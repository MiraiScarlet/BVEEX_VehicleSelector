using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

using BveTypes.ClassWrappers;

namespace VehicleSelector
{
    /// <summary>
    /// 旧 AtsEX 用の車両プラグインを使う車両を、BveEX の「レガシーモード」で読み込ませます。
    /// BveEX はこのような車両を見つけると、元のシナリオファイルを開き直す形で BVE を再起動する。再起動後は本プラグインが動かず、
    /// 選んだ車両も 32bit ATS の中継も失われるため、それらを書き込んだ一時シナリオ (%TEMP%) を代わりに開かせる。
    /// 元のシナリオ・車両ファイルは変更しません。
    /// </summary>
    internal static class LegacyMode
    {
        private static string RootDirectory => Path.Combine(Path.GetTempPath(), "VehicleSelector", "legacy");

        /// <summary>レガシーモードが必要な車両かどうか。</summary>
        public static bool IsRequired(string vehiclePath) => FindAtsExPluginUsing(vehiclePath) != null;

        /// <summary>車両が使う旧 AtsEX 用の PluginUsing ファイルを、BveEX と同じ順番で探します。無ければ <see langword="null"/>。</summary>
        private static string FindAtsExPluginUsing(string vehiclePath)
        {
            if (string.IsNullOrEmpty(vehiclePath) || !File.Exists(vehiclePath)) return null;

            string directory = Path.GetDirectoryName(vehiclePath);
            string path = new[] { Path.GetFileNameWithoutExtension(vehiclePath) + ".VehiclePluginUsing.xml", "VehiclePluginUsing.xml" }
                .Select(name => Path.Combine(directory, name)).FirstOrDefault(File.Exists);
            if (path is null) return null;

            try
            {
                return XDocument.Load(path).Root.Name.LocalName == "AtsExPluginUsing" ? path : null;
            }
            catch
            {
                // 壊れたファイルのエラーは BveEX に表示してもらう
                return null;
            }
        }

        /// <summary>選ばれた車両を指定した一時シナリオを作り、そのパスを返します。</summary>
        public static string CreateScenario(string scenarioPath, string vehiclePath, Settings settings)
        {
            string directory = Path.Combine(RootDirectory, Hash(scenarioPath + "|" + vehiclePath));
            Directory.CreateDirectory(directory);

            string copiedVehicle = VehicleConverter.ConvertTo(directory, vehiclePath, AtsBridge.DefaultArrayLength, soundPath =>
            {
                RunSoundOverride runOverride = settings.GetRunSoundOverride(soundPath);
                return runOverride is null ? soundPath : SoundDefinition.CreateOverriddenFile(soundPath, runOverride);
            });
            CopyPluginUsing(FindAtsExPluginUsing(vehiclePath), Path.Combine(directory, Path.GetFileNameWithoutExtension(copiedVehicle) + ".VehiclePluginUsing.xml"));

            string scenarioDirectory = Path.GetDirectoryName(scenarioPath);
            StringBuilder builder = new StringBuilder("BveTs Scenario 2.00\r\n");
            foreach (string rawLine in SoundDefinition.ReadLines(scenarioPath).Skip(1))
            {
                string line = VehicleConverter.StripComment(rawLine).Trim();
                int equal = line.IndexOf('=');
                if (equal <= 0) continue;

                string key = line.Substring(0, equal).Trim();
                string value = line.Substring(equal + 1).Trim();
                switch (key.ToLowerInvariant())
                {
                    case "vehicle":
                        continue;
                    case "route":
                        // 「a.txt * 1.3 | b.txt」のようなランダム指定にも対応する
                        value = string.Join(" | ", value.Split('|').Select(item => ResolveWeighted(item, scenarioDirectory)));
                        break;
                    case "image":
                        if (value.Length > 0) value = SoundDefinition.Resolve(value, scenarioDirectory);
                        break;
                }
                builder.Append($"{key} = {value}\r\n");
            }
            builder.Append($"Vehicle = {copiedVehicle}\r\n");

            // 車両の変換コピーと同じ名前にならないよう、シナリオは下のフォルダに置く
            string outputDirectory = Path.Combine(directory, "Scenario");
            Directory.CreateDirectory(outputDirectory);
            string outputPath = Path.Combine(outputDirectory, Path.GetFileName(scenarioPath));
            File.WriteAllText(outputPath, builder.ToString(), new UTF8Encoding(true));
            return outputPath;
        }

        /// <summary>
        /// 指定したシナリオを開く形で、BVE をレガシーモードで再起動します。成功した場合、このメソッドから戻りません。
        /// </summary>
        public static void Restart(MainForm mainForm, ScenarioInfo scenarioInfo, string scenarioPath)
        {
            Type exceptionType = AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType("BveEx.Launching.LaunchModeException", false)).FirstOrDefault(type => type != null)
                ?? throw new NotSupportedException("この版の BveEX では、レガシーモードへの切り替え方法が分かりません。");
            Exception request = (Exception)Activator.CreateInstance(exceptionType, true);

            // BveEX は、この例外が投げられた時点 (FirstChanceException) で、開いているシナリオを /legacy 付きで開き直して終了する
            string originalPath = scenarioInfo.Path;
            ScenarioInfo originalScenarioInfo = mainForm.CurrentScenarioInfo;
            scenarioInfo.Path = scenarioPath;
            mainForm.CurrentScenarioInfo = scenarioInfo;
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            try
            {
                throw request;
            }
            catch (Exception ex) when (ex.GetType() == exceptionType)
            {
            }

            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            scenarioInfo.Path = originalPath;
            mainForm.CurrentScenarioInfo = originalScenarioInfo;
            throw new InvalidOperationException("レガシーモードで再起動できませんでした。");
        }

        /// <summary>
        /// シナリオを読み込まずに終了すると、BVE の後片付け (ファイナライザー) で例外が起きて異常終了として記録される。
        /// この時点で設定の保存と新しい BVE の起動は済んでいるので、後片付けをせずに終了する。
        /// </summary>
        private static void OnProcessExit(object sender, EventArgs e) => System.Diagnostics.Process.GetCurrentProcess().Kill();

        private static string ResolveWeighted(string item, string baseDirectory)
        {
            int star = item.LastIndexOf('*');
            string path = (star < 0 ? item : item.Substring(0, star)).Trim();
            if (path.Length > 0) path = SoundDefinition.Resolve(path, baseDirectory);
            return star < 0 ? path : $"{path} * {item.Substring(star + 1).Trim()}";
        }

        /// <summary>PluginUsing ファイルを、プラグインの場所を絶対パスにしてコピーします。</summary>
        private static void CopyPluginUsing(string source, string destination)
        {
            XDocument document = XDocument.Load(source);
            foreach (XAttribute attribute in document.Root.Descendants().Attributes("Path"))
            {
                if (attribute.Value.Length > 0) attribute.Value = SoundDefinition.Resolve(attribute.Value, Path.GetDirectoryName(source));
            }
            document.Save(destination);
        }

        private static string Hash(string text)
        {
            using (SHA1 sha1 = SHA1.Create())
            {
                return string.Concat(sha1.ComputeHash(Encoding.UTF8.GetBytes(text.ToLowerInvariant())).Take(6).Select(b => b.ToString("x2")));
            }
        }
    }
}

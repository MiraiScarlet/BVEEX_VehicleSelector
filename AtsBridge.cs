using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace VehicleSelector
{
    /// <summary>
    /// 32bit 版しかない ATS プラグインを、64bit の BVE で使えるようにする中継を用意します。
    /// 元の DLL・車両ファイルは変更せず、%TEMP% に中継 DLL (64bit) と設定ファイルを作り、そちらを読み込ませます。
    /// 中継 DLL は 32bit のホスト プロセスを起動し、元の DLL をそのプロセスで動かします。
    /// </summary>
    internal static class AtsBridge
    {
        private const ushort MachineX86 = 0x014C;
        private const ushort MachineX64 = 0x8664;

        private const string BridgeResource = "VehicleSelector.Native.AtsBridge64.dll";
        private const string HostFileName = "AtsHost32.exe";

        public const int DefaultArrayLength = 256;

        private static string RootDirectory => Path.Combine(Path.GetTempPath(), "VehicleSelector", "ats");

        /// <summary>
        /// 32bit ホスト (AtsHost32.exe) の場所。本プラグインの DLL と同じフォルダの VehicleSelector\ に置いたものを、そのまま起動します。
        /// </summary>
        public static string HostPath { get; private set; }

        public static void SetPluginDirectory(string directory) => HostPath = Path.Combine(directory, "VehicleSelector", HostFileName);

        /// <summary>DLL の CPU アーキテクチャ (PE ヘッダーの Machine)。読めなければ 0。</summary>
        public static ushort GetMachine(string path)
        {
            try
            {
                using (FileStream stream = File.OpenRead(path))
                using (BinaryReader reader = new BinaryReader(stream))
                {
                    if (reader.ReadUInt16() != 0x5A4D) return 0; // "MZ"
                    stream.Position = 0x3C;
                    int peOffset = reader.ReadInt32();
                    stream.Position = peOffset;
                    if (reader.ReadUInt32() != 0x00004550) return 0; // "PE\0\0"
                    return reader.ReadUInt16();
                }
            }
            catch
            {
                return 0;
            }
        }

        public static bool Is32Bit(string path) => GetMachine(path) == MachineX86;
        public static bool Is64Bit(string path) => GetMachine(path) == MachineX64;

        /// <summary>
        /// 64bit の BVE で読み込めない 32bit の ATS プラグインの指定を探します。見つからなければ <see langword="null"/>。
        /// </summary>
        /// <param name="vehiclePath">車両ファイル。</param>
        /// <param name="atsPluginPath">BVE が車両ファイルから読んだ ATS プラグイン (64bit 用) のパス。</param>
        public static string Find32BitPlugin(string vehiclePath, string atsPluginPath)
        {
            // 64bit 用の指定が既に使えるなら何もしない
            if (!string.IsNullOrEmpty(atsPluginPath) && File.Exists(atsPluginPath))
            {
                return Is32Bit(atsPluginPath) ? atsPluginPath : null;
            }

            if (string.IsNullOrEmpty(vehiclePath) || !File.Exists(vehiclePath)) return null;

            // 車両ファイルから「Ats32 =」(古い形式では「Ats =」) の指定を探す
            string directory = Path.GetDirectoryName(vehiclePath);
            string[] lines = SoundDefinition.ReadLines(vehiclePath);
            foreach (string key in new[] { "ats32", "ats" })
            {
                foreach (string rawLine in lines.Skip(1))
                {
                    string line = StripComment(rawLine);
                    int equal = line.IndexOf('=');
                    if (equal < 0) continue;
                    if (!string.Equals(line.Substring(0, equal).Trim(), key, StringComparison.OrdinalIgnoreCase)) continue;

                    string value = line.Substring(equal + 1).Trim();
                    if (value.Length == 0) continue;
                    string path = SoundDefinition.Resolve(value, directory);
                    if (File.Exists(path) && Is32Bit(path)) return path;
                }
            }
            return null;
        }

        private static string StripComment(string line)
        {
            int hash = line.IndexOf('#');
            int semicolon = line.IndexOf(';');
            int cut = hash < 0 ? semicolon : semicolon < 0 ? hash : Math.Min(hash, semicolon);
            return cut < 0 ? line : line.Substring(0, cut);
        }

        /// <summary>
        /// 指定した 32bit の ATS プラグインを中継する 64bit DLL を用意して、そのパスを返します。
        /// </summary>
        public static string Prepare(string plugin32Path, int arrayLength)
        {
            string hostPath = HostPath;
            if (hostPath is null || !File.Exists(hostPath))
            {
                throw new FileNotFoundException(
                    $"32bit の ATS プラグインを動かすプログラム ({HostFileName}) がありません。導入時にコピーしていないか、ウイルス対策ソフトに削除された可能性があります。\n{hostPath}", hostPath);
            }

            string binDirectory = Path.Combine(RootDirectory, "bin");
            string bridgeSource = ExtractResource(BridgeResource, Path.Combine(binDirectory, "AtsBridge64.dll"));

            // 元のプラグインごとにフォルダを分け、元と同じファイル名にする (BVE の表示やログで分かりやすいように)
            string directory = Path.Combine(RootDirectory, Hash(SoundDefinition.NormalizePath(plugin32Path)));
            Directory.CreateDirectory(directory);
            string bridgePath = Path.Combine(directory, Path.GetFileName(plugin32Path));

            CopyIfChanged(bridgeSource, bridgePath);

            string settings = string.Join("\n", plugin32Path, hostPath, Math.Max(1, arrayLength).ToString()) + "\n";
            string settingsPath = bridgePath + ".bridge";
            if (!File.Exists(settingsPath) || File.ReadAllText(settingsPath, Encoding.UTF8) != settings)
            {
                File.WriteAllText(settingsPath, settings, new UTF8Encoding(false));
            }

            return bridgePath;
        }

        /// <summary>
        /// 中継 DLL の設定ファイルにある配列の要素数を更新します。中継 DLL でなければ何もしません。
        /// (車両ファイルの読込時点では要素数が分からないため、車両の読込直前に合わせる)
        /// </summary>
        public static void UpdateArrayLength(string bridgePath, int arrayLength)
        {
            if (string.IsNullOrEmpty(bridgePath)) return;
            string settingsPath = bridgePath + ".bridge";
            if (!File.Exists(settingsPath)) return;

            string[] lines = File.ReadAllText(settingsPath, Encoding.UTF8).Split('\n');
            if (lines.Length < 2) return;

            string settings = string.Join("\n", lines[0], lines[1], Math.Max(1, arrayLength).ToString()) + "\n";
            if (File.ReadAllText(settingsPath, Encoding.UTF8) != settings) File.WriteAllText(settingsPath, settings, new UTF8Encoding(false));
        }

        private static string ExtractResource(string resourceName, string path)
        {
            byte[] bytes;
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
                ?? throw new FileNotFoundException("中継用のファイルがプラグインに含まれていません。", resourceName))
            using (MemoryStream memory = new MemoryStream())
            {
                stream.CopyTo(memory);
                bytes = memory.ToArray();
            }

            if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes)) return path;

            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, bytes);
            return path;
        }

        /// <summary>
        /// 内容が違うときだけコピーします。前回の読込で BVE が中継 DLL を読み込んだままなら、
        /// 上書きできないが内容は同じなので問題ない。
        /// </summary>
        private static void CopyIfChanged(string source, string destination)
        {
            if (File.Exists(destination) && File.ReadAllBytes(destination).SequenceEqual(File.ReadAllBytes(source))) return;
            File.Copy(source, destination, true);
        }

        private static string Hash(string text)
        {
            using (SHA1 sha1 = SHA1.Create())
            {
                byte[] hash = sha1.ComputeHash(Encoding.UTF8.GetBytes(text.ToLowerInvariant()));
                return string.Concat(hash.Take(6).Select(b => b.ToString("x2")));
            }
        }
    }
}

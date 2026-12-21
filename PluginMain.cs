using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

using BveTypes.ClassWrappers;
using FastMember;
using ObjectiveHarmonyPatch;
using TypeWrapping;

using BveEx.PluginHost;
using BveEx.PluginHost.Plugins;
using BveEx.PluginHost.Plugins.Extensions;

namespace VehicleSelector
{
    /// <summary>
    /// シナリオの読込開始時に車両ファイルの指定を差し替える BveEX 拡張機能です。
    /// </summary>
    [Plugin(PluginType.Extension)]
    [Togglable]
    [HideExtensionMain]
    public class PluginMain : AssemblyPluginBase, ITogglableExtension
    {
        private const string Caption = "車両選択 (BveEX 拡張機能)";
        private const string MissingVehiclePlaceholderName = "(車両未指定)";
        private const string MissingVehicleTitle = "(車両未指定)";
        private const string VehicleNotFoundTitle = "(車両ファイルなし)";
        private static readonly System.Drawing.Color VehicleNotFoundForeColor = System.Drawing.Color.FromArgb(0xA0, 0x10, 0x48);
        private static readonly System.Drawing.Color VehicleNotFoundBackColor = System.Drawing.Color.FromArgb(0xFD, 0xE2, 0xEA);
        private const string Ats32Mark = "(32bit ATS)";
        private static readonly System.Drawing.Color Ats32ForeColor = System.Drawing.Color.FromArgb(0x60, 0x30, 0x98);
        private static readonly System.Drawing.Color Ats32BackColor = System.Drawing.Color.FromArgb(0xF0, 0xE6, 0xFC);
        private static readonly System.Drawing.Color MissingVehicleForeColor = System.Drawing.Color.FromArgb(0xB0, 0x30, 0x00);
        private static readonly System.Drawing.Color MissingVehicleBackColor = System.Drawing.Color.FromArgb(0xFF, 0xF0, 0xD8);

        /// <summary>差し替える前の車両の指定。元に戻すときに使う。</summary>
        private sealed class OriginalVehicle
        {
            public object FileList { get; set; }
            public string Title { get; set; }
        }

        private readonly Settings Settings;
        private readonly HarmonyPatch VehicleLoadPatch;
        private readonly HarmonyPatch ScenarioFromFilePatch;

        /// <summary>BVE の RandomFileList の (ファイル指定, 基準ディレクトリ) コンストラクタ。シナリオファイルの読込と同じ方法で車両リストを作るのに使う。</summary>
        private readonly ConstructorInfo FileListConstructor;

        /// <summary>BVE の RandomFileList の、各ファイルのヘッダーを読み込むメソッド。見つからなければ <see langword="null"/>。</summary>
        private readonly MethodInfo FileListReadHeaders;

        /// <summary>生成したサウンド定義ファイル → 元のサウンド定義ファイル。</summary>
        private readonly Dictionary<string, string> GeneratedSoundFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 車両の指定を差し替えた <see cref="ScenarioInfo"/> (のオリジナル オブジェクト) と、差し替える前の指定。
        /// 「シナリオの選択」画面が同じインスタンスを使い回しても、次回は元の指定から選び直せるようにするために使う。
        /// </summary>
        private readonly ConditionalWeakTable<object, OriginalVehicle> OriginalVehicles = new ConditionalWeakTable<object, OriginalVehicle>();

        /// <summary>直近の読込で適用した内容。再読込のときに同じ車両を使うために覚えておく。</summary>
        private string LastScenarioPath;
        private string LastVehiclePath;

        /// <summary>BveEX が BVE5 と BVE6 で状態を共有しても困らないよう、BVE5 で動かないことはここに反映しない (<see cref="IsSupported"/> で判断する)。</summary>
        public bool IsEnabled { get; set; } = true;

        /// <summary>BVE6 で読み込まれたか。BVE5 では何もしない。</summary>
        private static bool IsSupported => App.Instance.BveVersion.Major >= 6;

        public override string Description => IsSupported ? base.Description : "BVE5 では動作しません (BVE6 専用)。";

        public PluginMain(PluginBuilder builder) : base(builder)
        {
            if (!IsSupported)
            {
                Log($"Disabled: BVE {App.Instance.BveVersion} is not supported.");
                return;
            }

            string location = string.IsNullOrEmpty(Location) ? typeof(PluginMain).Assembly.Location : Location;
            string settingsPath = Path.Combine(Path.GetDirectoryName(location), Path.GetFileNameWithoutExtension(location) + ".settings.xml");
            Settings = Settings.Load(settingsPath);
            AtsBridge.SetPluginDirectory(Path.GetDirectoryName(location));

            // BveTypes の型定義にはこのコンストラクタが登録されていないので、元の型から直接取得する
            Type fileListType = BveHacker.BveTypes.GetClassInfoOf<RandomFileList>().OriginalType;
            FileListConstructor = fileListType.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(string), typeof(string) }, null)
                ?? throw new MissingMethodException(fileListType.FullName, ".ctor(string, string)");

            // 各ファイルの先頭行 (ヘッダー) を読んで設定するメソッド。シナリオ一覧はこのヘッダーが正しいシナリオだけを表示する。
            // 難読化された名前に頼らないよう、引数なし・戻り値 void の宣言メソッドを探す
            FileListReadHeaders = fileListType
                .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .SingleOrDefault(m => m.ReturnType == typeof(void) && m.GetParameters().Length == 0);

            BveHacker.ScenarioOpened += OnScenarioOpened;
            BveHacker.ScenarioCreated += OnScenarioCreated;

            // 車両の読込直前にサウンド定義の参照先を差し替える (元のファイルには書き込まない)
            ClassMemberSet vehicleMembers = BveHacker.BveTypes.GetClassInfoOf<Vehicle>();
            FastMethod loadMethod = vehicleMembers.GetSourceMethodOf(nameof(Vehicle.Load));
            VehicleLoadPatch = HarmonyPatch.Patch(nameof(VehicleSelector), loadMethod.Source, PatchType.Prefix);
            VehicleLoadPatch.Invoked += OnVehicleLoading;

            // シナリオファイルを読んだ直後に、車両未指定のシナリオへ仮の車両指定を入れて「車両未指定」エラーを消す。
            // BVE はこのエラーを読込開始前に判定するため、ScenarioOpened の時点では遅い。
            ClassMemberSet scenarioInfoMembers = BveHacker.BveTypes.GetClassInfoOf<ScenarioInfo>();
            FastMethod fromFileMethod = scenarioInfoMembers.GetSourceMethodOf(nameof(ScenarioInfo.FromFile));
            ScenarioFromFilePatch = HarmonyPatch.Patch(nameof(VehicleSelector), fromFileMethod.Source, PatchType.Postfix);
            ScenarioFromFilePatch.Invoked += OnScenarioFileLoaded;

            // シナリオ一覧を作り終えた直後に、車両未指定の行へ色を付ける
            MethodBase fillList = FindScenarioListFillMethod(fromFileMethod.Source);
            if (fillList is null)
            {
                Log("Scenario list method not found; rows will not be colored.");
            }
            else
            {
                ScenarioListPatch = HarmonyPatch.Patch(nameof(VehicleSelector), fillList, PatchType.Postfix);
                ScenarioListPatch.Invoked += OnScenarioListFilled;
            }

            // 車両ファイルの読込を横取りし、BVE6 で読めない車両ファイル (古い形式・32bit の ATS のみ) は変換したコピーを読ませる
            FastMethod vehicleFromFile = BveHacker.BveTypes.GetClassInfoOf<VehicleFile>().GetSourceMethodOf(nameof(VehicleFile.FromFile));
            VehicleFromFilePatch = HarmonyPatch.Patch(nameof(VehicleSelector), vehicleFromFile.Source, PatchType.Prefix);
            VehicleFromFilePatch.Invoked += OnVehicleFileLoading;

            // シナリオ一覧は車両ファイルのヘッダーで表示するかを決めるので、古い形式 (0.03・1.00) も受け付けるようにする (メモリ上のみ)
            AcceptOldVehicleHeaders();
        }

        private readonly HarmonyPatch VehicleFromFilePatch;

        /// <summary>シナリオ一覧を作るメソッドへのパッチ。メソッドが見つからなければ <see langword="null"/>。</summary>
        private readonly HarmonyPatch ScenarioListPatch;

        /// <summary>
        /// 「シナリオの選択」画面の、一覧を作るメソッドを探します。
        /// 難読化された名前に頼らないよう、シナリオファイルの読込メソッドを呼び出しているメソッドを探します。
        /// </summary>
        private MethodBase FindScenarioListFillMethod(MethodBase scenarioFromFile)
        {
            const byte Call = 0x28;
            Type formType = BveHacker.BveTypes.GetClassInfoOf<ScenarioSelectionForm>().OriginalType;
            return formType
                .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .FirstOrDefault(method =>
                {
                    if (method.ReturnType != typeof(void) || method.GetParameters().Length != 0) return false;

                    byte[] il = method.GetMethodBody()?.GetILAsByteArray();
                    if (il is null) return false;
                    for (int i = 0; i + 4 < il.Length; i++)
                    {
                        if (il[i] == Call && BitConverter.ToInt32(il, i + 1) == scenarioFromFile.MetadataToken) return true;
                    }
                    return false;
                });
        }

        /// <summary>
        /// 指定された車両の ATS が 32bit 版しかないシナリオのファイル名。
        /// 一覧は 1 フォルダ分を毎回読み直すので、ファイル名だけで区別できる。
        /// </summary>
        private readonly HashSet<string> Ats32Scenarios = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private bool HasOnly32BitAts(string vehiclePath)
        {
            try
            {
                return VehicleConverter.HasOnly32BitAts(vehiclePath);
            }
            catch (Exception ex)
            {
                Log($"HasOnly32BitAts failed: {vehiclePath}: {ex.Message}");
                return false;
            }
        }

        private PatchInvokationResult OnScenarioListFilled(object sender, PatchInvokedEventArgs e)
        {
            const int VehicleColumn = 2;
            const int FileNameColumn = 5;
            try
            {
                if (!IsEnabled && e.Instance is Form disabledForm)
                {
                    if (ScenarioListFilters.TryGetValue(disabledForm, out ScenarioListFilter unused))
                    {
                        unused.Reset();
                        unused.SetVisible(false);
                    }
                }
                else if (e.Instance is Form form)
                {
                    int count = 0;
                    int ats32Count = 0;
                    int notFoundCount = 0;
                    ListView listView = FindControls<ListView>(form).FirstOrDefault();
                    if (listView != null)
                    {
                        ScenarioListFilter filter = GetScenarioListFilter(form, listView);
                        filter?.Reset();

                        foreach (ListViewItem item in listView.Items)
                        {
                            if (item.SubItems.Count <= FileNameColumn) continue;

                            ListViewItem.ListViewSubItem vehicle = item.SubItems[VehicleColumn];
                            if (vehicle.Text.StartsWith(MissingVehicleTitle, StringComparison.Ordinal))
                            {
                                item.ForeColor = MissingVehicleForeColor;
                                item.BackColor = MissingVehicleBackColor;
                                filter?.AddMissingVehicle(item);
                                count++;
                            }
                            else if (vehicle.Text.StartsWith(VehicleNotFoundTitle, StringComparison.Ordinal))
                            {
                                item.ForeColor = VehicleNotFoundForeColor;
                                item.BackColor = VehicleNotFoundBackColor;
                                filter?.AddVehicleNotFound(item);
                                notFoundCount++;
                            }
                            else if (Ats32Scenarios.Contains(item.SubItems[FileNameColumn].Text))
                            {
                                // 車両名は読込後にも使われるので、ScenarioInfo ではなく一覧の表示だけを変える
                                vehicle.Text = $"{Ats32Mark} {vehicle.Text}".TrimEnd();
                                item.ForeColor = Ats32ForeColor;
                                item.BackColor = Ats32BackColor;
                                filter?.AddAts32(item);
                                ats32Count++;
                            }
                        }

                        filter?.Apply();
                    }
                    Log($"Scenario list: {count} row(s) without vehicle, {notFoundCount} row(s) with vehicle file not found, {ats32Count} row(s) with 32-bit ATS only");
                }
            }
            catch (Exception ex)
            {
                Log($"OnScenarioListFilled failed: {ex}");
            }

            return PatchInvokationResult.DoNothing(e);
        }

        private readonly ConditionalWeakTable<Form, ScenarioListFilter> ScenarioListFilters = new ConditionalWeakTable<Form, ScenarioListFilter>();

        /// <summary>画面ごとの絞り込み。初回はツールバーにチェックボックスを追加する。ツールバーが無ければ <see langword="null"/>。</summary>
        private ScenarioListFilter GetScenarioListFilter(Form form, ListView listView)
        {
            if (!ScenarioListFilters.TryGetValue(form, out ScenarioListFilter filter))
            {
                ToolStrip toolStrip = FindControls<ToolStrip>(form).FirstOrDefault();
                if (toolStrip is null) return null;

                MethodInfo regroup = FindRegroupMethod(form.GetType());
                if (regroup is null) Log("Regroup method not found; groups will not be refreshed.");

                filter = new ScenarioListFilter(listView, toolStrip, Settings, regroup is null ? (Action)null : () => regroup.Invoke(form, null), SaveSettings, Log,
                    MissingVehicleForeColor, MissingVehicleBackColor, VehicleNotFoundForeColor, VehicleNotFoundBackColor, Ats32ForeColor, Ats32BackColor);
                ScenarioListFilters.Add(form, filter);
            }

            filter.SetVisible(true);
            return filter;
        }

        /// <summary>
        /// BVE の、一覧の見出し (グループ) を作り直すメソッドを探します。
        /// 難読化された名前に頼らないよう、行に見出しを設定しているメソッドを探します。
        /// </summary>
        private static MethodInfo FindRegroupMethod(Type formType)
        {
            const byte CallVirt = 0x6F;
            MethodInfo setGroup = typeof(ListViewItem).GetProperty(nameof(ListViewItem.Group)).GetSetMethod();

            for (Type type = formType; type != null && type != typeof(Form); type = type.BaseType)
            {
                foreach (MethodInfo method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (method.ReturnType != typeof(void) || method.GetParameters().Length != 0) continue;

                    byte[] il = method.GetMethodBody()?.GetILAsByteArray();
                    if (il is null) continue;
                    for (int i = 0; i + 4 < il.Length; i++)
                    {
                        if (il[i] != CallVirt) continue;
                        try
                        {
                            if (type.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1)) == setGroup) return method;
                        }
                        catch (ArgumentException)
                        {
                            // 命令ではなく、たまたま同じ値のデータだった
                        }
                    }
                }
            }
            return null;
        }

        private static IEnumerable<T> FindControls<T>(Control parent) where T : Control =>
            parent.Controls.Cast<Control>().SelectMany(child => (child is T found ? new[] { found } : new T[0]).Concat(FindControls<T>(child)));

        private FieldInfo VehicleHeaderField;
        private string[] OriginalVehicleHeaders;

        /// <summary>BVE6 は受け付けないが、VehicleConverter で 2.00 形式に変換して読める車両ファイルのヘッダー。キーは 2.00 形式と同じ。</summary>
        private static readonly string[] OldVehicleHeaders = { "bvets vehicle 0.03", "bvets vehicle 1.00" };

        private void AcceptOldVehicleHeaders()
        {
            try
            {
                Type vehicleFileType = BveHacker.BveTypes.GetClassInfoOf<VehicleFile>().OriginalType;
                foreach (FieldInfo field in vehicleFileType.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (field.FieldType != typeof(string[]) || !(field.GetValue(null) is string[] headers)) continue;
                    if (!headers.Any(h => h.StartsWith("bvets vehicle", StringComparison.OrdinalIgnoreCase))) continue;
                    string[] missing = OldVehicleHeaders.Except(headers, StringComparer.OrdinalIgnoreCase).ToArray();
                    if (missing.Length == 0) return;

                    VehicleHeaderField = field;
                    OriginalVehicleHeaders = headers;
                    field.SetValue(null, headers.Concat(missing).ToArray());
                    return;
                }
            }
            catch (Exception ex)
            {
                Log($"AcceptOldVehicleHeaders failed: {ex}");
            }
        }

        private PatchInvokationResult OnVehicleFileLoading(object sender, PatchInvokedEventArgs e)
        {
            if (!IsEnabled) return PatchInvokationResult.DoNothing(e);

            string vehiclePath = e.Args[1] as string;
            string convertedPath;
            try
            {
                convertedPath = VehicleConverter.Convert(vehiclePath, AtsBridge.DefaultArrayLength);
            }
            catch (Exception ex)
            {
                Log($"Vehicle conversion failed: {vehiclePath}: {ex}");
                MessageBox.Show($"車両ファイルを BVE6 用に変換できませんでした。そのまま読み込みます。\n{vehiclePath}\n\n{ex.Message}", Caption,
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return PatchInvokationResult.DoNothing(e);
            }
            if (convertedPath is null) return PatchInvokationResult.DoNothing(e);

            Log($"Vehicle converted: {vehiclePath} -> {convertedPath}");

            // BVE の読込処理に渡すファイル名を、変換したコピーに差し替える (Harmony の __args への書き込みは元のメソッドに反映される)
            e.Args[1] = convertedPath;
            return PatchInvokationResult.DoNothing(e);
        }

        public override void Dispose()
        {
            if (!IsSupported) return;

            BveHacker.ScenarioOpened -= OnScenarioOpened;
            BveHacker.ScenarioCreated -= OnScenarioCreated;
            VehicleLoadPatch.Dispose();
            ScenarioFromFilePatch.Dispose();
            ScenarioListPatch?.Dispose();
            VehicleFromFilePatch.Dispose();
            if (VehicleHeaderField != null) VehicleHeaderField.SetValue(null, OriginalVehicleHeaders);
        }

        public override void Tick(TimeSpan elapsed)
        {
        }

        /// <summary>
        /// BVE がシナリオファイルの Vehicle = の行を読むのと同じ方法で、車両リストを作ります。
        /// </summary>
        private RandomFileList CreateFileList(string fileSpec, string baseDirectory)
        {
            object list = FileListConstructor.Invoke(new object[] { fileSpec, baseDirectory ?? "" });
            FileListReadHeaders?.Invoke(list, null);
            return RandomFileList.FromSource(list);
        }

        /// <summary>
        /// 車両未指定のシナリオに入れる仮の車両ファイルを用意して、そのパスを返します。
        /// シナリオ一覧に表示されるよう、正しい車両ファイルのヘッダーだけを持つファイルにする。
        /// </summary>
        private static string GetPlaceholderVehiclePath()
        {
            string directory = Path.Combine(Path.GetTempPath(), "VehicleSelector");
            string path = Path.Combine(directory, MissingVehiclePlaceholderName);
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(directory);
                File.WriteAllText(path, "BveTs Vehicle 2.00\r\n# VehicleSelector: 車両が指定されていないシナリオ用の仮ファイルです。\r\n", new System.Text.UTF8Encoding(false));
            }
            return path;
        }

        /// <summary>車両未指定のシナリオに入れた仮の車両指定かどうか。</summary>
        private static bool IsPlaceholder(string path) =>
            !string.IsNullOrEmpty(path) && string.Equals(Path.GetFileName(path), MissingVehiclePlaceholderName, StringComparison.Ordinal);

        /// <summary>車両は指定されているが、そのファイルが見つからないシナリオ (のオリジナル オブジェクト) と、指定されているパス。</summary>
        private readonly ConditionalWeakTable<object, string[]> NotFoundVehicles = new ConditionalWeakTable<object, string[]>();

        /// <summary>
        /// 車両ファイルを指しているつもりの指定かどうか。値が空 (シナリオのフォルダを指す) のほか、
        /// 「ATS-P搭載車」のような説明書きも「指定なし」として扱うため、拡張子の有無で見分ける。
        /// </summary>
        private static bool LooksLikeVehicleFile(string path) =>
            !string.IsNullOrEmpty(path) && !Directory.Exists(path) && Path.HasExtension(path);

        private PatchInvokationResult OnScenarioFileLoaded(object sender, PatchInvokedEventArgs e)
        {
            if (!IsEnabled || e.ReturnValue is null) return PatchInvokationResult.DoNothing(e);

            try
            {
                ScenarioInfo scenarioInfo = ScenarioInfo.FromSource(e.ReturnValue);
                RandomFileList vehicleFiles = scenarioInfo.VehicleFiles;

                // 「Vehicle =」の行が無い・値が空 (シナリオのフォルダを指す)・存在しないファイルを指す場合は、車両未指定として扱う
                string[] existingVehicles = vehicleFiles?.Select(file => file.Path).Where(File.Exists).ToArray() ?? new string[0];
                string scenarioFileName = Path.GetFileName(scenarioInfo.Path);
                Ats32Scenarios.Remove(scenarioFileName);
                if (existingVehicles.Length > 0)
                {
                    // ランダム指定で複数ある場合は、どの車両も 32bit 版の ATS しかないときだけ目印を付ける
                    if (existingVehicles.All(HasOnly32BitAts)) Ats32Scenarios.Add(scenarioFileName);
                    return PatchInvokationResult.DoNothing(e);
                }

                Log($"FromFile: {e.Args?.FirstOrDefault()} vehicles=[{(vehicleFiles is null ? "null" : string.Join(" | ", vehicleFiles.Select(f => f.Path)))}]");

                // 仮の車両指定を入れる。読込開始時 (ScenarioOpened) に、選ばれた車両で作り直す
                scenarioInfo.VehicleFiles = CreateFileList(GetPlaceholderVehiclePath(), scenarioInfo.DirectoryName);
                // 一覧で見分けられるように、車両名の先頭に目印を付ける (読込時は ApplyVehicle が実際の車両名に置き換える)
                string[] notFoundVehicles = vehicleFiles?.Select(file => file.Path).Where(LooksLikeVehicleFile).ToArray() ?? new string[0];
                NotFoundVehicles.Remove(scenarioInfo.Src);
                if (notFoundVehicles.Length > 0) NotFoundVehicles.Add(scenarioInfo.Src, notFoundVehicles);
                scenarioInfo.VehicleTitle = $"{(notFoundVehicles.Length > 0 ? VehicleNotFoundTitle : MissingVehicleTitle)} {scenarioInfo.VehicleTitle}".TrimEnd();

                RemoveVehicleNotSetErrors(scenarioInfo);
                Log($"  -> placeholder set: vehicles=[{string.Join(" | ", scenarioInfo.VehicleFiles.Select(f => f.Path))}] errors={scenarioInfo.ScenarioFileLoadErrors?.Count} readHeaders={(FileListReadHeaders is null ? "missing" : FileListReadHeaders.Name)}");
            }
            catch (Exception ex)
            {
                Log($"  !! {ex}");
            }

            return PatchInvokationResult.DoNothing(e);
        }

        private static readonly string LogPath = Path.Combine(Path.GetTempPath(), "VehicleSelector", "log.txt");

        private static void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath));
                File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff} {message}\r\n", new System.Text.UTF8Encoding(false));
            }
            catch
            {
            }
        }

        /// <summary>
        /// 「車両ファイルが指定されていない」というシナリオファイルの読込エラーを取り除きます。
        /// </summary>
        private static void RemoveVehicleNotSetErrors(ScenarioInfo scenarioInfo)
        {
            var errors = scenarioInfo.ScenarioFileLoadErrors;
            if (errors is null) return;

            for (int i = errors.Count - 1; i >= 0; i--)
            {
                string text = errors[i].Text ?? "";
                if (text.IndexOf("Vehicle", StringComparison.OrdinalIgnoreCase) >= 0 || text.Contains("車両")) errors.RemoveAt(i);
            }
        }

        private PatchInvokationResult OnVehicleLoading(object sender, PatchInvokedEventArgs e)
        {
            if (!IsEnabled) return PatchInvokationResult.DoNothing(e);

            VehicleFile atsVehicleFile = VehicleFile.FromSource(e.Args[1]);
            Log($"Vehicle.Load: {atsVehicleFile.Path} ats={atsVehicleFile.AtsPluginPath}");
            ApplyAtsBridge(atsVehicleFile, e.Instance);

            string soundPath = null;
            try
            {
                VehicleFile vehicleFile = atsVehicleFile;
                soundPath = vehicleFile.SoundPath;
                if (string.IsNullOrEmpty(soundPath)) return PatchInvokationResult.DoNothing(e);

                soundPath = SoundDefinition.Resolve(soundPath, Path.GetDirectoryName(vehicleFile.Path));

                // 再読込で前回生成したファイルが渡された場合は、元のファイルから作り直す
                if (GeneratedSoundFiles.TryGetValue(soundPath, out string originalSoundPath)) soundPath = originalSoundPath;

                RunSoundOverride runOverride = Settings.GetRunSoundOverride(soundPath);
                if (runOverride is null)
                {
                    vehicleFile.SoundPath = soundPath;
                    return PatchInvokationResult.DoNothing(e);
                }

                string generatedPath = SoundDefinition.CreateOverriddenFile(soundPath, runOverride);
                GeneratedSoundFiles[SoundDefinition.NormalizePath(generatedPath)] = soundPath;
                vehicleFile.SoundPath = generatedPath;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"走行音の差し替えに失敗しました。元のサウンド定義で読み込みます。\n{soundPath}\n\n{ex.Message}", Caption,
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            return PatchInvokationResult.DoNothing(e);
        }

        /// <summary>
        /// 路線の読込が終わったら、路線で使われている走行音の番号を記録します。
        /// 次に走行音の編集画面を開いたとき、BVE が解析した正確な番号を表示できるようにするため。
        /// </summary>
        private void OnScenarioCreated(ScenarioCreatedEventArgs e)
        {
            try
            {
                string routePath = OpenedScenarioInfo?.RouteFiles?.SelectedFile?.Path;
                if (string.IsNullOrEmpty(routePath)) return;

                RouteRunSoundUsage usage = RouteRunSounds.FromMap(e.Scenario.Map);
                Settings.SetRouteRunSounds(ToFullPath(routePath, OpenedScenarioInfo.DirectoryName), usage);
                SaveSettings();
                Log($"Recorded run sounds: {routePath} -> [{string.Join(", ", usage.Indices.Select(p => $"{p.Key}@{p.Value:0}"))}]");
            }
            catch (Exception ex)
            {
                Log($"Recording run sounds failed: {ex}");
            }
        }

        /// <summary>直近に開かれたシナリオ。路線の読込後に、どの路線ファイルを読んだかを知るために使う。</summary>
        private ScenarioInfo OpenedScenarioInfo;

        /// <summary>
        /// 車両の ATS プラグインが 32bit 版しかない場合に、64bit の中継 DLL を読み込ませます。
        /// 元の DLL・車両ファイルは変更しない。
        /// </summary>
        private void ApplyAtsBridge(VehicleFile vehicleFile, object vehicleSource)
        {
            string plugin32Path = null;
            try
            {
                // 車両ファイルを変換した時点で中継 DLL を指定済みなら、配列の要素数だけ合わせる
                AtsBridge.UpdateArrayLength(vehicleFile.AtsPluginPath, GetAtsArrayLength(vehicleSource));

                plugin32Path = AtsBridge.Find32BitPlugin(vehicleFile.Path, vehicleFile.AtsPluginPath);
                if (plugin32Path is null) return;

                string bridgePath = AtsBridge.Prepare(plugin32Path, GetAtsArrayLength(vehicleSource));
                vehicleFile.AtsPluginPath = bridgePath;
                Log($"ATS bridge: {plugin32Path} -> {bridgePath}");
            }
            catch (Exception ex)
            {
                Log($"ATS bridge failed: {ex}");
                MessageBox.Show($"32bit の ATS プラグインを中継する準備に失敗しました。ATS プラグインなしで読み込みます。\n{plugin32Path}\n\n{ex.Message}", Caption,
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>BVE が ATS プラグインに渡すパネル・サウンド配列の要素数。AtsArrayExtender などで拡張されている場合に合わせる。</summary>
        private static int GetAtsArrayLength(object vehicleSource)
        {
            try
            {
                AtsPlugin atsPlugin = Vehicle.FromSource(vehicleSource).Instruments.AtsPlugin;
                int panel = atsPlugin.PanelArray?.Length ?? AtsBridge.DefaultArrayLength;
                int sound = atsPlugin.SoundArray?.Length ?? AtsBridge.DefaultArrayLength;
                int length = Math.Min(panel, sound);
                return length > 0 ? length : AtsBridge.DefaultArrayLength;
            }
            catch
            {
                return AtsBridge.DefaultArrayLength;
            }
        }

        private void OnScenarioOpened(ScenarioOpenedEventArgs e)
        {
            OpenedScenarioInfo = e.ScenarioInfo;
            try
            {
                ApplyVehicle(e.ScenarioInfo, e.IsReload);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"車両の差し替えに失敗しました。シナリオの指定どおりに読み込みます。\n\n{ex}", Caption,
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ApplyVehicle(ScenarioInfo scenarioInfo, bool isReload)
        {
            object key = scenarioInfo.Src;

            if (OriginalVehicles.TryGetValue(key, out OriginalVehicle original))
            {
                // 再読込で前回と同じインスタンスが来たときは、差し替えたままにしておく
                if (isReload && IsEnabled) return;

                // 前回の差し替えを元に戻してから選び直す
                scenarioInfo.VehicleFiles = RandomFileList.FromSource(original.FileList);
                scenarioInfo.VehicleTitle = original.Title;
                OriginalVehicles.Remove(key);
            }

            if (!IsEnabled) return;

            RandomFileList vehicleFiles = scenarioInfo.VehicleFiles;
            string[] currentPaths = vehicleFiles?.Select(file => file.Path).ToArray() ?? new string[0];

            // 車両が指定されていないシナリオは、指定どおりに読み込めないので必ず車両を選んでもらう
            bool isVehicleMissing = currentPaths.Length == 0 || currentPaths.All(IsPlaceholder);

            string scenarioPath = scenarioInfo.Path;
            string vehiclePath;
            if (isReload && string.Equals(LastScenarioPath, scenarioPath, StringComparison.OrdinalIgnoreCase))
            {
                // 再読込 (ScenarioInfo が作り直された場合) は確認せず前回の選択を使う
                vehiclePath = LastVehiclePath;
            }
            else if (Settings.UseSpecifiedVehicle && !isVehicleMissing)
            {
                // ダイアログを出さず、シナリオに指定された車両をそのまま使う (前回の選択は残しておく)
                vehiclePath = null;
                Log($"Vehicle dialog skipped: {scenarioPath}");
            }
            else
            {
                Settings.LastChoices.TryGetValue(scenarioPath ?? "", out string preselected);
                if (isVehicleMissing && preselected is null) preselected = Settings.RecentVehicles.FirstOrDefault();

                string[] displayPaths = isVehicleMissing
                    ? new string[0]
                    : currentPaths.Select(path => ToFullPath(path, scenarioInfo.DirectoryName)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

                string[] routePaths = scenarioInfo.RouteFiles?.Select(file => ToFullPath(file.Path, scenarioInfo.DirectoryName))
                    .Where(path => !string.IsNullOrEmpty(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? new string[0];

                using (VehicleSelectForm form = new VehicleSelectForm(scenarioInfo.Title, scenarioPath, displayPaths, preselected, Settings, isVehicleMissing, routePaths,
                    isVehicleMissing && NotFoundVehicles.TryGetValue(key, out string[] notFoundVehicles) ? notFoundVehicles : null))
                {
                    DialogResult result = form.ShowDialog(BveHacker.MainFormSource as IWin32Window);
                    vehiclePath = result == DialogResult.OK ? form.SelectedVehiclePath : null;

                    if (result == DialogResult.OK)
                    {
                        if (vehiclePath is null)
                        {
                            Settings.LastChoices.Remove(scenarioPath ?? "");
                        }
                        else
                        {
                            Settings.AddRecent(vehiclePath);
                            if (scenarioPath != null) Settings.LastChoices[scenarioPath] = vehiclePath;
                        }
                    }
                    SaveSettings();
                }
            }

            // 旧 AtsEX 用の車両は BveEX がレガシーモードで開き直すため、選んだ車両が失われないようにこちらから切り替える
            string legacyVehicle = vehiclePath ?? (!isVehicleMissing && currentPaths.Length == 1 ? ToFullPath(currentPaths[0], scenarioInfo.DirectoryName) : null);
            if (LegacyMode.IsRequired(legacyVehicle) && (vehiclePath != null || VehicleConverter.NeedsConversion(legacyVehicle)))
            {
                string legacyScenario = LegacyMode.CreateScenario(scenarioPath, legacyVehicle, Settings);
                Log($"Restarting in legacy mode: {scenarioPath} vehicle={legacyVehicle} -> {legacyScenario}");
                LegacyMode.Restart(BveHacker.MainForm, scenarioInfo, legacyScenario);
            }

            LastScenarioPath = scenarioPath;
            LastVehiclePath = vehiclePath;

            if (vehiclePath is null) return;

            // BVE がシナリオファイルを読むのと同じ方法で、選ばれた車両だけを含むリストを作って差し替える。
            // (ランダム指定の場合も、選んだ車両に固定される)
            OriginalVehicles.Add(key, new OriginalVehicle { FileList = vehicleFiles?.Src, Title = scenarioInfo.VehicleTitle });
            scenarioInfo.VehicleFiles = CreateFileList(vehiclePath, scenarioInfo.DirectoryName);
            if (isVehicleMissing) scenarioInfo.VehicleTitle = Path.GetFileName(Path.GetDirectoryName(vehiclePath));
        }

        private void SaveSettings()
        {
            try
            {
                Settings.Save();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"設定ファイルを保存できませんでした。\n{ex.Message}", Caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static string ToFullPath(string path, string baseDirectory)
        {
            if (string.IsNullOrEmpty(path) || Path.IsPathRooted(path) || string.IsNullOrEmpty(baseDirectory)) return path;
            try { return Path.GetFullPath(Path.Combine(baseDirectory, path)); }
            catch { return path; }
        }
    }
}

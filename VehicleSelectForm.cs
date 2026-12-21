using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace VehicleSelector
{
    /// <summary>
    /// シナリオの読込前に、使用する車両ファイルを選ぶダイアログです。
    /// </summary>
    internal class VehicleSelectForm : Form
    {
        private sealed class VehicleItem
        {
            /// <summary>車両ファイルのパス。<see langword="null"/> はシナリオの指定どおりを表す。</summary>
            public string Path { get; }
            private readonly string Text;

            public VehicleItem(string path, string text)
            {
                Path = path;
                Text = text;
            }

            public override string ToString() => Text;
        }

        private readonly Settings Settings;
        private readonly string ScenarioDirectory;
        private readonly ListBox VehicleList;
        private readonly Label PathLabel;
        private readonly Button RemoveButton;
        private readonly Button RunSoundButton;
        private readonly IReadOnlyList<string> OriginalVehicles;

        /// <summary>シナリオで車両が指定されておらず、車両を選ばないと読み込めないかどうか。</summary>
        private readonly bool IsVehicleRequired;

        /// <summary>シナリオで指定されているが、ファイルが見つからない車両。指定自体が無ければ空。</summary>
        private readonly IReadOnlyList<string> NotFoundVehicles;

        /// <summary>候補の先頭位置 (「指定どおり」の項目の次)。</summary>
        private int FirstCandidateIndex => IsVehicleRequired ? 0 : 1;

        /// <summary>
        /// 選ばれた車両ファイルのパスを取得します。シナリオの指定どおりに読み込む場合は <see langword="null"/>。
        /// </summary>
        public string SelectedVehiclePath { get; private set; }

        /// <summary>シナリオの路線ファイル (絶対パス)。走行音の編集画面で、路線で使う番号を表示するのに使う。</summary>
        private readonly IReadOnlyList<string> RoutePaths;

        public VehicleSelectForm(string scenarioTitle, string scenarioPath, IReadOnlyList<string> originalVehicles, string preselectedVehicle, Settings settings,
            bool isVehicleRequired = false, IReadOnlyList<string> routePaths = null, IReadOnlyList<string> notFoundVehicles = null)
        {
            Settings = settings;
            RoutePaths = routePaths ?? new string[0];
            OriginalVehicles = originalVehicles;
            IsVehicleRequired = isVehicleRequired;
            NotFoundVehicles = notFoundVehicles ?? new string[0];
            ScenarioDirectory = System.IO.Path.GetDirectoryName(scenarioPath) ?? "";

            Text = "車両の選択";
            Font = new Font("Yu Gothic UI", 9f);
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(700, 400);
            MinimumSize = new Size(640, 340);
            Padding = new Padding(10);

            TableLayoutPanel layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 6,
            };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            string originalText = originalVehicles.Count == 0 ? "(指定なし)" : string.Join(Environment.NewLine + "　", originalVehicles);
            layout.Controls.Add(new Label
            {
                AutoSize = true,
                Text = $"シナリオ: {(string.IsNullOrWhiteSpace(scenarioTitle) ? System.IO.Path.GetFileName(scenarioPath) : scenarioTitle)}" + Environment.NewLine +
                       (NotFoundVehicles.Count > 0 ? $"指定されている車両: {string.Join(Environment.NewLine + "　", NotFoundVehicles)}" + Environment.NewLine + "指定されている車両ファイルが見つかりません。使用する車両を選んでください。" :
                        IsVehicleRequired ? "指定されている車両: (指定なし) ― 車両が指定されていないシナリオです。使用する車両を選んでください。" : $"指定されている車両: {originalText}"),
                Margin = new Padding(0, 0, 0, 8),
            });

            layout.Controls.Add(new Label
            {
                AutoSize = true,
                // 幅が足りないときは折り返す
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Text = "路線側のATSプラグインと車両側のATSプラグインは合わせて指定してください。正常に動作しない可能性が高いです。",
                ForeColor = Color.FromArgb(0xB0, 0x30, 0x00),
                Margin = new Padding(0, 0, 0, 8),
            });

            layout.Controls.Add(new Label { AutoSize = true, Text = "使用する車両:", Margin = new Padding(0, 0, 0, 2) });

            VehicleList = new ListBox
            {
                Dock = DockStyle.Fill,
                IntegralHeight = false,
                HorizontalScrollbar = true,
            };
            VehicleList.SelectedIndexChanged += (sender, e) => UpdateSelectionInfo();
            VehicleList.DoubleClick += (sender, e) => { if (VehicleList.SelectedItem != null) Accept(); };
            layout.Controls.Add(VehicleList);

            PathLabel = new Label
            {
                AutoSize = false,
                Dock = DockStyle.Fill,
                Height = 34,
                ForeColor = SystemColors.GrayText,
                AutoEllipsis = true,
                Margin = new Padding(0, 4, 0, 4),
            };
            layout.Controls.Add(PathLabel);

            FlowLayoutPanel buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0),
            };
            layout.Controls.Add(buttons);

            Button browseButton = CreateButton("参照(&B)...");
            browseButton.Click += (sender, e) => Browse();
            buttons.Controls.Add(browseButton);

            RemoveButton = CreateButton("履歴から削除(&D)");
            RemoveButton.Click += (sender, e) => RemoveSelected();
            buttons.Controls.Add(RemoveButton);

            RunSoundButton = CreateButton("走行音を編集(&R)...");
            RunSoundButton.Click += (sender, e) => EditRunSound();
            buttons.Controls.Add(RunSoundButton);

            Button okButton = CreateButton("この車両で読込(&O)");
            okButton.Margin = new Padding(16, 3, 3, 3);
            okButton.Click += (sender, e) => Accept();
            buttons.Controls.Add(okButton);

            Button cancelButton = CreateButton(IsVehicleRequired ? "読込を中止" : "指定どおり読込");
            cancelButton.DialogResult = DialogResult.Cancel;
            buttons.Controls.Add(cancelButton);

            AcceptButton = okButton;
            CancelButton = cancelButton;

            PopulateList(preselectedVehicle);
        }

        private static Button CreateButton(string text) => new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(6, 2, 6, 2),
        };

        private void PopulateList(string preselectedVehicle)
        {
            VehicleList.BeginUpdate();
            VehicleList.Items.Clear();
            if (!IsVehicleRequired) VehicleList.Items.Add(new VehicleItem(null, "(シナリオの指定どおり)"));

            foreach (string path in Settings.RecentVehicles)
            {
                VehicleList.Items.Add(CreateItem(path));
            }

            int index = 0;
            if (preselectedVehicle != null)
            {
                index = FindIndex(preselectedVehicle);
                if (index < 0)
                {
                    VehicleList.Items.Insert(FirstCandidateIndex, CreateItem(preselectedVehicle));
                    index = FirstCandidateIndex;
                }
            }

            VehicleList.SelectedIndex = Math.Min(index, VehicleList.Items.Count - 1);
            VehicleList.EndUpdate();
        }

        private VehicleItem CreateItem(string path)
        {
            string title = GetDisplayPath(path, ScenarioDirectory);
            string missing = File.Exists(path) ? "" : " [見つかりません]";
            return new VehicleItem(path, $"{title}{missing}");
        }

        /// <summary>
        /// 一覧の表示名を作ります。シナリオフォルダより下のパスを使い、シナリオフォルダの外にある車両はフルパスのままにします。
        /// </summary>
        /// <param name="scenarioDirectory">シナリオファイルのあるフォルダ。「Scenarios」のサブフォルダなら「Scenarios」を基準にする。</param>
        internal static string GetDisplayPath(string path, string scenarioDirectory)
        {
            if (string.IsNullOrEmpty(scenarioDirectory)) return path;

            string root = scenarioDirectory;
            for (DirectoryInfo directory = new DirectoryInfo(scenarioDirectory); directory != null; directory = directory.Parent)
            {
                if (!string.Equals(directory.Name, "Scenarios", StringComparison.OrdinalIgnoreCase)) continue;
                root = directory.FullName;
                break;
            }

            root = root.TrimEnd('\\', '/') + "\\";
            return path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? path.Substring(root.Length) : path;
        }

        private int FindIndex(string path)
        {
            for (int i = 0; i < VehicleList.Items.Count; i++)
            {
                if (string.Equals(((VehicleItem)VehicleList.Items[i]).Path, path, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        private void UpdateSelectionInfo()
        {
            VehicleItem item = VehicleList.SelectedItem as VehicleItem;
            string text = item?.Path ?? "シナリオファイルに書かれている車両をそのまま使います。";

            string vehiclePath = GetTargetVehiclePath();
            if (vehiclePath != null && File.Exists(vehiclePath))
            {
                try
                {
                    string soundPath = SoundDefinition.GetSoundPath(vehiclePath);
                    if (Settings.GetRunSoundOverride(soundPath) != null) text += Environment.NewLine + "走行音: 変更あり";
                }
                catch { }
            }

            PathLabel.Text = text;
            RemoveButton.Enabled = item?.Path != null;
            RunSoundButton.Enabled = vehiclePath != null;
        }

        /// <summary>走行音の編集対象になる車両ファイル。「指定どおり」の場合はシナリオで指定されている (最初の) 車両。</summary>
        private string GetTargetVehiclePath()
        {
            if (!(VehicleList.SelectedItem is VehicleItem item)) return null;
            return item.Path ?? OriginalVehicles.FirstOrDefault();
        }

        private void EditRunSound()
        {
            string vehiclePath = GetTargetVehiclePath();
            string error = RunSoundEditor.Edit(this, vehiclePath, Settings, RoutePaths);
            if (error != null) MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            UpdateSelectionInfo();
        }

        private void Browse()
        {
            using (OpenFileDialog dialog = new OpenFileDialog
            {
                Title = "車両ファイルを選択",
                Filter = "車両ファイル (*.txt)|*.txt|すべてのファイル (*.*)|*.*",
                CheckFileExists = true,
            })
            {
                string current = (VehicleList.SelectedItem as VehicleItem)?.Path;
                string initialDirectory = current != null ? Path.GetDirectoryName(current) : ScenarioDirectory;
                if (Directory.Exists(initialDirectory)) dialog.InitialDirectory = initialDirectory;

                if (dialog.ShowDialog(this) != DialogResult.OK) return;

                string path = dialog.FileName;
                if (!IsVehicleFile(path) &&
                    MessageBox.Show(this, "BVE の車両ファイル (\"BveTs Vehicle\" で始まるファイル) ではないようです。\nこのファイルを使いますか?",
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                {
                    return;
                }

                int index = FindIndex(path);
                if (index < 0)
                {
                    VehicleList.Items.Insert(FirstCandidateIndex, CreateItem(path));
                    index = FirstCandidateIndex;
                }
                VehicleList.SelectedIndex = index;
            }
        }

        private void RemoveSelected()
        {
            if (!(VehicleList.SelectedItem is VehicleItem item) || item.Path == null) return;

            Settings.RemoveRecent(item.Path);
            int index = VehicleList.SelectedIndex;
            VehicleList.Items.RemoveAt(index);
            VehicleList.SelectedIndex = Math.Min(index, VehicleList.Items.Count - 1);
        }

        private void Accept()
        {
            if (!(VehicleList.SelectedItem is VehicleItem item) || (IsVehicleRequired && item.Path is null))
            {
                if (IsVehicleRequired) MessageBox.Show(this, (NotFoundVehicles.Count > 0 ? "指定されている車両ファイルが見つかりません。" : "このシナリオは車両が指定されていません。") + "一覧から選ぶか「参照」で車両ファイルを選んでください。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (item.Path != null && !File.Exists(item.Path))
            {
                MessageBox.Show(this, $"車両ファイルが見つかりません。\n{item.Path}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            SelectedVehiclePath = item.Path;
            DialogResult = DialogResult.OK;
        }

        /// <summary>
        /// ファイルの先頭が "BveTs Vehicle" で始まるかどうかを調べます。
        /// </summary>
        internal static bool IsVehicleFile(string path)
        {
            try
            {
                byte[] buffer = new byte[64];
                int length;
                using (FileStream stream = File.OpenRead(path)) length = stream.Read(buffer, 0, buffer.Length);

                // UTF-8 BOM / UTF-16 LE を考慮して先頭を読む
                string head;
                if (length >= 2 && buffer[0] == 0xFF && buffer[1] == 0xFE) head = Encoding.Unicode.GetString(buffer, 2, length - 2);
                else if (length >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF) head = Encoding.ASCII.GetString(buffer, 3, length - 3);
                else head = Encoding.ASCII.GetString(buffer, 0, length);

                return head.TrimStart().StartsWith("BveTs Vehicle", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }
}

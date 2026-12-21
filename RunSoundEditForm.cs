using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Media;
using System.Windows.Forms;

namespace VehicleSelector
{
    /// <summary>
    /// 走行音定義 (番号ごとの音声ファイル) を編集するダイアログです。
    /// 左に読み込み元の定義、右に変更後の定義を並べて表示します。元のファイルは変更しません。
    /// </summary>
    internal class RunSoundEditForm : Form
    {
        private readonly string SoundPath;
        private readonly List<KeyValuePair<string, string>> Original;
        private readonly Dictionary<string, string> OriginalMap;

        /// <summary>読み込み元の走行音 (読み取り専用)。</summary>
        private readonly ListView OriginalList;
        /// <summary>変更後の走行音 (編集対象)。</summary>
        private readonly ListView EditedList;
        private readonly Label PathLabel;
        private readonly Label StatusLabel;

        /// <summary>路線で使われている走行音の番号。分からなければ <see langword="null"/>。</summary>
        private readonly RouteRunSoundUsage RouteUsage;
        private readonly Label RouteLabel;
        private readonly Button AddButton, ChangeButton, RemoveButton, RevertButton, PlayButton;

        /// <summary>最後に操作したリスト。再生ボタンはこのリストの選択行を再生する。</summary>
        private ListView ActiveList;
        private bool IsSyncingSelection;

        private SoundPlayer Player;

        /// <summary>OK で閉じたときの変更内容。</summary>
        public RunSoundOverride Result { get; private set; }

        public RunSoundEditForm(string vehiclePath, string soundPath, string sectionName, List<KeyValuePair<string, string>> original, RunSoundOverride current,
            RouteRunSoundUsage routeUsage = null)
        {
            SoundPath = soundPath;
            RouteUsage = routeUsage;
            Original = original;
            OriginalMap = original.ToDictionary(e => e.Key, e => e.Value, StringComparer.OrdinalIgnoreCase);

            Text = "走行音の編集";
            Font = new Font("Yu Gothic UI", 9f);
            MinimizeBox = false;
            MaximizeBox = true;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1040, 600);
            MinimumSize = new Size(840, 560);
            Padding = new Padding(10);

            TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 6 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 情報
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // リストの見出し
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); // リスト
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 選択中のパス
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 変更件数
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // OK / キャンセル
            Controls.Add(layout);

            Label info = new Label
            {
                AutoSize = true,
                Text = $"車両: {vehiclePath}{Environment.NewLine}サウンド定義: {soundPath}  [{sectionName}]{Environment.NewLine}" +
                       "元のファイルは変更されません。右のリストの番号はダブルクリック / F2 で変更できます。",
                Margin = new Padding(0, 0, 0, 4),
            };
            RouteLabel = new Label { AutoSize = true, Margin = new Padding(0, 0, 0, 8) };

            FlowLayoutPanel header = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
            header.Controls.Add(info);
            header.Controls.Add(RouteLabel);
            layout.Controls.Add(header, 0, 0);
            layout.SetColumnSpan(header, 3);

            layout.Controls.Add(CreateHeading("元の走行音 (読み込み元)"), 0, 1);
            layout.Controls.Add(CreateHeading("変更後の走行音"), 1, 1);

            OriginalList = CreateList(labelEdit: false);
            OriginalList.Columns.Add("番号", 50);
            OriginalList.Columns.Add("音声ファイル", 170);
            OriginalList.Columns.Add("変更後", 70);
            OriginalList.Columns.Add("路線", 90);
            OriginalList.Margin = new Padding(0, 0, 6, 0);
            layout.Controls.Add(OriginalList, 0, 2);

            EditedList = CreateList(labelEdit: true);
            EditedList.Columns.Add("番号", 50);
            EditedList.Columns.Add("音声ファイル", 170);
            EditedList.Columns.Add("状態", 70);
            EditedList.Columns.Add("路線", 90);
            EditedList.AfterLabelEdit += OnAfterLabelEdit;
            EditedList.DoubleClick += (sender, e) => GetSelectedItem(EditedList)?.BeginEdit();
            EditedList.KeyDown += (sender, e) => { if (e.KeyCode == Keys.F2) GetSelectedItem(EditedList)?.BeginEdit(); };
            layout.Controls.Add(EditedList, 1, 2);

            OriginalList.DoubleClick += (sender, e) => PlayPreview();

            FlowLayoutPanel side = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(6, 0, 0, 0) };
            layout.Controls.Add(side, 2, 2);

            AddButton = AddSideButton(side, "追加(&A)...", (sender, e) => AddEntry());
            ChangeButton = AddSideButton(side, "ファイル変更(&C)...", (sender, e) => ChangeEntry());
            RemoveButton = AddSideButton(side, "削除(&D)", (sender, e) => RemoveEntry());
            RevertButton = AddSideButton(side, "この番号を元に戻す", (sender, e) => RevertEntry());
            AddSideButton(side, "すべて元に戻す", (sender, e) => { StopPreview(); Populate(original); });
            PlayButton = AddSideButton(side, "▶ 再生(&P)", (sender, e) => PlayPreview());
            PlayButton.Margin = new Padding(3, 16, 3, 3);
            AddSideButton(side, "■ 停止(&S)", (sender, e) => StopPreview());

            PathLabel = new Label { AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
            layout.Controls.Add(PathLabel, 0, 3);
            layout.SetColumnSpan(PathLabel, 3);

            StatusLabel = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 4, 0, 4) };
            layout.Controls.Add(StatusLabel, 0, 4);
            layout.SetColumnSpan(StatusLabel, 3);

            FlowLayoutPanel bottom = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0) };
            layout.Controls.Add(bottom, 0, 5);
            layout.SetColumnSpan(bottom, 3);

            Button cancelButton = CreateButton("キャンセル");
            cancelButton.DialogResult = DialogResult.Cancel;
            Button okButton = CreateButton("OK");
            okButton.Click += (sender, e) => Accept();
            bottom.Controls.Add(cancelButton);
            bottom.Controls.Add(okButton);
            AcceptButton = okButton;
            CancelButton = cancelButton;

            // 左: 読み込み元の定義 (常に元のまま)
            OriginalList.BeginUpdate();
            foreach (KeyValuePair<string, string> entry in original) OriginalList.Items.Add(CreateItem(entry.Key, entry.Value));
            OriginalList.EndUpdate();

            // 右: 読込時点で指定されている車両の走行音に、保存済みの変更があれば適用したもの
            ActiveList = EditedList;
            Populate(current is null ? original : current.Apply(original));
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            StopPreview();
            base.OnFormClosed(e);
        }

        private static Label CreateHeading(string text) => new Label
        {
            AutoSize = true,
            Text = text,
            Font = new Font("Yu Gothic UI", 9f, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 2),
        };

        private ListView CreateList(bool labelEdit)
        {
            ListView list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = false,
                LabelEdit = labelEdit,
                GridLines = true,
                ShowItemToolTips = true,
            };
            list.Enter += (sender, e) => { ActiveList = list; UpdateSelectionInfo(); };
            list.SelectedIndexChanged += (sender, e) => OnSelectionChanged(list);
            return list;
        }

        private static Button CreateButton(string text) => new Button { Text = text, AutoSize = true, MinimumSize = new Size(90, 0), Padding = new Padding(6, 2, 6, 2) };

        private static Button AddSideButton(FlowLayoutPanel panel, string text, EventHandler onClick)
        {
            Button button = CreateButton(text);
            button.MinimumSize = new Size(140, 0);
            button.Click += onClick;
            panel.Controls.Add(button);
            return button;
        }

        private static ListViewItem GetSelectedItem(ListView list) => list.SelectedItems.Cast<ListViewItem>().FirstOrDefault();

        private static ListViewItem FindItem(ListView list, string key) =>
            list.Items.Cast<ListViewItem>().FirstOrDefault(item => string.Equals(item.Text, key, StringComparison.OrdinalIgnoreCase));

        private IEnumerable<KeyValuePair<string, string>> EditedEntries =>
            EditedList.Items.Cast<ListViewItem>().Select(item => new KeyValuePair<string, string>(item.Text, (string)item.Tag));

        private static ListViewItem CreateItem(string key, string path) =>
            new ListViewItem(new[] { key, Path.GetFileName(path), "", "" }) { Tag = path, ToolTipText = path };

        /// <summary>路線列の表示。路線で使われていれば最初の距離程を添える。</summary>
        private string GetRouteText(string key)
        {
            if (RouteUsage is null) return "";
            if (!int.TryParse(key, out int index) || !RouteUsage.Indices.TryGetValue(index, out double? location)) return "使用なし";
            return location is double m ? $"使用 {m:0}m〜" : "使用";
        }

        private bool IsUsedByRoute(string key) => RouteUsage != null && int.TryParse(key, out int index) && RouteUsage.Indices.ContainsKey(index);

        /// <summary>路線の番号のまとめ (上部の表示) を更新します。</summary>
        private void RefreshRouteSummary(Dictionary<string, string> edited)
        {
            if (RouteUsage is null)
            {
                RouteLabel.Text = "路線で使う番号: 路線ファイルが分からないため表示できません。";
                RouteLabel.ForeColor = SystemColors.GrayText;
                return;
            }

            string source = RouteUsage.IsRecorded ? "BVE が読み込んだ結果の記録" : "路線ファイルからの推定。一度走らせると正確な番号を記録します";
            string used = RouteUsage.Indices.Count == 0 ? "(見つかりません)" : string.Join(", ", RouteUsage.Indices.Keys);
            List<int> undefined = RouteUsage.Indices.Keys.Where(index => !edited.ContainsKey(index.ToString())).ToList();

            string text = $"路線で使う番号: {used}  ({source})";
            if (RouteUsage.UnreadableCount > 0) text += $"{Environment.NewLine}　変数や式で書かれていて読めなかった指定: {RouteUsage.UnreadableCount} 箇所";
            if (RouteUsage.Problems.Count > 0) text += $"{Environment.NewLine}　読めなかったファイル: {RouteUsage.Problems.Count} 件 ({RouteUsage.Problems[0]})";
            if (undefined.Count > 0) text += $"{Environment.NewLine}　変更後の定義に無い番号: {string.Join(", ", undefined)} (この番号の区間では走行音が鳴りません)";

            RouteLabel.Text = text;
            RouteLabel.ForeColor = undefined.Count > 0 ? Color.Firebrick : SystemColors.ControlText;
        }

        private void Populate(IEnumerable<KeyValuePair<string, string>> entries)
        {
            EditedList.BeginUpdate();
            EditedList.Items.Clear();
            foreach (KeyValuePair<string, string> entry in SoundDefinition.SortEntries(entries)) EditedList.Items.Add(CreateItem(entry.Key, entry.Value));
            EditedList.EndUpdate();
            RefreshStates();
            if (EditedList.Items.Count > 0) EditedList.Items[0].Selected = true;
            UpdateSelectionInfo();
        }

        private void SetPath(ListViewItem item, string path)
        {
            item.Tag = path;
            item.ToolTipText = path;
            item.SubItems[1].Text = Path.GetFileName(path);
            RefreshStates();
        }

        /// <summary>両方のリストの状態欄と、変更件数の表示を更新します。</summary>
        private void RefreshStates()
        {
            Dictionary<string, string> edited = EditedEntries.GroupBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);

            foreach (ListViewItem item in EditedList.Items)
            {
                string path = (string)item.Tag;
                string state;
                if (!OriginalMap.TryGetValue(item.Text, out string originalPath)) state = "追加";
                else if (!SoundDefinition.PathEquals(originalPath, path)) state = "変更";
                else state = "";

                if (!File.Exists(path)) state = state == "" ? "未検出" : state + "/未検出";
                item.SubItems[2].Text = state;
                item.SubItems[3].Text = GetRouteText(item.Text);
                item.Font = IsUsedByRoute(item.Text) ? new Font(EditedList.Font, FontStyle.Bold) : EditedList.Font;
                item.ForeColor = state == "" ? SystemColors.WindowText : state.Contains("未検出") ? Color.Firebrick : Color.RoyalBlue;
            }

            foreach (ListViewItem item in OriginalList.Items)
            {
                string state;
                if (!edited.TryGetValue(item.Text, out string editedPath)) state = "削除";
                else if (!SoundDefinition.PathEquals((string)item.Tag, editedPath)) state = "変更";
                else state = "そのまま";

                if (!File.Exists((string)item.Tag)) state += "/未検出";
                item.SubItems[2].Text = state;
                item.SubItems[3].Text = GetRouteText(item.Text);
                item.Font = IsUsedByRoute(item.Text) ? new Font(OriginalList.Font, FontStyle.Bold) : OriginalList.Font;
                item.ForeColor = state.StartsWith("そのまま") ? SystemColors.WindowText : state.StartsWith("削除") ? Color.Firebrick : Color.RoyalBlue;
            }

            RefreshRouteSummary(edited);

            RunSoundOverride diff = RunSoundOverride.FromDifference(Original, EditedEntries);
            StatusLabel.Text = diff.IsEmpty
                ? "変更はありません。"
                : $"変更: {diff.Set.Count(e => OriginalMap.ContainsKey(e.Key))} 件 / 追加: {diff.Set.Count(e => !OriginalMap.ContainsKey(e.Key))} 件 / 削除: {diff.Removed.Count} 件";
        }

        /// <summary>片方のリストで選んだ番号を、もう片方のリストでも選びます。</summary>
        private void OnSelectionChanged(ListView source)
        {
            if (!IsSyncingSelection)
            {
                ListViewItem selected = GetSelectedItem(source);
                if (selected != null)
                {
                    ActiveList = source;

                    ListView other = source == OriginalList ? EditedList : OriginalList;
                    IsSyncingSelection = true;
                    try
                    {
                        foreach (ListViewItem item in other.SelectedItems.Cast<ListViewItem>().ToList()) item.Selected = false;
                        ListViewItem counterpart = FindItem(other, selected.Text);
                        if (counterpart != null)
                        {
                            counterpart.Selected = true;
                            counterpart.EnsureVisible();
                        }
                    }
                    finally
                    {
                        IsSyncingSelection = false;
                    }
                }
            }

            UpdateSelectionInfo();
        }

        private void UpdateSelectionInfo()
        {
            ListViewItem edited = GetSelectedItem(EditedList);
            ListViewItem active = GetSelectedItem(ActiveList);

            AddButton.Enabled = true;
            ChangeButton.Enabled = RemoveButton.Enabled = edited != null;
            PlayButton.Enabled = active != null;

            ListViewItem originalItem = edited is null ? GetSelectedItem(OriginalList) : FindItem(OriginalList, edited.Text);
            RevertButton.Enabled = originalItem != null && (edited is null || !SoundDefinition.PathEquals((string)originalItem.Tag, (string)edited.Tag));

            string key = (active ?? edited ?? originalItem)?.Text;
            PathLabel.Text = key is null ? "" :
                $"番号 {key}{Environment.NewLine}" +
                $"　元　: {(originalItem != null ? (string)originalItem.Tag : "(なし)")}{Environment.NewLine}" +
                $"　変更後: {(edited != null && string.Equals(edited.Text, key, StringComparison.OrdinalIgnoreCase) ? (string)edited.Tag : FindItem(EditedList, key)?.Tag as string ?? "(削除)")}";
        }

        private string BrowseWave(string currentPath)
        {
            using (OpenFileDialog dialog = new OpenFileDialog
            {
                Title = "音声ファイルを選択",
                Filter = "WAVE ファイル (*.wav)|*.wav|すべてのファイル (*.*)|*.*",
                CheckFileExists = true,
            })
            {
                string directory = Path.GetDirectoryName(currentPath ?? SoundPath);
                if (Directory.Exists(directory)) dialog.InitialDirectory = directory;
                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
            }
        }

        private void AddEntry()
        {
            string path = BrowseWave((string)GetSelectedItem(EditedList)?.Tag);
            if (path is null) return;

            // 路線で使うのに定義の無い番号があれば、その番号から埋める
            HashSet<string> existing = new HashSet<string>(EditedList.Items.Cast<ListViewItem>().Select(i => i.Text), StringComparer.OrdinalIgnoreCase);
            int? undefined = RouteUsage?.Indices.Keys.Cast<int?>().FirstOrDefault(index => !existing.Contains(index.ToString()));
            int next = undefined ?? EditedList.Items.Cast<ListViewItem>().Select(i => int.TryParse(i.Text, out int n) ? n : -1).DefaultIfEmpty(-1).Max() + 1;
            ListViewItem item = CreateItem(next.ToString(), path);
            EditedList.Items.Add(item);
            RefreshStates();
            ActiveList = EditedList;
            item.Selected = true;
            item.EnsureVisible();
        }

        private void ChangeEntry()
        {
            ListViewItem item = GetSelectedItem(EditedList);
            if (item is null) return;

            StopPreview();
            string path = BrowseWave((string)item.Tag);
            if (path is null) return;
            SetPath(item, path);
            UpdateSelectionInfo();
        }

        private void RemoveEntry()
        {
            ListViewItem item = GetSelectedItem(EditedList);
            if (item is null) return;

            StopPreview();
            int index = item.Index;
            EditedList.Items.Remove(item);
            RefreshStates();
            if (EditedList.Items.Count > 0) EditedList.Items[Math.Min(index, EditedList.Items.Count - 1)].Selected = true;
            UpdateSelectionInfo();
        }

        /// <summary>選択中の番号を元の定義に戻します。削除した番号も復活させます。</summary>
        private void RevertEntry()
        {
            ListViewItem edited = GetSelectedItem(EditedList);
            string key = edited?.Text ?? GetSelectedItem(OriginalList)?.Text;
            if (key is null || !OriginalMap.TryGetValue(key, out string originalPath)) return;

            StopPreview();
            ListViewItem target = FindItem(EditedList, key);
            if (target is null)
            {
                target = CreateItem(key, originalPath);
                EditedList.Items.Add(target);
                List<ListViewItem> sorted = EditedList.Items.Cast<ListViewItem>()
                    .OrderBy(i => int.TryParse(i.Text, out int n) ? n : int.MaxValue).ThenBy(i => i.Text, StringComparer.OrdinalIgnoreCase).ToList();
                EditedList.BeginUpdate();
                EditedList.Items.Clear();
                EditedList.Items.AddRange(sorted.ToArray());
                EditedList.EndUpdate();
            }
            SetPath(target, originalPath);
            target.Selected = true;
            target.EnsureVisible();
            UpdateSelectionInfo();
        }

        private void OnAfterLabelEdit(object sender, LabelEditEventArgs e)
        {
            if (e.Label is null) return; // 編集キャンセル

            string key = e.Label.Trim();
            string error = null;
            if (key == "") error = "番号を入力してください。";
            else if (!int.TryParse(key, out int n) || n < 0) error = "番号には 0 以上の整数を入力してください。";
            else if (EditedList.Items.Cast<ListViewItem>().Any(i => i.Index != e.Item && string.Equals(i.Text, key, StringComparison.OrdinalIgnoreCase))) error = $"番号 {key} は既に使われています。";

            if (error != null)
            {
                e.CancelEdit = true;
                MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // AfterLabelEdit の時点ではまだ Text が更新されていないので、反映後に状態を更新する
            BeginInvoke((Action)(() => { RefreshStates(); OnSelectionChanged(EditedList); }));
        }

        /// <summary>
        /// 最後に操作したリストの選択中の音をループ再生します。再生できない場合はエラーを表示します。
        /// </summary>
        private void PlayPreview()
        {
            ListViewItem item = GetSelectedItem(ActiveList);
            if (item is null) return;

            StopPreview();
            string path = (string)item.Tag;
            string listName = ActiveList == OriginalList ? "元" : "変更後";

            string error = TryPlay(path, out SoundPlayer player);
            if (error != null)
            {
                MessageBox.Show(this, $"{listName}の番号 {item.Text} の音を再生できません。\n\n{path}\n\n理由: {error}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            Player = player;
        }

        /// <summary>音声ファイルをループ再生します。成功すれば <see langword="null"/>、失敗すればエラー内容を返します。</summary>
        internal static string TryPlay(string path, out SoundPlayer player)
        {
            player = null;
            if (string.IsNullOrWhiteSpace(path)) return "ファイルが指定されていません。";
            if (!File.Exists(path)) return "ファイルが見つかりません。";

            SoundPlayer candidate = new SoundPlayer(path);
            try
            {
                candidate.Load();
                candidate.PlayLooping();
                player = candidate;
                return null;
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException || ex is TimeoutException)
            {
                candidate.Dispose();
                return ex is InvalidOperationException ? $"再生できない形式です (PCM 形式の WAVE ファイルのみ再生できます)。{ex.Message}" : ex.Message;
            }
        }

        private void StopPreview()
        {
            if (Player is null) return;
            Player.Stop();
            Player.Dispose();
            Player = null;
        }

        private void Accept()
        {
            List<ListViewItem> missing = EditedList.Items.Cast<ListViewItem>().Where(i => !File.Exists((string)i.Tag)).ToList();
            if (missing.Count > 0 &&
                MessageBox.Show(this, $"見つからない音声ファイルがあります ({string.Join(", ", missing.Select(i => i.Text))} 番)。\nこのまま保存しますか?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                return;
            }

            Result = RunSoundOverride.FromDifference(Original, EditedEntries);
            DialogResult = DialogResult.OK;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace VehicleSelector
{
    /// <summary>
    /// 「シナリオの選択」画面のツールバーにチェックボックスを追加し、目印を付けた行の表示・非表示を切り替えます。
    /// ListView の行は隠せないので、一覧から取り除いて覚えておき、表示するときに戻します。
    /// </summary>
    internal sealed class ScenarioListFilter
    {
        private sealed class Category
        {
            public string Label;
            public CheckBox CheckBox;
            public ToolStripControlHost Host;
            public readonly List<ListViewItem> Items = new List<ListViewItem>();
        }

        private readonly ListView ListView;
        private readonly Action Regroup;
        private readonly Action<string> Log;
        private readonly ToolStripSeparator Separator = new ToolStripSeparator();
        private readonly Category MissingVehicle;
        private readonly Category VehicleNotFound;
        private readonly Category Ats32;
        private readonly ToolStripSeparator OptionSeparator = new ToolStripSeparator();
        private readonly ToolStripControlHost UseSpecifiedVehicleHost;

        /// <summary>BVE が一覧を作ったときの、すべての行 (作られた順)。</summary>
        private ListViewItem[] AllItems = new ListViewItem[0];

        private IEnumerable<Category> Categories => new[] { MissingVehicle, VehicleNotFound, Ats32 };

        /// <param name="regroup">BVE の、並べ替えの列に合わせて見出し (グループ) を作り直す処理。</param>
        /// <param name="save">設定を保存する処理。</param>
        public ScenarioListFilter(ListView listView, ToolStrip toolStrip, Settings settings, Action regroup, Action save, Action<string> log,
            Color missingForeColor, Color missingBackColor, Color notFoundForeColor, Color notFoundBackColor, Color ats32ForeColor, Color ats32BackColor)
        {
            ListView = listView;
            Regroup = regroup;
            Log = log;

            toolStrip.Items.Add(Separator);
            MissingVehicle = CreateCategory(toolStrip, "車両未指定", settings.ShowMissingVehicle, missingForeColor, missingBackColor);
            VehicleNotFound = CreateCategory(toolStrip, "車両ファイルなし", settings.ShowVehicleNotFound, notFoundForeColor, notFoundBackColor);
            Ats32 = CreateCategory(toolStrip, "32bit ATS のみ", settings.ShowAts32, ats32ForeColor, ats32BackColor);

            CheckBox useSpecifiedVehicle = new CheckBox
            {
                Text = "指定車両でそのまま読み込む",
                Checked = settings.UseSpecifiedVehicle,
                AutoSize = true,
                BackColor = Color.Transparent,
            };
            useSpecifiedVehicle.CheckedChanged += (sender, e) =>
            {
                settings.UseSpecifiedVehicle = useSpecifiedVehicle.Checked;
                save();
            };
            UseSpecifiedVehicleHost = new ToolStripControlHost(useSpecifiedVehicle)
            {
                Margin = new Padding(4, 1, 4, 1),
                ToolTipText = "「車両の選択」画面を出さずに、シナリオに指定された車両で読み込みます (車両未指定のシナリオでは表示します)",
            };
            toolStrip.Items.Add(OptionSeparator);
            toolStrip.Items.Add(UseSpecifiedVehicleHost);

            MissingVehicle.CheckBox.CheckedChanged += (sender, e) =>
            {
                settings.ShowMissingVehicle = MissingVehicle.CheckBox.Checked;
                OnCheckedChanged(save);
            };
            VehicleNotFound.CheckBox.CheckedChanged += (sender, e) =>
            {
                settings.ShowVehicleNotFound = VehicleNotFound.CheckBox.Checked;
                OnCheckedChanged(save);
            };
            Ats32.CheckBox.CheckedChanged += (sender, e) =>
            {
                settings.ShowAts32 = Ats32.CheckBox.Checked;
                OnCheckedChanged(save);
            };
        }

        private static Category CreateCategory(ToolStrip toolStrip, string label, bool isChecked, Color foreColor, Color backColor)
        {
            CheckBox checkBox = new CheckBox
            {
                Text = label,
                AccessibleName = label,
                Checked = isChecked,
                AutoSize = true,
                // 行と同じ色にして、どの行に対応するか分かるようにする
                ForeColor = foreColor,
                BackColor = backColor,
                Padding = new Padding(4, 0, 2, 0),
            };
            ToolStripControlHost host = new ToolStripControlHost(checkBox)
            {
                Margin = new Padding(4, 1, 4, 1),
                ToolTipText = $"「{label}」のシナリオを一覧に表示します",
            };
            toolStrip.Items.Add(host);
            return new Category { Label = label, CheckBox = checkBox, Host = host };
        }

        /// <summary>一覧が作り直されたときに呼びます。前の行を捨てて、いまの行を覚えます。</summary>
        public void Reset()
        {
            foreach (Category category in Categories) category.Items.Clear();
            AllItems = ListView.Items.Cast<ListViewItem>().ToArray();
        }

        public void AddMissingVehicle(ListViewItem item) => MissingVehicle.Items.Add(item);
        public void AddVehicleNotFound(ListViewItem item) => VehicleNotFound.Items.Add(item);
        public void AddAts32(ListViewItem item) => Ats32.Items.Add(item);

        /// <summary>拡張機能が無効のときはチェックボックスも隠します。</summary>
        public void SetVisible(bool visible)
        {
            Separator.Visible = visible;
            OptionSeparator.Visible = visible;
            UseSpecifiedVehicleHost.Visible = visible;
            foreach (Category category in Categories) category.Host.Visible = visible;
        }

        private void OnCheckedChanged(Action save)
        {
            try
            {
                Apply();
                save();
            }
            catch (Exception ex)
            {
                Log($"ScenarioListFilter failed: {ex}");
            }
        }

        /// <summary>
        /// チェックボックスの状態に合わせて一覧を並べ直します。
        /// BVE の並べ替えは同じ値の行を追加順のまま並べるので、元の位置に戻るように、毎回元の順番で入れ直します。
        /// </summary>
        public void Apply()
        {
            foreach (Category category in Categories) category.CheckBox.Text = $"{category.Label} ({category.Items.Count})";

            HashSet<ListViewItem> hidden = new HashSet<ListViewItem>(Categories.Where(c => !c.CheckBox.Checked).SelectMany(c => c.Items));
            ListViewItem[] visible = AllItems.Where(item => !hidden.Contains(item)).ToArray();
            ListViewItem selected = ListView.SelectedItems.Cast<ListViewItem>().FirstOrDefault();

            ListView.BeginUpdate();
            try
            {
                // 選択を外してから取り除く (隠れるシナリオの詳細が画面に残らないように)
                if (selected != null) selected.Selected = false;
                ListView.Items.Clear();

                // 取り除いている間に見出しが作り直されるので、古い見出しは外しておく
                foreach (ListViewItem item in AllItems) item.Group = null;
                ListView.Items.AddRange(visible);
                ListView.Sort();
                Regroup?.Invoke();

                if (selected != null && !hidden.Contains(selected)) selected.Selected = true;
            }
            finally
            {
                ListView.EndUpdate();
            }

            if (ListView.SelectedItems.Count > 0) ListView.SelectedItems[0].EnsureVisible();
            Log($"Scenario list filter: shown {ListView.Items.Count} row(s), missing={MissingVehicle.CheckBox.Checked}, notFound={VehicleNotFound.CheckBox.Checked}, ats32={Ats32.CheckBox.Checked}");
        }
    }
}

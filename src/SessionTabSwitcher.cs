using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class SessionTabSwitcher : ThemeWindow
    {
        private readonly Panel[] pages;
        private readonly TextBox search = new TextBox { AccessibleName = "搜索标签" };
        private readonly ListBox results = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false,
            BorderStyle = BorderStyle.FixedSingle, AccessibleName = "会话标签" };
        private readonly Button open = Ui.Button("切换", ButtonKind.Primary);
        private readonly Label empty = new Label { Text = "没有匹配的标签", ForeColor = Ui.Muted, Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter };
        private int[] matches = new int[0];

        public Panel SelectedPage { get; private set; }

        public SessionTabSwitcher(Panel[] pages, Panel current) : base(false)
        {
            this.pages = pages;
            Text = "切换会话标签";
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(415, 357);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
                Padding = new Padding(13, 0, 13, 8) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.Controls.Add(Caption(Text, false), 0, 0);
            layout.Controls.Add(Ui.Label("输入标签编号或名称", Ui.Muted), 0, 1);
            layout.Controls.Add(new DialogField(search) { Dock = DockStyle.Fill }, 0, 2);
            var list = new Panel { Dock = DockStyle.Fill, Margin = new Padding(3, 3, 3, 0), BackColor = Ui.Field };
            list.Controls.Add(results);
            list.Controls.Add(empty);
            layout.Controls.Add(list, 0, 3);
            var cancel = Ui.Button("取消", ButtonKind.Secondary);
            cancel.DialogResult = DialogResult.Cancel;
            open.Size = cancel.Size = new Size(82, 30);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(0, 3, 0, 0), WrapContents = false };
            buttons.Controls.AddRange(new Control[] { open, cancel });
            layout.Controls.Add(buttons, 0, 4);
            Controls.Add(layout);
            search.TextChanged += delegate { Filter(0); };
            search.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (results.Items.Count == 0 || (e.KeyData != Keys.Up && e.KeyData != Keys.Down)) return;
                int move = e.KeyData == Keys.Up ? -1 : 1;
                results.SelectedIndex = Math.Max(0, Math.Min(results.Items.Count - 1, results.SelectedIndex + move));
                e.SuppressKeyPress = true;
            };
            open.Click += delegate { AcceptSelection(); };
            results.DoubleClick += delegate { AcceptSelection(); };
            AcceptButton = open;
            CancelButton = cancel;
            Shown += delegate { search.Focus(); };
            Filter(Math.Max(0, Array.IndexOf(pages, current)));
        }

        private void Filter(int preferredIndex)
        {
            string query = search.Text.Trim();
            int number;
            bool byNumber = Int32.TryParse(query, out number);
            matches = Enumerable.Range(0, pages.Length).Where(index => byNumber ? index + 1 == number :
                pages[index].Text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0).ToArray();
            results.BeginUpdate();
            results.Items.Clear();
            foreach (int index in matches) results.Items.Add((index + 1) + "   " + pages[index].Text);
            results.EndUpdate();
            bool found = matches.Length != 0;
            results.Visible = open.Enabled = found;
            empty.Visible = !found;
            if (found) results.SelectedIndex = Math.Min(preferredIndex, matches.Length - 1);
        }

        private void AcceptSelection()
        {
            int index = results.SelectedIndex;
            if (index < 0) return;
            SelectedPage = pages[matches[index]];
            DialogResult = DialogResult.OK;
        }
    }
}

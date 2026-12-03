using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class SessionImportPreview : ThemeWindow
    {
        public SessionImportMode Mode { get; private set; }

        public SessionImportPreview(SessionCatalog catalog, string detail, int conflicts, string note) : base(true)
        {
            Text = "预览导入会话";
            ClientSize = new Size(795, 492);
            MinimumSize = new Size(660, 345);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(15, 0, 15, 9) };
            foreach (int height in new[] { 46, 30, 42 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
            layout.Controls.Add(Caption(Text, false), 0, 0);
            var summary = Ui.Label(detail + (note.Length == 0 ? "" : " · " + note), Ui.Muted);
            summary.Dock = DockStyle.Fill;
            summary.AutoEllipsis = true;
            layout.Controls.Add(summary, 0, 1);
            var search = new CommandTextBox { AccessibleName = "搜索待导入会话" };
            search.SetPlaceholder("搜索会话、目录、协议、地址或用户名");
            layout.Controls.Add(new DialogField(search) { Dock = DockStyle.Fill }, 0, 2);
            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, BorderStyle = BorderStyle.None,
                MultiSelect = false, AccessibleName = "待导入会话列表" };
            list.Columns.Add("会话", 167);
            list.Columns.Add("目录", 143);
            list.Columns.Add("协议", 65);
            list.Columns.Add("主机 / 串口", 153);
            list.Columns.Add("端口", 63);
            list.Columns.Add("用户名", 118);
            var entries = catalog.SessionsInTreeOrder().Select(profile => new ListViewItem(new[] {
                profile.Name, profile.Folder ?? "", profile.IsSerial ? "Serial" : profile.ProtocolName,
                profile.IsSerial ? profile.ComPort + " / " + profile.Serial.Baud : profile.Host,
                profile.IsSerial ? "" : profile.Port.ToString(), profile.User ?? "" })).ToArray();
            Action refresh = delegate
            {
                string query = search.Text.Trim();
                list.BeginUpdate();
                try
                {
                    list.Items.Clear();
                    list.Items.AddRange(entries.Where(item => item.SubItems.Cast<ListViewItem.ListViewSubItem>()
                        .Any(cell => cell.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)).ToArray());
                }
                finally { list.EndUpdate(); }
            };
            search.TextChanged += delegate { refresh(); };
            refresh();
            var border = new ThemeFrame { Dock = DockStyle.Fill };
            border.Controls.Add(list);
            layout.Controls.Add(border, 0, 3);
            var policies = new[] { "合并并跳过重复会话", "合并并覆盖重复会话", "整批另存到新目录" };
            var mode = Ui.Button("", ButtonKind.Secondary, Glyph.Chevron);
            mode.Dock = DockStyle.Fill;
            mode.TextAlign = ContentAlignment.MiddleLeft;
            mode.AccessibleName = "会话导入方式";
            var menu = Ui.FieldMenu(true);
            Action<int> selectMode = index =>
            {
                Mode = (SessionImportMode)index;
                mode.Text = policies[index];
                mode.AccessibleDescription = mode.Text;
                for (int row = 0; row < policies.Length; row++) ((ToolStripMenuItem)menu.Items[row]).Checked = row == index;
            };
            for (int index = 0; index < policies.Length; index++)
            {
                int choice = index;
                menu.Items.Add(policies[index], null, (sender, args) => selectMode(choice));
            }
            selectMode(conflicts == 0 ? 0 : 2);
            mode.Click += delegate
            {
                menu.MinimumSize = new Size(mode.Width, 0);
                menu.Show(mode, new Point(0, mode.Height), ToolStripDropDownDirection.BelowRight);
            };
            mode.KeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.KeyCode != Keys.Down) return;
                args.SuppressKeyPress = true;
                mode.PerformClick();
            };
            Disposed += delegate { menu.Dispose(); };
            layout.Controls.Add(mode, 0, 4);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var confirm = Ui.Button("确认导入", ButtonKind.Primary, Glyph.Import);
            var cancel = Ui.Button("取消", ButtonKind.Secondary);
            confirm.Size = new Size(110, 31);
            cancel.Size = new Size(80, 31);
            confirm.DialogResult = DialogResult.OK;
            cancel.DialogResult = DialogResult.Cancel;
            buttons.Controls.AddRange(new Control[] { confirm, cancel });
            layout.Controls.Add(buttons, 0, 5);
            Controls.Add(layout);
            AcceptButton = confirm;
            CancelButton = cancel;
            Shown += delegate { search.Focus(); };
        }
    }
}

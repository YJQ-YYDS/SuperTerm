using System;
using System.Drawing;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class SessionArchivePasswordWindow : ThemeWindow
    {
        private readonly TextBox input = new TextBox { UseSystemPasswordChar = true, MaxLength = 256, AccessibleName = "ZIP 加密口令" };
        public string Password { get { return input.Text; } }

        public SessionArchivePasswordWindow(bool creating, string detail) : this(creating, detail, null, false) { }

        public SessionArchivePasswordWindow(bool creating, string detail, Func<string, bool> validator, bool mfa = true) : base(false)
        {
            Text = creating ? (mfa ? "设置 MFA 加密口令" : "设置 ZIP 加密口令") : (mfa ? "解锁 MFA 备份" : "解锁会话包");
            if (mfa) input.AccessibleName = "MFA 加密口令";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ClientSize = new Size(502, creating ? 258 : 214);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = creating ? 6 : 5, Padding = new Padding(16, 0, 16, 9) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in creating ? new[] { 45, 33, 44, 44, 31, 44 } : new[] { 45, 33, 44, 31, 44 })
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            var caption = Caption(Text, false);
            layout.Controls.Add(caption, 0, 0);
            layout.SetColumnSpan(caption, 2);
            var instruction = Ui.Label(detail, Ui.Muted);
            instruction.Dock = DockStyle.Fill;
            layout.Controls.Add(instruction, 0, 1);
            layout.SetColumnSpan(instruction, 2);
            SettingsWindow.AddRow(layout, 2, "加密口令", new DialogField(input));
            var confirmation = new TextBox { UseSystemPasswordChar = true, MaxLength = 256, AccessibleName = "确认 ZIP 加密口令" };
            if (creating) SettingsWindow.AddRow(layout, 3, "确认口令", new DialogField(confirmation));
            else confirmation.Dispose();
            var error = Ui.Label("", Ui.Red);
            layout.Controls.Add(error, 0, creating ? 4 : 3);
            layout.SetColumnSpan(error, 2);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, FlowDirection = FlowDirection.RightToLeft };
            var proceed = Ui.Button(creating ? "继续" : "解锁", ButtonKind.Primary);
            var cancel = Ui.Button("取消", ButtonKind.Secondary);
            proceed.Size = cancel.Size = new Size(82, 32);
            cancel.DialogResult = DialogResult.Cancel;
            proceed.Click += delegate
            {
                if (String.IsNullOrWhiteSpace(input.Text)) { error.Text = "请输入加密口令。"; input.Focus(); return; }
                if (creating && !(validator ?? SessionArchive.ValidExportPassword)(input.Text))
                {
                    error.Text = mfa ? "请输入 12–128 个字符的口令。" : "请输入 3–99 个半角字符，首尾空格不计入最短长度。";
                    input.Focus();
                    return;
                }
                if (creating && !String.Equals(input.Text, confirmation.Text, StringComparison.Ordinal))
                {
                    error.Text = "两次输入的口令不一致。";
                    confirmation.Focus();
                    return;
                }
                DialogResult = DialogResult.OK;
            };
            actions.Controls.Add(proceed);
            actions.Controls.Add(cancel);
            layout.Controls.Add(actions, 0, creating ? 5 : 4);
            layout.SetColumnSpan(actions, 2);
            Controls.Add(layout);
            AcceptButton = proceed;
            CancelButton = cancel;
            Shown += delegate { input.Focus(); };
        }
    }
}

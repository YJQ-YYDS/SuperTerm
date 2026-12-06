using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class ShortcutVariablesWindow : ThemeWindow
    {
        public bool Submitted { get; private set; }

        public ShortcutVariablesWindow(string[] names, Dictionary<string, string> variables, bool execute) : base(false)
        {
            Text = "填写快捷命令变量";
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(485, 158 + 42 * Math.Min(names.Length, 6));
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
                Padding = new Padding(12, 0, 12, 9) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            layout.Controls.Add(Caption(Text, false), 0, 0);
            layout.Controls.Add(Ui.Label("可从终端复制内容，粘贴到下方输入框。", Ui.Muted), 0, 1);
            var list = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
            var fields = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = names.Length };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 67));
            var inputs = new TextBox[names.Length];
            for (int index = 0; index < names.Length; index++)
            {
                string label = "$" + names[index];
                var caption = Ui.Label(label, Ui.Ink);
                caption.AutoSize = false;
                caption.AutoEllipsis = true;
                caption.Dock = DockStyle.Fill;
                inputs[index] = new TextBox { MaxLength = CommandShortcut.CommandLimit, AccessibleName = label };
                fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
                fields.Controls.Add(caption, 0, index);
                fields.Controls.Add(new DialogField(inputs[index]), 1, index);
            }
            list.Controls.Add(fields);
            layout.Controls.Add(list, 0, 2);
            var message = Ui.Label("", Ui.Red);
            layout.Controls.Add(message, 0, 3);
            foreach (var input in inputs) input.TextChanged += delegate { message.Text = ""; };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var accept = Ui.Button(execute ? "执行" : "填入", ButtonKind.Primary);
            var cancel = Ui.Button("取消", ButtonKind.Secondary);
            accept.Size = cancel.Size = new Size(86, 30);
            accept.Click += delegate
            {
                for (int index = 0; index < names.Length; index++)
                {
                    string value = inputs[index].Text;
                    if (!String.IsNullOrWhiteSpace(value) && CommandShortcut.IsSingleLine(value)) continue;
                    message.Text = "请填写一个非空的单行值。";
                    inputs[index].Focus();
                    return;
                }
                for (int index = 0; index < names.Length; index++) variables[names[index]] = inputs[index].Text;
                Submitted = true;
                Close();
            };
            cancel.Click += delegate { Close(); };
            buttons.Controls.AddRange(new Control[] { accept, cancel });
            layout.Controls.Add(buttons, 0, 4);
            Controls.Add(layout);
            AcceptButton = accept;
            CancelButton = cancel;
            Shown += delegate { inputs[0].Focus(); };
        }
    }
}

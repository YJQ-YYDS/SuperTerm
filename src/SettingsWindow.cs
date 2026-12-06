using System;
using System.Drawing;
using System.IO.Ports;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class SettingsWindow : ThemeWindow
    {
        public SerialSettings Settings { get; private set; }

        public SettingsWindow(SerialSettings current) : this(current, false) { }

        public SettingsWindow(SerialSettings current, bool readOnly) : base(false)
        {
            Settings = current.Copy();
            Text = "串口设置";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(425, 479);
            ShowInTaskbar = MaximizeBox = MinimizeBox = false;

            var frame = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, Dock = DockStyle.Fill, BackColor = Ui.Shell };
            frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
            frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            frame.Controls.Add(Caption("串口设置", false), 0, 0);
            var layout = new TableLayoutPanel { ColumnCount = 2, RowCount = 10, Dock = DockStyle.Fill, Margin = Padding.Empty,
                Padding = new Padding(23, 4, 23, 15), BackColor = Ui.Shell };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 117));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int row = 0; row < 9; row++)
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var bits = Ui.Choice(5, 6, 7, 8);
            bits.SelectedItem = current.DataBits;
            var parity = Ui.Choice("无校验 (N)", "奇校验 (O)", "偶校验 (E)", "置 1 (M)", "置 0 (S)");
            parity.SelectedIndex = (int)current.Parity;
            var stop = Ui.Choice("1", "2", "1.5");
            stop.SelectedIndex = (int)current.StopBits - 1;
            var flow = Ui.Choice("无", "XON/XOFF", "RTS/CTS", "RTS/CTS + XON/XOFF");
            flow.SelectedIndex = (int)current.Flow;
            var encoding = Ui.Choice("UTF-8", "GB18030", "ASCII");
            encoding.SelectedItem = current.EncodingName;
            var enter = Ui.Choice("CR", "LF", "CRLF");
            enter.SelectedItem = current.Enter;
            var dtr = new ThemeCheck { Text = "DTR", Checked = current.Dtr, Size = new Size(62, 29) };
            var rts = new ThemeCheck { Text = "RTS", Checked = current.Rts, Size = new Size(62, 29) };
            var echo = new ThemeCheck { Text = "显示本机输入", Checked = current.Echo, Size = new Size(155, 29) };
            var ime = new ThemeCheck { Text = "允许终端内使用输入法", Checked = current.EnableIme, Size = new Size(193, 29) };
            var signals = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty,
                Padding = new Padding(1, 3, 0, 0), BackColor = Ui.Shell };
            signals.Controls.AddRange(new Control[] { dtr, rts });
            Action updateRts = delegate { rts.Enabled = flow.SelectedIndex < (int)Handshake.RequestToSend; };
            flow.SelectedIndexChanged += delegate { updateRts(); };
            updateRts();

            AddRow(layout, 0, "数据位", bits);
            AddRow(layout, 1, "校验位", parity);
            AddRow(layout, 2, "停止位", stop);
            AddRow(layout, 3, "流控", flow);
            AddRow(layout, 4, "字符编码", encoding);
            AddRow(layout, 5, "回车发送", enter);
            AddRow(layout, 6, "控制信号", signals);
            AddRow(layout, 7, "本地回显", echo);
            AddRow(layout, 8, "键盘输入", ime);

            var commands = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false, Margin = Padding.Empty, Padding = new Padding(0, 11, 0, 0) };
            var ok = Ui.Button("确定", ButtonKind.Primary);
            var cancel = Ui.Button(readOnly ? "关闭" : "取消", ButtonKind.Secondary);
            ok.Size = cancel.Size = new Size(83, 35);
            ok.DialogResult = DialogResult.OK;
            cancel.DialogResult = DialogResult.Cancel;
            ok.Click += delegate
            {
                Settings.DataBits = (int)bits.SelectedItem;
                Settings.Parity = (Parity)parity.SelectedIndex;
                Settings.StopBits = (StopBits)(stop.SelectedIndex + 1);
                Settings.Flow = (Handshake)flow.SelectedIndex;
                Settings.EncodingName = (string)encoding.SelectedItem;
                Settings.Enter = (string)enter.SelectedItem;
                Settings.Dtr = dtr.Checked;
                Settings.Rts = rts.Checked;
                Settings.Echo = echo.Checked;
                Settings.EnableIme = ime.Checked;
            };
            commands.Controls.AddRange(new Control[] { ok, cancel });
            if (readOnly)
            {
                foreach (Control field in layout.Controls)
                    if (!(field is Label)) field.Enabled = false;
                ok.Visible = false;
            }
            layout.Controls.Add(commands, 0, 9);
            layout.SetColumnSpan(commands, 2);
            AcceptButton = readOnly ? cancel : ok;
            CancelButton = cancel;
            frame.Controls.Add(layout, 0, 1);
            Controls.Add(frame);
        }

        internal static void AddRow(TableLayoutPanel layout, int row, string caption, Control input)
        {
            var label = Ui.Label(caption, Ui.Muted);
            label.Anchor = AnchorStyles.Left;
            input.AccessibleName = caption;
            input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            layout.Controls.Add(label, 0, row);
            layout.Controls.Add(input, 1, row);
        }
    }
}

using System;
using System.Drawing;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class AppearanceWindow : ThemeWindow
    {
        private sealed class ColorPreset
        {
            public readonly string Name, Background, Foreground;
            public ColorPreset(string name, string background, string foreground)
            { Name = name; Background = background; Foreground = foreground; }
            public override string ToString() { return Name; }
        }

        private static readonly ColorPreset[] ColorPresets = {
            new ColorPreset("石墨深色", TerminalAppearance.Hex(Ui.Surface), TerminalAppearance.Hex(Ui.TerminalInk)),
            new ColorPreset("纯黑高对比", "#000000", "#FFFFFF"),
            new ColorPreset("深海蓝", "#102235", "#E3EEF9"),
            new ColorPreset("松林绿", "#112620", "#E2F4E8"),
            new ColorPreset("暖灰深色", "#26201D", "#F3E8DC"),
            new ColorPreset("夜紫", "#21192D", "#F1E9FC"),
            new ColorPreset("纸白浅色", "#F5F7FA", "#19252F"),
            new ColorPreset("柔和米白", "#FAF4E8", "#252C32")
        };

        private readonly TextBox background, foreground, keywords;
        private readonly ThemeCheck bold;
        private readonly Label error = Ui.Label("", Ui.Red);
        private readonly TerminalView preview = new TerminalView { TabStop = false };
        public TerminalAppearance Appearance { get; private set; }

        public AppearanceWindow(TerminalAppearance current) : base(false)
        {
            Appearance = current.Copy();
            Text = "终端外观";
            ClientSize = new Size(510, 470);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = MaximizeBox = MinimizeBox = false;

            var frame = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, Dock = DockStyle.Fill, BackColor = Ui.Shell };
            frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
            frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            frame.Controls.Add(Caption("终端外观", false), 0, 0);
            var layout = new TableLayoutPanel { ColumnCount = 2, RowCount = 9, Dock = DockStyle.Fill,
                Padding = new Padding(22, 4, 22, 14), Margin = Padding.Empty, BackColor = Ui.Shell };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            for (int row = 1; row < 4; row++)
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 21));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));

            var presets = Ui.Choice("选择预设");
            presets.Items.AddRange(ColorPresets);
            presets.SelectedIndex = 0;
            var backdrop = new ColorField(current.Background);
            var lettering = new ColorField(current.Foreground);
            background = backdrop.Editor;
            foreground = lettering.Editor;
            background.AccessibleName = "终端背景 HEX";
            foreground.AccessibleName = "终端文字 HEX";
            bold = new ThemeCheck { Text = "加粗全部终端文字", Checked = current.Bold, Size = new Size(180, 30) };
            SettingsWindow.AddRow(layout, 0, "配色预设", presets);
            SettingsWindow.AddRow(layout, 1, "背景颜色", backdrop);
            SettingsWindow.AddRow(layout, 2, "字体颜色", lettering);
            SettingsWindow.AddRow(layout, 3, "字重", bold);

            var caption = Ui.Label("自定义高亮关键词（用逗号或换行分隔）", Ui.Muted);
            caption.Margin = Padding.Empty;
            layout.Controls.Add(caption, 0, 4);
            layout.SetColumnSpan(caption, 2);
            var words = new ThemeFrame { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 7), Padding = new Padding(9, 7, 9, 7) };
            keywords = new TextBox { Text = current.Keywords, Dock = DockStyle.Fill, Multiline = true, MaxLength = 600,
                AcceptsReturn = true, BorderStyle = BorderStyle.None, BackColor = Ui.Field, ForeColor = Ui.Ink, AccessibleName = "自定义关键词" };
            words.Controls.Add(keywords);
            layout.Controls.Add(words, 0, 5);
            layout.SetColumnSpan(words, 2);

            preview.Dock = DockStyle.Fill;
            preview.Margin = Padding.Empty;
            var previewFrame = new ThemeFrame { Dock = DockStyle.Fill, Margin = Padding.Empty };
            previewFrame.Controls.Add(preview);
            layout.Controls.Add(previewFrame, 0, 6);
            layout.SetColumnSpan(previewFrame, 2);
            error.Anchor = AnchorStyles.Left;
            error.Margin = Padding.Empty;
            layout.Controls.Add(error, 0, 7);
            layout.SetColumnSpan(error, 2);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false, Margin = Padding.Empty, Padding = new Padding(0, 4, 0, 0), BackColor = Ui.Shell };
            var ok = Ui.Button("应用", ButtonKind.Primary);
            var cancel = Ui.Button("取消", ButtonKind.Secondary);
            ok.Size = cancel.Size = new Size(83, 33);
            cancel.DialogResult = DialogResult.Cancel;
            ok.Click += delegate
            {
                TerminalAppearance result = Read();
                if (result == null)
                {
                    error.Text = "请输入六位 HEX 颜色，例如 #11151A。";
                    return;
                }
                Appearance = result;
                DialogResult = DialogResult.OK;
            };
            actions.Controls.AddRange(new Control[] { ok, cancel });
            layout.Controls.Add(actions, 0, 8);
            layout.SetColumnSpan(actions, 2);
            AcceptButton = ok;
            CancelButton = cancel;
            frame.Controls.Add(layout, 0, 1);
            Controls.Add(frame);
            Shown += delegate { RefreshPreview(); };
            background.TextChanged += delegate { RefreshPreview(); };
            foreground.TextChanged += delegate { RefreshPreview(); };
            bold.CheckedChanged += delegate { RefreshPreview(); };
            presets.SelectionChangeCommitted += delegate
            {
                var preset = presets.SelectedItem as ColorPreset;
                if (preset == null) return;
                background.Text = preset.Background;
                foreground.Text = preset.Foreground;
            };
        }

        private TerminalAppearance Read()
        {
            Color backdrop, lettering;
            if (!TerminalAppearance.TryColor(background.Text, out backdrop) || !TerminalAppearance.TryColor(foreground.Text, out lettering))
                return null;
            var result = Appearance.Copy();
            result.Background = backdrop;
            result.Foreground = lettering;
            result.Bold = bold.Checked;
            result.Keywords = keywords.Text;
            return result;
        }

        private void RefreshPreview()
        {
            TerminalAppearance result = Read();
            if (result == null)
                return;
            error.Text = "";
            result.Size = 11;
            result.HighlightIp = result.HighlightWords = true;
            preview.ApplyAppearance(result);
            preview.Reset();
            preview.Feed("$ ping -c 1 192.0.2.10\r\nINFO  192.0.2.10   2001:db8::10   UP\r\nERROR  Connection timed out");
        }

        private sealed class ColorField : ThemeFrame
        {
            public readonly TextBox Editor;

            public ColorField(Color color)
            {
                Height = 31;
                Padding = new Padding(33, 1, 6, 1);
                Editor = new TextBox { BorderStyle = BorderStyle.None, MaxLength = 7, Text = TerminalAppearance.Hex(color),
                    BackColor = Ui.Field, ForeColor = Ui.Ink, Anchor = AnchorStyles.Left | AnchorStyles.Right };
                Editor.Location = new Point(33, 7);
                Editor.Width = Math.Max(20, Width - 40);
                Editor.TextChanged += delegate { Invalidate(); };
                Controls.Add(Editor);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                Color color;
                if (!TerminalAppearance.TryColor(Editor.Text, out color))
                    color = Ui.Line;
                int side = (int)Math.Round(16 * e.Graphics.DpiX / 96F);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var fill = new SolidBrush(color))
                using (var border = new Pen(Ui.Muted))
                using (var path = Ui.Rounded(new Rectangle(side / 2 + 1, (Height - side) / 2, side, side), 4))
                {
                    e.Graphics.FillPath(fill, path);
                    e.Graphics.DrawPath(border, path);
                }
            }
        }
    }
}

using System;
using System.Drawing;
using System.Windows.Forms;

namespace SuperTerm
{
    internal enum RemoteDesktopQuality { Automatic, Smooth, Detailed }

    internal sealed class RemoteDesktopDisplayOptions
    {
        public Size Resolution;
        public int Zoom;
        public RemoteDesktopQuality Quality;

        public static bool IsValidResolution(Size size)
        {
            return size.Width >= 200 && size.Width <= 8192 && (size.Width & 1) == 0 &&
                size.Height >= 200 && size.Height <= 8192;
        }

        public Size DesktopSize(Size viewport, bool constrained)
        {
            if (!Resolution.IsEmpty) return Resolution;
            double limit = Math.Min(1.0, Math.Min(8192.0 / Math.Max(1, viewport.Width),
                8192.0 / Math.Max(1, viewport.Height)));
            if (constrained)
                limit = Math.Min(limit, Math.Min(1920.0 / Math.Max(1, viewport.Width),
                    1080.0 / Math.Max(1, viewport.Height)));
            return new Size(Math.Max(200, ((int)(viewport.Width * limit)) & ~1),
                Math.Max(200, (int)(viewport.Height * limit)));
        }

        public static int FitZoom(Size viewport, Size desktop)
        {
            if (desktop.Width <= 0 || desktop.Height <= 0) return 100;
            return Math.Max(1, Math.Min(500, (int)Math.Floor(100.0 * Math.Min(
                viewport.Width / (double)desktop.Width, viewport.Height / (double)desktop.Height))));
        }
    }

    internal sealed class RemoteDesktopDisplayDialog : ThemeWindow
    {
        private static readonly Size[] WindowSizes = { Size.Empty, new Size(1024, 720), new Size(1280, 900),
            new Size(1600, 1000), new Size(1920, 1080) };
        private static readonly Size[] Resolutions = { Size.Empty, new Size(1280, 720), new Size(1600, 900),
            new Size(1920, 1080), new Size(2560, 1440), new Size(3840, 2160) };
        private static readonly int[] Zooms = { 0, 50, 75, 100, 125, 150, 175, 200, 250, 300 };

        public Size WindowSize { get; private set; }
        public Size Resolution { get; private set; }
        public bool Maximize { get; private set; }
        public int Zoom { get; private set; }
        public RemoteDesktopQuality Quality { get; private set; }

        public RemoteDesktopDisplayDialog(RemoteDesktopDisplayOptions options) : base(false)
        {
            Text = "远程桌面显示设置";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ClientSize = new Size(505, 397);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 9,
                Padding = new Padding(16, 0, 16, 9) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 46, 42, 42, 42, 42, 42, 60, 32, 40 })
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            AddWide(layout, Caption(Text, false, null, Glyph.Desktop), 0);

            var window = Ui.Choice("保持当前大小", "1024 × 720", "1280 × 900", "1600 × 1000", "1920 × 1080", "最大化");
            window.SelectedIndex = 0;
            SettingsWindow.AddRow(layout, 1, "窗口大小", window);

            var resolution = Ui.Choice("跟随窗口", "1280 × 720", "1600 × 900", "1920 × 1080",
                "2560 × 1440", "3840 × 2160", "自定义");
            int resolutionIndex = Array.IndexOf(Resolutions, options.Resolution);
            resolution.SelectedIndex = resolutionIndex < 0 ? Resolutions.Length : resolutionIndex;
            SettingsWindow.AddRow(layout, 2, "远程分辨率", resolution);

            var width = new TextBox { Text = options.Resolution.IsEmpty ? "1920" : options.Resolution.Width.ToString(),
                MaxLength = 4, AccessibleName = "分辨率宽度", TextAlign = HorizontalAlignment.Center };
            var heightField = new TextBox { Text = options.Resolution.IsEmpty ? "1080" : options.Resolution.Height.ToString(),
                MaxLength = 4, AccessibleName = "分辨率高度", TextAlign = HorizontalAlignment.Center };
            var custom = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, Width = 284, Height = 34,
                Margin = new Padding(3, 0, 3, 0) };
            custom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            custom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            custom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 24));
            custom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            custom.Controls.Add(new DialogField(width) { Dock = DockStyle.Fill, Margin = Padding.Empty }, 0, 0);
            custom.Controls.Add(new Label { Text = "×", ForeColor = Ui.Muted, AutoSize = false,
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Margin = Padding.Empty }, 1, 0);
            custom.Controls.Add(new DialogField(heightField) { Dock = DockStyle.Fill, Margin = Padding.Empty }, 2, 0);
            SettingsWindow.AddRow(layout, 3, "自定义宽 × 高", custom);
            resolution.SelectedIndexChanged += delegate { custom.Enabled = resolution.SelectedIndex == Resolutions.Length; };
            custom.Enabled = resolution.SelectedIndex == Resolutions.Length;

            var zoom = Ui.Choice("自动等比适应", "50%", "75%", "100%", "125%", "150%", "175%", "200%", "250%", "300%");
            zoom.SelectedIndex = Math.Max(0, Array.IndexOf(Zooms, options.Zoom));
            SettingsWindow.AddRow(layout, 4, "显示比例", zoom);

            var quality = Ui.Choice("网络自适应", "流畅优先", "画质优先");
            quality.SelectedIndex = (int)options.Quality;
            SettingsWindow.AddRow(layout, 5, "传输画质", quality);
            var note = Ui.Label("帧率和码率由 Windows RDP 与服务器协商。\r\n流畅优先和画质优先在下一次连接时生效。", Ui.Muted);
            note.AutoSize = false;
            AddWide(layout, note, 6);
            var error = Ui.Label("", Ui.Red);
            error.AutoSize = false;
            AddWide(layout, error, 7);
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var apply = Ui.Button("应用", ButtonKind.Primary);
            var cancel = Ui.Button("取消", ButtonKind.Secondary);
            cancel.DialogResult = DialogResult.Cancel;
            apply.Size = cancel.Size = new Size(84, 31);
            buttons.Controls.AddRange(new Control[] { apply, cancel });
            AddWide(layout, buttons, 8);
            apply.Click += delegate
            {
                if (resolution.SelectedIndex == Resolutions.Length)
                {
                    int x, y;
                    if (!Int32.TryParse(width.Text, out x) || !Int32.TryParse(heightField.Text, out y) ||
                        !RemoteDesktopDisplayOptions.IsValidResolution(new Size(x, y)))
                    {
                        error.Text = "宽高请输入 200–8192，宽度须为偶数。";
                        width.Focus();
                        return;
                    }
                    Resolution = new Size(x, y);
                }
                else Resolution = Resolutions[resolution.SelectedIndex];
                Maximize = window.SelectedIndex == WindowSizes.Length;
                WindowSize = Maximize ? Size.Empty : WindowSizes[window.SelectedIndex];
                Zoom = Zooms[zoom.SelectedIndex];
                Quality = (RemoteDesktopQuality)quality.SelectedIndex;
                DialogResult = DialogResult.OK;
            };
            Controls.Add(layout);
            AcceptButton = apply;
            CancelButton = cancel;
        }

        private static void AddWide(TableLayoutPanel layout, Control control, int row)
        {
            control.Dock = DockStyle.Fill;
            control.Margin = Padding.Empty;
            layout.Controls.Add(control, 0, row);
            layout.SetColumnSpan(control, 2);
        }
    }
}

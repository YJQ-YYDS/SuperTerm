using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class TerminalColorWindow : ThemeWindow
    {
        private readonly CommandTextBox hex = new CommandTextBox { MaxLength = 7, AccessibleName = "十六进制颜色" };
        private readonly ThemeButton apply = Ui.Button("确定", ButtonKind.Primary);
        private readonly ColorSpectrum spectrum;
        private bool updatingHex;
        public event Action<Color> ColorChanged;

        public TerminalColorWindow(string label, Color background, Color foreground, bool chooseBackground) : base(false)
        {
            Color initial = chooseBackground ? background : foreground;
            Text = "选择" + label;
            ClientSize = new Size(388, 366);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = MaximizeBox = MinimizeBox = false;
            var frame = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Ui.Shell };
            frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            frame.Controls.Add(Caption(Text, false), 0, 0);
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
                Padding = new Padding(16, 2, 16, 10), Margin = Padding.Empty };
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 65));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            frame.Controls.Add(body, 0, 1);
            Controls.Add(frame);

            spectrum = new ColorSpectrum(initial) { Dock = DockStyle.Fill, Margin = new Padding(2, 2, 2, 0) };
            spectrum.ColorChanged += delegate
            {
                updatingHex = true;
                try { hex.Text = TerminalAppearance.Hex(spectrum.SelectedColor); }
                finally { updatingHex = false; }
                PublishColor(spectrum.SelectedColor);
            };
            body.Controls.Add(spectrum, 0, 0);
            hex.Text = TerminalAppearance.Hex(initial);
            hex.TextChanged += delegate
            {
                if (updatingHex) return;
                Color color;
                apply.Enabled = TerminalAppearance.TryColor(hex.Text, out color);
                if (apply.Enabled)
                {
                    spectrum.SetSelectedColor(color);
                    PublishColor(color);
                }
            };
            var codes = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            codes.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
            codes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            SettingsWindow.AddRow(codes, 0, "色值", new DialogField(hex));
            body.Controls.Add(codes, 0, 1);

            var preview = Ui.Label("user@host:~$ ls\r\n配置文件    logs    readme.txt", Ui.Ink);
            preview.AutoSize = false;
            preview.Dock = DockStyle.Fill;
            preview.Padding = new Padding(10, 6, 10, 6);
            preview.Margin = new Padding(2, 2, 2, 6);
            preview.TextAlign = ContentAlignment.MiddleLeft;
            preview.UseMnemonic = false;
            preview.AccessibleName = "配色实时预览";
            preview.BackColor = background;
            preview.ForeColor = foreground;
            ColorChanged += color =>
            {
                if (chooseBackground) preview.BackColor = color;
                else preview.ForeColor = color;
            };
            body.Controls.Add(preview, 0, 2);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false, Margin = Padding.Empty };
            var cancel = Ui.Button("取消", ButtonKind.Secondary);
            apply.Size = cancel.Size = new Size(78, 32);
            apply.DialogResult = DialogResult.OK;
            cancel.DialogResult = DialogResult.Cancel;
            actions.Controls.AddRange(new Control[] { apply, cancel });
            body.Controls.Add(actions, 0, 3);
            AcceptButton = apply;
            CancelButton = cancel;
            Shown += delegate { spectrum.Focus(); };
        }

        private void PublishColor(Color color)
        {
            apply.Enabled = true;
            if (ColorChanged != null) ColorChanged(color);
        }

        private sealed class ColorSpectrum : Control
        {
            private float hue, saturation, brightness;
            private bool dragging, draggingHue;
            public event EventHandler ColorChanged;
            public Color SelectedColor { get { return ToColor(hue, saturation, brightness); } }

            public ColorSpectrum(Color initial)
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                    ControlStyles.Selectable, true);
                TabStop = true;
                AccessibleName = "颜色光谱，方向键调节饱和度和亮度，Ctrl 加左右方向键调节色相";
                SetSelectedColor(initial);
            }

            public void SetSelectedColor(Color color)
            {
                hue = color.GetHue() / 360F;
                float max = Math.Max(color.R, Math.Max(color.G, color.B));
                float min = Math.Min(color.R, Math.Min(color.G, color.B));
                brightness = max / 255F;
                saturation = max == 0 ? 0 : (max - min) / max;
                Invalidate();
            }

            private Rectangle Plane { get { return new Rectangle(6, 6, Math.Max(1, Width - 12), Math.Max(1, Height - HueHeight - 22)); } }
            private int HueHeight { get { return Math.Max(10, (int)Math.Round(Font.Height * .9)); } }
            private Rectangle HueStrip { get { return new Rectangle(Plane.Left, Plane.Bottom + 10, Plane.Width, HueHeight); } }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                Graphics graphics = e.Graphics;
                Rectangle plane = Plane, hues = HueStrip;
                using (var sat = new LinearGradientBrush(plane, Color.White, ToColor(hue, 1, 1), LinearGradientMode.Horizontal))
                using (var light = new LinearGradientBrush(plane, Color.FromArgb(0, Color.Black), Color.Black, LinearGradientMode.Vertical))
                using (var hueBrush = new LinearGradientBrush(hues, Color.Red, Color.Red, LinearGradientMode.Horizontal))
                {
                    graphics.FillRectangle(sat, plane);
                    graphics.FillRectangle(light, plane);
                    hueBrush.InterpolationColors = new ColorBlend
                    {
                        Colors = new[] { Color.Red, Color.Yellow, Color.Lime, Color.Cyan, Color.Blue, Color.Magenta, Color.Red },
                        Positions = new[] { 0F, 1F / 6, 2F / 6, 3F / 6, 4F / 6, 5F / 6, 1F }
                    };
                    graphics.FillRectangle(hueBrush, hues);
                }
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float x = plane.Left + saturation * (plane.Width - 1);
                float y = plane.Top + (1F - brightness) * (plane.Height - 1);
                float hx = hues.Left + hue * (hues.Width - 1);
                using (var dark = new Pen(Color.FromArgb(175, Color.Black), 4))
                using (var light = new Pen(Color.White, 2))
                {
                    graphics.DrawEllipse(dark, x - 5, y - 5, 10, 10);
                    graphics.DrawEllipse(light, x - 5, y - 5, 10, 10);
                    graphics.DrawRectangle(dark, hx - 3, hues.Top - 2, 6, hues.Height + 4);
                    graphics.DrawRectangle(light, hx - 3, hues.Top - 2, 6, hues.Height + 4);
                }
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(graphics, ClientRectangle);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                var hueTarget = HueStrip;
                hueTarget.Inflate(0, 4);
                if (!Plane.Contains(e.Location) && !hueTarget.Contains(e.Location)) return;
                Focus();
                draggingHue = hueTarget.Contains(e.Location);
                dragging = true;
                Capture = true;
                SelectAt(e.Location);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (dragging && Capture) SelectAt(e.Location);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && dragging)
                {
                    SelectAt(e.Location);
                    dragging = false;
                    Capture = false;
                }
                base.OnMouseUp(e);
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                if (!Capture) dragging = false;
                base.OnMouseCaptureChanged(e);
            }

            private void SelectAt(Point point)
            {
                if (draggingHue) hue = Clamp((point.X - HueStrip.Left) / (float)Math.Max(1, HueStrip.Width - 1));
                else
                {
                    saturation = Clamp((point.X - Plane.Left) / (float)Math.Max(1, Plane.Width - 1));
                    brightness = 1F - Clamp((point.Y - Plane.Top) / (float)Math.Max(1, Plane.Height - 1));
                }
                Changed();
            }

            protected override bool IsInputKey(Keys keyData)
            {
                Keys key = keyData & Keys.KeyCode;
                return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || base.IsInputKey(keyData);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                const float step = .025F;
                switch (e.KeyCode)
                {
                    case Keys.Left:
                    case Keys.Right:
                        float delta = e.KeyCode == Keys.Left ? -step : step;
                        if (e.Control) hue = (hue + delta + 1F) % 1F;
                        else saturation = Clamp(saturation + delta);
                        break;
                    case Keys.Up: brightness = Clamp(brightness + step); break;
                    case Keys.Down: brightness = Clamp(brightness - step); break;
                    default: base.OnKeyDown(e); return;
                }
                e.Handled = true;
                Changed();
            }

            private void Changed()
            {
                Invalidate();
                if (ColorChanged != null) ColorChanged(this, EventArgs.Empty);
            }

            private static float Clamp(float value) { return Math.Max(0, Math.Min(1, value)); }

            private static Color ToColor(float hue, float saturation, float brightness)
            {
                float channel = hue * 6F;
                float chroma = brightness * saturation;
                float secondary = chroma * (1F - Math.Abs(channel % 2F - 1F));
                float red = 0, green = 0, blue = 0;
                switch ((int)channel % 6)
                {
                    case 0: red = chroma; green = secondary; break;
                    case 1: red = secondary; green = chroma; break;
                    case 2: green = chroma; blue = secondary; break;
                    case 3: green = secondary; blue = chroma; break;
                    case 4: red = secondary; blue = chroma; break;
                    case 5: red = chroma; blue = secondary; break;
                }
                float minimum = brightness - chroma;
                return Color.FromArgb((int)Math.Round(255F * (red + minimum)), (int)Math.Round(255F * (green + minimum)),
                    (int)Math.Round(255F * (blue + minimum)));
            }
        }
    }
}

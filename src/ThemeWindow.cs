using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SuperTerm
{
    internal class ThemeWindow : Form
    {
        private const int NonClientLeftButtonDown = 0x00a1;
        private const int BottomRight = 17;
        private readonly bool resizable;
        private readonly ToolTip captionTips = new ToolTip();
        private ThemeButton maximize;
        private ThemeButton close;
        private Control resizeGrip;
        private FormWindowState lastWindowState;
        private Size normalSize;
        protected static readonly Icon ApplicationIcon = new Icon(typeof(ThemeWindow), "SuperTerm.ico");
        private static readonly Font BrandTitleFont = new Font("Segoe UI Semibold", 12F);
        private static readonly Font DialogTitleFont = new Font(Ui.Font.FontFamily, 10.5F, FontStyle.Bold);

        protected ThemeWindow(bool resizable)
        {
            this.resizable = resizable;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = Ui.Font;
            BackColor = Ui.Shell;
            ForeColor = Ui.Ink;
            FormBorderStyle = FormBorderStyle.None;
            Padding = new Padding(1);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnLoad(EventArgs e)
        {
            Ui.PrepareWindow(this);
            ApplyWindowChrome();
            base.OnLoad(e);
            if (!(this is MainWindow)) PerformLayout();
        }

        internal void ShowNonModal(IWin32Window owner, Action accepted = null)
        {
            BindDialogButtons(this);
            if (accepted != null)
                FormClosed += delegate { if (DialogResult == DialogResult.OK) accepted(); };
            Show(owner);
        }

        private void BindDialogButtons(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                var button = child as Button;
                if (button != null && (button.DialogResult != DialogResult.None || button == AcceptButton))
                    button.Click += delegate { if (DialogResult != DialogResult.None) Close(); };
                BindDialogButtons(child);
            }
        }

        protected Control Caption(string title, bool brand, Action openSettings = null, Glyph glyph = Glyph.None)
        {
            bool hasMark = brand || glyph != Glyph.None;
            var bar = new ThemeChromeTable { ColumnCount = 3, RowCount = 1, Dock = DockStyle.Fill, Padding = new Padding(14, 0, 7, 0),
                BackColor = Ui.Shell, Margin = Padding.Empty };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, hasMark ? (brand ? 29 : 38) : 0));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var titleText = Ui.Label(title, Ui.Ink);
            titleText.BackColor = Color.Transparent;
            titleText.Font = brand ? BrandTitleFont : DialogTitleFont;
            titleText.Dock = DockStyle.Fill;
            titleText.Margin = Padding.Empty;
            if (!brand)
            {
                titleText.AutoSize = false;
                titleText.AutoEllipsis = true;
                bar.Paint += delegate(object sender, PaintEventArgs e)
                {
                    using (var line = new Pen(Ui.Line))
                        e.Graphics.DrawLine(line, 0, bar.Height - 1, bar.Width, bar.Height - 1);
                };
            }
            bar.Controls.Add(titleText, 1, 0);
            if (hasMark)
            {
                bar.Paint += delegate(object sender, PaintEventArgs e)
                {
                    var area = bar.DisplayRectangle;
                    float dpiScale = bar.DeviceDpi / 96F;
                    int size = (int)Math.Round((brand ? 24 : 29) * dpiScale);
                    var mark = new Rectangle(area.Left, area.Top + (area.Height - size) / 2, size, size);
                    if (!e.ClipRectangle.IntersectsWith(mark)) return;
                    if (glyph == Glyph.None)
                    {
                        using (var icon = new Icon(ApplicationIcon, mark.Size))
                            e.Graphics.DrawIcon(icon, mark);
                    }
                    else
                    {
                        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                        float scale = mark.Width / 29F;
                        using (var shape = Ui.Rounded(Rectangle.Inflate(mark, -1, -1), Math.Max(1, (int)(7 * scale))))
                        using (var fill = new SolidBrush(Ui.SelectedFill))
                            e.Graphics.FillPath(fill, shape);
                        Ui.DrawGlyph(e.Graphics, glyph, Ui.Accent,
                            new RectangleF(mark.Left + 6 * scale, mark.Top + 6 * scale, 17 * scale, 17 * scale));
                    }
                };
            }
            AttachCaptionEvents(bar);
            AttachCaptionEvents(titleText);

            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right,
                BackColor = Color.Transparent, Margin = Padding.Empty };
            if (openSettings != null) buttons.Controls.Add(CaptionButton("设置", Glyph.Gear, openSettings));
            if (resizable)
            {
                buttons.Controls.Add(CaptionButton("最小化", Glyph.Minimize, delegate { WindowState = FormWindowState.Minimized; }));
                maximize = CaptionButton("最大化", Glyph.Maximize, ToggleMaximize);
                buttons.Controls.Add(maximize);
            }
            close = CaptionButton("关闭", Glyph.Close, Close);
            buttons.Controls.Add(close);
            bar.Controls.Add(buttons, 2, 0);
            return bar;
        }

        private ThemeButton CaptionButton(string name, Glyph icon, Action action)
        {
            var button = Ui.Button("", icon == Glyph.Close ? ButtonKind.Close : ButtonKind.Caption, icon);
            button.Size = new Size(37, 30);
            button.Margin = Padding.Empty;
            button.TabStop = false;
            button.AccessibleName = name;
            button.Click += delegate { action(); };
            captionTips.SetToolTip(button, name);
            return button;
        }

        private void AttachCaptionEvents(Control control)
        {
            control.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && e.Clicks == 1)
                {
                    Point screen = control.PointToScreen(e.Location);
                    int resizeHit = ResizeHit(screen);
                    StartFrameDrag(resizeHit == 1 ? 2 : resizeHit, screen);
                }
            };
            control.MouseDoubleClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && resizable)
                    ToggleMaximize();
            };
        }

        protected void BindResizeEdge(Control control)
        {
            control.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                var screen = control.PointToScreen(e.Location);
                int resizeHit = ResizeHit(screen);
                if (resizeHit != 1) StartFrameDrag(resizeHit, screen);
            };
        }

        private void StartFrameDrag(int hit, Point screen)
        {
            ReleaseCapture();
            SendMessage(Handle, NonClientLeftButtonDown, new IntPtr(hit), new IntPtr((screen.X & 0xffff) | (screen.Y << 16)));
        }

        protected Control CreateResizeGrip()
        {
            var grip = new Panel {
                Size = new Size(32, 32), Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
                BackColor = Color.Transparent, Margin = Padding.Empty, Cursor = Cursors.SizeNWSE, AccessibleRole = AccessibleRole.Grip,
                AccessibleName = "调整窗口大小", Visible = WindowState == FormWindowState.Normal
            };
            grip.Paint += delegate(object sender, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = Math.Min(grip.Width, grip.Height) / 32F;
                bool hovered = grip.ClientRectangle.Contains(grip.PointToClient(MousePosition));
                using (var pen = new Pen(hovered ? Ui.Accent : Ui.Muted, 1.5F * scale) {
                    StartCap = LineCap.Round, EndCap = LineCap.Round
                })
                {
                    float right = grip.Width - 7 * scale, bottom = grip.Height - 7 * scale;
                    for (int length = 5; length <= 15; length += 5)
                        e.Graphics.DrawLine(pen, right - length * scale, bottom, right, bottom - length * scale);
                }
            };
            grip.MouseEnter += delegate { grip.Invalidate(); };
            grip.MouseLeave += delegate { grip.Invalidate(); };
            grip.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left || WindowState != FormWindowState.Normal)
                    return;
                StartFrameDrag(BottomRight, grip.PointToScreen(e.Location));
            };
            resizeGrip = grip;
            return grip;
        }

        private void ToggleMaximize()
        {
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (resizable && WindowState == FormWindowState.Normal)
                normalSize = Size;
            if (WindowState == lastWindowState)
                return;
            lastWindowState = WindowState;
            if (resizeGrip != null)
                resizeGrip.Visible = WindowState == FormWindowState.Normal;
            if (maximize != null)
            {
                bool maximized = WindowState == FormWindowState.Maximized;
                maximize.IconGlyph = maximized ? Glyph.Restore : Glyph.Maximize;
                maximize.AccessibleName = maximized ? "向下还原" : "最大化";
                captionTips.SetToolTip(maximize, maximize.AccessibleName);
            }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.Style &= ~0x00C00000; // The title bar is painted in the client area.
                parameters.ExStyle &= ~(0x00000001 | 0x00000100 | 0x00000200);
                if (resizable)
                    parameters.Style |= 0x00040000 | 0x00020000 | 0x00010000 | 0x00080000;
                return parameters;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int rounded = 2;
            DwmSetWindowAttribute(Handle, 33, ref rounded, sizeof(int));
            UpdateWindowFrame();
        }

        internal void ApplyWindowChrome()
        {
            double opacity = Ui.ThemeChoice == WindowTheme.TransparentMonochrome && !SystemInformation.HighContrast ? 0.90 : 1.0;
            if (Opacity != opacity) Opacity = opacity;
            var main = this as MainWindow;
            if (main != null) main.ConfigureTerminalBackdrop();
            if (IsHandleCreated) UpdateWindowFrame();
        }

        internal static void RefreshTerminalTransparency()
        {
            foreach (Form form in Application.OpenForms)
                if (form is MainWindow && !form.IsDisposed) ((MainWindow)form).ConfigureTerminalBackdrop();
        }

        private void UpdateWindowFrame()
        {
            int dark = Ui.DarkWindow ? 1 : 0;
            if (DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)) != 0)
                DwmSetWindowAttribute(Handle, 19, ref dark, sizeof(int));
            int border = ColorTranslator.ToWin32(Ui.Line);
            DwmSetWindowAttribute(Handle, 34, ref border, sizeof(int));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width > 0 && Height > 0)
                using (var pen = new Pen(Ui.Line))
                    e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            base.OnPaint(e);
        }

        protected override void WndProc(ref Message m)
        {
            const int sizeFrame = 0x0083, hit = 0x0084, paintFrame = 0x0085, activateFrame = 0x0086;
            const int positionChanging = 0x0046, positionChanged = 0x0047;
            if (m.Msg == positionChanging && resizable && m.LParam != IntPtr.Zero && IsZoomed(m.HWnd))
            {
                base.WndProc(ref m);
                FitMaximizedFrame(m.HWnd, m.LParam);
                return;
            }
            if (m.Msg == sizeFrame)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == paintFrame)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == activateFrame)
            {
                // Keep the default activation behavior while suppressing native frame painting.
                m.Result = DefWindowProc(m.HWnd, m.Msg, m.WParam, new IntPtr(-1));
                return;
            }
            Size restoredSize = Size.Empty;
            if (m.Msg == positionChanged && resizable && lastWindowState == FormWindowState.Maximized && !IsZoomed(m.HWnd))
                restoredSize = normalSize;
            base.WndProc(ref m);
            // WinForms may add a thick-frame allowance to the restored bounds. Our normal client fills that frame.
            if (!restoredSize.IsEmpty && WindowState == FormWindowState.Normal && Size != restoredSize)
                Size = restoredSize;
            if (m.Msg != hit)
                return;
            int coordinates = (int)m.LParam.ToInt64();
            var screenPoint = new Point((short)(coordinates & 0xffff), (short)(coordinates >> 16));
            m.Result = new IntPtr(ResizeHit(screenPoint));
        }

        private int ResizeHit(Point screenPoint)
        {
            if (!resizable || WindowState != FormWindowState.Normal) return 1;
            if (close != null && close.Visible && close.ClientRectangle.Contains(close.PointToClient(screenPoint))) return 1;
            Point point = PointToClient(screenPoint);
            int margin = SystemInformation.FrameBorderSize.Width + 1;
            int corner = Math.Max(13, margin + 6);
            bool nearLeft = point.X < corner, nearRight = point.X >= ClientSize.Width - corner;
            bool nearTop = point.Y < corner, nearBottom = point.Y >= ClientSize.Height - corner;
            // Hit-test the resize corners without placing a control over the painted title bar.
            if ((nearLeft || nearRight) && (nearTop || nearBottom))
                return nearTop ? (nearLeft ? 13 : 14) : (nearLeft ? 16 : BottomRight);
            bool left = point.X < margin, right = point.X >= ClientSize.Width - margin;
            bool top = point.Y < margin, bottom = point.Y >= ClientSize.Height - margin;
            if (top || bottom)
                return top ? (left ? 13 : right ? 14 : 12) : (left ? 16 : right ? BottomRight : 15);
            return left ? 10 : right ? 11 : 1;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) captionTips.Dispose();
            base.Dispose(disposing);
        }

        private static void FitMaximizedFrame(IntPtr handle, IntPtr windowPosition)
        {
            const uint noSize = 0x0001, noMove = 0x0002;
            var position = (WindowPosition)Marshal.PtrToStructure(windowPosition, typeof(WindowPosition));
            if ((position.Flags & (noSize | noMove)) == (noSize | noMove)) return;

            NativeRectangle proposed;
            if (!GetWindowRect(handle, out proposed)) return;
            int width = (position.Flags & noSize) != 0 ? proposed.Right - proposed.Left : position.Width;
            int height = (position.Flags & noSize) != 0 ? proposed.Bottom - proposed.Top : position.Height;
            if ((position.Flags & noMove) == 0)
            {
                proposed.Left = position.X;
                proposed.Top = position.Y;
            }
            proposed.Right = proposed.Left + width;
            proposed.Bottom = proposed.Top + height;
            var monitor = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetMonitorInfo(MonitorFromRect(ref proposed, 2), ref monitor)) return;

            // Set final screen coordinates after Windows has applied its native frame allowance.
            var area = monitor.WorkArea;
            position.X = area.Left;
            position.Y = area.Top;
            position.Width = area.Right - area.Left;
            position.Height = area.Bottom - area.Top;
            position.Flags &= ~(noSize | noMove);
            Marshal.StructureToPtr(position, windowPosition, false);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRectangle
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public NativeRectangle Bounds, WorkArea;
            public int Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowPosition
        {
            public IntPtr Handle, InsertAfter;
            public int X, Y, Width, Height;
            public uint Flags;
        }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr handle, out NativeRectangle bounds);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromRect(ref NativeRectangle bounds, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr DefWindowProc(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);
    }
}

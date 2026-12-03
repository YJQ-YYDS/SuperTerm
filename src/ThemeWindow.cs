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
        private Control resizeGrip;
        private Control[] resizeCorners;
        private FormWindowState lastWindowState;
        private Size normalSize;
        protected static readonly Icon ApplicationIcon = new Icon(typeof(ThemeWindow), "SuperTerm.ico");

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

        protected Control Caption(string title, bool brand, Action openSettings = null)
        {
            var bar = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, Dock = DockStyle.Fill, Padding = new Padding(14, 0, 7, 0),
                BackColor = Ui.Shell, Margin = Padding.Empty };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, brand ? 29 : 0));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var titleText = Ui.Label(title, Ui.Ink);
            titleText.Font = new Font(brand ? "Segoe UI Semibold" : "Microsoft YaHei UI", brand ? 12F : 10F, FontStyle.Regular);
            titleText.Dock = DockStyle.Fill;
            titleText.Margin = Padding.Empty;
            bar.Controls.Add(titleText, 1, 0);
            if (brand)
            {
                var mark = new Panel { Size = new Size(24, 24), Anchor = AnchorStyles.Left, Margin = Padding.Empty };
                mark.Paint += delegate(object sender, PaintEventArgs e)
                {
                    using (var icon = new Icon(ApplicationIcon, mark.Size))
                        e.Graphics.DrawIcon(icon, mark.ClientRectangle);
                };
                bar.Controls.Add(mark, 0, 0);
                AttachCaptionEvents(mark);
            }
            AttachCaptionEvents(bar);
            AttachCaptionEvents(titleText);

            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
            if (openSettings != null) buttons.Controls.Add(CaptionButton("设置", Glyph.Gear, openSettings));
            if (resizable)
            {
                buttons.Controls.Add(CaptionButton("最小化", Glyph.Minimize, delegate { WindowState = FormWindowState.Minimized; }));
                maximize = CaptionButton("最大化", Glyph.Maximize, ToggleMaximize);
                buttons.Controls.Add(maximize);
            }
            buttons.Controls.Add(CaptionButton("关闭", Glyph.Close, Close));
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
                    ReleaseCapture();
                    SendMessage(Handle, NonClientLeftButtonDown, new IntPtr(2), IntPtr.Zero);
                }
            };
            control.MouseDoubleClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && resizable)
                    ToggleMaximize();
            };
        }

        protected Control CreateResizeGrip()
        {
            var grip = new Panel {
                Size = new Size(32, 32), Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
                Margin = Padding.Empty, Cursor = Cursors.SizeNWSE, AccessibleRole = AccessibleRole.Grip,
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
                Point screen = grip.PointToScreen(e.Location);
                int position = (screen.X & 0xffff) | (screen.Y << 16);
                ReleaseCapture();
                SendMessage(Handle, NonClientLeftButtonDown, new IntPtr(BottomRight), new IntPtr(position));
            };
            resizeGrip = grip;
            return grip;
        }

        private void ToggleMaximize()
        {
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (!resizable || resizeCorners != null) return;
            resizeCorners = new[] { CreateCorner(13, Cursors.SizeNWSE), CreateCorner(14, Cursors.SizeNESW),
                CreateCorner(16, Cursors.SizeNESW) };
            Controls.AddRange(resizeCorners);
            LayoutResizeCorners();
        }

        private Control CreateCorner(int hit, Cursor cursor)
        {
            var corner = new Panel { Cursor = cursor, BackColor = Color.Transparent };
            corner.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left || WindowState != FormWindowState.Normal) return;
                Point point = corner.PointToScreen(e.Location);
                ReleaseCapture();
                SendMessage(Handle, NonClientLeftButtonDown, new IntPtr(hit), new IntPtr((point.X & 0xffff) | (point.Y << 16)));
            };
            return corner;
        }

        private void LayoutResizeCorners()
        {
            if (resizeCorners == null) return;
            int side = Math.Max(13, SystemInformation.FrameBorderSize.Width + 7);
            resizeCorners[0].SetBounds(0, 0, side, side);
            resizeCorners[1].SetBounds(ClientSize.Width - side, 0, side, side);
            resizeCorners[2].SetBounds(0, ClientSize.Height - side, side, side);
            foreach (var corner in resizeCorners)
            {
                corner.Visible = WindowState == FormWindowState.Normal;
                corner.BringToFront();
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutResizeCorners();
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
            const int sizeFrame = 0x0083, hit = 0x0084, paintFrame = 0x0085, activateFrame = 0x0086, positionChanged = 0x0047;
            if (m.Msg == sizeFrame)
            {
                if (resizable && m.LParam != IntPtr.Zero && IsZoomed(m.HWnd))
                {
                    // Let Windows size the outer frame for the destination monitor.
                    // Clip that frame to the monitor work area for the custom-drawn client.
                    var proposed = (NativeRectangle)Marshal.PtrToStructure(m.LParam, typeof(NativeRectangle));
                    var bounds = Rectangle.FromLTRB(proposed.Left, proposed.Top, proposed.Right, proposed.Bottom);
                    var workArea = Screen.FromRectangle(bounds).WorkingArea;
                    var client = Rectangle.Intersect(bounds, workArea);
                    if (client.Width > 0 && client.Height > 0)
                        Marshal.StructureToPtr(new NativeRectangle { Left = client.Left, Top = client.Top,
                            Right = client.Right, Bottom = client.Bottom }, m.LParam, false);
                }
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
            m.Result = new IntPtr(1);
            if (!resizable || WindowState != FormWindowState.Normal)
                return;
            int coordinates = (int)m.LParam.ToInt64();
            Point point = PointToClient(new Point((short)(coordinates & 0xffff), (short)(coordinates >> 16)));
            int margin = SystemInformation.FrameBorderSize.Width + 1;
            bool left = point.X < margin, right = point.X >= ClientSize.Width - margin;
            bool top = point.Y < margin, bottom = point.Y >= ClientSize.Height - margin;
            if (top || bottom)
                m.Result = new IntPtr(top ? (left ? 13 : right ? 14 : 12) : (left ? 16 : right ? BottomRight : 15));
            else if (left || right)
                m.Result = new IntPtr(left ? 10 : 11);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) captionTips.Dispose();
            base.Dispose(disposing);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRectangle
        {
            public int Left, Top, Right, Bottom;
        }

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

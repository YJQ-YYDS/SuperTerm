using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed partial class MainWindow
    {
        private TerminalBackdropWindow terminalBackdrop;
        private bool backdropUpdatePending;

        internal void ConfigureTerminalBackdrop()
        {
            bool needed = Opacity > 0 && Opacity < 1 && !TerminalAppearance.Load().SyncTransparentTheme;
            if (needed && terminalBackdrop == null) terminalBackdrop = new TerminalBackdropWindow();
            if (!needed && terminalBackdrop != null)
            {
                terminalBackdrop.Dispose();
                terminalBackdrop = null;
            }
            UpdateTerminalBackdrop();
        }

        private void QueueTerminalBackdropUpdate(object sender, EventArgs args)
        {
            if (terminalBackdrop == null || backdropUpdatePending || !IsHandleCreated || Disposing) return;
            backdropUpdatePending = true;
            BeginInvoke(new Action(delegate
            {
                backdropUpdatePending = false;
                UpdateTerminalBackdrop();
            }));
        }

        internal void UpdateTerminalBackdrop()
        {
            if (terminalBackdrop == null || terminalBackdrop.IsDisposed) return;
            if (!IsHandleCreated || !Visible || Disposing || WindowState == FormWindowState.Minimized || Opacity == 0)
            {
                terminalBackdrop.HideSurface();
                return;
            }

            // Clip each terminal to its visible pane. No backing is drawn beneath toolbars or file transfer tabs.
            var fills = workspaces.Values.Select(workspace => workspace.View)
                .Where(view => view != null && view.Visible && view.IsHandleCreated && !view.IsDisposed)
                .Select(view => new BackdropFill(VisibleTerminalBounds(view), view.BackColor))
                .Where(fill => fill.Bounds.Width > 0 && fill.Bounds.Height > 0).ToArray();
            terminalBackdrop.Place(this, fills);
        }

        private Rectangle VisibleTerminalBounds(TerminalView view)
        {
            Rectangle visible = RectangleToClient(view.RectangleToScreen(view.ClientRectangle));
            for (Control parent = view.Parent; parent != null && parent != this; parent = parent.Parent)
                visible.Intersect(RectangleToClient(parent.RectangleToScreen(parent.ClientRectangle)));
            visible.Intersect(ClientRectangle);
            return visible;
        }

        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            const int positionChanged = 0x0047, showWindow = 0x0018;
            if (message.Msg == positionChanged || message.Msg == showWindow) UpdateTerminalBackdrop();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (terminalBackdrop != null) terminalBackdrop.HideSurface();
            backdropUpdatePending = false;
            base.OnHandleDestroyed(e);
        }

        private struct BackdropFill
        {
            public readonly Rectangle Bounds;
            public readonly Color Color;

            public BackdropFill(Rectangle bounds, Color color)
            {
                Bounds = bounds;
                Color = color;
            }
        }

        private sealed class TerminalBackdropWindow : Form
        {
            private BackdropFill[] fills = new BackdropFill[0];

            public TerminalBackdropWindow()
            {
                AutoScaleMode = AutoScaleMode.None;
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    var parameters = base.CreateParams;
                    parameters.ExStyle |= 0x08000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
                    return parameters;
                }
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                int noRounding = 1, noTransition = 1;
                DwmSetWindowAttribute(Handle, 33, ref noRounding, sizeof(int));
                DwmSetWindowAttribute(Handle, 3, ref noTransition, sizeof(int));
            }

            public void Place(MainWindow owner, BackdropFill[] next)
            {
                if (next.Length == 0)
                {
                    HideSurface();
                    return;
                }
                var handle = Handle;
                if (!fills.SequenceEqual(next))
                {
                    fills = next;
                    var previousRegion = Region;
                    var region = new Region(fills[0].Bounds);
                    for (int index = 1; index < fills.Length; index++) region.Union(fills[index].Bounds);
                    Region = region;
                    if (previousRegion != null) previousRegion.Dispose();
                    Invalidate();
                }
                var origin = owner.PointToScreen(Point.Empty);
                const uint noActivate = 0x0010, show = 0x0040, noOwnerZOrder = 0x0200;
                SetWindowPos(handle, owner.Handle, origin.X, origin.Y, owner.ClientSize.Width, owner.ClientSize.Height,
                    noActivate | show | noOwnerZOrder);
            }

            public void HideSurface()
            {
                if (IsHandleCreated) ShowWindow(Handle, 0);
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                foreach (var fill in fills)
                    if (e.ClipRectangle.IntersectsWith(fill.Bounds))
                        using (var brush = new SolidBrush(fill.Color)) e.Graphics.FillRectangle(brush, fill.Bounds);
            }

            protected override void WndProc(ref Message message)
            {
                if (message.Msg == 0x0084) { message.Result = new IntPtr(-1); return; } // HTTRANSPARENT
                base.WndProc(ref message);
            }

            [DllImport("user32.dll")]
            private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

            [DllImport("user32.dll")]
            private static extern bool ShowWindow(IntPtr hwnd, int command);

            [DllImport("dwmapi.dll")]
            private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        }
    }
}

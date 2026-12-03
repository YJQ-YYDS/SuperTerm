using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class PortField : Control
    {
        private readonly ContextMenuStrip menu = Ui.FieldMenu(true);
        private PortItem[] ports = new PortItem[0];
        private int selection = -1;
        private string missing;
        private bool hovering;
        public event EventHandler Opening;
        public event EventHandler SelectionCommitted;

        public PortField()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Opaque |
                ControlStyles.Selectable, true);
            Height = 34;
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleName = "COM 端口";
            AccessibleDescription = "按 Enter、F4 或 Alt+向下打开串口列表";
            menu.Closed += delegate { Invalidate(); };
        }

        public PortItem SelectedPort { get { return selection < 0 ? null : ports[selection]; } }
        public int PortCount { get { return ports.Length; } }
        public bool DroppedDown { get { return menu.Visible; } }

        public void SetPorts(PortItem[] available, string preferred, bool preserveMissing = false)
        {
            int index = Array.FindIndex(available, port => String.Equals(port.Name, preferred, StringComparison.OrdinalIgnoreCase));
            string unavailable = preserveMissing && index < 0 && !String.IsNullOrEmpty(preferred) ? preferred : null;
            int next = index < 0 && unavailable == null && available.Length != 0 ? 0 : index;
            bool changed = !ports.Select(port => port.ToString()).SequenceEqual(available.Select(port => port.ToString()));
            if (!changed && selection == next && missing == unavailable) return;
            ports = available;
            missing = unavailable;
            SetSelection(next, false);
            if (menu.Visible)
                FillMenu();
        }

        private void SetSelection(int index, bool commit)
        {
            selection = index;
            if (index >= 0) missing = null;
            Invalidate();
            if (commit)
            {
                AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
                if (SelectionCommitted != null)
                    SelectionCommitted(this, EventArgs.Empty);
            }
        }

        private void OpenMenu()
        {
            if (!Enabled || menu.Visible)
                return;
            if (Opening != null)
                Opening(this, EventArgs.Empty);
            if (ports.Length == 0)
                return;

            FillMenu();
            menu.Font = Font;
            menu.MinimumSize = new Size(Math.Min(Width, (int)Math.Round(420 * Height / 34F)), 0);
            menu.Show(this, new Point(0, Height + 2));
            if (selection >= 0)
                menu.Items[selection].Select();
            Invalidate();
        }

        private void FillMenu()
        {
            while (menu.Items.Count != 0)
            {
                ToolStripItem item = menu.Items[0];
                menu.Items.RemoveAt(0);
                item.Dispose();
            }
            for (int index = 0; index < ports.Length; index++)
            {
                var item = new ToolStripMenuItem(ports[index].ToString()) { Checked = index == selection };
                int choice = index;
                item.Click += delegate { SetSelection(choice, true); };
                menu.Items.Add(item);
            }
            if (ports.Length == 0)
                menu.Close();
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Enter:
                case Keys.Space:
                case Keys.F4:
                case Keys.Alt | Keys.Down:
                    OpenMenu();
                    return true;
                case Keys.Up:
                case Keys.Down:
                    if (Enabled && ports.Length != 0)
                    {
                        int next = Math.Max(0, Math.Min(ports.Length - 1, selection + (keyData == Keys.Up ? -1 : 1)));
                        if (next != selection)
                            SetSelection(next, true);
                    }
                    return true;
            }
            return base.ProcessCmdKey(ref message, keyData);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
                Focus();
            base.OnMouseDown(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
                OpenMenu();
            base.OnMouseClick(e);
        }

        protected override void OnMouseEnter(EventArgs e) { hovering = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovering = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (!Enabled)
                menu.Close();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            float scale = e.Graphics.DpiX / 96F;
            int padding = (int)Math.Round(12 * scale);
            int arrowSize = (int)Math.Round(16 * scale);
            int arrowArea = (int)Math.Round(28 * scale);
            var bounds = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
            Color edge = Enabled && (Focused || menu.Visible || hovering) ? Ui.Accent : Ui.Line;
            e.Graphics.Clear(Parent == null ? Ui.Shell : Parent.BackColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Ui.Rounded(bounds, (int)Math.Round(7 * scale)))
            using (var fill = new SolidBrush(Enabled ? Ui.Field : Ui.Panel))
            using (var pen = new Pen(edge))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(pen, path);
            }
            var textArea = new Rectangle(padding, 0, Math.Max(1, Width - padding - arrowArea), Height);
            TextRenderer.DrawText(e.Graphics, SelectedPort == null ? (missing == null ? "" : missing + "（未连接）") : SelectedPort.ToString(),
                Font, textArea, Enabled ? Ui.Ink : Ui.Muted, Ui.TextFlags);
            Ui.DrawGlyph(e.Graphics, Glyph.Chevron, Ui.Muted,
                new RectangleF(Width - (arrowArea + arrowSize) / 2F, (Height - arrowSize) / 2F, arrowSize, arrowSize));
        }

        protected override AccessibleObject CreateAccessibilityInstance() { return new PortFieldAccessibleObject(this); }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                menu.Dispose();
            base.Dispose(disposing);
        }

        private sealed class PortFieldAccessibleObject : ControlAccessibleObject
        {
            private readonly PortField field;
            public PortFieldAccessibleObject(PortField field) : base(field) { this.field = field; }
            public override AccessibleRole Role { get { return AccessibleRole.PushButton; } }
            public override string DefaultAction { get { return "打开串口列表"; } }
            public override string Value { get { return field.SelectedPort == null ? "" : field.SelectedPort.ToString(); } }
            public override void DoDefaultAction() { field.OpenMenu(); }
        }
    }
}

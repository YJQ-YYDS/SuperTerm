using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class DialogField : Panel
    {
        private readonly TextBox input;

        public DialogField(TextBox input)
        {
            this.input = input;
            Height = 34;
            Margin = new Padding(3, 2, 3, 2);
            Anchor = AnchorStyles.Left | AnchorStyles.Right;
            TabStop = false;
            Cursor = Cursors.IBeam;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            input.BorderStyle = BorderStyle.None;
            input.ForeColor = Ui.Ink;
            input.BackColor = Ui.Field;
            input.Dock = DockStyle.None;
            Controls.Add(input);
            input.GotFocus += delegate { Invalidate(); };
            input.LostFocus += delegate { Invalidate(); };
            MouseDown += delegate { input.Focus(); };
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (input == null) return;
            int inset = Math.Max(9, Height / 4);
            int height = input.PreferredHeight;
            input.SetBounds(inset, (Height - height) / 2, Math.Max(1, Width - 2 * inset), height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Width < 2 || Height < 2) return;
            var rectangle = new Rectangle(0, 0, Width - 1, Height - 1);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Ui.Rounded(rectangle, Math.Max(6, Width / 100)))
            using (var surface = new SolidBrush(Ui.Field))
            using (var border = new Pen(input.Focused ? Ui.Accent : Ui.Line))
            {
                e.Graphics.FillPath(surface, path);
                e.Graphics.DrawPath(border, path);
            }
        }
    }
}

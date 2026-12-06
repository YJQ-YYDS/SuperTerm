using System;
using System.Drawing;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class TerminalRecordingRegion : Form
    {
        private readonly Bitmap preview;
        private Point origin;
        private bool dragging;
        public Rectangle Selection { get; private set; }

        public TerminalRecordingRegion(Bitmap preview, Rectangle bounds)
        {
            this.preview = preview;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            ShowInTaskbar = false;
            TopMost = true;
            Cursor = Cursors.Cross;
            Text = "框选录制区域";
            DoubleBuffered = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.DrawImage(preview, ClientRectangle);
            using (var shade = new SolidBrush(Color.FromArgb(128, Color.Black)))
            using (var outside = new Region(ClientRectangle))
            using (var outline = new Pen(Color.FromArgb(255, 94, 104), 2))
            {
                outside.Exclude(Selection);
                e.Graphics.FillRegion(shade, outside);
                if (!Selection.IsEmpty) e.Graphics.DrawRectangle(outline, Selection);
            }
            if (!dragging)
            {
                var label = new Rectangle(12, 12, Math.Min(415, ClientSize.Width - 24), 40);
                e.Graphics.FillRectangle(Brushes.Black, label);
                TextRenderer.DrawText(e.Graphics, "拖动选择录制区域 · Esc 取消", Ui.Font,
                    label, Color.White, Ui.TextFlags | TextFormatFlags.HorizontalCenter);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; return; }
            if (e.Button != MouseButtons.Left) return;
            origin = e.Location;
            Selection = Rectangle.Empty;
            dragging = Capture = true;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            Selection = Rectangle.Intersect(ClientRectangle, Rectangle.FromLTRB(Math.Min(origin.X, e.X),
                Math.Min(origin.Y, e.Y), Math.Max(origin.X, e.X), Math.Max(origin.Y, e.Y)));
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragging && e.Button == MouseButtons.Left)
            {
                OnMouseMove(e);
                dragging = Capture = false;
                if (Selection.Width >= 8 && Selection.Height >= 8)
                {
                    Selection = Rectangle.FromLTRB(Selection.Left * preview.Width / Width,
                        Selection.Top * preview.Height / Height, (int)Math.Ceiling(Selection.Right * (double)preview.Width / Width),
                        (int)Math.Ceiling(Selection.Bottom * (double)preview.Height / Height));
                    DialogResult = DialogResult.OK;
                }
                else { Selection = Rectangle.Empty; Invalidate(); }
            }
            base.OnMouseUp(e);
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            if (keyData != Keys.Escape) return base.ProcessCmdKey(ref message, keyData);
            DialogResult = DialogResult.Cancel;
            return true;
        }
    }
}

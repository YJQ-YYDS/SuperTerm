using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class BaudField : Panel
    {
        private static readonly string[] Rates = {
            "1200", "2400", "4800", "9600", "19200", "38400", "57600",
            "115200", "230400", "460800", "500000", "921600", "1000000", "1500000", "2000000"
        };

        private readonly TextBox editor;
        private readonly ThemeButton arrow;
        private readonly ContextMenuStrip presets;
        public event EventHandler Submitted;

        public BaudField()
        {
            Height = 34;
            AccessibleName = "波特率";
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Field;
            editor = new TextBox {
                BorderStyle = BorderStyle.None, TextAlign = HorizontalAlignment.Center, MaxLength = 7,
                BackColor = Ui.Field, ForeColor = Ui.Ink, HideSelection = true,
                ImeMode = ImeMode.Disable, AccessibleName = "波特率"
            };
            editor.GotFocus += delegate { Invalidate(); };
            editor.LostFocus += delegate { Invalidate(); };
            editor.TextChanged += delegate { Invalidate(); };
            editor.KeyDown += EditorKeyDown;

            arrow = Ui.Button("", ButtonKind.Quiet, Glyph.Chevron);
            arrow.TabStop = false;
            arrow.AccessibleName = "选择预设波特率";
            arrow.Click += delegate { ShowPresets(); };
            presets = Ui.FieldMenu(false);
            foreach (string rate in Rates)
            {
                var item = new ToolStripMenuItem(rate);
                item.Click += delegate
                {
                    Value = item.Text;
                    editor.Focus();
                    editor.SelectionStart = editor.TextLength;
                    editor.SelectionLength = 0;
                };
                presets.Items.Add(item);
            }
            presets.Closed += delegate { Invalidate(); };
            Controls.Add(editor);
            Controls.Add(arrow);
        }

        public string Value
        {
            get { return editor.Text; }
            set { editor.Text = value; }
        }

        public void SelectAll()
        {
            editor.Focus();
            editor.SelectAll();
        }

        private void EditorKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyData == Keys.F4 || e.KeyData == (Keys.Alt | Keys.Down))
                ShowPresets();
            else if (e.KeyData == Keys.Enter)
            {
                if (Submitted != null)
                    Submitted(this, EventArgs.Empty);
            }
            else
                return;
            e.SuppressKeyPress = true;
        }

        private void ShowPresets()
        {
            if (!Enabled || presets.Visible)
                return;
            presets.MinimumSize = new Size(Width, 0);
            presets.Font = Font;
            presets.Show(this, new Point(0, Height + 2));
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (editor == null)
                return;
            if (!Enabled)
            {
                presets.Close();
                editor.SelectionStart = editor.TextLength;
                editor.SelectionLength = 0;
            }
            editor.Visible = Enabled;
            BackColor = Enabled ? Ui.Field : Ui.Panel;
            Invalidate();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (editor == null || arrow == null)
                return;
            float scale = Height / 34F;
            int arrowWidth = (int)Math.Round(26 * scale);
            int outer = Math.Max(2, (int)Math.Round(4 * scale));
            arrow.SetBounds(Math.Max(outer, Width - arrowWidth - outer), outer, arrowWidth, Math.Max(1, Height - outer * 2));
            editor.SetBounds(outer, Math.Max(0, (Height - editor.PreferredHeight) / 2),
                Math.Max(1, arrow.Left - outer * 2), editor.PreferredHeight);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? Ui.Shell : Parent.BackColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int radius = (int)Math.Round(7 * e.Graphics.DpiX / 96F);
            var bounds = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
            Color edge = ContainsFocus || presets.Visible ? Ui.Accent : Ui.Line;
            using (var path = Ui.Rounded(bounds, radius))
            using (var fill = new SolidBrush(BackColor))
            using (var pen = new Pen(edge))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(pen, path);
            }
            if (!Enabled)
                TextRenderer.DrawText(e.Graphics, Value, editor.Font,
                    new Rectangle(editor.Left, 0, editor.Width, Height), Ui.Muted, Ui.TextFlags | TextFormatFlags.HorizontalCenter);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                presets.Dispose();
            base.Dispose(disposing);
        }

    }
}

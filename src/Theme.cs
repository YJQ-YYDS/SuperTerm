using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SuperTerm
{
    internal enum Glyph
    {
        None, Terminal, Connect, Disconnect, Settings, Minus, Plus, Clear, Copy, Minimize, Maximize, Restore,
        Close, Chevron, ChevronUp, TriangleLeft, TriangleRight, FileTransfer, Save, NewWindow, History, Folder, Import, Export, Refresh, Gear,
        FolderOpen, SerialPort, Lock, Network, SecureTransfer, File, Shield, Record, StopRecording, TextExport, Desktop, Info, Search
    }
    internal enum ButtonKind { Primary, Secondary, Quiet, Caption, Close }

    internal static partial class Ui
    {
        public static readonly Color Surface = ColorTranslator.FromHtml("#11151A");
        public static readonly Color TerminalInk = ColorTranslator.FromHtml("#E5EBF3");
        public static readonly Color BrandFill = ColorTranslator.FromHtml("#83E6C3");
        public static readonly Color BrandInk = ColorTranslator.FromHtml("#132921");
        public static readonly Font Font = new Font("Microsoft YaHei UI", 9F);

        public const TextFormatFlags TextFlags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

        public static Label Label(string text, Color color)
        {
            return new Label { Text = text, ForeColor = color, AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
        }

        public static ThemeButton Button(string text, ButtonKind kind, Glyph glyph = Glyph.None)
        {
            return new ThemeButton { Text = text, Kind = kind, IconGlyph = glyph, AccessibleName = text };
        }

        public static ThemeCombo Choice(params object[] items)
        {
            var box = new ThemeCombo { DropDownStyle = ComboBoxStyle.DropDownList, MaxDropDownItems = 12 };
            box.Items.AddRange(items);
            return box;
        }

        public static ContextMenuStrip FieldMenu(bool showCheckMargin)
        {
            return new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = showCheckMargin,
                BackColor = Field, ForeColor = Ink, Renderer = new ToolStripProfessionalRenderer(new FieldMenuColors()) };
        }

        private sealed class FieldMenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Field; } }
            public override Color MenuBorder { get { return Line; } }
            public override Color MenuItemBorder { get { return Hover; } }
            public override Color MenuItemSelected { get { return Hover; } }
            public override Color MenuItemSelectedGradientBegin { get { return Hover; } }
            public override Color MenuItemSelectedGradientEnd { get { return Hover; } }
            public override Color ImageMarginGradientBegin { get { return Panel; } }
            public override Color ImageMarginGradientMiddle { get { return Panel; } }
            public override Color ImageMarginGradientEnd { get { return Panel; } }
            public override Color CheckBackground { get { return SelectedFill; } }
            public override Color CheckSelectedBackground { get { return SelectedHover; } }
            public override Color SeparatorDark { get { return Line; } }
            public override Color SeparatorLight { get { return Field; } }
        }

        public static GraphicsPath Rounded(Rectangle bounds, int radius)
        {
            int d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
            var path = new GraphicsPath();
            if (d <= 1)
            {
                path.AddRectangle(bounds);
                return path;
            }
            path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void DrawGlyph(Graphics graphics, Glyph glyph, Color color, RectangleF area)
        {
            if (glyph == Glyph.None)
                return;
            GraphicsState state = graphics.Save();
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TranslateTransform(area.Left, area.Top);
            graphics.ScaleTransform(area.Width / 16, area.Height / 16);
            using (var pen = new Pen(color, 1.35F) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                switch (glyph)
                {
                    case Glyph.Desktop:
                        graphics.DrawRectangle(pen, 2, 2.5F, 12, 8.5F);
                        graphics.DrawLine(pen, 8, 11, 8, 13.5F);
                        graphics.DrawLine(pen, 4.5F, 13.5F, 11.5F, 13.5F);
                        break;
                    case Glyph.Terminal:
                        graphics.DrawLines(pen, new[] { new PointF(2.5F, 4.5F), new PointF(6.5F, 8F), new PointF(2.5F, 11.5F) });
                        graphics.DrawLine(pen, 8.5F, 11.5F, 13.5F, 11.5F);
                        break;
                    case Glyph.Connect:
                        graphics.DrawPolygon(pen, new[] { new PointF(5F, 3F), new PointF(12F, 8F), new PointF(5F, 13F) });
                        break;
                    case Glyph.Disconnect: graphics.DrawRectangle(pen, 4, 4, 8, 8); break;
                    case Glyph.Settings:
                        graphics.DrawLine(pen, 2, 5, 14, 5);
                        graphics.DrawLine(pen, 2, 11, 14, 11);
                        graphics.DrawLine(pen, 5, 3, 5, 7);
                        graphics.DrawLine(pen, 11, 9, 11, 13);
                        break;
                    case Glyph.Gear:
                        graphics.DrawEllipse(pen, 3, 3, 10, 10);
                        graphics.DrawEllipse(pen, 6.2F, 6.2F, 3.6F, 3.6F);
                        for (int index = 0; index < 8; index++)
                        {
                            double angle = Math.PI * index / 4;
                            float x = (float)Math.Cos(angle), y = (float)Math.Sin(angle);
                            graphics.DrawLine(pen, 8 + x * 5, 8 + y * 5, 8 + x * 6.7F, 8 + y * 6.7F);
                        }
                        break;
                    case Glyph.Minus:
                    case Glyph.Plus:
                        graphics.DrawLine(pen, 4, 8, 12, 8);
                        if (glyph == Glyph.Plus)
                            graphics.DrawLine(pen, 8, 4, 8, 12);
                        break;
                    case Glyph.Clear:
                        graphics.DrawLine(pen, 3, 4.5F, 13, 4.5F);
                        graphics.DrawLine(pen, 6.5F, 2.5F, 9.5F, 2.5F);
                        graphics.DrawLines(pen, new[] { new PointF(4.5F, 7F), new PointF(5.5F, 13F), new PointF(10.5F, 13F), new PointF(11.5F, 7F) });
                        break;
                    case Glyph.Copy:
                        graphics.DrawRectangle(pen, 6, 5, 7, 8);
                        graphics.DrawLines(pen, new[] { new PointF(10, 2.5F), new PointF(3, 2.5F), new PointF(3, 10) });
                        break;
                    case Glyph.Search:
                        graphics.DrawEllipse(pen, 3, 3, 7, 7);
                        graphics.DrawLine(pen, 9, 9, 13, 13);
                        break;
                    case Glyph.Minimize: graphics.DrawLine(pen, 3, 8, 13, 8); break;
                    case Glyph.Maximize: graphics.DrawRectangle(pen, 3.5F, 3.5F, 9, 9); break;
                    case Glyph.Restore:
                        graphics.DrawRectangle(pen, 3, 6, 7, 7);
                        graphics.DrawLines(pen, new[] { new PointF(6, 4), new PointF(6, 3), new PointF(13, 3), new PointF(13, 10), new PointF(12, 10) });
                        break;
                    case Glyph.Close:
                        graphics.DrawLine(pen, 4, 4, 12, 12);
                        graphics.DrawLine(pen, 12, 4, 4, 12);
                        break;
                    case Glyph.Chevron:
                        graphics.DrawLines(pen, new[] { new PointF(4, 6.5F), new PointF(8, 10.5F), new PointF(12, 6.5F) });
                        break;
                    case Glyph.ChevronUp:
                        graphics.DrawLines(pen, new[] { new PointF(4, 9.5F), new PointF(8, 5.5F), new PointF(12, 9.5F) });
                        break;
                    case Glyph.TriangleLeft:
                    case Glyph.TriangleRight:
                        float tip = glyph == Glyph.TriangleLeft ? 4.5F : 11.5F;
                        float edge = 16 - tip;
                        using (var fill = new SolidBrush(color))
                            graphics.FillPolygon(fill, new[] { new PointF(tip, 8), new PointF(edge, 3.5F), new PointF(edge, 12.5F) });
                        break;
                    case Glyph.FileTransfer:
                        graphics.DrawLines(pen, new[] { new PointF(2, 12.5F), new PointF(2, 4), new PointF(6, 4),
                            new PointF(7.5F, 5.5F), new PointF(14, 5.5F), new PointF(14, 12.5F), new PointF(2, 12.5F) });
                        graphics.DrawLines(pen, new[] { new PointF(6, 9), new PointF(10, 9), new PointF(8.5F, 7.5F) });
                        break;
                    case Glyph.Save:
                        graphics.DrawPolygon(pen, new[] { new PointF(4, 2.5F), new PointF(12, 2.5F), new PointF(12, 13.5F),
                            new PointF(8, 10.5F), new PointF(4, 13.5F) });
                        break;
                    case Glyph.NewWindow:
                        graphics.DrawRectangle(pen, 2.5F, 3, 11, 10);
                        graphics.DrawLine(pen, 2.5F, 6, 13.5F, 6);
                        graphics.DrawLine(pen, 6, 9.5F, 10, 9.5F);
                        graphics.DrawLine(pen, 8, 7.5F, 8, 11.5F);
                        break;
                    case Glyph.Shield:
                        graphics.DrawPolygon(pen, new[] { new PointF(3, 4), new PointF(8, 2), new PointF(13, 4),
                            new PointF(13, 8), new PointF(11.5F, 11.5F), new PointF(8, 14), new PointF(4.5F, 11.5F), new PointF(3, 8) });
                        graphics.DrawLines(pen, new[] { new PointF(5.7F, 8), new PointF(7.4F, 9.7F), new PointF(10.4F, 6.6F) });
                        break;
                    case Glyph.History:
                        graphics.DrawEllipse(pen, 2.5F, 2.5F, 11, 11);
                        graphics.DrawLines(pen, new[] { new PointF(8, 4.5F), new PointF(8, 8), new PointF(10.5F, 9.5F) });
                        break;
                    case Glyph.Refresh:
                        graphics.DrawArc(pen, 2.6F, 2.6F, 10.8F, 10.8F, -43, 302);
                        graphics.DrawLines(pen, new[] { new PointF(12.4F, 2.3F), new PointF(12.4F, 4.8F), new PointF(9.8F, 4.8F) });
                        break;
                    case Glyph.Folder:
                        graphics.DrawLines(pen, new[] { new PointF(2, 12.5F), new PointF(2, 4), new PointF(6, 4),
                            new PointF(7.5F, 5.5F), new PointF(14, 5.5F), new PointF(14, 12.5F), new PointF(2, 12.5F) });
                        break;
                    case Glyph.FolderOpen:
                        graphics.DrawLines(pen, new[] { new PointF(2F, 12.5F), new PointF(2F, 4F), new PointF(6F, 4F),
                            new PointF(7.5F, 5.5F), new PointF(13F, 5.5F), new PointF(13F, 7.5F) });
                        graphics.DrawPolygon(pen, new[] { new PointF(2F, 12.5F), new PointF(4.5F, 7.5F),
                            new PointF(14.5F, 7.5F), new PointF(12.5F, 12.5F) });
                        break;
                    case Glyph.SerialPort:
                        graphics.DrawPolygon(pen, new[] { new PointF(2F, 4.5F), new PointF(14F, 4.5F),
                            new PointF(12F, 11.5F), new PointF(4F, 11.5F) });
                        using (var pin = new SolidBrush(color))
                            for (int x = 5; x <= 11; x += 3) graphics.FillEllipse(pin, x - .7F, 7.3F, 1.4F, 1.4F);
                        break;
                    case Glyph.Lock:
                        graphics.DrawArc(pen, 5F, 2F, 6F, 8F, 180, 180);
                        graphics.DrawLine(pen, 5F, 6F, 5F, 7.5F);
                        graphics.DrawLine(pen, 11F, 6F, 11F, 7.5F);
                        graphics.DrawRectangle(pen, 3.5F, 7.5F, 9F, 6F);
                        graphics.DrawLine(pen, 8F, 10F, 8F, 11F);
                        break;
                    case Glyph.Network:
                        graphics.DrawRectangle(pen, 2F, 3F, 12F, 8F);
                        graphics.DrawLine(pen, 5F, 13.5F, 11F, 13.5F);
                        graphics.DrawLine(pen, 8F, 11F, 8F, 13.5F);
                        break;
                    case Glyph.Info:
                        graphics.DrawEllipse(pen, 2F, 2F, 12F, 12F);
                        graphics.DrawLine(pen, 8F, 7.5F, 8F, 11F);
                        using (var dot = new SolidBrush(color)) graphics.FillEllipse(dot, 7.2F, 4.6F, 1.6F, 1.6F);
                        break;
                    case Glyph.SecureTransfer:
                        graphics.DrawLines(pen, new[] { new PointF(2F, 5F), new PointF(14F, 5F), new PointF(11F, 2F) });
                        graphics.DrawLines(pen, new[] { new PointF(14F, 11F), new PointF(2F, 11F), new PointF(5F, 14F) });
                        break;
                    case Glyph.File:
                        graphics.DrawPolygon(pen, new[] { new PointF(4F, 2F), new PointF(9F, 2F), new PointF(12.5F, 5.5F),
                            new PointF(12.5F, 14F), new PointF(4F, 14F) });
                        graphics.DrawLines(pen, new[] { new PointF(9F, 2F), new PointF(9F, 5.5F), new PointF(12.5F, 5.5F) });
                        break;
                    case Glyph.Record:
                        using (var record = new SolidBrush(ColorTranslator.FromHtml("#D22D48")))
                            graphics.FillEllipse(record, 3F, 3F, 10F, 10F);
                        break;
                    case Glyph.StopRecording:
                        using (var stop = new SolidBrush(ColorTranslator.FromHtml("#D22D48")))
                            graphics.FillRectangle(stop, 3F, 3F, 10F, 10F);
                        break;
                    case Glyph.TextExport:
                        graphics.DrawLines(pen, new[] { new PointF(9F, 13.5F), new PointF(3F, 13.5F), new PointF(3F, 2F),
                            new PointF(8F, 2F), new PointF(11F, 5F), new PointF(11F, 7F) });
                        graphics.DrawLine(pen, 5F, 6F, 8F, 6F);
                        graphics.DrawLine(pen, 5F, 9F, 7F, 9F);
                        graphics.DrawLines(pen, new[] { new PointF(10F, 9F), new PointF(13.5F, 12F), new PointF(10F, 15F) });
                        graphics.DrawLine(pen, 8F, 12F, 13.5F, 12F);
                        break;
                    case Glyph.Import:
                    case Glyph.Export:
                        float start = glyph == Glyph.Import ? 4F : 10F;
                        float end = glyph == Glyph.Import ? 10F : 4F;
                        float wing = (start + end) / 2;
                        graphics.DrawLines(pen, new[] { new PointF(2.5F, 10), new PointF(2.5F, 13), new PointF(13.5F, 13), new PointF(13.5F, 10) });
                        graphics.DrawLine(pen, 8, start, 8, end);
                        graphics.DrawLines(pen, new[] { new PointF(5, wing), new PointF(8, end), new PointF(11, wing) });
                        break;
                }
            }
            graphics.Restore(state);
        }
    }

    internal sealed class ThemeButton : Button
    {
        private bool hover, pressed, active;
        private Glyph glyph;
        public ButtonKind Kind { get; set; }
        public bool Active { get { return active; } set { active = value; Invalidate(); } }
        public Glyph IconGlyph { get { return glyph; } set { glyph = value; Invalidate(); } }

        public ThemeButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            UseMnemonic = false;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
        }

        internal Size ContentSize(Graphics graphics)
        {
            float scale = graphics.DpiX / 96F;
            int textWidth = Text.Length == 0 ? 0 : TextRenderer.MeasureText(graphics, Text, Font,
                Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
            int textHeight = Text.Length == 0 ? 0 : (int)Math.Ceiling(Font.GetHeight(graphics));
            int icon = glyph == Glyph.None ? 0 : (int)Math.Round(16 * scale);
            int gap = icon != 0 && Text.Length != 0 ? (int)Math.Round(6 * scale) : 0;
            int inset = TextAlign == ContentAlignment.MiddleLeft ? 24 : 12;
            return new Size(textWidth + icon + gap + (int)Math.Ceiling(inset * scale),
                Math.Max(textHeight, icon) + (int)Math.Ceiling(8 * scale));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            float scale = e.Graphics.DpiX / 96F;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Ui.PaintControlBackdrop(this, e.Graphics);
            var bounds = new Rectangle(1, 1, Math.Max(1, Width - 3), Math.Max(1, Height - 3));
            bool primary = Kind == ButtonKind.Primary;
            bool outlined = Kind == ButtonKind.Secondary;
            Color baseFill = primary ? Ui.PrimaryFill : active ? Ui.SelectedFill : outlined ? Ui.Field : Color.Transparent;
            Color face = primary ? Color.White : active ? Ui.Pressed : Ui.Ink;
            Color fill = baseFill;
            if (!Enabled)
            {
                fill = primary || outlined ? Ui.Panel : Color.Transparent;
                face = Ui.Muted;
            }
            else if (pressed || hover)
            {
                fill = primary ? (pressed ? Ui.PrimaryFill : Ui.PrimaryHover) :
                    Kind == ButtonKind.Close ? ColorTranslator.FromHtml(pressed ? "#8C303B" : "#A9414E") :
                    active ? Ui.SelectedHover : pressed ? Ui.Line : Ui.Hover;
                if (Kind == ButtonKind.Close)
                    face = Color.White;
            }
            bool keyboardFocus = Enabled && Focused && ShowFocusCues;
            using (var path = Ui.Rounded(bounds, (int)(7 * scale)))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(keyboardFocus ? Ui.Accent : Ui.Line, keyboardFocus ? Math.Max(1.5F, scale) : 1F))
            {
                if (fill.A != 0)
                    e.Graphics.FillPath(brush, path);
                if (outlined || keyboardFocus)
                    e.Graphics.DrawPath(pen, path);
            }
            bool hasIcon = glyph != Glyph.None;
            int iconSize = (int)Math.Round(16 * scale);
            int gap = hasIcon && Text.Length != 0 ? (int)Math.Round(6 * scale) : 0;
            TextFormatFlags buttonText = Ui.TextFlags & ~TextFormatFlags.EndEllipsis;
            int textWidth = Text.Length == 0 ? 0 :
                TextRenderer.MeasureText(e.Graphics, Text, Font, new Size(32768, 32768), buttonText).Width;
            if (TextAlign == ContentAlignment.MiddleLeft)
            {
                int iconSpace = hasIcon ? iconSize + gap : 0;
                bool iconBeforeText = TextImageRelation == TextImageRelation.ImageBeforeText;
                int standardInset = (int)Math.Round(12 * scale);
                int inset = iconBeforeText ? standardInset : Math.Max(3, Math.Min(standardInset, (Width - textWidth - iconSpace) / 2));
                int textLeft = inset + (iconBeforeText ? iconSpace : 0);
                int available = Math.Max(1, Width - inset * 2 - iconSpace);
                TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(textLeft, 0, available, Height), face, Ui.TextFlags);
                if (hasIcon)
                {
                    int iconLeft = iconBeforeText ? inset : Width - inset - iconSize;
                    Ui.DrawGlyph(e.Graphics, glyph, face, new RectangleF(iconLeft, (Height - iconSize) / 2F, iconSize, iconSize));
                }
                return;
            }
            if (hasIcon && Text.Length != 0 && Width < textWidth + iconSize + gap + 6)
                hasIcon = false;
            if (!hasIcon) gap = 0;
            int left = Math.Max(3, (Width - textWidth - gap - (hasIcon ? iconSize : 0)) / 2);
            if (hasIcon)
            {
                Ui.DrawGlyph(e.Graphics, glyph, face, new RectangleF(left, (Height - iconSize) / 2F, iconSize, iconSize));
                left += iconSize + gap;
            }
            if (Text.Length != 0)
                TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(left, 0, Math.Max(1, Width - left - 2), Height), face, Ui.TextFlags);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = e.Button == MouseButtons.Left; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e) { pressed = false; Invalidate(); base.OnMouseCaptureChanged(e); }
    }

    internal sealed class ThemeCheck : CheckBox
    {
        public ThemeCheck()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            MinimumSize = new Size(56, 28);
            Padding = new Padding(0, 0, 4, 0);
            Cursor = Cursors.Hand;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            float scale = e.Graphics.DpiX / 96F;
            int side = (int)Math.Round(16 * scale);
            int offset = (Height - side) / 2;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.Clear(Parent.BackColor);
            var color = Enabled && Checked ? Ui.Accent : Ui.Line;
            using (var path = Ui.Rounded(new Rectangle(1, offset, side, side), (int)(4 * scale)))
            using (var background = new SolidBrush(Checked && Enabled ? Ui.PrimaryFill : Ui.Field))
            using (var edge = new Pen(Focused && ShowFocusCues ? Ui.Accent : color))
            {
                e.Graphics.FillPath(background, path);
                e.Graphics.DrawPath(edge, path);
            }
            if (Checked)
            {
                using (var mark = new Pen(Enabled ? Color.White : Ui.Muted, 1.5F * scale) { LineJoin = LineJoin.Round })
                    e.Graphics.DrawLines(mark, new[] { new PointF(4 * scale, offset + 8 * scale),
                        new PointF(7 * scale, offset + 11 * scale), new PointF(13 * scale, offset + 5 * scale) });
            }
            int left = side + (int)(9 * scale);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(left, 0, Math.Max(1, Width - left), Height),
                Enabled ? Ui.Ink : Ui.Muted, Ui.TextFlags);
        }
    }

    internal sealed class ThemeCombo : ComboBox
    {
        public ThemeCombo()
        {
            // The field is painted below. WinForms' flat adapter must not draw its own frame.
            FlatStyle = FlatStyle.Standard;
            IntegralHeight = false;
            DrawMode = DrawMode.OwnerDrawFixed;
            BackColor = Ui.Field;
            ForeColor = Ui.Ink;
            ItemHeight = 28;
            DpiChangedAfterParent += delegate { if (IsHandleCreated) TightenHeight(); };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            TightenHeight();
            SetWindowTheme(Handle, String.Empty, String.Empty);
            LayoutEditor();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (IsHandleCreated)
                TightenHeight();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                // The rounded outline is painted across the entire field.
                const int border = 0x00800000, dialogFrame = 0x00400000;
                const int dialogModalFrame = 0x00000001, windowEdge = 0x00000100;
                const int clientEdge = 0x00000200, staticEdge = 0x00020000;
                parameters.Style &= ~(border | dialogFrame);
                parameters.ExStyle &= ~(dialogModalFrame | windowEdge | clientEdge | staticEdge);
                if (DropDownStyle == ComboBoxStyle.DropDown)
                    parameters.Style |= 0x02000000; // WS_CLIPCHILDREN keeps the native text editor out of the paint pass.
                return parameters;
            }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            LayoutEditor();
            Invalidate();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            // Wait for the parent layout and the initial native frame to finish.
            if (IsHandleCreated && Visible && !Disposing && !IsDisposed)
                BeginInvoke(new MethodInvoker(delegate
                {
                    ClearEditSelection();
                    RedrawField();
                }));
        }

        protected override void OnDropDown(EventArgs e)
        {
            FitDropDown();
            base.OnDropDown(e);
            Invalidate();
        }

        protected override void OnDropDownClosed(EventArgs e)
        {
            base.OnDropDownClosed(e);
            Invalidate();
            if (DropDownStyle == ComboBoxStyle.DropDown && IsHandleCreated && !IsDisposed)
                BeginInvoke(new MethodInvoker(ClearEditSelection));
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            if (DropDownStyle == ComboBoxStyle.DropDown && MouseButtons == MouseButtons.None)
                BeginInvoke(new MethodInvoker(ClearEditSelection));
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            ClearEditSelection();
            Invalidate();
        }

        protected override void OnSelectedIndexChanged(EventArgs e)
        {
            base.OnSelectedIndexChanged(e);
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (!Enabled)
                ClearEditSelection();
            Invalidate();
        }

        private void ClearEditSelection()
        {
            if (DropDownStyle == ComboBoxStyle.DropDown && IsHandleCreated && !IsDisposed && !DroppedDown)
                Select(Text.Length, 0);
        }

        private void TightenHeight()
        {
            using (Graphics graphics = CreateGraphics())
            {
                ItemHeight = (int)Math.Round(28 * graphics.DpiY / 96F);
                SendMessage(Handle, 0x0153, new IntPtr(-1), new IntPtr(ItemHeight));
                Height = PreferredHeight;
                FitDropDown();
                LayoutEditor();
            }
        }

        private void FitDropDown()
        {
            int rows = Math.Max(1, Math.Min(Items.Count, MaxDropDownItems));
            DropDownHeight = ItemHeight * rows + 2 * SystemInformation.BorderSize.Height;
        }

        private void LayoutEditor()
        {
            if (DropDownStyle != ComboBoxStyle.DropDown || !IsHandleCreated || Width < 36) return;
            var info = new ComboWindowInfo { Size = Marshal.SizeOf(typeof(ComboWindowInfo)) };
            if (!GetComboBoxInfo(Handle, ref info) || info.Editor == IntPtr.Zero) return;
            const int windowStyle = -16, center = 0x0001, noHideSelection = 0x0100;
            int style = GetWindowLong(info.Editor, windowStyle);
            int editorStyle = (style | center) & ~noHideSelection;
            if (editorStyle != style) SetWindowLong(info.Editor, windowStyle, editorStyle);
            var bounds = EditorBounds();
            if (bounds.Height > 0)
                SetWindowPos(info.Editor, IntPtr.Zero, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x0014);
        }

        private Rectangle EditorBounds()
        {
            int inset = Math.Max(4, Height / 5);
            int arrowWidth = (int)Math.Round(26 * Height / 34F);
            int editorHeight = Math.Min(Height - 2, Font.Height + 2);
            return new Rectangle(inset, (Height - editorHeight) / 2, Math.Max(1, Width - 2 * inset - arrowWidth), editorHeight);
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if ((e.State & DrawItemState.ComboBoxEdit) != 0)
                return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (var background = new SolidBrush(selected ? Ui.Hover : Ui.Field))
                e.Graphics.FillRectangle(background, e.Bounds);
            if (e.Index >= 0 && e.Index < Items.Count)
            {
                Rectangle content = Rectangle.Inflate(e.Bounds, -8, 0);
                TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, content,
                    selected ? Ui.Accent : Ui.Ink, Ui.TextFlags);
            }
        }

        protected override void WndProc(ref Message m)
        {
            const int paint = 0x000f, nonClientLayout = 0x0083, nonClientPaint = 0x0085;
            const int print = 0x0317, printClient = 0x0318, reflected = 0x2000;
            const int eraseBackground = 0x0014;
            const int setFocus = 0x0007, killFocus = 0x0008, enable = 0x000a, showWindow = 0x0018;
            const int windowPositionChanged = 0x0047;
            const int mouseLeave = 0x02a3, showDropDown = 0x014f;
            const int editColor = 0x0133, listColor = 0x0134, staticColor = 0x0138;
            int message = m.Msg >= reflected ? m.Msg - reflected : m.Msg;
            if (message == editColor || message == listColor ||
                (message == staticColor && DropDownStyle == ComboBoxStyle.DropDown))
            {
                SetBkColor(m.WParam, ColorTranslator.ToWin32(Ui.Field));
                SetTextColor(m.WParam, ColorTranslator.ToWin32(Enabled ? Ui.Ink : Ui.Muted));
                m.Result = ListBackground.For(Ui.Field);
                return;
            }
            if ((m.Msg == print || m.Msg == printClient) && m.WParam != IntPtr.Zero)
            {
                using (Graphics graphics = Graphics.FromHdc(m.WParam))
                    DrawChrome(graphics, true);
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == nonClientLayout || m.Msg == nonClientPaint)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == eraseBackground)
            {
                m.Result = new IntPtr(1);
                return;
            }
            if (m.Msg == paint && IsHandleCreated)
            {
                PaintField(m.HWnd);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
            // The native combo can draw directly while handling these messages. Repaint
            // the whole field before yielding so the corners are covered as well.
            switch (m.Msg)
            {
                case setFocus:
                case killFocus:
                case enable:
                case showWindow:
                case mouseLeave:
                case showDropDown:
                    RedrawField();
                    break;
                case windowPositionChanged:
                    // Geometry changes already reach OnSizeChanged. Coalesce paint during window drags.
                    Invalidate();
                    break;
            }
        }

        private void RedrawField()
        {
            if (!IsHandleCreated || !Visible || Disposing || IsDisposed) return;
            const uint invalidate = 0x0001, noErase = 0x0020, noChildren = 0x0040, updateNow = 0x0100;
            RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, invalidate | noErase | noChildren | updateNow);
        }

        private void PaintField(IntPtr window)
        {
            PaintState state;
            IntPtr context = BeginPaint(window, out state);
            try
            {
                if (context == IntPtr.Zero || Width < 2 || Height < 2)
                    return;
                using (Graphics graphics = Graphics.FromHdc(context))
                using (BufferedGraphics buffer = BufferedGraphicsManager.Current.Allocate(graphics, ClientRectangle))
                {
                    DrawChrome(buffer.Graphics, DropDownStyle == ComboBoxStyle.DropDownList);
                    buffer.Render(graphics);
                }
            }
            finally
            {
                EndPaint(window, ref state);
            }
        }

        private void DrawChrome(Graphics graphics, bool drawText)
        {
            float scale = graphics.DpiX / 96F;
            int arrowWidth = (int)Math.Round(26 * scale);
            var bounds = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
            // Paint the entire backing buffer before blending the rounded outline.
            graphics.SmoothingMode = SmoothingMode.None;
            Ui.PaintControlBackdrop(this, graphics);

            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Ui.Rounded(bounds, (int)Math.Round(7 * scale)))
            using (var fill = new SolidBrush(Enabled ? Ui.Field : Ui.Panel))
            using (var pen = new Pen(ContainsFocus || DroppedDown ? Ui.Pressed : Ui.Line))
            {
                graphics.FillPath(fill, path);
                if (drawText)
                    DrawField(graphics, bounds, Text);
                graphics.DrawPath(pen, path);
            }
            int size = (int)Math.Round(16 * scale);
            Ui.DrawGlyph(graphics, Glyph.Chevron, Ui.Muted,
                new RectangleF(Width - (arrowWidth + size) / 2F, (Height - size) / 2F, size, size));
        }

        private void DrawField(Graphics graphics, Rectangle bounds, string text)
        {
            if (DropDownStyle == ComboBoxStyle.DropDown)
            {
                TextRenderer.DrawText(graphics, text, Font, EditorBounds(),
                    Enabled ? Ui.Ink : Ui.Muted, Ui.TextFlags | TextFormatFlags.HorizontalCenter);
                return;
            }
            int scale = (int)Math.Round(8 * graphics.DpiX / 96F);
            bounds.X += scale + 3;
            bounds.Width = Math.Max(1, bounds.Width - scale * 4);
            TextRenderer.DrawText(graphics, text, Font, bounds, Enabled ? Ui.Ink : Ui.Muted, Ui.TextFlags);
        }

        private static class ListBackground
        {
            private static readonly Dictionary<int, IntPtr> Brushes = new Dictionary<int, IntPtr>();

            internal static IntPtr For(Color color)
            {
                int key = ColorTranslator.ToWin32(color);
                IntPtr brush;
                if (!Brushes.TryGetValue(key, out brush))
                {
                    brush = CreateSolidBrush(key);
                    Brushes.Add(key, brush);
                }
                return brush;
            }
        }

        [StructLayout(LayoutKind.Sequential, Size = 32)]
        private struct PaintReserved { }

        [StructLayout(LayoutKind.Sequential)]
        private struct PaintState
        {
            public IntPtr Context;
            public int Erase;
            public int Left, Top, Right, Bottom;
            public int Restore, Incremental;
            public PaintReserved Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ComboWindowInfo
        {
            public int Size;
            public int ItemLeft, ItemTop, ItemRight, ItemBottom;
            public int ButtonLeft, ButtonTop, ButtonRight, ButtonBottom;
            public int ButtonState;
            public IntPtr Combo, Editor, List;
        }

        [DllImport("user32.dll")]
        private static extern bool GetComboBoxInfo(IntPtr window, ref ComboWindowInfo info);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr window, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        private static extern int SetWindowLong(IntPtr window, int index, int value);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr BeginPaint(IntPtr window, out PaintState state);

        [DllImport("user32.dll")]
        private static extern bool EndPaint(IntPtr window, ref PaintState state);

        [DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr window, IntPtr rectangle, IntPtr region, uint flags);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr window, string appName, string idList);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateSolidBrush(int color);

        [DllImport("gdi32.dll")]
        private static extern int SetBkColor(IntPtr context, int color);

        [DllImport("gdi32.dll")]
        private static extern int SetTextColor(IntPtr context, int color);
    }

    internal class ThemeFrame : Panel
    {
        public Color Outline { get; set; }
        public bool HighlightFocus { get; set; }
        public bool RoundedOutline { get; set; }
        public ThemeFrame()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Field;
            Padding = new Padding(1);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width > 1 && Height > 1)
            {
                var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
                using (var pen = new Pen(HighlightFocus && ContainsFocus ? Ui.Accent : Outline.IsEmpty ? Ui.Line : Outline))
                {
                    if (RoundedOutline)
                    {
                        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                        Ui.PaintControlBackdrop(this, e.Graphics);
                        using (var path = Ui.Rounded(bounds, (int)Math.Round(7 * e.Graphics.DpiX / 96F)))
                        using (var fill = new SolidBrush(BackColor))
                        {
                            e.Graphics.FillPath(fill, path);
                            e.Graphics.DrawPath(pen, path);
                        }
                    }
                    else e.Graphics.DrawRectangle(pen, bounds);
                }
            }
            base.OnPaint(e);
        }
    }
}

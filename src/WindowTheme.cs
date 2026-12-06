using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SuperTerm
{
    internal enum WindowTheme { System, Light, Dark, MistBlue, JadeGlass, Monochrome, FrostedMonochrome, TransparentMonochrome }

    internal static partial class Ui
    {
        internal sealed class WindowColors
        {
            public readonly Color Shell, Panel, Field, Ink, Muted, Line, Hover, Accent, Pressed, Red, Green;
            public readonly Color Selected, SelectedHover, Primary, PrimaryHover, GlassTint;

            public WindowColors(string shell, string panel, string field, string ink, string muted, string line,
                string hover, string accent, string pressed, string red, string green, string selected,
                string selectedHover, string primary, string primaryHover, string glassTint = null)
            {
                Shell = ColorTranslator.FromHtml(shell); Panel = ColorTranslator.FromHtml(panel);
                Field = ColorTranslator.FromHtml(field); Ink = ColorTranslator.FromHtml(ink);
                Muted = ColorTranslator.FromHtml(muted); Line = ColorTranslator.FromHtml(line);
                Hover = ColorTranslator.FromHtml(hover); Accent = ColorTranslator.FromHtml(accent);
                Pressed = ColorTranslator.FromHtml(pressed); Red = ColorTranslator.FromHtml(red);
                Green = ColorTranslator.FromHtml(green); Selected = ColorTranslator.FromHtml(selected);
                SelectedHover = ColorTranslator.FromHtml(selectedHover); Primary = ColorTranslator.FromHtml(primary);
                PrimaryHover = ColorTranslator.FromHtml(primaryHover);
                GlassTint = glassTint == null ? Color.Empty : ColorTranslator.FromHtml(glassTint);
            }

            public Color[] Values()
            {
                return new[] { Shell, Panel, Field, Ink, Muted, Line, Hover, Accent, Pressed, Red, Green,
                    Selected, SelectedHover, Primary, PrimaryHover };
            }
        }

        internal static readonly WindowColors LightWindow = new WindowColors("#FAFBFD", "#F0F3F7", "#FFFFFF",
            "#172535", "#526378", "#D2DBE6", "#E6EDF5", "#2765AA", "#1E518A", "#A62943", "#206B4D",
            "#E0ECFA", "#D1E3F7", "#2765AA", "#245A97");
        internal static readonly WindowColors DarkWindowColors = new WindowColors("#202226", "#282B31", "#24272C",
            "#E7EBF1", "#A8B3C0", "#404650", "#343B46", "#78B9F8", "#9BCAFA", "#F399A9", "#79D9AE",
            "#2D4561", "#345373", "#245D9B", "#2A6BAE");
        private static readonly WindowColors MistBlue = new WindowColors("#ECF7FC", "#DDEFF8", "#F5FBFE",
            "#17354B", "#456279", "#B7D4E5", "#D5EBF7", "#2471A6", "#174D71", "#A52946", "#24684F",
            "#CBE7F6", "#BFE1F4", "#22618F", "#1D537C", "#CAEAF9");
        private static readonly WindowColors JadeGlass = new WindowColors("#EDF9F4", "#DEF1EA", "#F5FCF9",
            "#183D37", "#41665E", "#B5D9CD", "#D4EEE5", "#237969", "#17584D", "#A82B46", "#24674B",
            "#C5E9DF", "#B8E4D7", "#236D60", "#1E5D51", "#C5EDE3");
        private static readonly WindowColors Monochrome = new WindowColors("#FCFCFC", "#F2F2F2", "#FEFEFE",
            "#171717", "#565656", "#D8D8D8", "#EBEBEB", "#4B4B4B", "#2A2A2A", "#A72A3D", "#216949",
            "#E3E3E3", "#DBDBDB", "#111111", "#282828");
        private static readonly WindowColors FrostedMonochrome = new WindowColors("#F0F1F2", "#E5E7E9", "#F7F8F9",
            "#202123", "#505255", "#C7C9CC", "#DFE0E2", "#45474A", "#292B2E", "#A32B3E", "#28654B",
            "#D9DBDD", "#CFD1D4", "#262729", "#3A3B3D", "#D3D6D9");
        private static readonly WindowColors TransparentMonochrome = new WindowColors("#FAFAFA", "#EFEFEF", "#FDFDFD",
            "#151515", "#4D4D4D", "#CCCCCC", "#E8E8E8", "#414141", "#242424", "#9B293F", "#285E46",
            "#DEDEDE", "#D4D4D4", "#101010", "#2C2C2C");
        private static WindowColors WindowPalette = LightWindow;
        internal static bool DarkWindow { get { return WindowPalette == DarkWindowColors; } }
        internal static WindowTheme ThemeChoice { get; private set; }

        public static Color Shell { get { return WindowPalette.Shell; } }
        public static Color Panel { get { return WindowPalette.Panel; } }
        public static Color Field { get { return WindowPalette.Field; } }
        public static Color Ink { get { return WindowPalette.Ink; } }
        public static Color Muted { get { return WindowPalette.Muted; } }
        public static Color Line { get { return WindowPalette.Line; } }
        public static Color Hover { get { return WindowPalette.Hover; } }
        public static Color Accent { get { return WindowPalette.Accent; } }
        public static Color Pressed { get { return WindowPalette.Pressed; } }
        public static Color Red { get { return WindowPalette.Red; } }
        public static Color Green { get { return WindowPalette.Green; } }
        public static Color SelectedFill { get { return WindowPalette.Selected; } }
        public static Color SelectedHover { get { return WindowPalette.SelectedHover; } }
        public static Color PrimaryFill { get { return WindowPalette.Primary; } }
        public static Color PrimaryHover { get { return WindowPalette.PrimaryHover; } }
        internal static Color GlassTint { get { return WindowPalette.GlassTint; } }

        internal static void ApplyWindowTheme(WindowTheme choice)
        {
            ThemeChoice = choice;
            var palette = PaletteFor(choice);
            if (palette == WindowPalette) return;
            Color[] previous = WindowPalette.Values();
            WindowPalette = palette;
            Color[] next = WindowPalette.Values();
            foreach (Form form in Application.OpenForms.Cast<Form>().ToArray())
            {
                Recolor(form, previous, next);
                var window = form as ThemeWindow;
                if (window != null) window.ApplyWindowChrome();
            }
        }

        internal static void PrepareWindow(Form form)
        {
            if (WindowPalette != LightWindow) Recolor(form, LightWindow.Values(), WindowPalette.Values());
        }

        private static WindowColors PaletteFor(WindowTheme choice)
        {
            switch (choice)
            {
                case WindowTheme.MistBlue: return MistBlue;
                case WindowTheme.JadeGlass: return JadeGlass;
                case WindowTheme.Monochrome: return Monochrome;
                case WindowTheme.FrostedMonochrome: return FrostedMonochrome;
                case WindowTheme.TransparentMonochrome: return TransparentMonochrome;
                case WindowTheme.Dark: return DarkWindowColors;
                case WindowTheme.System: return SystemUsesDarkApps() ? DarkWindowColors : LightWindow;
                default: return LightWindow;
            }
        }

        private static bool SystemUsesDarkApps()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return key != null && Object.Equals(key.GetValue("AppsUseLightTheme"), 0);
            }
            catch (System.Security.SecurityException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static Color Remap(Color color, Color[] previous, Color[] next)
        {
            int match = Array.FindIndex(previous, value => value.ToArgb() == color.ToArgb());
            if (match >= 0) return next[match];
            if (color == SystemColors.Control) return Panel;
            if (color == SystemColors.ControlText || color == SystemColors.WindowText) return Ink;
            return color;
        }

        private static void Recolor(Control control, Color[] previous, Color[] next)
        {
            if (control.IsDisposed || control is TerminalView) return;
            Func<Color, Color> remap = color => Remap(color, previous, next);
            Color background = remap(control.BackColor), foreground = remap(control.ForeColor);
            if (background != control.BackColor) control.BackColor = background;
            if (foreground != control.ForeColor) control.ForeColor = foreground;
            var frame = control as ThemeFrame;
            if (frame != null) frame.Outline = remap(frame.Outline);
            var tree = control as TreeView;
            if (tree != null) tree.LineColor = remap(tree.LineColor);
            var list = control as ListView;
            if (list != null)
                foreach (ListViewItem item in list.Items)
                {
                    item.BackColor = remap(item.BackColor);
                    item.ForeColor = remap(item.ForeColor);
                }
            foreach (Control child in control.Controls) Recolor(child, previous, next);
            var menu = control.ContextMenuStrip;
            if (menu != null) Recolor(menu, previous, next);
            control.Invalidate();
        }

        internal static void PaintControlBackdrop(Control control, Graphics graphics)
        {
            var parent = control.Parent;
            var offset = control.Location;
            while (parent != null && parent.BackColor == Color.Transparent)
            {
                offset.Offset(parent.Location);
                parent = parent.Parent;
            }
            var chrome = parent as ThemeChromeTable;
            if (chrome != null)
                chrome.PaintSurface(graphics, control.ClientRectangle, offset);
            else
                graphics.Clear(parent == null ? Shell : parent.BackColor);
        }
    }

    internal sealed class ThemeChromeTable : TableLayoutPanel
    {
        public bool ReverseGlass { get; set; }
        public bool BufferChildWindows { get; set; }
        public bool UseGlassTint { get; set; }

        public ThemeChromeTable()
        {
            UseGlassTint = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                if (BufferChildWindows) parameters.ExStyle |= 0x02000000; // WS_EX_COMPOSITED
                return parameters;
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (!UseGlassTint || Ui.GlassTint.IsEmpty || SystemInformation.HighContrast)
                base.OnPaintBackground(e);
            else
                PaintSurface(e.Graphics, ClientRectangle, Point.Empty);
        }

        internal void PaintSurface(Graphics graphics, Rectangle area, Point offset)
        {
            if (area.Width < 1 || area.Height < 1) return;
            var smoothing = graphics.SmoothingMode;
            graphics.SmoothingMode = SmoothingMode.None;
            try
            {
                if (!UseGlassTint || Width < 2 || Ui.GlassTint.IsEmpty || SystemInformation.HighContrast)
                {
                    using (var solid = new SolidBrush(BackColor)) graphics.FillRectangle(solid, area);
                    return;
                }
                var span = new Rectangle(-offset.X, -offset.Y, Width, Math.Max(1, Height));
                Color glow = Ui.GlassTint;
                using (var gradient = new LinearGradientBrush(span, BackColor, glow, LinearGradientMode.Horizontal))
                {
                    gradient.InterpolationColors = new ColorBlend
                    {
                        Colors = ReverseGlass ? new[] { BackColor, BackColor, glow } : new[] { glow, BackColor, BackColor },
                        Positions = ReverseGlass ? new[] { 0F, .55F, 1F } : new[] { 0F, .63F, 1F }
                    };
                    graphics.FillRectangle(gradient, area);
                }
            }
            finally { graphics.SmoothingMode = smoothing; }
        }
    }
}

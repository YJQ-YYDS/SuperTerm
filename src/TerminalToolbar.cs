using System;
using System.Drawing;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class TerminalToolbar : FlowLayoutPanel
    {
        private readonly TerminalView terminal;
        private readonly ToolTip hints = new ToolTip();
        private readonly ThemeButton zoom, ip, words;
        private readonly ThemeButton interrupt;
        private TerminalAppearance appearance = TerminalAppearance.Load();

        public TerminalToolbar(TerminalView terminal, Action onInterrupt)
        {
            this.terminal = terminal;
            Dock = DockStyle.Fill;
            WrapContents = false;
            BackColor = Ui.Panel;
            Margin = Padding.Empty;
            Padding = new Padding(8, 3, 0, 0);
            if (onInterrupt != null)
            {
                interrupt = Add("中断命令", Glyph.Disconnect, 100, onInterrupt);
                interrupt.Enabled = false;
                hints.SetToolTip(interrupt, "中断本地命令 (Ctrl+Shift+C)");
            }
            var copy = Add("复制全部", Glyph.Copy, 94, terminal.CopyAll);
            var clear = Add("清屏", Glyph.Clear, 69, terminal.Clear);
            var find = Add("", Glyph.Search, 30, terminal.ShowOutputSearch, focusTerminal: false);
            find.AccessibleName = "查找终端输出";
            hints.SetToolTip(find, "查找终端输出（Ctrl+Shift+F）");
            clear.Margin = new Padding(0, 1, 7, 1);
            ip = Add("IP", Glyph.None, 44, delegate { appearance.HighlightIp = !appearance.HighlightIp; Apply(true); });
            words = Add("关键词", Glyph.None, 59, delegate { appearance.HighlightWords = !appearance.HighlightWords; Apply(true); });
            Add("", Glyph.Minus, 30, delegate { terminal.ChangeZoom(-1); });
            zoom = Add("13 pt", Glyph.None, 51, delegate { terminal.ChangeZoom(0); });
            Add("", Glyph.Plus, 30, delegate { terminal.ChangeZoom(1); });
            Add("外观", Glyph.Settings, 70, Customize);
            terminal.ZoomChanged += delegate(int size) { appearance.Size = size; zoom.Text = size + " pt"; appearance.Save(); };
            terminal.ClipboardStatus += delegate(string message) { if (copy.Visible) hints.Show(message, copy, 0, copy.Height + 3, 1400); };
            hints.SetToolTip(ip, "开关 IP 高亮");
            hints.SetToolTip(words, "开关关键词高亮");
            Apply(false);
        }

        public int FitButtons(Graphics graphics)
        {
            SuspendLayout();
            int width = Padding.Horizontal;
            try
            {
                foreach (ThemeButton button in Controls)
                {
                    var content = button.ContentSize(graphics);
                    button.Width = Math.Max(button.Width, content.Width);
                    button.Height = Math.Max(button.Height, content.Height);
                    width += button.Width + button.Margin.Horizontal;
                }
                return width;
            }
            finally { ResumeLayout(true); }
        }

        public void SetInterruptEnabled(bool enabled)
        {
            if (interrupt != null) interrupt.Enabled = enabled;
        }

        public void SetAppearance(TerminalAppearance value)
        {
            appearance = value.Copy();
            Apply(false);
        }

        private ThemeButton Add(string text, Glyph glyph, int width, Action action, bool focusTerminal = true)
        {
            var button = Ui.Button(text, ButtonKind.Quiet, glyph);
            button.Size = new Size(width, 29);
            button.Margin = new Padding(0, 1, 1, 1);
            button.Click += delegate { action(); if (focusTerminal) terminal.Focus(); };
            Controls.Add(button);
            return button;
        }

        private void Customize()
        {
            var owner = FindForm();
            if (appearanceWindow != null) { appearanceWindow.Activate(); return; }
            appearance.SyncTransparentTheme = TerminalAppearance.Load().SyncTransparentTheme;
            var dialog = new AppearanceWindow(appearance);
            appearanceWindow = dialog;
            dialog.FormClosed += delegate { appearanceWindow = null; };
            dialog.ShowNonModal(owner, delegate
            {
                if (IsDisposed || Disposing) return;
                appearance = dialog.Appearance;
                appearance.Save(saveTransparency: true);
                Apply(false);
                ThemeWindow.RefreshTerminalTransparency();
            });
        }

        private AppearanceWindow appearanceWindow;

        private void Apply(bool save)
        {
            terminal.ApplyAppearance(appearance);
            zoom.Text = appearance.Size + " pt";
            ip.Active = appearance.HighlightIp;
            words.Active = appearance.HighlightWords;
            if (save) appearance.Save();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (appearanceWindow != null) appearanceWindow.Close();
                hints.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class CollapsibleTerminalBar : Panel
    {
        private const int CollapsedHeight = 20;
        private readonly Control tools;
        private readonly Panel viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Visible = false };
        private readonly ThemeButton toggle = Ui.Button("", ButtonKind.Caption, Glyph.Chevron);
        private readonly ToolTip hints = new ToolTip();
        private readonly int expandedHeight, toolsWidth;
        private bool preferredCollapsed;
        private bool narrow, expandedWhenNarrow;

        public CollapsibleTerminalBar(Control tools, TerminalView terminal, int expandedHeight, int toolsWidth = 480,
            ToolbarVisibility mode = ToolbarVisibility.Collapsed)
        {
            this.tools = tools;
            this.expandedHeight = expandedHeight;
            this.toolsWidth = toolsWidth;
            Dock = DockStyle.Top;
            Height = CollapsedHeight;
            BackColor = Ui.Panel;
            toggle.Dock = DockStyle.Right;
            toggle.Width = 30;
            tools.Dock = DockStyle.None;
            viewport.Controls.Add(tools);
            Controls.Add(viewport);
            Controls.Add(toggle);
            SetMode(mode);
            Resize += delegate { UpdateToolbar(); };
            HandleCreated += delegate { UpdateToolbar(); };
            toggle.Click += delegate
            {
                if (narrow) expandedWhenNarrow = !expandedWhenNarrow;
                else preferredCollapsed = !preferredCollapsed;
                UpdateToolbar();
                terminal.Focus();
            };
        }

        public void SetMode(ToolbarVisibility mode)
        {
            preferredCollapsed = mode != ToolbarVisibility.Expanded;
            expandedWhenNarrow = false;
            Visible = mode != ToolbarVisibility.Hidden;
            if (IsHandleCreated) UpdateToolbar();
        }

        private void UpdateToolbar()
        {
            if (!IsHandleCreated) return;
            float scale;
            int minimum;
            using (Graphics graphics = CreateGraphics())
            {
                scale = graphics.DpiY / 96f;
                minimum = (int)Math.Round(toolsWidth * scale);
                var toolbar = tools as TerminalToolbar;
                if (toolbar != null) minimum = Math.Max(minimum, toolbar.FitButtons(graphics));
            }
            bool wasNarrow = narrow;
            narrow = Width - toggle.Width < minimum;
            if (wasNarrow != narrow) expandedWhenNarrow = false;
            bool collapsed = narrow ? !expandedWhenNarrow : preferredCollapsed;
            viewport.Visible = !collapsed;
            int height = (int)Math.Round((collapsed ? CollapsedHeight : expandedHeight) * scale);
            if (!collapsed && narrow) height += SystemInformation.HorizontalScrollBarHeight;
            Height = height;
            if (!collapsed)
            {
                int contentWidth = Math.Max(minimum, Width - toggle.Width);
                if (tools.Width != contentWidth || wasNarrow != narrow)
                    viewport.AutoScrollPosition = Point.Empty;
                tools.Size = new Size(contentWidth, (int)Math.Round(expandedHeight * scale));
            }
            toggle.IconGlyph = collapsed ? Glyph.Chevron : Glyph.ChevronUp;
            toggle.AccessibleName = collapsed ? "展开终端工具栏" : "折叠终端工具栏";
            hints.SetToolTip(toggle, toggle.AccessibleName);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) hints.Dispose();
            base.Dispose(disposing);
        }
    }
}

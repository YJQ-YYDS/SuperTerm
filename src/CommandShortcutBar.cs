using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class CommandShortcutBar : TableLayoutPanel
    {
        private const string DragFormat = "SuperTerm.CommandShortcut";
        private readonly Panel viewport = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, AllowDrop = true };
        private readonly Panel strip = new Panel { AllowDrop = true };
        private readonly Panel marker = new Panel { Width = 2, BackColor = Ui.Accent, Visible = false, AllowDrop = true };
        private readonly HScrollBar scroll = new HScrollBar { Dock = DockStyle.Bottom, Visible = false, SmallChange = 34 };
        private readonly ToolTip hints = new ToolTip();
        private readonly Timer dragScroll = new Timer { Interval = 55 };
        private ThemeButton[] buttons = new ThemeButton[0];
        private CommandShortcut[] entries = new CommandShortcut[0];
        private CommandShortcut dragging;
        private int dragDirection, stripWidth;

        public CommandShortcutBar(Action add)
        {
            Dock = DockStyle.Fill;
            BackColor = Ui.Panel;
            Margin = Padding.Empty;
            ColumnCount = 2;
            RowCount = 1;
            Padding = new Padding(5, 0, 4, 0);
            ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 111));
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            AccessibleName = "终端快捷命令栏";
            var addButton = Ui.Button("快捷命令", ButtonKind.Secondary, Glyph.Plus);
            addButton.AccessibleName = "添加快捷命令";
            addButton.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            addButton.Height = 28;
            addButton.Margin = new Padding(0, 0, 6, 0);
            addButton.Click += delegate { add(); };
            hints.SetToolTip(addButton, "添加快捷命令");
            Controls.Add(addButton, 0, 0);

            scroll.AccessibleName = "横向滚动快捷命令";
            viewport.Controls.Add(strip);
            viewport.Controls.Add(scroll);
            strip.Controls.Add(marker);
            Controls.Add(viewport, 1, 0);
            viewport.SizeChanged += delegate { UpdateScroll(); };
            scroll.ValueChanged += delegate { strip.Left = -scroll.Value; };
            viewport.MouseWheel += ScrollWheel;
            strip.MouseWheel += ScrollWheel;
            BindDropTarget(viewport);
            BindDropTarget(strip);
            BindDropTarget(marker);
            dragScroll.Tick += delegate
            {
                SetScroll(scroll.Value + dragDirection * scroll.SmallChange);
                ShowMarker(viewport.PointToClient(MousePosition).X + scroll.Value);
            };
        }

        public event Action<CommandShortcut> Insert;
        public event Action<ThemeButton, CommandShortcut, Point> MenuRequested;
        public event Action<Guid, Guid?> Reordered;

        public void SetEntries(CommandShortcut[] value)
        {
            if (entries.Length == value.Length && entries.Zip(value, (a, b) => a.Id == b.Id && a.Name == b.Name &&
                a.Command == b.Command && a.AutoExecute == b.AutoExecute &&
                (a.ProtectedPassword ?? Array.Empty<byte>()).SequenceEqual(b.ProtectedPassword ?? Array.Empty<byte>())).All(equal => equal)) return;

            Guid? nearScroll = buttons.Where(button => button.Right > scroll.Value)
                .Select(button => (Guid?)((CommandShortcut)button.Tag).Id).FirstOrDefault();
            entries = value;
            foreach (var button in buttons) { hints.SetToolTip(button, ""); button.Dispose(); }
            strip.SuspendLayout();
            stripWidth = 0;
            buttons = entries.Select(AddEntry).ToArray();
            strip.ResumeLayout(false);
            UpdateScroll();
            var first = buttons.FirstOrDefault(button => ((CommandShortcut)button.Tag).Id == nearScroll);
            if (first != null) SetScroll(first.Left);
        }

        public void Reveal(Guid id)
        {
            var button = buttons.FirstOrDefault(item => ((CommandShortcut)item.Tag).Id == id);
            if (button != null && button.Right > scroll.Value + viewport.ClientSize.Width)
                SetScroll(button.Right - viewport.ClientSize.Width);
        }

        private ThemeButton AddEntry(CommandShortcut entry)
        {
            int padding = Math.Max(16, Font.Height + 2);
            int maxWidth = Math.Max(192, Font.Height * 13);
            string title = FitTitle(entry.Title, maxWidth - padding);
            var button = Ui.Button(title, ButtonKind.Secondary);
            button.AccessibleName = entry.Title;
            button.Tag = entry;
            button.Width = Math.Max(44, MeasureTitle(title) + padding);
            button.Left = stripWidth;
            stripWidth += button.Width + 5;
            hints.SetToolTip(button, entry.ForAuthentication ? entry.Title + "\r\n在密码提示处自动提交" :
                entry.AutoExecute ? entry.Title + "\r\n点击后自动执行" : entry.Title);
            strip.Controls.Add(button);

            Rectangle dragBounds = Rectangle.Empty;
            bool suppressClick = false;
            button.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                suppressClick = false;
                Size size = SystemInformation.DragSize;
                var origin = button.PointToScreen(e.Location);
                dragBounds = new Rectangle(origin.X - size.Width / 2, origin.Y - size.Height / 2, size.Width, size.Height);
            };
            button.MouseUp += delegate(object sender, MouseEventArgs e)
            {
                dragBounds = Rectangle.Empty;
                if (e.Button == MouseButtons.Right && MenuRequested != null) MenuRequested(button, entry, e.Location);
            };
            button.MouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left || dragBounds.IsEmpty || dragBounds.Contains(button.PointToScreen(e.Location))) return;
                suppressClick = true;
                dragBounds = Rectangle.Empty;
                dragging = entry;
                button.Capture = false;
                var data = new DataObject();
                data.SetData(DragFormat, false, entry.Id.ToString("N"));
                try { button.DoDragDrop(data, DragDropEffects.Move); }
                finally
                {
                    dragging = null;
                    StopTrackingDrop();
                    if (!IsDisposed && !button.IsDisposed) BeginInvoke(new Action(() => suppressClick = false));
                }
            };
            button.Click += delegate { if (!suppressClick && Insert != null) Insert(entry); };
            button.Enter += delegate { if (button.Left < scroll.Value) SetScroll(button.Left);
                else if (button.Right > scroll.Value + viewport.ClientSize.Width) SetScroll(button.Right - viewport.ClientSize.Width); };
            button.MouseWheel += ScrollWheel;
            BindDropTarget(button);
            return button;
        }

        private void BindDropTarget(Control target)
        {
            target.AllowDrop = true;
            target.DragEnter += TrackDrop;
            target.DragOver += TrackDrop;
            target.DragLeave += delegate { StopTrackingDrop(); };
            target.DragDrop += delegate(object sender, DragEventArgs e)
            {
                if (!IsOwnDrag(e)) return;
                Guid source = dragging.Id;
                var point = viewport.PointToClient(new Point(e.X, e.Y));
                var anchor = FindAnchor(point.X + scroll.Value);
                Guid? before = anchor == null ? (Guid?)null : ((CommandShortcut)anchor.Tag).Id;
                e.Effect = DragDropEffects.Move;
                StopTrackingDrop();
                BeginInvoke(new Action(delegate { if (Reordered != null) Reordered(source, before); }));
            };
        }

        private bool IsOwnDrag(DragEventArgs e)
        {
            return dragging != null && e.Data != null && e.Data.GetDataPresent(DragFormat, false) &&
                String.Equals(e.Data.GetData(DragFormat, false) as string, dragging.Id.ToString("N"), StringComparison.Ordinal);
        }

        private void TrackDrop(object sender, DragEventArgs e)
        {
            if (!IsOwnDrag(e)) { e.Effect = DragDropEffects.None; return; }
            var point = viewport.PointToClient(new Point(e.X, e.Y));
            e.Effect = DragDropEffects.Move;
            ShowMarker(point.X + scroll.Value);
            dragDirection = point.X < 25 ? -1 : point.X > viewport.ClientSize.Width - 25 ? 1 : 0;
            dragScroll.Enabled = dragDirection != 0 && scroll.Visible;
        }

        private ThemeButton FindAnchor(int coordinate)
        {
            return buttons.FirstOrDefault(button => coordinate < button.Left + button.Width / 2);
        }

        private void ShowMarker(int coordinate)
        {
            var anchor = FindAnchor(coordinate);
            marker.Height = Math.Max(1, strip.Height - 8);
            marker.Location = new Point(Math.Max(0, (anchor == null ? stripWidth : anchor.Left) - 3), 4);
            marker.BringToFront();
            marker.Visible = true;
        }

        private void StopTrackingDrop() { dragScroll.Stop(); marker.Visible = false; }

        private void ScrollWheel(object sender, MouseEventArgs e)
        {
            if (!scroll.Visible) return;
            SetScroll(scroll.Value - e.Delta * scroll.SmallChange / 60);
            var handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
        }

        private void SetScroll(int offset)
        {
            scroll.Value = Math.Max(0, Math.Min(Math.Max(0, stripWidth - viewport.ClientSize.Width), offset));
            strip.Left = -scroll.Value;
        }

        private void UpdateScroll()
        {
            int width = viewport.ClientSize.Width;
            scroll.Visible = stripWidth > width;
            scroll.Maximum = Math.Max(0, stripWidth - 1);
            scroll.LargeChange = Math.Max(1, width);
            int height = viewport.ClientSize.Height - (stripWidth > width ? scroll.Height : 0);
            strip.Size = new Size(stripWidth, Math.Max(0, height));
            foreach (var button in buttons)
            {
                button.Height = Math.Max(1, Math.Min(29, height - 4));
                button.Top = Math.Max(0, (height - button.Height) / 2);
            }
            scroll.BringToFront();
            SetScroll(scroll.Value);
        }

        private int MeasureTitle(string text)
        {
            return TextRenderer.MeasureText(text, Font, new Size(32768, 32768), Ui.TextFlags & ~TextFormatFlags.EndEllipsis).Width;
        }

        private string FitTitle(string title, int maxWidth)
        {
            if (MeasureTitle(title) <= maxWidth) return title;
            int[] characters = StringInfo.ParseCombiningCharacters(title);
            int lower = 0, upper = characters.Length - 1;
            while (lower < upper)
            {
                int middle = (lower + upper + 1) / 2;
                if (MeasureTitle(title.Substring(0, characters[middle]) + "…") <= maxWidth) lower = middle;
                else upper = middle - 1;
            }
            return title.Substring(0, characters[lower]) + "…";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { dragScroll.Dispose(); hints.Dispose(); }
            base.Dispose(disposing);
        }
    }
}

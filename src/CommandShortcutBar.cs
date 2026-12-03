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
        private readonly Panel addArea = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        private readonly Panel viewport = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, AllowDrop = true };
        private readonly Panel strip = new Panel { AllowDrop = true };
        private readonly Panel marker = new Panel { Width = 2, BackColor = Ui.Accent, Visible = false, AllowDrop = true };
        private readonly HScrollBar scroll = new HScrollBar { Dock = DockStyle.Bottom, Visible = false, SmallChange = 34 };
        private readonly VScrollBar rowScroll = new VScrollBar { Visible = false, SmallChange = 1, LargeChange = 2,
            AccessibleName = "滚动查看更多快捷命令" };
        private readonly ToolTip hints = new ToolTip();
        private readonly Timer dragScroll = new Timer { Interval = 55 };
        private readonly ThemeButton addButton;
        private ThemeButton[] buttons = new ThemeButton[0];
        private CommandShortcut[] entries = new CommandShortcut[0];
        private CommandShortcut dragging;
        private Point dragPoint, dragDirection;
        private int lastDragRowScroll, stripWidth;
        private int commandsPerRow, previousToolbarHeight;
        private int ButtonHeight { get { return Math.Max(29, Font.Height + 10); } }
        private int RowHeight { get { return ButtonHeight + 4; } }
        private int Rows { get { return commandsPerRow == 0 || buttons.Length == 0 ? 1 : 1 + (buttons.Length - 1) / commandsPerRow; } }
        private int AvailableWidth { get { return Math.Max(1, viewport.ClientSize.Width - (Rows > 2 ? rowScroll.Width : 0)); } }
        private int MinimumButtonWidth { get { return Math.Max(44, Font.Height * 3); } }

        public int CommandsPerRow
        {
            get { return commandsPerRow; }
            set
            {
                if (commandsPerRow == value) return;
                commandsPerRow = value;
                rowScroll.Value = 0;
                UpdateScroll();
            }
        }

        public int ToolbarHeight
        {
            get
            {
                if (commandsPerRow == 0) return Math.Max(48, Font.Height * 2 + SystemInformation.HorizontalScrollBarHeight);
                int count = Math.Min(buttons.Length, commandsPerRow);
                int scrollHeight = count * (MinimumButtonWidth + 5) - 5 > AvailableWidth ? scroll.Height : 0;
                return Math.Min(Rows, 2) * RowHeight + scrollHeight;
            }
        }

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
            addButton = Ui.Button("快捷命令", ButtonKind.Secondary, Glyph.Plus);
            addButton.AccessibleName = "添加快捷命令";
            addButton.Height = 28;
            addButton.Margin = new Padding(0, 0, 6, 0);
            addButton.Click += delegate { add(); };
            hints.SetToolTip(addButton, "添加快捷命令");
            addArea.Controls.Add(addButton);
            Controls.Add(addArea, 0, 0);

            scroll.AccessibleName = "横向滚动快捷命令";
            viewport.Controls.Add(strip);
            viewport.Controls.Add(scroll);
            viewport.Controls.Add(rowScroll);
            strip.Controls.Add(marker);
            Controls.Add(viewport, 1, 0);
            addArea.SizeChanged += delegate { UpdateScroll(); };
            viewport.SizeChanged += delegate { UpdateScroll(); };
            scroll.ValueChanged += delegate { strip.Left = -scroll.Value; };
            rowScroll.ValueChanged += delegate { strip.Top = -rowScroll.Value * RowHeight; };
            viewport.MouseWheel += ScrollWheel;
            strip.MouseWheel += ScrollWheel;
            MouseUp += RequestBackgroundMenu;
            addArea.MouseUp += RequestBackgroundMenu;
            viewport.MouseUp += RequestBackgroundMenu;
            strip.MouseUp += RequestBackgroundMenu;
            BindDropTarget(viewport);
            BindDropTarget(strip);
            BindDropTarget(marker);
            dragScroll.Tick += delegate { ScrollWhileDragging(); };
        }

        public event Action<CommandShortcut> Insert;
        public event Action<CommandShortcut, Point> MenuRequested;
        public event Action<Guid, Guid?> Reordered;
        public event Action PreferredHeightChanged;

        public void SetEntries(CommandShortcut[] value)
        {
            if (entries.Length == value.Length && entries.Zip(value, (a, b) => a.Id == b.Id && a.Name == b.Name &&
                a.Command == b.Command && a.AutoExecute == b.AutoExecute && a.Variables == b.Variables && a.ShellScript == b.ShellScript &&
                a.TerminalFlow == b.TerminalFlow &&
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
            if (first != null && commandsPerRow == 0) SetScroll(first.Left);
        }

        public void Reveal(Guid id)
        {
            var button = buttons.FirstOrDefault(item => ((CommandShortcut)item.Tag).Id == id);
            if (button != null) RevealButton(button);
        }

        private ThemeButton AddEntry(CommandShortcut entry)
        {
            var button = Ui.Button(entry.Title, ButtonKind.Secondary);
            button.AccessibleName = entry.Title;
            button.Tag = entry;
            hints.SetToolTip(button, entry.ForAuthentication ? entry.Title + "\r\n发送密码并回车" :
                entry.StartsAutomatically ? entry.Title + "\r\n点击后自动执行" : entry.Title);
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
                if (e.Button == MouseButtons.Right && MenuRequested != null)
                    MenuRequested(entry, PointToClient(button.PointToScreen(e.Location)));
            };
            button.MouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left || dragBounds.IsEmpty || dragBounds.Contains(button.PointToScreen(e.Location))) return;
                suppressClick = true;
                dragBounds = Rectangle.Empty;
                dragging = entry;
                lastDragRowScroll = Environment.TickCount;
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
            button.Enter += delegate { RevealButton(button); };
            button.MouseWheel += ScrollWheel;
            BindDropTarget(button);
            return button;
        }

        private void RequestBackgroundMenu(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right && MenuRequested != null)
                MenuRequested(null, PointToClient(((Control)sender).PointToScreen(e.Location)));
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
                var anchor = FindAnchor(ContentPoint(point));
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
            dragPoint = viewport.PointToClient(new Point(e.X, e.Y));
            e.Effect = DragDropEffects.Move;
            ShowMarker(ContentPoint(dragPoint));
            int height = viewport.ClientSize.Height - (scroll.Visible ? scroll.Height : 0);
            int verticalEdge = RowHeight / 3;
            int horizontal = scroll.Visible ? EdgeDirection(dragPoint.X, AvailableWidth, 25) : 0;
            int vertical = rowScroll.Visible ? EdgeDirection(dragPoint.Y, height, verticalEdge) : 0;
            dragDirection = new Point(horizontal, vertical);
            dragScroll.Enabled = dragDirection != Point.Empty;
        }

        private static int EdgeDirection(int coordinate, int length, int edge)
        {
            if (coordinate < 0 || coordinate >= length) return 0;
            if (coordinate < edge) return -1;
            return coordinate >= length - edge ? 1 : 0;
        }

        private void ScrollWhileDragging()
        {
            if (dragDirection.X != 0) SetScroll(scroll.Value + dragDirection.X * scroll.SmallChange);
            int now = Environment.TickCount;
            if (dragDirection.Y != 0 && unchecked(now - lastDragRowScroll) >= 175)
            {
                SetRowScroll(rowScroll.Value + dragDirection.Y);
                lastDragRowScroll = now;
            }
            ShowMarker(ContentPoint(dragPoint));
        }

        private Point ContentPoint(Point point)
        {
            return new Point(point.X + scroll.Value, point.Y + rowScroll.Value * RowHeight);
        }

        private ThemeButton FindAnchor(Point point)
        {
            if (commandsPerRow == 0) return buttons.FirstOrDefault(button => point.X < button.Left + button.Width / 2);
            int first = Math.Max(0, point.Y / RowHeight) * commandsPerRow;
            int end = Math.Min(first + commandsPerRow, buttons.Length);
            for (int index = first; index < end; index++)
                if (point.X < buttons[index].Left + buttons[index].Width / 2) return buttons[index];
            return end < buttons.Length ? buttons[end] : null;
        }

        private void ShowMarker(Point point)
        {
            var anchor = FindAnchor(point);
            var last = buttons.LastOrDefault();
            if (last == null) return;
            marker.Height = (anchor ?? last).Height;
            marker.Location = new Point(Math.Max(0, anchor == null ? last.Right + 2 : anchor.Left - 3), (anchor ?? last).Top);
            marker.BringToFront();
            marker.Visible = true;
        }

        private void StopTrackingDrop() { dragScroll.Stop(); marker.Visible = false; }

        private void ScrollWheel(object sender, MouseEventArgs e)
        {
            if (Rows > 2 && (ModifierKeys & Keys.Shift) == 0)
                SetRowScroll(rowScroll.Value - Math.Sign(e.Delta));
            else if (scroll.Visible)
                SetScroll(scroll.Value - e.Delta * scroll.SmallChange / 60);
            else return;
            var handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
        }

        private void SetScroll(int offset)
        {
            scroll.Value = Math.Max(0, Math.Min(Math.Max(0, stripWidth - AvailableWidth), offset));
            strip.Left = -scroll.Value;
        }

        private void SetRowScroll(int row)
        {
            rowScroll.Value = Math.Max(0, Math.Min(Math.Max(0, Rows - 2), row));
            strip.Top = -rowScroll.Value * RowHeight;
        }

        private void RevealButton(ThemeButton button)
        {
            if (button.Left < scroll.Value) SetScroll(button.Left);
            else if (button.Right > scroll.Value + AvailableWidth) SetScroll(button.Right - AvailableWidth);
            if (Rows <= 2) return;
            int row = button.Top / RowHeight;
            if (row < rowScroll.Value) SetRowScroll(row);
            else if (row >= rowScroll.Value + 2) SetRowScroll(row - 1);
        }

        private void UpdateScroll()
        {
            int width = AvailableWidth;
            int perRow = commandsPerRow == 0 ? Math.Max(1, buttons.Length) : Math.Min(commandsPerRow, Math.Max(1, buttons.Length));
            int padding = Math.Max(16, Font.Height + 2);
            int maximumWidth = Math.Max(135, Font.Height * 9);
            int wrappedWidth = Math.Max(MinimumButtonWidth, (width + 5) / perRow - 5);
            if (commandsPerRow != 0) maximumWidth = Math.Min(maximumWidth, wrappedWidth);
            int left = 0;
            stripWidth = 0;
            for (int index = 0; index < buttons.Length; index++)
            {
                if (index % perRow == 0) left = 0;
                var button = buttons[index];
                string title = FitTitle(entries[index].Title, maximumWidth - padding);
                if (button.Text != title) button.Text = title;
                button.Width = Math.Min(maximumWidth, Math.Max(44, MeasureTitle(title) + padding));
                button.Left = left;
                stripWidth = Math.Max(stripWidth, button.Right);
                left = button.Right + 5;
            }
            bool horizontal = stripWidth > width;
            scroll.Visible = horizontal;
            scroll.Maximum = Math.Max(0, stripWidth - 1);
            scroll.LargeChange = width;
            rowScroll.Visible = Rows > 2;
            rowScroll.Maximum = Rows - 1;
            int height = viewport.ClientSize.Height - (horizontal ? scroll.Height : 0);
            rowScroll.SetBounds(width, 0, rowScroll.Width, Math.Max(0, height));
            scroll.Dock = DockStyle.None;
            scroll.SetBounds(0, Math.Max(0, height), width, scroll.Height);
            strip.Size = new Size(stripWidth, commandsPerRow == 0 ? Math.Max(0, height) : Rows * RowHeight);
            int buttonHeight = commandsPerRow == 0 ? Math.Max(1, Math.Min(ButtonHeight, height - 4)) : ButtonHeight;
            int buttonTop = commandsPerRow == 0 ? Math.Max(0, (height - buttonHeight) / 2) : 2;
            addButton.SetBounds(0, buttonTop, Math.Max(1, addArea.ClientSize.Width - addButton.Margin.Right), buttonHeight);
            for (int index = 0; index < buttons.Length; index++)
            {
                var button = buttons[index];
                button.Height = buttonHeight;
                button.Top = buttonTop + index / perRow * RowHeight;
            }
            scroll.BringToFront();
            rowScroll.BringToFront();
            SetScroll(scroll.Value);
            SetRowScroll(rowScroll.Value);
            int preferred = ToolbarHeight;
            if (preferred != previousToolbarHeight)
            {
                previousToolbarHeight = preferred;
                if (PreferredHeightChanged != null) PreferredHeightChanged();
            }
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

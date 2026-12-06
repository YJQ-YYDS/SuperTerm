using System;
using System.Collections.Generic;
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
        private readonly Panel commandViewport = new Panel { Margin = Padding.Empty };
        private readonly Panel strip = new Panel { AllowDrop = true };
        private readonly Panel marker = new Panel { Width = 2, BackColor = Ui.Accent, Visible = false, AllowDrop = true };
        private readonly HScrollBar scroll = new HScrollBar { Visible = false, SmallChange = 34 };
        private readonly VScrollBar rowScroll = new VScrollBar { Visible = false, SmallChange = 1, LargeChange = 2,
            AccessibleName = "滚动查看更多快捷命令" };
        private readonly ToolTip hints = new ToolTip();
        private readonly Timer dragScroll = new Timer { Interval = 55 };
        private readonly Timer scrollHover = new Timer { Interval = 75 };
        private readonly Timer folderHover = new Timer { Interval = 250 };
        private readonly Timer childFolderHover = new Timer { Interval = 220 };
        private readonly Timer folderLeave = new Timer { Interval = 65 };
        private readonly Timer dragFolderHover = new Timer { Interval = 375 };
        private Control dragFolderButton;
        private ThemeButton dragFolderItem;
        private ThemeButton menuDropItem;
        private int folderLastInside;
        private ThemeButton hoveredFolder;
        private ThemeButton hoveredChildFolder;
        private ThemeButton folderAnchor;
        private readonly List<FolderPopup> folderPopups = new List<FolderPopup>();
        private ContextMenuStrip folderContext;
        private readonly ThemeButton addButton;
        private ThemeButton[] buttons = new ThemeButton[0];
        private CommandShortcut[] entries = new CommandShortcut[0];
        private CommandShortcut dragging;
        private Point dragPoint, dragDirection;
        private int lastDragRowScroll, stripWidth;
        private int commandsPerRow, previousToolbarHeight;
        private bool showCommandContent = true;
        private int ButtonHeight { get { return Math.Max(29, Font.Height + 10); } }
        private int RowHeight { get { return ButtonHeight + 4; } }
        private int Rows { get { return commandsPerRow == 0 || buttons.Length == 0 ? 1 : 1 + (buttons.Length - 1) / commandsPerRow; } }
        private int AvailableWidth { get { return Math.Max(1, viewport.ClientSize.Width - (Rows > 2 ? rowScroll.Width : 0)); } }
        private int MinimumButtonWidth { get { return Math.Max(44, Font.Height * 3); } }
        private bool HasHorizontalOverflow { get { return stripWidth > AvailableWidth; } }
        private int HorizontalBarHeight { get { return Math.Max(10, (int)Math.Round(10 * DeviceDpi / 96F)); } }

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

        public bool ShowCommandContent
        {
            get { return showCommandContent; }
            set
            {
                if (showCommandContent == value) return;
                showCommandContent = value;
                foreach (var button in buttons)
                    hints.SetToolTip(button, EntryTooltip((CommandShortcut)button.Tag, value));
                CloseFolder();
            }
        }

        public int ToolbarHeight
        {
            get { return Math.Min(Rows, 2) * RowHeight + (HasHorizontalOverflow ? HorizontalBarHeight : 0); }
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
            commandViewport.Controls.Add(strip);
            viewport.Controls.Add(commandViewport);
            viewport.Controls.Add(scroll);
            viewport.Controls.Add(rowScroll);
            strip.Controls.Add(marker);
            Controls.Add(viewport, 1, 0);
            addArea.SizeChanged += delegate { UpdateScroll(); };
            viewport.SizeChanged += delegate { UpdateScroll(); };
            DpiChangedAfterParent += delegate { UpdateScroll(); };
            VisibleChanged += delegate { UpdateScrollBarVisibility(); };
            scrollHover.Tick += delegate { UpdateScrollBarVisibility(); };
            scroll.ValueChanged += delegate { strip.Left = -scroll.Value; };
            rowScroll.ValueChanged += delegate { strip.Top = -rowScroll.Value * RowHeight; };
            viewport.MouseWheel += ScrollWheel;
            commandViewport.MouseWheel += ScrollWheel;
            strip.MouseWheel += ScrollWheel;
            MouseUp += RequestBackgroundMenu;
            addArea.MouseUp += RequestBackgroundMenu;
            viewport.MouseUp += RequestBackgroundMenu;
            commandViewport.MouseUp += RequestBackgroundMenu;
            strip.MouseUp += RequestBackgroundMenu;
            BindDropTarget(this);
            BindDropTarget(addArea);
            BindDropTarget(addButton);
            BindDropTarget(viewport);
            BindDropTarget(commandViewport);
            BindDropTarget(strip);
            BindDropTarget(marker);
            dragScroll.Tick += delegate { ScrollWhileDragging(); };
            dragFolderHover.Tick += delegate
            {
                dragFolderHover.Stop();
                var button = dragFolderButton as ThemeButton;
                if (button != null && button.Visible) ShowFolder(button);
                else if (dragFolderItem != null && dragFolderItem.Visible)
                    ShowChildFolder(dragFolderItem);
            };
            folderHover.Tick += delegate
            {
                folderHover.Stop();
                var button = hoveredFolder;
                if (button != null && dragging == null && folderContext == null &&
                    button.RectangleToScreen(button.ClientRectangle).Contains(MousePosition))
                    ShowFolder(button);
            };
            childFolderHover.Tick += delegate
            {
                childFolderHover.Stop();
                var item = hoveredChildFolder;
                if (item == null || !item.Visible || folderContext != null || dragging != null ||
                    !item.RectangleToScreen(item.ClientRectangle).Contains(MousePosition)) return;
                ShowChildFolder(item);
            };
            folderLeave.Tick += delegate
            {
                if (dragging != null) return;
                var owner = folderAnchor;
                if (owner == null || !owner.Visible || !Visible)
                {
                    CloseFolder();
                    return;
                }
                if (folderContext != null) return;
                Point pointer = MousePosition;
                int now = Environment.TickCount;
                Rectangle anchor = Rectangle.Intersect(owner.RectangleToScreen(owner.ClientRectangle),
                    viewport.RectangleToScreen(viewport.ClientRectangle));
                if (anchor.Contains(pointer) || folderPopups.Any(popup => popup.RectangleToScreen(popup.ClientRectangle).Contains(pointer)))
                    folderLastInside = now;
                else if (unchecked(now - folderLastInside) >= 340) CloseFolder();
            };
        }

        public event Action<CommandShortcut, bool> Insert;
        public Func<CommandShortcut, ContextMenuStrip> CreateContextMenu { get; set; }
        public event Action<Guid, Guid, Guid?, bool> Moved;
        public event Action PreferredHeightChanged;

        public void SetEntries(CommandShortcut[] value)
        {
            if (entries.Length == value.Length && entries.Zip(value, (a, b) => a.Id == b.Id && a.Name == b.Name &&
                a.Command == b.Command && a.AutoExecute == b.AutoExecute && a.Variables == b.Variables && a.ShellScript == b.ShellScript &&
                a.TerminalFlow == b.TerminalFlow && a.IsFolder == b.IsFolder && a.ParentId == b.ParentId &&
                (a.ProtectedPassword ?? Array.Empty<byte>()).SequenceEqual(b.ProtectedPassword ?? Array.Empty<byte>())).All(equal => equal)) return;

            Guid? nearScroll = buttons.Where(button => button.Right > scroll.Value)
                .Select(button => (Guid?)((CommandShortcut)button.Tag).Id).FirstOrDefault();
            folderHover.Stop();
            hoveredFolder = null;
            if (folderContext != null) folderContext.Close();
            CloseFolder();
            entries = value;
            foreach (var button in buttons) { hints.SetToolTip(button, ""); button.Dispose(); }
            strip.SuspendLayout();
            stripWidth = 0;
            buttons = entries.Where(entry => entry.ParentId == Guid.Empty).Select(AddEntry).ToArray();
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
            var button = Ui.Button(entry.Title, ButtonKind.Secondary, entry.IsFolder ? Glyph.Folder : Glyph.None);
            button.Active = entry.IsFolder;
            button.AccessibleName = entry.Title;
            if (entry.IsFolder) button.AccessibleDescription = "快捷命令目录";
            button.Tag = entry;
            hints.SetToolTip(button, EntryTooltip(entry, showCommandContent));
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
                if (e.Button == MouseButtons.Right)
                    ShowShortcutContext(entry, PointToClient(button.PointToScreen(e.Location)));
            };
            button.MouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left || dragBounds.IsEmpty || dragBounds.Contains(button.PointToScreen(e.Location))) return;
                suppressClick = true;
                dragBounds = Rectangle.Empty;
                button.Capture = false;
                try { DragShortcut(button, entry); }
                finally
                {
                    if (!IsDisposed && !button.IsDisposed) BeginInvoke(new Action(() => suppressClick = false));
                }
            };
            button.Click += delegate
            {
                if (suppressClick) return;
                if (entry.IsFolder) ShowFolder(button);
                else if (Insert != null) Insert(entry, true);
            };
            if (entry.IsFolder)
            {
                button.MouseEnter += delegate
                {
                    hoveredFolder = button;
                    folderHover.Start();
                };
                button.MouseLeave += delegate
                {
                    hoveredFolder = null;
                    folderHover.Stop();
                };
            }
            button.Enter += delegate { RevealButton(button); };
            button.MouseWheel += ScrollWheel;
            BindDropTarget(button);
            return button;
        }

        private void ShowFolder(ThemeButton button)
        {
            if (!button.Visible || button.IsDisposed || folderAnchor == button) return;
            CloseFolder();
            var host = FindForm();
            if (host == null) return;
            folderAnchor = button;
            ShowFolderPopup(host, button, GuidFor(button), true);
            folderLastInside = Environment.TickCount;
            folderLeave.Start();
        }

        private void ShowChildFolder(ThemeButton item)
        {
            int depth = folderPopups.FindIndex(popup => popup.Items.Contains(item));
            if (depth < 0) return;
            if (folderPopups.Count > depth + 1 && folderPopups[depth + 1].AnchorButton == item) return;
            CloseFolderPopups(depth + 1);
            ShowFolderPopup((Form)folderPopups[depth].Parent, item, GuidFor(item), false);
        }

        private static Guid GuidFor(ThemeButton item) { return ((CommandShortcut)item.Tag).Id; }

        private void ShowFolderPopup(Form host, ThemeButton anchor, Guid parent, bool root)
        {
            var children = entries.Where(item => item.ParentId == parent).ToArray();
            int rowHeight = Math.Max(26, Font.Height + 10);
            var anchorBounds = host.RectangleToClient(anchor.RectangleToScreen(anchor.ClientRectangle));
            var available = Rectangle.Inflate(host.ClientRectangle, -2, -2);
            int maxHeight = root && anchorBounds.Top - available.Top > rowHeight
                ? anchorBounds.Top - available.Top : available.Height;
            int height = Math.Min(maxHeight, Math.Min(Math.Max(1, children.Length), 14) * rowHeight + 8);
            int maxTitle = Math.Max(184, Font.Height * 15);
            int textWidth = children.Select(item => MeasureTitle(FitTitle(item.Title, maxTitle)))
                .DefaultIfEmpty(MeasureTitle("此目录为空")).Max();
            int scrollWidth = children.Length * rowHeight + 8 > height ? SystemInformation.VerticalScrollBarWidth : 0;
            int rowDecorationWidth = (int)Math.Ceiling(46 * DeviceDpi / 96F);
            int width = Math.Min(available.Width, Math.Max(94, textWidth + rowDecorationWidth + 8 + scrollWidth));
            if (width < 1 || height < 1) return;

            var popup = new FolderPopup(anchor, parent)
            {
                Font = Font,
                AccessibleName = ((CommandShortcut)anchor.Tag).Title,
                Size = new Size(width, height)
            };
            int x = root ? anchorBounds.Left : anchorBounds.Right - 1;
            if (!root && x + width > available.Right) x = anchorBounds.Left - width + 1;
            int y = root ? anchorBounds.Top - height : anchorBounds.Top;
            popup.Location = new Point(Math.Max(available.Left, Math.Min(x, available.Right - width)),
                Math.Max(available.Top, Math.Min(y, available.Bottom - height)));
            int itemWidth = Math.Max(1, width - 8 - scrollWidth);

            foreach (var entry in children)
            {
                var row = Ui.Button(FitTitle(entry.Title, Math.Min(maxTitle, itemWidth - rowDecorationWidth)), ButtonKind.Quiet,
                    entry.IsFolder ? Glyph.Folder : Glyph.Terminal);
                row.TextAlign = ContentAlignment.MiddleLeft;
                row.TextImageRelation = TextImageRelation.ImageBeforeText;
                row.Tag = entry;
                row.AccessibleName = entry.Title;
                row.AccessibleDescription = entry.IsFolder ? "快捷命令目录" : "执行快捷命令";
                hints.SetToolTip(row, EntryTooltip(entry, showCommandContent));
                BindFolderRow(popup, row, entry);
                popup.AddRow(row, itemWidth, rowHeight);
            }
            if (children.Length == 0)
            {
                var empty = Ui.Label("此目录为空", Ui.Muted);
                empty.AutoSize = false;
                popup.AddRow(empty, itemWidth, rowHeight);
            }

            BindFolderDrop(popup, popup);
            BindFolderDrop(popup.Scroller, popup);
            popup.Scroller.Scroll += delegate
            {
                int depth = folderPopups.IndexOf(popup);
                if (depth >= 0) CloseFolderPopups(depth + 1);
            };
            folderPopups.Add(popup);
            host.Controls.Add(popup);
            popup.BringToFront();
        }

        private void BindFolderRow(FolderPopup popup, ThemeButton row, CommandShortcut entry)
        {
            Rectangle dragBounds = Rectangle.Empty;
            bool suppressClick = false;
            row.MouseDown += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button != MouseButtons.Left) return;
                suppressClick = false;
                var size = SystemInformation.DragSize;
                var point = row.PointToScreen(args.Location);
                if (!entry.IsFolder)
                    dragBounds = new Rectangle(point.X - size.Width / 2, point.Y - size.Height / 2, size.Width, size.Height);
            };
            row.MouseMove += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button != MouseButtons.Left || dragBounds.IsEmpty || dragBounds.Contains(row.PointToScreen(args.Location))) return;
                suppressClick = true;
                dragBounds = Rectangle.Empty;
                row.Capture = false;
                DragShortcut(row, entry);
            };
            row.MouseUp += delegate(object sender, MouseEventArgs args)
            {
                dragBounds = Rectangle.Empty;
                if (args.Button != MouseButtons.Right) return;
                var at = row.PointToScreen(new Point(row.Width, 0));
                ShowShortcutContext(entry, PointToClient(at), popup.PointToScreen(Point.Empty).X);
            };
            row.Click += delegate
            {
                if (suppressClick) return;
                if (entry.IsFolder) ShowChildFolder(row);
                else if (Insert != null) Insert(entry, true);
            };
            if (entry.IsFolder)
            {
                row.MouseEnter += delegate
                {
                    hoveredChildFolder = row;
                    childFolderHover.Stop();
                    childFolderHover.Start();
                };
                row.MouseLeave += delegate
                {
                    if (hoveredChildFolder != row) return;
                    hoveredChildFolder = null;
                    childFolderHover.Stop();
                };
            }
            row.MouseWheel += delegate(object sender, MouseEventArgs args)
            {
                var current = popup.Scroller.AutoScrollPosition;
                popup.Scroller.AutoScrollPosition = new Point(-current.X, -current.Y - Math.Sign(args.Delta) * row.Height * 3);
                int depth = folderPopups.IndexOf(popup);
                if (depth >= 0) CloseFolderPopups(depth + 1);
                var handled = args as HandledMouseEventArgs;
                if (handled != null) handled.Handled = true;
            };
            BindFolderDrop(row, popup);
        }

        public bool DismissFolder()
        {
            if (folderAnchor == null) return false;
            CloseFolder();
            return true;
        }

        private void CloseFolder()
        {
            folderHover.Stop();
            folderLeave.Stop();
            childFolderHover.Stop();
            hoveredChildFolder = null;
            folderAnchor = null;
            CloseFolderPopups(0);
        }

        private void CloseFolderPopups(int start)
        {
            if (start >= folderPopups.Count) return;
            ClearMenuDrop();
            for (int index = folderPopups.Count - 1; index >= start; index--)
            {
                var popup = folderPopups[index];
                folderPopups.RemoveAt(index);
                foreach (var row in popup.Items) hints.SetToolTip(row, "");
                popup.Dispose();
            }
        }

        private sealed class FolderPopup : ThemeFrame
        {
            public readonly ThemeButton AnchorButton;
            public readonly Guid Folder;
            public readonly List<ThemeButton> Items = new List<ThemeButton>();
            public readonly Panel Scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Ui.Field };

            public FolderPopup(ThemeButton anchor, Guid folder)
            {
                AnchorButton = anchor;
                Folder = folder;
                Name = "CommandShortcutFolderPopup";
                Padding = new Padding(4);
                Controls.Add(Scroller);
            }

            public void AddRow(Control row, int width, int height)
            {
                row.Bounds = new Rectangle(0, Scroller.Controls.Count * height, width, height);
                Scroller.Controls.Add(row);
                var button = row as ThemeButton;
                if (button != null) Items.Add(button);
            }

            public ThemeButton ItemAt(Point screen)
            {
                Point position = Scroller.PointToClient(screen);
                if (!Scroller.ClientRectangle.Contains(position)) return null;
                return Scroller.GetChildAtPoint(position) as ThemeButton;
            }
        }

        private void RequestBackgroundMenu(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
                ShowShortcutContext(null, PointToClient(((Control)sender).PointToScreen(e.Location)));
        }

        private void ShowShortcutContext(CommandShortcut entry, Point at, int? folderLeft = null)
        {
            if (CreateContextMenu == null || IsDisposed) return;
            if (folderContext != null) folderContext.Close();
            var menu = CreateContextMenu(entry);
            menu.Font = Font;
            if (folderLeft.HasValue)
            {
                folderContext = menu;
                var point = PointToScreen(at);
                int width = menu.GetPreferredSize(Size.Empty).Width;
                var workArea = Screen.FromPoint(point).WorkingArea;
                if (point.X + width > workArea.Right)
                    at = PointToClient(new Point(Math.Max(workArea.Left, folderLeft.Value - width), point.Y));
            }
            menu.Closed += delegate
            {
                if (folderContext == menu)
                {
                    folderContext = null;
                    folderLastInside = Environment.TickCount;
                    if (folderAnchor != null) folderLeave.Start();
                }
                if (IsHandleCreated && !IsDisposed && !Disposing) BeginInvoke(new Action(menu.Dispose));
                else menu.Dispose();
            };
            menu.Show(this, at);
        }

        private void DragShortcut(Control source, CommandShortcut entry)
        {
            dragging = entry;
            folderHover.Stop();
            lastDragRowScroll = Environment.TickCount;
            var data = new DataObject();
            data.SetData(DragFormat, false, entry.Id.ToString("N"));
            try { source.DoDragDrop(data, DragDropEffects.Move); }
            finally
            {
                dragging = null;
                StopTrackingDrop();
                folderLastInside = Environment.TickCount;
                if (folderAnchor != null) folderLeave.Start();
            }
        }

        private void BindFolderDrop(Control surface, FolderPopup popup)
        {
            surface.AllowDrop = true;
            surface.DragEnter += (sender, e) => TrackFolderDrop(popup, e);
            surface.DragOver += (sender, e) => TrackFolderDrop(popup, e);
            surface.DragLeave += delegate { StopTrackingDrop(); };
            surface.DragDrop += delegate(object sender, DragEventArgs e)
            {
                if (!IsOwnDrag(e) || dragging.IsFolder) return;
                var point = new Point(e.X, e.Y);
                var row = popup.ItemAt(point);
                var entry = row == null ? null : (CommandShortcut)row.Tag;
                int y = row == null ? 0 : row.PointToClient(point).Y;
                e.Effect = DragDropEffects.Move;
                if (IsSubfolderCenter(row, entry, y)) PostMove(entry.Id, null, false);
                else PostMove(popup.Folder, entry == null ? (Guid?)null : entry.Id, row != null && y >= row.Height / 2);
            };
        }

        private static bool IsSubfolderCenter(ThemeButton row, CommandShortcut entry, int y)
        {
            return entry != null && entry.IsFolder && y >= row.Height / 4 && y < row.Height - row.Height / 4;
        }

        private void TrackFolderDrop(FolderPopup popup, DragEventArgs e)
        {
            if (!IsOwnDrag(e) || dragging.IsFolder) { e.Effect = DragDropEffects.None; return; }
            dragScroll.Stop();
            marker.Visible = false;
            e.Effect = DragDropEffects.Move;
            var point = new Point(e.X, e.Y);
            var row = popup.ItemAt(point);
            var entry = row == null ? null : (CommandShortcut)row.Tag;
            if (menuDropItem != row)
            {
                ClearMenuDrop();
                menuDropItem = row;
                if (row != null) row.Active = true;
            }
            bool into = row != null && IsSubfolderCenter(row, entry, row.PointToClient(point).Y);
            ScheduleDragFolder(null, into ? row : null);
        }

        private void ClearMenuDrop()
        {
            if (menuDropItem != null) menuDropItem.Active = false;
            menuDropItem = null;
        }

        private void ScheduleDragFolder(Control button, ThemeButton item)
        {
            if (dragFolderButton == button && dragFolderItem == item) return;
            dragFolderButton = button;
            dragFolderItem = item;
            dragFolderHover.Stop();
            if (button != null || item != null) dragFolderHover.Start();
        }

        private void PostMove(Guid parent, Guid? anchor, bool after)
        {
            Guid source = dragging.Id;
            StopTrackingDrop();
            if (anchor == source) return;
            BeginInvoke(new Action(delegate { if (Moved != null) Moved(source, parent, anchor, after); }));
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
                var point = ContentPoint(viewport.PointToClient(new Point(e.X, e.Y)));
                var folder = FindDropFolder(point);
                e.Effect = DragDropEffects.Move;
                if (folder != null) PostMove(((CommandShortcut)folder.Tag).Id, null, false);
                else
                {
                    var anchor = point.X < 0 ? null : FindAnchor(point);
                    PostMove(Guid.Empty, anchor == null ? (Guid?)null : ((CommandShortcut)anchor.Tag).Id, false);
                }
            };
        }

        private bool IsOwnDrag(DragEventArgs e)
        {
            return dragging != null && (e.AllowedEffect & DragDropEffects.Move) != 0 &&
                e.Data != null && e.Data.GetDataPresent(DragFormat, false) &&
                String.Equals(e.Data.GetData(DragFormat, false) as string, dragging.Id.ToString("N"), StringComparison.Ordinal);
        }

        private void TrackDrop(object sender, DragEventArgs e)
        {
            if (!IsOwnDrag(e)) { e.Effect = DragDropEffects.None; return; }
            dragPoint = viewport.PointToClient(new Point(e.X, e.Y));
            e.Effect = DragDropEffects.Move;
            ShowMarker(ContentPoint(dragPoint));
            int height = commandViewport.Height;
            int verticalEdge = RowHeight / 3;
            int horizontal = HasHorizontalOverflow ? EdgeDirection(dragPoint.X, AvailableWidth, 25) : 0;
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

        private ThemeButton FindDropFolder(Point point)
        {
            if (dragging == null || dragging.IsFolder) return null;
            return buttons.FirstOrDefault(button => ((CommandShortcut)button.Tag).IsFolder &&
                Rectangle.Inflate(button.Bounds, -Math.Min(16, button.Width / 5), 0).Contains(point));
        }

        private void ShowMarker(Point point)
        {
            ClearMenuDrop();
            var folder = FindDropFolder(point);
            ScheduleDragFolder(folder, null);
            if (folder != null)
            {
                marker.SetBounds(folder.Left, folder.Bottom - 2, folder.Width, 2);
                marker.BringToFront();
                marker.Visible = true;
                return;
            }
            var anchor = FindAnchor(point);
            var last = buttons.LastOrDefault();
            if (last == null) return;
            marker.Width = 2;
            marker.Height = (anchor ?? last).Height;
            marker.Location = new Point(Math.Max(0, anchor == null ? last.Right + 2 : anchor.Left - 3), (anchor ?? last).Top);
            marker.BringToFront();
            marker.Visible = true;
        }

        private void StopTrackingDrop()
        {
            dragScroll.Stop();
            marker.Visible = false;
            ScheduleDragFolder(null, null);
            ClearMenuDrop();
        }

        private void ScrollWheel(object sender, MouseEventArgs e)
        {
            if (Rows > 2 && (ModifierKeys & Keys.Shift) == 0)
                SetRowScroll(rowScroll.Value - Math.Sign(e.Delta));
            else if (HasHorizontalOverflow)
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
            if (IsDisposed || Disposing) return;
            int width = AvailableWidth;
            int perRow = commandsPerRow == 0 ? Math.Max(1, buttons.Length) : Math.Min(commandsPerRow, Math.Max(1, buttons.Length));
            int padding = Math.Max(16, Font.Height + 2);
            int maximumWidth = Math.Max(135, Font.Height * 9);
            int left = 0;
            stripWidth = 0;
            for (int index = 0; index < buttons.Length; index++)
            {
                if (index % perRow == 0) left = 0;
                var button = buttons[index];
                var entry = (CommandShortcut)button.Tag;
                int iconSpace = entry.IsFolder ? Math.Max(24, Font.Height + 8) : 0;
                string title = FitTitle(entry.Title, maximumWidth - padding - iconSpace);
                if (button.Text != title) button.Text = title;
                button.Width = Math.Min(maximumWidth, Math.Max(MinimumButtonWidth, MeasureTitle(title) + padding + iconSpace));
                button.Left = left;
                stripWidth = Math.Max(stripWidth, button.Right);
                left = button.Right + 5;
            }
            int scrollHeight = HasHorizontalOverflow ? HorizontalBarHeight : 0;
            scroll.Maximum = Math.Max(0, stripWidth - 1);
            scroll.LargeChange = width;
            rowScroll.Visible = Rows > 2;
            rowScroll.Maximum = Rows - 1;
            int height = Math.Max(0, viewport.ClientSize.Height - scrollHeight);
            commandViewport.SetBounds(0, 0, width, height);
            rowScroll.SetBounds(width, 0, rowScroll.Width, height);
            scroll.SetBounds(0, height, width, HorizontalBarHeight);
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
            UpdateScrollBarVisibility();
            int preferred = ToolbarHeight;
            if (preferred != previousToolbarHeight)
            {
                previousToolbarHeight = preferred;
                if (PreferredHeightChanged != null) PreferredHeightChanged();
            }
        }

        private void UpdateScrollBarVisibility()
        {
            if (IsDisposed || Disposing) return;
            bool canScroll = Visible && HasHorizontalOverflow;
            scrollHover.Enabled = canScroll;
            scroll.Visible = canScroll && (scroll.Capture || viewport.RectangleToScreen(viewport.ClientRectangle).Contains(MousePosition));
        }

        private int MeasureTitle(string text)
        {
            return TextRenderer.MeasureText(text, Font, new Size(32768, 32768), Ui.TextFlags & ~TextFormatFlags.EndEllipsis).Width;
        }

        internal static string EntryTooltip(CommandShortcut entry, bool showContent)
        {
            if (!showContent || entry.IsFolder) return entry.Title;
            if (entry.ForAuthentication) return entry.Title + "\r\n发送密码并回车";

            string content = (entry.Command ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
            string hint = entry.StartsAutomatically ? "\r\n点击后自动执行" : "";
            return entry.Title + "\r\n" + content + hint;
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
            if (disposing)
            {
                if (folderContext != null) folderContext.Dispose();
                CloseFolder();
                folderHover.Dispose();
                childFolderHover.Dispose();
                folderLeave.Dispose();
                dragScroll.Dispose();
                scrollHover.Dispose();
                dragFolderHover.Dispose();
                hints.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

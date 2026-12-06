using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace SuperTerm
{
    internal enum SessionTabState { Idle, Busy, Ready, Disconnected }

    [Flags]
    internal enum SessionTabDisplay { None = 0, Numbers = 1, Status = 2, Default = Numbers | Status }

    internal sealed class SessionTabs : UserControl
    {
        private readonly Panel bar = new Panel { Dock = DockStyle.Top, BackColor = Ui.Panel };
        private readonly PaneLayout content = new PaneLayout { Dock = DockStyle.Fill };
        private readonly ThemeButton add = Ui.Button("", ButtonKind.Caption, Glyph.Plus);
        private readonly ThemeButton more = Ui.Button("", ButtonKind.Caption, Glyph.Chevron);
        private readonly ToolTip hints = new ToolTip();
        private readonly List<TabHeader> headers = new List<TabHeader>();
        private TabHeader selected;
        private TabHeader dragged;
        private Panel dropStrip;
        private TileStrip mergeTarget;
        private TabHeader mergeHeader;
        private TileStrip newTabGroup;
        private int dropBefore = -1, dropMarker;
        private PaneArrangement arrangement;
        private SessionTabDisplay display = SessionTabDisplay.Default;

        public event Action AddRequested;
        public event Action<Control, Point, Action<Action>> ShellRequested;
        public event Action<Panel> CloseRequested;
        public event Action<Panel, Point> MenuRequested;
        public event Action SelectionChanged;

        public SessionTabDisplay Display
        {
            get { return display; }
            set
            {
                if (display == value) return;
                display = value;
                foreach (var header in headers) UpdateLabel(header);
                LayoutHeaders();
                RefreshPages();
            }
        }

        public SessionTabs()
        {
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            bar.Height = 30;
            ConfigureStrip(bar, add, more);
            Controls.Add(content);
            Controls.Add(bar);
            bar.SizeChanged += delegate
            {
                LayoutHeaders();
                if (arrangement != PaneArrangement.Single)
                    foreach (var group in Groups()) LayoutTileStrip(group);
            };
            FontChanged += delegate { LayoutHeaders(); };
            HandleCreated += delegate { LayoutHeaders(); };
        }

        public Panel SelectedTab
        {
            get { return selected == null ? null : selected.Page; }
            set
            {
                var next = headers.Find(header => header.Page == value);
                if (next == selected) return;
                if (selected != null) selected.MarkSelected(false);
                selected = next;
                if (selected != null)
                {
                    selected.MarkSelected(true);
                    if (selected.Group != null) selected.Group.Current = selected;
                }
                RefreshPages();
                LayoutHeaders();
                if (SelectionChanged != null) SelectionChanged();
            }
        }

        public void AddSession(PaneLayout page)
        {
            var header = new TabHeader(page);
            header.Label.Click += delegate { SelectPage(page); };
            header.Close.Click += delegate { if (CloseRequested != null) CloseRequested(page); };
            MouseEventHandler openMenu = delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Right && MenuRequested != null)
                    MenuRequested(page, PointToClient(((Control)sender).PointToScreen(e.Location)));
            };
            header.Label.MouseUp += openMenu;
            header.Close.MouseUp += openMenu;
            MouseEventHandler wheel = delegate(object sender, MouseEventArgs e)
            {
                if (header.Group != null && header.Parent == header.Group) ScrollTileStrip(header.Group, e);
            };
            header.Label.MouseWheel += wheel;
            header.Close.MouseWheel += wheel;
            header.Label.DragStarted += delegate
            {
                dragged = header;
                try { header.Label.DoDragDrop(header, DragDropEffects.Move); }
                finally { dragged = null; ClearDropMarker(); }
            };
            BindDropTarget(header);
            BindDropTarget(header.Label);
            BindDropTarget(header.Close);
            page.TextChanged += PageTitleChanged;
            hints.SetToolTip(header.Close, "关闭标签");
            header.Number = headers.Count + 1;
            UpdateLabel(header);
            headers.Add(header);
            if (arrangement != PaneArrangement.Single)
            {
                header.Group = newTabGroup ?? NewGroup(header);
                if (newTabGroup != null)
                {
                    headers.RemoveAt(headers.Count - 1);
                    headers.Insert(headers.FindLastIndex(item => item.Group == newTabGroup) + 1, header);
                    Renumber();
                }
            }
            bar.Controls.Add(header);
            page.Hide();
            content.Controls.Add(page);
            SelectedTab = page;
        }

        public void RemoveSession(PaneLayout page)
        {
            int index = headers.FindIndex(item => item.Page == page);
            if (index < 0) return;
            var header = headers[index];
            headers.RemoveAt(index);
            var group = header.Group;
            if (group != null && group.Current == header)
                group.Current = headers.FirstOrDefault(item => item.Group == group);
            if (selected == header)
                SelectedTab = group != null && group.Current != null ? group.Current.Page :
                    headers.Count == 0 ? null : headers[Math.Min(index, headers.Count - 1)].Page;
            content.Controls.Remove(page);
            page.SetTabStrip(null);
            page.TextChanged -= PageTitleChanged;
            hints.SetToolTip(header.Label, null);
            hints.SetToolTip(header.Close, null);
            header.Dispose();
            if (group != null && group.Current == null) group.Dispose();
            Renumber();
            if (arrangement != PaneArrangement.Single && headers.Count <= 1) Arrange(PaneArrangement.Single);
            else
            {
                LayoutHeaders();
                RefreshPages();
            }
        }

        public PaneArrangement Arrangement { get { return arrangement; } }
        public bool UpdatingPages { get; private set; }
        public int Count { get { return headers.Count; } }
        public int NumberOf(PaneLayout page)
        {
            var header = headers.Find(item => item.Page == page);
            return header == null ? 0 : header.Number;
        }
        public int VisiblePaneCount
        {
            get { return content.Panes.Sum(page => ((PaneLayout)page).PaneCount); }
        }

        public void Arrange(PaneArrangement next)
        {
            var oldGroups = Groups();
            if (next == PaneArrangement.Single)
            {
                foreach (var header in headers) header.Group = null;
            }
            else if (arrangement == PaneArrangement.Single)
            {
                foreach (var header in headers) header.Group = NewGroup(header);
            }
            arrangement = next;
            RefreshPages();
            if (next == PaneArrangement.Single)
                foreach (var group in oldGroups) group.Dispose();
            LayoutHeaders();
        }

        public bool CanMoveToOwnGroup(PaneLayout page)
        {
            var header = headers.Find(item => item.Page == page);
            return header != null && header.Group != null &&
                headers.Any(item => item != header && item.Group == header.Group);
        }

        public void MoveToOwnGroup(PaneLayout page)
        {
            if (!CanMoveToOwnGroup(page)) return;
            var header = headers.Find(item => item.Page == page);
            var original = header.Group;
            header.Page.SetTabStrip(null);
            headers.Remove(header);
            if (original.Current == header) original.Current = headers.First(item => item.Group == original);
            int position = headers.FindLastIndex(item => item.Group == original);
            header.Group = NewGroup(header);
            headers.Insert(position + 1, header);
            Renumber();
            if (SelectedTab == page) RefreshPages();
            else SelectPage(page);
            LayoutHeaders();
        }

        private TileStrip[] Groups()
        {
            return headers.Select(header => header.Group).Where(group => group != null).Distinct().ToArray();
        }

        private TileStrip NewGroup(TabHeader header)
        {
            var group = new TileStrip { Current = header, Height = bar.Height };
            ConfigureStrip(group, group.Add, group.More);
            group.SizeChanged += delegate { LayoutTileStrip(group); };
            group.Scrollbar.ValueChanged += delegate
            {
                if (group.UpdatingScroll) return;
                group.FirstVisible = group.Scrollbar.Value;
                LayoutTileStrip(group);
            };
            group.MouseWheel += delegate(object sender, MouseEventArgs e) { ScrollTileStrip(group, e); };
            return group;
        }

        public void RefreshPages()
        {
            if (UpdatingPages) return;
            UpdatingPages = true;
            try { LayoutPages(); }
            finally { UpdatingPages = false; }
        }

        private void LayoutPages()
        {
            if (selected == null)
            {
                bar.Show();
                content.SetTiles(new Panel[0], PaneArrangement.Single);
                return;
            }
            var visible = new List<Panel>();
            var groups = Groups();
            if (arrangement == PaneArrangement.Single) visible.Add(selected.Page);
            else
            {
                int active = Array.IndexOf(groups, selected.Group);
                int start = 0, used = 0;
                for (int i = 0; i < groups.Length; i++)
                {
                    int weight = groups[i].Current.Page.PaneCount;
                    if (used + weight > PaneLayout.MaxPanes)
                    {
                        if (i > active) break;
                        while (used + weight > PaneLayout.MaxPanes && start < i)
                            used -= groups[start++].Current.Page.PaneCount;
                    }
                    used += weight;
                }
                used = 0;
                for (int i = start; i < groups.Length; i++)
                {
                    var page = groups[i].Current.Page;
                    used += page.PaneCount;
                    if (used > PaneLayout.MaxPanes) break;
                    visible.Add(page);
                }
            }
            content.SuspendLayout();
            try
            {
                bool tiled = arrangement != PaneArrangement.Single;
                bar.Visible = !tiled;
                foreach (var header in headers)
                    if (!tiled || !visible.Contains(header.Page)) header.Page.SetTabStrip(null);
                foreach (var header in headers)
                {
                    bool showing = visible.Contains(header.Page);
                    bool showGroup = tiled && visible.Contains(header.Group.Current.Page);
                    Panel strip = showGroup ? header.Group : bar;
                    if (header.Parent != strip) strip.Controls.Add(header);
                    if (showing && tiled) header.Page.SetTabStrip(header.Group);
                    header.Page.Visible = showing;
                }
                content.SetTiles(visible.ToArray(), arrangement);
                if (tiled)
                    foreach (var group in groups) LayoutTileStrip(group);
            }
            finally { content.ResumeLayout(); }
        }

        private void ConfigureStrip(Panel strip, ThemeButton newTab, ThemeButton allTabs)
        {
            strip.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (var line = new Pen(Ui.Line))
                    e.Graphics.DrawLine(line, 0, strip.Height - 1, strip.Width, strip.Height - 1);
                if (strip == mergeTarget)
                    using (var line = new Pen(Ui.Accent, 3))
                        e.Graphics.DrawLine(line, 0, strip.Height - 2, strip.Width, strip.Height - 2);
                else if (strip == dropStrip && dropBefore >= 0)
                    using (var line = new Pen(Ui.Accent, 2))
                        e.Graphics.DrawLine(line, dropMarker, 3, dropMarker, strip.Height - 3);
            };
            newTab.AccessibleName = "新建标签";
            allTabs.AccessibleName = "所有标签";
            hints.SetToolTip(newTab, "新建标签 (Ctrl+Shift+T)，右键选择本地 Shell");
            newTab.MouseUp += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Right || ShellRequested == null) return;
                ShellRequested(newTab, new Point(0, newTab.Height), open =>
                {
                    newTabGroup = strip as TileStrip;
                    try { open(); }
                    finally { newTabGroup = null; }
                });
            };
            hints.SetToolTip(allTabs, "所有标签");
            newTab.Click += delegate
            {
                newTabGroup = strip as TileStrip;
                try { if (AddRequested != null) AddRequested(); }
                finally { newTabGroup = null; }
            };
            allTabs.Click += ShowTabs;
            strip.Controls.Add(newTab);
            strip.Controls.Add(allTabs);
            BindDropTarget(strip);
            BindDropTarget(newTab);
            BindDropTarget(allTabs);
        }

        public void BindTerminalDropTarget(Control control, PaneLayout page)
        {
            control.AllowDrop = true;
            control.DragEnter += delegate(object sender, DragEventArgs e) { PreviewMerge(page, e); };
            control.DragOver += delegate(object sender, DragEventArgs e) { PreviewMerge(page, e); };
            control.DragLeave += delegate { ClearDropMarker(); };
            control.DragDrop += delegate(object sender, DragEventArgs e)
            {
                if (!IsTabDrag(e)) return;
                PreviewMerge(page, e);
                if (mergeTarget != null) MergeDraggedTab();
            };
        }

        private bool IsTabDrag(DragEventArgs e)
        {
            return dragged != null && (e.AllowedEffect & DragDropEffects.Move) != 0 && e.Data != null &&
                e.Data.GetDataPresent(typeof(TabHeader)) && ReferenceEquals(e.Data.GetData(typeof(TabHeader)), dragged);
        }

        private void PreviewMerge(PaneLayout page, DragEventArgs e)
        {
            if (!IsTabDrag(e)) return;
            var header = headers.Find(item => item.Page == page);
            var target = header == null ? null : header.Group;
            if (target == null || target == dragged.Group)
            {
                e.Effect = DragDropEffects.None;
                ClearDropMarker();
                return;
            }
            if (mergeTarget != target)
            {
                ClearDropMarker();
                mergeTarget = target;
                target.BackColor = Ui.Hover;
                target.Invalidate();
            }
            e.Effect = DragDropEffects.Move;
        }

        private void MergeDraggedTab()
        {
            var header = dragged;
            var destination = mergeTarget;
            ClearDropMarker();
            var source = header.Group;
            header.Page.SetTabStrip(null);
            headers.Remove(header);
            int index = headers.FindLastIndex(item => item.Group == destination);
            headers.Insert(index + 1, header);
            header.Group = destination;
            if (source.Current == header)
                source.Current = headers.FirstOrDefault(item => item.Group == source);
            destination.Current = header;
            if (source.Current == null)
            {
                destination.Controls.Add(header);
                source.Dispose();
            }
            Renumber();
            if (SelectedTab == header.Page) RefreshPages();
            SelectPage(header.Page);
        }

        private void BindDropTarget(Control target)
        {
            target.AllowDrop = true;
            target.DragEnter += PreviewDrop;
            target.DragOver += PreviewDrop;
            target.DragLeave += delegate { ClearDropMarker(); };
            target.DragDrop += delegate(object sender, DragEventArgs e)
            {
                PreviewDrop(sender, e);
                if (e.Effect == DragDropEffects.Move)
                {
                    if (mergeHeader != null) MergeFromTabBar();
                    else if (mergeTarget != null) MergeDraggedTab();
                    else MoveTab(dragged, dropBefore);
                }
                ClearDropMarker();
            };
        }

        private void PreviewDrop(object sender, DragEventArgs e)
        {
            if (!IsTabDrag(e))
            {
                e.Effect = DragDropEffects.None;
                ClearDropMarker();
                return;
            }
            var strip = FindStrip((Control)sender);
            if (strip == null)
            {
                e.Effect = DragDropEffects.None;
                ClearDropMarker();
                return;
            }
            var group = strip as TileStrip;
            var point = strip.PointToClient(new Point(e.X, e.Y));
            if (strip == bar && arrangement == PaneArrangement.Single)
            {
                var tab = headers.FirstOrDefault(item => item != dragged && item.Visible &&
                    item.Parent == bar && item.Bounds.Contains(point));
                if (tab != null && IsMergeCenter(tab, point.X))
                {
                    if (mergeHeader != tab)
                    {
                        ClearDropMarker();
                        mergeHeader = tab;
                        tab.MergePreview = true;
                        tab.Invalidate();
                    }
                    e.Effect = DragDropEffects.Move;
                    return;
                }
            }
            if (group != null && group != dragged.Group)
            {
                var tab = headers.FirstOrDefault(item => item.Parent == group && item.Visible && item.Bounds.Contains(point));
                if (headers.Count(item => item.Group == group) > 1 || headers.Count(item => item.Group == dragged.Group) > 1 ||
                    tab == null || IsMergeCenter(tab, point.X))
                {
                    PreviewMerge(group.Current.Page, e);
                    return;
                }
            }
            if (mergeTarget != null || mergeHeader != null) ClearDropMarker();
            if (dropStrip != strip) ClearDropMarker();
            dropStrip = strip;
            dropBefore = -1;
            for (int i = 0; i < headers.Count; i++)
            {
                var header = headers[i];
                if (header.Parent != strip || !header.Visible) continue;
                if (point.X < header.Left + header.Width / 2)
                {
                    dropBefore = i;
                    dropMarker = header.Left - 2;
                    break;
                }
                dropBefore = i + 1;
                dropMarker = header.Right + 1;
            }
            e.Effect = dropBefore >= 0 ? DragDropEffects.Move : DragDropEffects.None;
            strip.Invalidate();
        }

        private static bool IsMergeCenter(TabHeader tab, int x)
        {
            int edge = Math.Min(16, Math.Max(8, tab.Width / 5));
            return x >= tab.Left + edge && x < tab.Right - edge;
        }

        private void MergeFromTabBar()
        {
            var target = mergeHeader;
            ClearDropMarker();
            foreach (var header in headers) header.Group = NewGroup(header);
            arrangement = PaneArrangement.SideBySide;
            mergeTarget = target.Group;
            MergeDraggedTab();
        }

        private Panel FindStrip(Control control)
        {
            for (; control != null; control = control.Parent)
                if (control == bar || control is TileStrip) return (Panel)control;
            return null;
        }

        private void ClearDropMarker()
        {
            dropBefore = -1;
            if (mergeHeader != null)
            {
                mergeHeader.MergePreview = false;
                mergeHeader.Invalidate();
                mergeHeader = null;
            }
            if (mergeTarget != null)
            {
                mergeTarget.BackColor = Ui.Panel;
                mergeTarget.Invalidate();
                mergeTarget = null;
            }
            if (dropStrip == null) return;
            dropStrip.Invalidate();
            dropStrip = null;
        }

        private void MoveTab(TabHeader header, int before)
        {
            int from = headers.IndexOf(header);
            if (from < 0 || before < 0 || before > headers.Count) return;
            int to = before > from ? before - 1 : before;
            if (from == to) return;
            headers.RemoveAt(from);
            headers.Insert(to, header);
            Renumber();
            LayoutHeaders();
            RefreshPages();
        }

        private void Renumber()
        {
            for (int i = 0; i < headers.Count; i++)
            {
                headers[i].Number = i + 1;
                UpdateLabel(headers[i]);
            }
        }

        public bool SelectRelative(int step)
        {
            if (headers.Count < 2) return false;
            int index = headers.IndexOf(selected);
            SelectedTab = headers[(index + step + headers.Count) % headers.Count].Page;
            return true;
        }

        public bool SelectNumber(int number)
        {
            if (number < 1 || number > headers.Count) return false;
            SelectPage(headers[number - 1].Page);
            return true;
        }

        public bool ShowTabSwitcher(Form owner)
        {
            if (headers.Count == 0) return false;
            using (var dialog = new SessionTabSwitcher(headers.Select(header => (Panel)header.Page).ToArray(), SelectedTab))
            {
                if (dialog.ShowDialog(owner) == DialogResult.OK && headers.Any(header => header.Page == dialog.SelectedPage))
                    SelectPage(dialog.SelectedPage);
            }
            return true;
        }

        private void SelectPage(Panel page)
        {
            if (SelectedTab == page && SelectionChanged != null) SelectionChanged();
            else SelectedTab = page;
        }

        public void SetState(Panel page, SessionTabState state)
        {
            var header = headers.Find(item => item.Page == page);
            if (header == null || header.Label.State == state) return;
            header.Label.State = state;
            UpdateLabel(header);
        }

        private void PageTitleChanged(object sender, EventArgs e)
        {
            var header = headers.Find(item => item.Page == sender);
            if (header == null) return;
            UpdateLabel(header);
            LayoutHeaders();
            if (header.Group != null) LayoutTileStrip(header.Group);
        }

        private void UpdateLabel(TabHeader header)
        {
            string state = header.Label.State == SessionTabState.Ready ? "就绪" :
                header.Label.State == SessionTabState.Busy ? "处理中" :
                header.Label.State == SessionTabState.Disconnected ? "已断开" : "未连接";
            bool showNumber = (display & SessionTabDisplay.Numbers) != 0;
            header.Label.Text = showNumber ? header.Number + "  " + header.Page.Text : header.Page.Text;
            header.Label.ShowStatus = (display & SessionTabDisplay.Status) != 0;
            header.Label.AccessibleName = header.Label.Text;
            header.Label.AccessibleDescription = state;
            header.Close.AccessibleName = "关闭 " + header.Page.Text;
            hints.SetToolTip(header.Label, header.Page.Text + " · " + state);
            header.Label.Invalidate();
        }

        private void LayoutHeaders()
        {
            if (!IsHandleCreated || !bar.Visible) return;
            float scale;
            using (Graphics graphics = bar.CreateGraphics()) scale = graphics.DpiX / 96f;
            int buttonWidth = (int)Math.Round(26 * scale);
            int spacing = (int)Math.Round(3 * scale);
            int height = Math.Max(1, bar.Height - spacing - 1);
            int[] widths = new int[headers.Count];
            int total = spacing;
            for (int i = 0; i < headers.Count; i++)
            {
                widths[i] = HeaderWidth(headers[i], scale);
                total += widths[i] + spacing;
            }

            bool overflow = total + buttonWidth + spacing > bar.Width && headers.Count > 0;
            int limit = Math.Max(0, bar.Width - (overflow ? 2 : 1) * (buttonWidth + spacing));
            int start = 0;
            int selectedIndex = headers.IndexOf(selected);
            if (overflow && selectedIndex >= 0)
            {
                int needed = spacing;
                for (int i = 0; i <= selectedIndex; i++) needed += widths[i] + spacing;
                while (needed > limit && start < selectedIndex) needed -= widths[start++] + spacing;
            }

            int left = spacing;
            bar.SuspendLayout();
            try
            {
                bool rowFull = false;
                for (int i = 0; i < headers.Count; i++)
                {
                    var header = headers[i];
                    int width = i == selectedIndex ? Math.Min(widths[i], limit - left) : widths[i];
                    bool fits = !rowFull && i >= start && width > 0 && left + width <= limit;
                    header.Visible = fits;
                    if (!fits)
                    {
                        if (i >= start) rowFull = true;
                        continue;
                    }
                    header.SetBounds(left, spacing, width, height);
                    left += width + spacing;
                }
                add.SetBounds(Math.Min(left, limit), spacing, buttonWidth, height);
                more.SetBounds(add.Right + spacing, spacing, buttonWidth, height);
                more.Visible = overflow;
            }
            finally { bar.ResumeLayout(false); }
            bar.Invalidate();
        }

        private void LayoutTileStrip(TileStrip strip)
        {
            var members = headers.Where(header => header.Parent == strip).ToArray();
            if (members.Length == 0 || !IsHandleCreated || strip.UpdatingScroll) return;
            strip.UpdatingScroll = true;
            try { LayoutTileHeaders(strip, members); }
            finally { strip.UpdatingScroll = false; }
        }

        private void LayoutTileHeaders(TileStrip strip, TabHeader[] members)
        {
            float scale;
            using (Graphics graphics = strip.CreateGraphics()) scale = graphics.DpiX / 96f;
            int spacing = (int)Math.Round(3 * scale);
            int button = (int)Math.Round(26 * scale);
            int minimum = (int)Math.Round(39 * scale);
            int height = Math.Max(1, bar.Height - spacing - 1);
            int available = Math.Max(1, strip.Width - 2 * spacing);
            int[] widths = members.Select(header => HeaderWidth(header, scale)).ToArray();
            int total = widths.Sum() + (members.Length - 1) * spacing;
            bool showMore = (total > available - button - spacing || headers.Any(item => item.Parent == bar)) &&
                available >= minimum + button + spacing;
            int moreSpace = showMore ? button + spacing : 0;
            bool showAdd = available - moreSpace >= minimum + button + spacing;
            int room = available - moreSpace - (showAdd ? button + spacing : 0);
            int current = Array.IndexOf(members, strip.Current);
            int lastStart = members.Length - 1;
            int needed = widths[lastStart];
            while (lastStart > 0 && needed + spacing + widths[lastStart - 1] <= room)
                needed += spacing + widths[--lastStart];
            bool scrolling = total > room && lastStart > 0;
            int first = Math.Min(strip.FirstVisible, lastStart);
            if (strip.LastCurrent != strip.Current && current >= 0)
            {
                if (current < first) first = current;
                int fit = 0;
                for (int index = first; index <= current; index++) fit += widths[index] + spacing;
                while (fit - spacing > room && first < current) fit -= widths[first++] + spacing;
            }
            strip.LastCurrent = strip.Current;
            strip.FirstVisible = scrolling ? Math.Min(first, lastStart) : 0;
            first = strip.FirstVisible;
            int left = spacing;
            int right = spacing + room;
            for (int index = 0; index < members.Length; index++)
            {
                var header = members[index];
                int width = Math.Min(widths[index], right - left);
                bool fits = index >= first && (index == first ? width > 0 : width >= minimum);
                header.Visible = fits;
                if (!fits) continue;
                header.SetBounds(left, spacing, width, height);
                left += width + spacing;
            }
            strip.Add.SetBounds(Math.Min(left, right + spacing), spacing, button, height);
            strip.More.SetBounds(strip.Width - spacing - button, spacing, button, height);
            strip.Add.Visible = showAdd;
            strip.More.Visible = showMore;
            strip.Scrollbar.Maximum = lastStart;
            strip.Scrollbar.Value = first;
            strip.Scrollbar.Visible = scrolling;
            int scrollHeight = scrolling ? SystemInformation.HorizontalScrollBarHeight : 0;
            strip.Scrollbar.SetBounds(spacing, bar.Height, available, scrollHeight);
            if (strip.Height != bar.Height + scrollHeight)
            {
                strip.Height = bar.Height + scrollHeight;
                var parent = strip.Parent;
                if (parent != null && parent.IsHandleCreated)
                    parent.BeginInvoke(new Action(() => { if (!parent.IsDisposed) parent.PerformLayout(); }));
            }
        }

        private static void ScrollTileStrip(TileStrip strip, MouseEventArgs e)
        {
            if (!strip.Scrollbar.Visible || e.Delta == 0) return;
            int step = Math.Max(1, Math.Abs(e.Delta) / SystemInformation.MouseWheelScrollDelta);
            strip.Scrollbar.Value = Math.Max(0, Math.Min(strip.Scrollbar.Maximum,
                strip.Scrollbar.Value - Math.Sign(e.Delta) * step));
            if (e is HandledMouseEventArgs) ((HandledMouseEventArgs)e).Handled = true;
        }

        private static int HeaderWidth(TabHeader header, float scale)
        {
            int textWidth = TextRenderer.MeasureText(header.Label.Text, header.Label.Font, new Size(32768, 32768),
                Ui.TextFlags & ~TextFormatFlags.EndEllipsis).Width;
            int padding = header.Label.ShowStatus ? 57 : 44;
            return Math.Min((int)(216 * scale), Math.Max((int)(80 * scale), textWidth + (int)(padding * scale)));
        }

        private void ShowTabs(object sender, EventArgs e)
        {
            var menu = Ui.FieldMenu(true);
            foreach (var header in headers)
            {
                var page = header.Page;
                var item = new ToolStripMenuItem(header.Label.Text) { Checked = header == selected };
                item.Click += delegate { SelectedTab = page; };
                menu.Items.Add(item);
            }
            menu.Closed += delegate
            {
                if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(menu.Dispose));
                else menu.Dispose();
            };
            var button = (Control)sender;
            menu.Show(button, new Point(0, button.Height));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (var group in Groups())
                    if (group.Parent == null) group.Dispose();
                hints.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class TabHeader : Panel
        {
            public bool MergePreview;
            private bool active;
            public readonly PaneLayout Page;
            public readonly TabLabel Label = new TabLabel { Dock = DockStyle.Fill };
            public readonly ThemeButton Close = Ui.Button("", ButtonKind.Caption, Glyph.Close);
            public TileStrip Group;
            public int Number;

            public TabHeader(PaneLayout page)
            {
                Page = page;
                BackColor = Ui.Panel;
                Close.Dock = DockStyle.Right;
                Close.Width = 24;
                Controls.Add(Label);
                Controls.Add(Close);
                Padding = new Padding(0, 0, 2, 2);
            }

            public void MarkSelected(bool value)
            {
                active = value;
                BackColor = active ? Ui.SelectedFill : Ui.Panel;
                Invalidate(true);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (MergePreview)
                {
                    using (var highlight = new Pen(Ui.Accent, 3))
                        e.Graphics.DrawLine(highlight, 0, Height - 2, Width, Height - 2);
                    return;
                }
                if (!active) return;
                using (var line = new Pen(Ui.Accent, 2))
                    e.Graphics.DrawLine(line, 0, Height - 1, Width, Height - 1);
            }
        }

        private sealed class TileStrip : Panel
        {
            public TabHeader Current;
            public TabHeader LastCurrent;
            public int FirstVisible;
            public bool UpdatingScroll;
            public readonly ThemeButton Add = Ui.Button("", ButtonKind.Caption, Glyph.Plus);
            public readonly ThemeButton More = Ui.Button("", ButtonKind.Caption, Glyph.Chevron);
            public readonly HScrollBar Scrollbar = new HScrollBar { Visible = false, LargeChange = 1, SmallChange = 1,
                AccessibleName = "横向滚动标签" };
            public TileStrip() { BackColor = Ui.Panel; Controls.Add(Scrollbar); }
        }

        private sealed class TabLabel : Button
        {
            private static readonly Color Connected = Color.FromArgb(24, 151, 98);
            private static readonly Color Connecting = Color.FromArgb(185, 118, 34);
            private static readonly Color Idle = Color.FromArgb(141, 154, 169);
            private static readonly Color Disconnected = Color.FromArgb(206, 57, 70);
            public SessionTabState State;
            public bool ShowStatus;
            private bool hover;
            private Rectangle dragBox;
            private bool suppressClick;
            public event Action DragStarted;

            public TabLabel()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                Cursor = Cursors.Hand;
                AccessibleRole = AccessibleRole.PageTab;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var graphics = e.Graphics;
                graphics.Clear(hover ? Ui.Hover : Parent.BackColor);
                float scale = graphics.DpiX / 96f;
                float dot = 7 * scale;
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var color = State == SessionTabState.Ready ? Connected : State == SessionTabState.Busy ? Connecting :
                    State == SessionTabState.Disconnected ? Disconnected : Idle;
                if (ShowStatus)
                {
                    using (var fill = new SolidBrush(color))
                        graphics.FillEllipse(fill, 9 * scale, (Height - dot) / 2f, dot, dot);
                }
                int left = (int)((ShowStatus ? 24 : 11) * scale);
                TextRenderer.DrawText(graphics, Text, Font, new Rectangle(left, 0, Math.Max(1, Width - left), Height), Ui.Ink, Ui.TextFlags);
                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(graphics, Rectangle.Inflate(ClientRectangle, -2, -2));
            }

            protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnMouseDown(MouseEventArgs e)
            {
                suppressClick = false;
                if (e.Button == MouseButtons.Left)
                {
                    Size threshold = SystemInformation.DragSize;
                    dragBox = new Rectangle(e.X - threshold.Width / 2, e.Y - threshold.Height / 2, threshold.Width, threshold.Height);
                }
                base.OnMouseDown(e);
            }
            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (e.Button != MouseButtons.Left || dragBox.IsEmpty || dragBox.Contains(e.Location)) return;
                dragBox = Rectangle.Empty;
                suppressClick = true;
                if (DragStarted != null) DragStarted();
            }
            protected override void OnMouseUp(MouseEventArgs e)
            {
                dragBox = Rectangle.Empty;
                base.OnMouseUp(e);
            }
            protected override void OnClick(EventArgs e)
            {
                if (!suppressClick) base.OnClick(e);
                suppressClick = false;
            }
            protected override void OnKeyDown(KeyEventArgs e)
            {
                suppressClick = false;
                base.OnKeyDown(e);
            }
        }
    }
}

using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace SuperTerm;

internal sealed partial class MainWindow
{
    private readonly Dictionary<TabItem, TerminalSurface> surfaces = new();
    private readonly Dictionary<TabItem, LocalLaunch> launchCommands = new();
    private readonly Dictionary<TabItem, string> localShellPaths = new();
    private readonly Dictionary<TabItem, DockPanel> terminalViews = new();
    private readonly ContentControl terminalWorkspace = new();
    private readonly List<DockPanel> visibleTiles = new();
    private readonly List<TabGroup> tabGroups = new();
    private readonly Dictionary<TabItem, Border> tabSelections = new();
    private readonly Dictionary<TabItem, TabState> tabStates = new();
    private readonly Dictionary<TabItem, Action> updateTabDetails = new();
    private TabArrangement arrangement;
    private TabGroup newTabGroup;
    private bool updatingTabs;
    private LocalDrag<TabItem> terminalTabDrag;
    private Button cancelArrangementButton;
    private const int MaxVisiblePanes = 8;

    private enum TabArrangement { Single, SideBySide, Stacked, Grid }
    private enum TabState { Starting, Ready, Reconnecting, Disconnected }
    private sealed class TabGroup(TabItem tab)
    {
        public List<TabItem> Tabs { get; } = new() { tab };
        public TabItem Selected { get; set; } = tab;
    }
    private sealed record LocalLaunch(string Executable, string[] Arguments);

    private TabItem ActivePane => tabs.SelectedItem as TabItem;
    private static Control SessionIcon(SessionProfile profile) => WorkspaceStyle.ProtocolIcon(profile);

    private void BindTerminalTabs()
    {
        terminalTabDrag = new LocalDrag<TabItem>(this, Safe);
        ((INotifyCollectionChanged)tabs.Items).CollectionChanged += (_, _) =>
        {
            if (updatingTabs) return;
            SyncTabGroups();
            RebuildTerminalWorkspace();
        };
        tabs.SelectionChanged += (_, _) =>
        {
            if (updatingTabs) return;
            UpdateLineCount();
            UpdateConnectionInfo();
            if (ActivePane is not { } tab || !tabSelections.ContainsKey(tab) ||
                terminalViews.GetValueOrDefault(tab)?.GetVisualRoot() != this)
                RebuildTerminalWorkspace();
            else
                UpdateTabSelections();
        };
    }

    private void SyncTabGroups()
    {
        if (arrangement == TabArrangement.Single) return;
        var current = tabs.Items.OfType<TabItem>().ToArray();
        foreach (var group in tabGroups)
        {
            group.Tabs.RemoveAll(tab => !current.Contains(tab));
            if (!group.Tabs.Contains(group.Selected)) group.Selected = group.Tabs.FirstOrDefault();
        }
        tabGroups.RemoveAll(group => group.Tabs.Count == 0);
        foreach (var tab in current.Where(tab => tabGroups.All(group => !group.Tabs.Contains(tab))))
        {
            if (newTabGroup != null && tabGroups.Contains(newTabGroup))
            {
                newTabGroup.Tabs.Add(tab);
                newTabGroup.Selected = tab;
            }
            else tabGroups.Add(new TabGroup(tab));
        }
    }

    private void ActivatePane(TabItem tab)
    {
        if (!terminalViews.TryGetValue(tab, out var view) || !tabs.Items.Contains(tab)) return;
        var surface = surfaces.GetValueOrDefault(tab);
        var group = tabGroups.FirstOrDefault(group => group.Tabs.Contains(tab));
        if (group != null) group.Selected = tab;
        if (tabs.SelectedItem != tab) tabs.SelectedItem = tab;
        if (view.GetVisualRoot() != this) RebuildTerminalWorkspace();
        UpdateTabSelections();
        UpdateLineCount();
        UpdateConnectionInfo();
        if (surface != null)
            Dispatcher.UIThread.Post(() => { if (ActivePane == tab && surface.GetVisualRoot() == this) surface.Focus(); });
    }

    private void RebuildTerminalWorkspace()
    {
        if (updatingTabs) return;
        if (cancelArrangementButton != null)
            cancelArrangementButton.IsVisible = arrangement != TabArrangement.Single;
        foreach (var tile in visibleTiles) tile.Children.Clear();
        visibleTiles.Clear();
        tabSelections.Clear();
        updateTabDetails.Clear();
        terminalWorkspace.Content = null;
        var ordered = tabs.Items.OfType<TabItem>().ToArray();
        var numbers = ordered.Select((tab, index) => (tab, number: index + 1)).ToDictionary(item => item.tab, item => item.number);
        if (arrangement == TabArrangement.Single || tabGroups.Count == 0)
        {
            terminalWorkspace.Content = BuildTile(ordered, ActivePane ?? ordered.FirstOrDefault(), null, numbers);
            return;
        }

        var selectedGroup = tabGroups.FirstOrDefault(group => group.Tabs.Contains(ActivePane));
        if (selectedGroup != null) selectedGroup.Selected = ActivePane;
        int anchor = selectedGroup == null ? 0 : tabGroups.IndexOf(selectedGroup);
        int start = Math.Max(0, anchor - MaxVisiblePanes + 1);
        var tiles = tabGroups.Skip(start).Take(MaxVisiblePanes).ToArray();
        var views = tiles.Select(group => BuildTile(group.Tabs, group.Selected, group, numbers)).ToArray();
        terminalWorkspace.Content = arrangement switch
        {
            TabArrangement.Stacked => SplitViews(views, false),
            TabArrangement.Grid => BuildGrid(views),
            _ => SplitViews(views, true)
        };
    }

    private DockPanel BuildTile(IReadOnlyList<TabItem> items, TabItem selected, TabGroup group, Dictionary<TabItem, int> numbers)
    {
        var tile = new DockPanel();
        visibleTiles.Add(tile);
        var strip = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
        var list = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        foreach (var tab in items) list.Children.Add(BuildTabHeader(tab, numbers[tab]));
        var add = IconButton(WorkspaceStyle.Plus, "新建本地终端（⌘T）", () => OpenLocalInGroup(group));
        add.Margin = new Thickness(3, 0, 2, 0);
        add.Focusable = false;
        var shells = new ContextMenu();
        foreach (string shell in new[] { "/bin/zsh", "/bin/bash", "/bin/sh" })
            shells.Items.Add(Item(System.IO.Path.GetFileName(shell), () => OpenLocalInGroup(group, shell)));
        add.ContextMenu = shells;
        var all = IconButton(WorkspaceStyle.ChevronDown, "所有标签", SwitchTerminal);
        all.Focusable = false;
        DockPanel.SetDock(all, Dock.Right);
        DockPanel.SetDock(add, Dock.Right);
        strip.Children.Add(all);
        strip.Children.Add(add);
        var scroll = new ScrollViewer { Content = list, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        scroll.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            double range = scroll.Extent.Width - scroll.Viewport.Width;
            if (range <= 0 || e.Delta.X != 0 || e.Delta.Y == 0) return;
            scroll.Offset = new Vector(Math.Clamp(scroll.Offset.X - e.Delta.Y * 48, 0, range), 0);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        strip.Children.Add(scroll);
        DockPanel.SetDock(strip, Dock.Top);
        tile.Children.Add(strip);
        if (selected != null && terminalViews.TryGetValue(selected, out var terminal)) tile.Children.Add(terminal);
        if (selected != null && tabSelections.TryGetValue(selected, out var marker))
            Dispatcher.UIThread.Post(() => { if (marker.GetVisualRoot() == this) marker.BringIntoView(); });
        UpdateTabSelections();
        return tile;
    }

    private Control BuildTabHeader(TabItem tab, int number)
    {
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), MinWidth = 95, MaxWidth = 194, MinHeight = 30 };
        var tabTitle = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*"), ColumnSpacing = 5 };
        var protocolIcon = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
        var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
        var titleLabel = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center };
        Add(tabTitle, dot, 0);
        var indexLabel = new TextBlock { Text = number.ToString(), FontSize = 11, Opacity = 0.8,
            VerticalAlignment = VerticalAlignment.Center };
        Add(tabTitle, indexLabel, 1);
        Add(tabTitle, protocolIcon, 2);
        Add(tabTitle, titleLabel, 3);
        var select = new Button { Content = tabTitle, Background = Brushes.Transparent, Padding = new Thickness(6, 4), MinHeight = 29,
            HorizontalAlignment = HorizontalAlignment.Stretch, Focusable = false };
        select.Click += (_, _) => ActivatePane(tab);
        Add(header, select, 0);
        var close = IconButton(WorkspaceStyle.Close, "关闭标签页", () => CloseTerminalTab(tab));
        close.Classes.Clear();
        close.Classes.Add("tab-close");
        close.Focusable = false;
        close.VerticalAlignment = VerticalAlignment.Center;
        Add(header, close, 1);
        var marker = new Border { Child = header, CornerRadius = new CornerRadius(6, 6, 0, 0), BorderThickness = new Thickness(0, 0, 0, 2) };
        tabSelections[tab] = marker;
        void RefreshDetails()
        {
            var (state, color) = TabStatus(tab);
            titleLabel.Text = TabTitle(tab);
            dot.Fill = WorkspaceStyle.Brush(color);
            dot.IsVisible = preferences.ShowTerminalTabStatus;
            indexLabel.IsVisible = preferences.ShowTerminalTabNumbers;
            protocolIcon.Content = SessionIcon(fileTransferViews.TryGetValue(tab, out var transfer)
                ? new SessionProfile { Protocol = transfer.Protocol }
                : launchCommands.ContainsKey(tab) ? null : tabProfiles.GetValueOrDefault(tab));
            string description = $"{number}  {titleLabel.Text} · {state}";
            ToolTip.SetTip(marker, description);
            Avalonia.Automation.AutomationProperties.SetName(select, description);
        }
        updateTabDetails[tab] = RefreshDetails;
        RefreshDetails();
        var menu = new ContextMenu();
        var layout = new MenuItem { Header = "标签排列" };
        layout.Items.Add(Item("左右并排", () => SetTabArrangement(TabArrangement.SideBySide)));
        layout.Items.Add(Item("上下排列", () => SetTabArrangement(TabArrangement.Stacked)));
        layout.Items.Add(Item("网格排列", () => SetTabArrangement(TabArrangement.Grid)));
        layout.Items.Add(new Separator());
        layout.Items.Add(Item("合并标签组（取消排列）", () => SetTabArrangement(TabArrangement.Single)));
        if (surfaces.ContainsKey(tab))
        {
            menu.Items.Add(Item("复制终端", () => DuplicateTerminal(tab)));
            menu.Items.Add(Item("展开或折叠终端工具栏", () => toggleTerminalToolbars.GetValueOrDefault(tab)?.Invoke()));
        }
        if (!fileTransferViews.ContainsKey(tab))
        {
            var files = Item("文件传输", () => { ActivatePane(tab); OpenActiveFiles(); });
            var jumpedFiles = Item("跳转后文件传输", () => { ActivatePane(tab); OpenActiveFiles(chooseRoute: true); });
            var save = Item("会话另存为…", () =>
            {
                if (tabProfiles.TryGetValue(tab, out var profile)) SaveSessionCopy(profile);
            });
            menu.Items.Add(files);
            menu.Items.Add(jumpedFiles);
            menu.Items.Add(save);
            menu.Opening += (_, _) =>
            {
                bool hasProfile = tabProfiles.TryGetValue(tab, out var profile);
                files.IsVisible = hasProfile && profile.UsesSsh && !launchCommands.ContainsKey(tab);
                files.IsEnabled = connections.GetValueOrDefault(tab) is SshConnection connection && connection.Session.Ready;
                jumpedFiles.IsVisible = files.IsVisible;
                jumpedFiles.IsEnabled = files.IsEnabled;
                save.IsVisible = hasProfile;
            };
        }
        menu.Items.Add(layout);
        menu.Items.Add(Item("移到独立分屏", () => MoveToOwnGroup(tab)));
        menu.Items.Add(Item("关闭标签页", () => CloseTerminalTab(tab)));
        marker.ContextMenu = menu;
        // Keep the button's implicit capture until LocalDrag detects movement.
        terminalTabDrag.BindSource(marker, tab, e => (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) != close);
        terminalTabDrag.BindTarget(marker, (source, _) => source != tab && tabs.Items.Contains(source), (source, point) =>
        {
            if (!tabs.Items.Contains(source) || !tabs.Items.Contains(tab)) return;
            double x = point.X;
            double edge = Math.Clamp(marker.Bounds.Width / 5, 8, 16);
            if (x >= edge && x < marker.Bounds.Width - edge) MergeTabs(tab, source);
            else MoveTab(tab, source, x >= marker.Bounds.Width / 2);
        });
        return marker;
    }

    private string TabTitle(TabItem tab)
    {
        string original = tab.Tag?.ToString() ?? "";
        if (!launchCommands.TryGetValue(tab, out var launch)) return original;
        string shell = System.IO.Path.GetFileName(localShellPaths.GetValueOrDefault(tab, launch.Executable));
        if (tabProfiles.ContainsKey(tab)) return $"{original} · 本地 {shell}";
        return launch.Executable == "/usr/bin/sudo" ? original : "本地 · " + shell;
    }

    private (string Text, string Color) TabStatus(TabItem tab) => tabStates.GetValueOrDefault(tab) switch
    {
        TabState.Ready => (launchCommands.ContainsKey(tab) ? "本地就绪" : "已连接", "#159277"),
        TabState.Reconnecting => ("等待重连", "#C48928"),
        TabState.Disconnected => ("已断开", "#8791A2"),
        _ => ("正在启动或连接", "#C48928")
    };

    private void SetTabState(TabItem tab, TabState state)
    {
        if (!terminalViews.ContainsKey(tab)) return;
        tabStates[tab] = state;
        updateTabDetails.GetValueOrDefault(tab)?.Invoke();
        if (ActivePane == tab) UpdateConnectionInfo();
    }

    private void UpdateTabSelections()
    {
        bool dark = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        foreach (var (tab, marker) in tabSelections)
        {
            bool active = ActivePane == tab;
            bool displayed = active || tabGroups.Any(group => group.Selected == tab);
            marker.Background = displayed ? WorkspaceStyle.SelectedTab(dark) : Brushes.Transparent;
            marker.BorderBrush = active ? WorkspaceStyle.TabBorder(dark) : Brushes.Transparent;
        }
    }

    private void OpenLocalInGroup(TabGroup group, string shell = null)
    {
        newTabGroup = group;
        try { OpenLocal(shell); }
        finally { newTabGroup = null; }
    }

    private void SetTabArrangement(TabArrangement mode)
    {
        arrangement = mode;
        if (mode == TabArrangement.Single) tabGroups.Clear();
        else SyncTabGroups();
        RebuildTerminalWorkspace();
        if (ActivePane != null) ActivatePane(ActivePane);
    }

    private void MergeTabs(TabItem target, TabItem source)
    {
        if (arrangement == TabArrangement.Single)
        {
            arrangement = TabArrangement.SideBySide;
            SyncTabGroups();
        }
        var destination = tabGroups.First(group => group.Tabs.Contains(target));
        var origin = tabGroups.First(group => group.Tabs.Contains(source));
        if (destination == origin) return;
        origin.Tabs.Remove(source);
        destination.Tabs.Add(source);
        destination.Selected = source;
        if (origin.Selected == source) origin.Selected = origin.Tabs.FirstOrDefault();
        if (origin.Tabs.Count == 0) tabGroups.Remove(origin);
        UpdateOrder(source, destination.Tabs[^2], true);
        RebuildTerminalWorkspace();
        ActivatePane(source);
    }

    private void MoveToOwnGroup(TabItem tab)
    {
        var origin = tabGroups.FirstOrDefault(group => group.Tabs.Contains(tab));
        if (origin == null || origin.Tabs.Count == 1) return;
        origin.Tabs.Remove(tab);
        if (origin.Selected == tab) origin.Selected = origin.Tabs[0];
        tabGroups.Insert(tabGroups.IndexOf(origin) + 1, new TabGroup(tab));
        RebuildTerminalWorkspace();
        ActivatePane(tab);
    }

    private void MoveTab(TabItem target, TabItem source, bool after)
    {
        if (arrangement != TabArrangement.Single)
        {
            var group = tabGroups.First(item => item.Tabs.Contains(target));
            var origin = tabGroups.First(item => item.Tabs.Contains(source));
            if (group != origin)
            {
                MergeTabs(target, source);
                return;
            }
            group.Tabs.Remove(source);
            group.Tabs.Insert(group.Tabs.IndexOf(target) + (after ? 1 : 0), source);
            UpdateOrder(source, target, after);
        }
        else UpdateOrder(source, target, after);
        RebuildTerminalWorkspace();
        ActivatePane(source);
    }

    private void UpdateOrder(TabItem source, TabItem target, bool after)
    {
        updatingTabs = true;
        try
        {
            tabs.Items.Remove(source);
            tabs.Items.Insert(tabs.Items.IndexOf(target) + (after ? 1 : 0), source);
            tabs.SelectedItem = source;
        }
        finally { updatingTabs = false; }
    }

    private static Control BuildGrid(Control[] views)
    {
        int columns = Math.Min(4, Math.Max(2, (views.Length + 1) / 2));
        return SplitViews(views.Chunk(columns).Select(row => SplitViews(row, true)).ToArray(), false);
    }

    private static Control SplitViews(IReadOnlyList<Control> views, bool horizontal)
    {
        if (views.Count == 1) return views[0];
        var grid = new Grid();
        for (int index = 0; index < views.Count; index++)
        {
            if (index > 0)
            {
                if (horizontal) grid.ColumnDefinitions.Add(new ColumnDefinition(5, GridUnitType.Pixel));
                else grid.RowDefinitions.Add(new RowDefinition(5, GridUnitType.Pixel));
                var divider = new GridSplitter
                {
                    ResizeDirection = horizontal ? GridResizeDirection.Columns : GridResizeDirection.Rows,
                    ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                    Background = WorkspaceStyle.Brush("#505762"),
                    HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch
                };
                if (horizontal) Grid.SetColumn(divider, index * 2 - 1);
                else Grid.SetRow(divider, index * 2 - 1);
                grid.Children.Add(divider);
            }
            if (horizontal)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 80 });
                Grid.SetColumn(views[index], index * 2);
            }
            else
            {
                grid.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Star) { MinHeight = 65 });
                Grid.SetRow(views[index], index * 2);
            }
            grid.Children.Add(views[index]);
        }
        return grid;
    }

    private void CloseTerminalTab(TabItem tab)
    {
        if (IsMac && tabs.Items.Count == 1) Close();
        else CloseTab(tab);
    }

    private void DuplicateTerminal(TabItem tab)
    {
        if (launchCommands.TryGetValue(tab, out var local))
        {
            if (local.Executable == "/usr/bin/sudo") OpenPty("本地 · 管理员", local.Executable, local.Arguments);
            else OpenLocal(localShellPaths.GetValueOrDefault(tab, local.Executable));
        }
        else if (connections.GetValueOrDefault(tab) is SshConnection ssh && ssh.Session.Ready && tabProfiles.TryGetValue(tab, out var profile))
            OpenManagedSsh(profile, ssh.Session);
        else if (tabProfiles.TryGetValue(tab, out profile)) Connect(profile);
    }
}

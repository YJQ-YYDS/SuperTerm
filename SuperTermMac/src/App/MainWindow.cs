using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace SuperTerm;

internal sealed partial class MainWindow : Window
{
    private static readonly bool IsMac = OperatingSystem.IsMacOS();
    private readonly TreeView sessions = new() { SelectionMode = SelectionMode.Multiple, Background = Brushes.Transparent };
    private readonly TabControl tabs = new();
    private readonly TextBox sessionSearch = new() { Watermark = "搜索会话" };
    private readonly TextBlock emptySessions = new() { FontSize = 12, Margin = new Thickness(6, 12),
        TextWrapping = TextWrapping.Wrap, IsHitTestVisible = false };
    private readonly TextBox target = new() { Watermark = "用户名@主机 [端口]" };
    private readonly ComboBox protocol = Choices(new[] { "SSH", "Telnet", "SFTP", "FTP", "SCP", "RDP", "自定义" });
    private readonly TextBlock status = new() { Foreground = Brushes.LightSteelBlue, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock lineCount = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock connectionInfo = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly MenuItem commands = new() { Header = "快捷命令" };
    private readonly NativeMenu macCommands = new();
    private readonly Border sidebar = new() { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
    private readonly TransparentWindowBackdrop transparentBackdrop = new() { IsHitTestVisible = false, IsVisible = false };
    private readonly Grid workspaceLayout;
    private readonly SessionCatalogStore store;
    private readonly CommandShortcutStore shortcuts;
    private readonly string dataDirectory;
    private readonly Dictionary<TabItem, IDisposable> connections = new();
    private readonly Dictionary<TabItem, SessionProfile> tabProfiles = new();
    internal Action NewWindow { get; set; }
    private Window variableWindow;
    private readonly KeyModifiers commandModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    public MainWindow()
    {
        Title = "SuperTerm";
        Width = 1080;
        Height = 720;
        MinWidth = 840;
        MinHeight = 470;
        SystemDecorations = SystemDecorations.Full;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dataDirectory = ProfileStore.DataDirectory;
        preferences = AppPreferences.Load();
        store = new SessionCatalogStore(dataDirectory);
        shortcuts = new CommandShortcutStore(dataDirectory);
        WorkspaceStyle.Install(this);
        target.Classes.Add("workspace-input");
        sessionSearch.Classes.Add("workspace-input");
        status.FontSize = 11;
        status.Margin = new Thickness(4, 0, 0, 0);
        BindTerminalTabs();
        protocol.CornerRadius = new CornerRadius(7);
        protocol.MinHeight = 30;
        protocol.FontSize = 13;

        var menu = new Menu();
        var file = new MenuItem { Header = "文件" };
        file.Items.Add(Item("新建终端", () => OpenLocal()));
        file.Items.Add(Item("打开串口…", () => OpenSerial(new SerialSettings())));
        file.Items.Add(Item("导入会话…", ImportSessions));
        file.Items.Add(Item("导出会话…", ExportSessions));
        file.Items.Add(Item("导出当前终端 TXT…", ExportTerminal));
        file.Items.Add(Item("查找终端输出…", FindOutput));
        file.Items.Add(Item("切换终端…", SwitchTerminal));
        file.Items.Add(Item("打开数据目录", OpenDataDirectory));
        menu.Items.Add(file);
        menu.Items.Add(commands);
        if (IsMac) InstallMacMenus();

        var execute = Button("执行", ConnectQuick);
        execute.Classes.Add("primary");
        execute.MinWidth = 72;
        target.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; ConnectQuick(); } };
        void UpdateQuickHint() => ToolTip.SetTip(target, preferences.CommandHints ? ConnectionHint() : null);
        target.TextChanged += (_, _) => UpdateQuickHint();
        protocol.SelectionChanged += (_, _) =>
        {
            target.Watermark = protocol.SelectedIndex == 6 ? "输入完整连接命令或本地命令" :
                protocol.SelectedIndex == 1 ? "主机地址 [端口号]" : "用户名@主机地址 [端口号]";
            UpdateQuickHint();
        };
        var examples = Button("?", () => ShowCommandHelp(linux: false));
        ToolTip.SetTip(examples, "连接命令示例");
        var quick = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,96,*,Auto,Auto,Auto,Auto"),
            ColumnSpacing = 6, Margin = new Thickness(0, 0, 0, 10) };
        Add(quick, new TextBlock { Text = "快速命令", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }, 0);
        Add(quick, protocol, 1);
        Add(quick, target, 2);
        Add(quick, execute, 3);
        var openConsole = Button("打开 Console", () => OpenSerial(new SerialSettings()));
        Add(quick, openConsole, 4);
        Add(quick, Button("管理员终端", () => OpenPty("本地 · 管理员", "/usr/bin/sudo", new[] { "--", "/bin/zsh", "-l" })), 5);
        Add(quick, examples, 6);

        var side = new DockPanel { Margin = new Thickness(10, 8) };
        var sideHeader = new TextBlock { Text = "会话管理", FontWeight = FontWeight.SemiBold, Margin = new Thickness(2, 0, 0, 8) };
        DockPanel.SetDock(sideHeader, Dock.Top);
        side.Children.Add(sideHeader);
        DockPanel.SetDock(sessionSearch, Dock.Top);
        side.Children.Add(sessionSearch);
        sessionSearch.TextChanged += (_, _) => Safe(RefreshSessions);
        var sessionArea = new Grid();
        sessionArea.Children.Add(sessions);
        sessionArea.Children.Add(emptySessions);
        var sessionBackgroundMenu = new ContextMenu();
        sessionBackgroundMenu.Items.Add(Item("新建会话…", () => EditSession()));
        sessionBackgroundMenu.Items.Add(Item("新建目录…", () => EditFolder()));
        sessionBackgroundMenu.Items.Add(new Separator());
        sessionBackgroundMenu.Items.Add(Item("导入会话…", ImportSessions));
        sessionBackgroundMenu.Items.Add(Item("导出会话…", ExportSessions));
        BindPointerMenu(sessions, sessionBackgroundMenu);
        sessionTreeDrag = new LocalDrag<SessionTreeDrag>(this, Safe);
        sessionTreeDrag.BindTarget(sessions, (_, _) => string.IsNullOrWhiteSpace(sessionSearch.Text),
            (source, _) => MoveSessionTreeEntry(source.Value, null, 1));
        string SelectedFolder() => (sessions.SelectedItem as TreeViewItem)?.Tag switch
        {
            string folder => folder, SessionProfile profile => profile.Folder ?? "", _ => ""
        };
        var sessionButtons = new StackPanel { Spacing = 5, Margin = new Thickness(0, 8, 0, 0) };
        void SessionButtons(Button left, Button right)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 5 };
            left.HorizontalAlignment = right.HorizontalAlignment = HorizontalAlignment.Stretch;
            Add(row, left, 0); Add(row, right, 1);
            sessionButtons.Children.Add(row);
        }
        SessionButtons(Button("新建会话", () => EditSession(folder: SelectedFolder())), Button("新建目录", () => EditFolder(SelectedFolder())));
        SessionButtons(Button("导入", ImportSessions), Button("导出", ExportSessions));
        DockPanel.SetDock(sessionButtons, Dock.Bottom);
        side.Children.Add(sessionButtons);
        side.Children.Add(sessionArea);
        sessions.DoubleTapped += (_, e) =>
        {
            if (e.Source is Avalonia.Visual visual && visual.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.Tag is SessionProfile profile)
                Connect(profile);
        };
        sessions.KeyDown += (_, e) => { if (e.Key == Key.Enter && SelectedProfile() is { } profile) { Connect(profile); e.Handled = true; } };

        var middle = new Grid { ColumnDefinitions = new ColumnDefinitions("222,8,*") };
        middle.ColumnDefinitions[0].MinWidth = 186;
        middle.ColumnDefinitions[0].MaxWidth = 360;
        sidebar.Child = side;
        Add(middle, sidebar, 0);
        Add(middle, new GridSplitter { Width = 8, Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns }, 1);
        var workspace = new DockPanel();
        var toolbar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Margin = new Thickness(0, 0, 0, 6) };
        var leading = new WrapPanel { ItemSpacing = 5, LineSpacing = 4 };
        var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        bool startupCollapsed = preferences.CollapseSessions;
        bool collapsed = startupCollapsed;
        void SetSidebar(bool value)
        {
            collapsed = value;
            sidebar.IsVisible = middle.Children[1].IsVisible = !collapsed;
            middle.ColumnDefinitions[0].MinWidth = collapsed ? 0 : 186;
            middle.ColumnDefinitions[0].Width = new GridLength(collapsed ? 0 : 222);
            middle.ColumnDefinitions[1].Width = new GridLength(collapsed ? 0 : 8);
        }
        var toggle = Button("‹", () => SetSidebar(!collapsed));
        SetSidebar(startupCollapsed);
        ToolTip.SetTip(toggle, "显示或隐藏会话栏");
        leading.Children.Add(toggle);
        var recent = Button("最近连接", ShowRecentConnections);
        leading.Children.Add(recent);
        leading.Children.Add(Button("保存当前会话", SaveActiveSession));
        leading.Children.Add(Button("文件传输", () => OpenActiveFiles()));
        cancelArrangementButton = Button("取消排列", () => SetTabArrangement(TabArrangement.Single));
        cancelArrangementButton.IsVisible = false;
        leading.Children.Add(cancelArrangementButton);
        trailing.Children.Add(RecordingButton());
        trailing.Children.Add(IconButton(WorkspaceStyle.Download, "导出终端 TXT", ExportTerminal));
        var mfaButton = Button("MFA", ShowMfa);
        trailing.Children.Add(mfaButton);
        trailing.Children.Add(Button("新窗口", () => NewWindow?.Invoke()));
        trailing.Children.Add(Button("设置", ShowPreferences));
        foreach (var button in leading.Children.Concat(trailing.Children).OfType<Button>())
            button.Classes.Add("compact-toolbar");
        Add(toolbar, leading, 0); Add(toolbar, trailing, 1);
        DockPanel.SetDock(toolbar, Dock.Top);
        workspace.Children.Add(toolbar);
        var shortcutsBar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 12, Margin = new Thickness(0, 8, 0, 2) };
        var addShortcut = Button("", () =>
            EditShortcut(this, null, Guid.Empty, false, RefreshShortcutViews));
        addShortcut.Content = SessionHeader(WorkspaceStyle.Plus, "快捷命令");
        addShortcut.VerticalAlignment = VerticalAlignment.Top;
        Avalonia.Automation.AutomationProperties.SetName(addShortcut, "添加快捷命令");
        ToolTip.SetTip(addShortcut, "添加快捷命令");
        BindPointerMenu(addShortcut, ShortcutContext(null));
        var shortcutStrip = ShortcutButtons();
        Add(shortcutsBar, addShortcut, 0);
        Add(shortcutsBar, shortcutStrip, 1);
        DockPanel.SetDock(shortcutsBar, Dock.Bottom);
        workspace.Children.Add(shortcutsBar);
        workspace.Children.Add(terminalWorkspace);
        Add(middle, workspace, 2);
        applyPreferences = () =>
        {
            quick.IsVisible = !preferences.HideQuickCommandBar;
            examples.IsVisible = preferences.CommandHints;
            UpdateQuickHint();
            if (startupCollapsed != preferences.CollapseSessions)
            {
                startupCollapsed = preferences.CollapseSessions;
                SetSidebar(startupCollapsed);
            }
            openConsole.IsVisible = !preferences.HideOpenConsoleButton;
            mfaButton.IsVisible = !preferences.HideMfaButton;
            recent.IsVisible = preferences.RecentConnectionCount > 0;
            shortcutsBar.IsVisible = !preferences.HideCommandShortcutBar;
            foreach (var terminal in surfaces.Values)
            {
                terminal.EnableInputUndo = preferences.RemoteInputUndo;
                terminal.UpdateHistoryLimit(preferences.ScrollbackLines);
                ApplyTerminalAppearance(terminal);
            }
            foreach (var update in terminalToolbars.Values) update();
            foreach (var update in updateTabDetails.Values) update();
        };
        applyPreferences();
        workspaceLayout = new Grid { RowDefinitions = new RowDefinitions(IsMac ? "Auto,*,Auto" : "Auto,Auto,*,Auto"),
            Margin = new Thickness(12, 10) };
        menu.Margin = middle.Margin = new Thickness(0, 0, 0, 10);
        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,2*"), ColumnSpacing = 12 };
        var connectionFooter = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        Add(connectionFooter, lineCount, 0);
        Add(connectionFooter, connectionInfo, 1);
        Add(footer, connectionFooter, 0);
        Add(footer, status, 1);
        foreach (var (control, row) in new (Control, int)[] { (menu, 0), (quick, 1), (middle, 2), (footer, 3) })
        {
            if (IsMac && control == menu) continue;
            Grid.SetRow(control, IsMac ? row - 1 : row);
            workspaceLayout.Children.Add(control);
        }
        Content = new Panel { Children = { transparentBackdrop, workspaceLayout } };
        LayoutUpdated += (_, _) =>
        {
            if (transparentBackdrop.IsVisible)
                transparentBackdrop.UpdateHoles(surfaces.Values.Where(surface => surface.GetVisualRoot() == this &&
                    surface.IsEffectivelyVisible));
        };
        UpdateConnectionInfo();
        ActualThemeVariantChanged += (_, _) => ApplyAppearance();
        ApplyAppearance();
        AddHandler(KeyDownEvent, HandleShortcut, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Opened += (_, _) =>
        {
            Safe(RefreshSessions);
            Safe(RefreshCommands);
            OpenLocal();
        };
        Closing += ConfirmCloseDuringRecording;
        Closed += (_, _) =>
        {
            foreach (var tab in tabs.Items.OfType<TabItem>().ToArray()) CloseTab(tab, false);
        };
    }

    internal void ApplyAppearance()
    {
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        WorkspaceStyle.Update(this, dark);
        sidebar.Background = WorkspaceStyle.Sidebar(dark);
        sidebar.BorderBrush = WorkspaceStyle.Border(dark);
        status.Foreground = WorkspaceStyle.Muted(dark);
        lineCount.Foreground = status.Foreground;
        connectionInfo.Foreground = status.Foreground;
        UpdateTabSelections();
        emptySessions.Foreground = status.Foreground;
    }

    internal void SetTransparentBackdrop(IBrush brush)
    {
        transparentBackdrop.SetFill(brush);
        foreach (var surface in surfaces.Values)
            surface.UseTransparentBackground(brush != null && preferences.SyncTransparentTheme);
    }

    private sealed class TransparentWindowBackdrop : Control
    {
        private IBrush fill;
        private Rect[] holes = Array.Empty<Rect>();

        public void SetFill(IBrush brush)
        {
            fill = brush;
            IsVisible = brush != null;
            InvalidateVisual();
        }

        public void UpdateHoles(IEnumerable<TerminalSurface> terminals)
        {
            var bounds = new Rect(Bounds.Size);
            var visible = terminals.Select(surface => surface.TranslatePoint(default, this) is { } origin
                    ? bounds.Intersect(new Rect(origin, surface.Bounds.Size)) : default)
                .Where(rect => rect.Width > 0 && rect.Height > 0).ToArray();
            if (holes.SequenceEqual(visible)) return;
            holes = visible;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            if (fill == null) return;
            var bounds = new Rect(Bounds.Size);
            if (holes.Length == 0)
            {
                context.FillRectangle(fill, bounds);
                return;
            }
            var geometry = new StreamGeometry();
            using (var path = geometry.Open())
            {
                path.SetFillRule(FillRule.EvenOdd);
                AddRect(bounds);
                foreach (var hole in holes) AddRect(hole);

                void AddRect(Rect rect)
                {
                    path.BeginFigure(rect.TopLeft, true);
                    path.LineTo(rect.TopRight);
                    path.LineTo(rect.BottomRight);
                    path.LineTo(rect.BottomLeft);
                    path.EndFigure(true);
                }
            }
            context.DrawGeometry(fill, null, geometry);
        }
    }

    private void InstallMacMenus()
    {
        var menu = new NativeMenu();
        var file = new NativeMenu();
        file.Add(MacItem("新建标签页", OpenLocal, Key.T));
        file.Add(MacItem("打开串口…", () => OpenSerial(new SerialSettings())));
        file.Add(new NativeMenuItemSeparator());
        file.Add(MacItem("导入会话…", ImportSessions));
        file.Add(MacItem("导出会话…", ExportSessions));
        file.Add(MacItem("导出当前终端 TXT…", ExportTerminal));
        file.Add(new NativeMenuItemSeparator());
        file.Add(MacItem("关闭标签页", CloseActiveTabOrWindow, Key.W));
        file.Add(MacItem("关闭窗口", Close, Key.W, KeyModifiers.Shift));
        menu.Add(new NativeMenuItem("文件") { Menu = file });

        var edit = new NativeMenu();
        edit.Add(MacItem("查找终端输出…", FindOutput, Key.F));
        edit.Add(MacItem("聚焦快速命令", () => target.Focus(), Key.L));
        menu.Add(new NativeMenuItem("编辑") { Menu = edit });
        menu.Add(new NativeMenuItem("快捷命令") { Menu = macCommands });

        var window = new NativeMenu();
        window.Add(MacItem("最小化", () => WindowState = WindowState.Minimized, Key.M));
        window.Add(MacItem("切换终端…", SwitchTerminal));
        window.Add(MacItem("打开数据目录", OpenDataDirectory));
        menu.Add(new NativeMenuItem("窗口") { Menu = window });
        NativeMenu.SetMenu(this, menu);
    }

    private static NativeMenuItem MacItem(string label, Action action, Key key = Key.None, KeyModifiers extra = KeyModifiers.None)
    {
        var item = new NativeMenuItem(label);
        if (key != Key.None) item.Gesture = new KeyGesture(key, KeyModifiers.Meta | extra);
        item.Click += (_, _) => action();
        return item;
    }

    private TerminalSurface ActiveTerminal => ActivePane is { } pane ? surfaces.GetValueOrDefault(pane) : null;
    private void UpdateLineCount() => lineCount.Text = ActiveTerminal is { } surface ? $"{surface.TotalLines} 行" : "";
    private void UpdateConnectionInfo()
    {
        string detail = "未打开会话";
        if (ActivePane is { } tab)
        {
            var state = TabStatus(tab).Text;
            if (launchCommands.TryGetValue(tab, out var launch))
            {
                string shell = Path.GetFileName(localShellPaths.GetValueOrDefault(tab, launch.Executable));
                if (launch.Executable == "/usr/bin/sudo") shell = "管理员 · " + shell;
                detail = $"本地终端 · {shell} · {state}";
            }
            else if (tabProfiles.GetValueOrDefault(tab) is { IsSerial: true } serial)
                detail = $"Console · {serial.MacSerialPort} · {serial.Serial.Baud} 波特 · {state}";
            else if (tabProfiles.GetValueOrDefault(tab) is { } profile)
            {
                string host = profile.Host.Contains(':') ? $"[{profile.Host}]" : profile.Host;
                string address = string.IsNullOrWhiteSpace(profile.User) ? host : $"{profile.User}@{host}";
                if (jumpSessions.GetValueOrDefault(tab)?.Target is { } target)
                    address += $" → {target.Account}@{target.Hostname}";
                detail = $"{profile.ProtocolName} · {address}:{profile.Port} · {state}";
            }
            else if (fileTransferViews.GetValueOrDefault(tab) is { } transfer)
                detail = $"{transfer.Protocol.ToString().ToUpperInvariant()} · {tab.Tag} · {state}";
            else if (tab.Tag is { } title) detail = $"{title} · {state}";
        }
        if (connectionInfo.Text == detail) return;
        connectionInfo.Text = detail;
        ToolTip.SetTip(connectionInfo, detail);
    }
    private SessionProfile SelectedProfile() => (sessions.SelectedItem as TreeViewItem)?.Tag as SessionProfile;
    private static string TimeStamp() => DateTime.Now.ToString(Program.ExportTimestampFormat, CultureInfo.InvariantCulture);
    private static Button Button(string text, Action action)
    {
        var button = new Button { Content = text };
        button.Classes.Add("workspace");
        button.Click += (_, _) => action();
        return button;
    }
    private static Button IconButton(string path, string label, Action action = null)
    {
        var button = new Button { Content = WorkspaceStyle.Icon(path) };
        button.Classes.Add("workspace");
        button.Classes.Add("icon");
        ToolTip.SetTip(button, label);
        Avalonia.Automation.AutomationProperties.SetName(button, label);
        if (action != null) button.Click += (_, _) => action();
        return button;
    }
    private static MenuItem Item(string text, Action action)
    {
        var item = new MenuItem { Header = text };
        item.Click += (_, _) => action();
        return item;
    }
    private static void Add(Grid grid, Control control, int column)
    {
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }
    private void Safe(Action action)
    {
        try { action(); }
        catch (Exception error) { status.Text = error.Message; }
    }
    private async void SafeAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) { status.Text = error.Message; }
    }

    private void OpenLocal() => OpenLocal(null);

    private string LocalShell(string shell = null)
    {
        shell ??= string.IsNullOrEmpty(preferences.DefaultShell) ? Environment.GetEnvironmentVariable("SHELL") : preferences.DefaultShell;
        if (string.IsNullOrWhiteSpace(shell) || !Path.IsPathFullyQualified(shell) || !File.Exists(shell)) shell = "/bin/zsh";
        return shell;
    }

    private void OpenLocal(string chosen)
    {
        string shell = LocalShell(chosen);
        OpenPty("本地 · " + Path.GetFileName(shell), shell, new[] { "-l" });
    }

    private (TabItem Tab, TerminalSurface Surface) AddTerminal(string title)
    {
        var surface = new TerminalSurface();
        surface.UpdateHistoryLimit(preferences.ScrollbackLines);
        surface.EnableInputUndo = preferences.RemoteInputUndo;
        ApplyTerminalAppearance(surface);
        surface.ShortcutStatus += notification => status.Text = notification;
        surface.LinesChanged += () => { if (ActiveTerminal == surface) UpdateLineCount(); };
        surface.AddBatchMenu(ExecuteBatch);
        var tab = new TabItem { Tag = title };
        surfaces.Add(tab, surface);
        surface.FindOutputRequested += () => { ActivatePane(tab); FindOutput(); };
        surface.ZoomRequested += step => ChangeTerminalAppearance(() =>
            preferences.TerminalFontSize = Math.Clamp(preferences.TerminalFontSize + step, 9, 30));
        var split = new MenuItem { Header = "终端排列" };
        split.Items.Add(Item("左右并排", () => SetTabArrangement(TabArrangement.SideBySide)));
        split.Items.Add(Item("上下排列", () => SetTabArrangement(TabArrangement.Stacked)));
        split.Items.Add(Item("网格排列", () => SetTabArrangement(TabArrangement.Grid)));
        split.Items.Add(Item("取消排列", () => SetTabArrangement(TabArrangement.Single)));
        surface.ContextMenu.Items.Add(split);
        var help = Item("Linux 命令提示…", () => ShowCommandHelp(linux: true));
        surface.ContextMenu.Items.Add(help);
        surface.ContextMenu.Opening += (_, _) =>
            help.IsVisible = preferences.CommandHints && tabProfiles.GetValueOrDefault(tab)?.UsesSsh == true && !launchCommands.ContainsKey(tab);
        DragDrop.SetAllowDrop(surface, true);
        surface.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            if (!launchCommands.ContainsKey(tab)) return;
            e.DragEffects = surface.Send != null && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        surface.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (!launchCommands.ContainsKey(tab)) return;
            e.Handled = true;
            if (surface.Send == null) return;
            var paths = e.DataTransfer.TryGetFiles()?.Select(file => file.TryGetLocalPath()).OfType<string>()
                .Where(CommandShortcut.IsSingleLine)
                .Select(path => "'" + path.Replace("'", "'\\''") + "'").ToArray();
            if (paths?.Length > 0) surface.SendInput(string.Join(' ', paths));
        });
        terminalViews.Add(tab, BuildTerminalView(surface, tab));
        surface.GotFocus += (_, _) =>
        {
            if (ActivePane != tab && tabs.Items.Contains(tab)) ActivatePane(tab);
        };
        tabs.Items.Add(tab);
        ActivatePane(tab);
        Dispatcher.UIThread.Post(() => surface.Focus());
        return (tab, surface);
    }

    private void CloseTab(TabItem tab, bool focus = true)
    {
        if (connections.Remove(tab, out var connection)) connection.Dispose();
        if (fileTransferViews.Remove(tab, out var transfer)) SafeAsync(transfer.Release);
        if (surfaces.Remove(tab, out var surface))
        {
            surface.Send = null;
            surface.CloseOutput();
        }
        terminalViews.Remove(tab);
        terminalToolbars.Remove(tab);
        toggleTerminalToolbars.Remove(tab);
        tabStates.Remove(tab);
        tabProfiles.Remove(tab);
        jumpSessions.Remove(tab);
        nestedSsh.Remove(tab);
        launchCommands.Remove(tab);
        localShellPaths.Remove(tab);
        tabs.Items.Remove(tab);
        if (focus) ActiveTerminal?.Focus();
    }

    private void CloseActiveTabOrWindow()
    {
        if (IsMac && tabs.Items.Count <= 1) Close();
        else if (ActivePane is { } tab) CloseTab(tab);
    }

    private void OpenPty(string title, string executable, IEnumerable<string> arguments)
    {
        var (tab, surface) = AddTerminal(title);
        StartPty(tab, surface, executable, arguments);
    }

    private void StartPty(TabItem tab, TerminalSurface surface, string executable, IEnumerable<string> arguments)
    {
        var launch = new LocalLaunch(executable, arguments.ToArray());
        launchCommands[tab] = launch;
        Safe(() =>
        {
            PtySession session = null;
            session = new PtySession(executable, launch.Arguments,
                Directory.Exists(preferences.LocalTerminalDirectory) ? preferences.LocalTerminalDirectory :
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), surface.Feed, code =>
                {
                    if (!ReferenceEquals(connections.GetValueOrDefault(tab), session)) return;
                    surface.Send = null;
                    surface.ResizeTerminal = null;
                    surface.Feed("\r\n[进程已退出，代码 " + code + "]\r\n");
                    connections.Remove(tab);
                    SetTabState(tab, TabState.Disconnected);
                }, shell =>
                {
                    if (!ReferenceEquals(connections.GetValueOrDefault(tab), session) ||
                        !Path.IsPathFullyQualified(shell) || !File.Exists(shell)) return;
                    localShellPaths[tab] = shell;
                    updateTabDetails.GetValueOrDefault(tab)?.Invoke();
                    if (ActivePane == tab) UpdateConnectionInfo();
                });
            connections.Add(tab, session);
            surface.Send = session.Send;
            surface.ResizeTerminal = session.Resize;
            session.Resize(surface.Columns, surface.Rows);
        });
        SetTabState(tab, connections.ContainsKey(tab) ? TabState.Ready : TabState.Disconnected);
    }

    private void ConnectQuick() => Safe(() =>
    {
        string value = target.Text?.Trim() ?? "";
        if (value.Length == 0) { target.Focus(); return; }
        string word = QuickCommandHint.CommandWord(value).ToLowerInvariant();
        bool explicitProtocol = word is "ssh" or "telnet" or "sftp" or "ftp" or "scp" or "rdp";
        if (!explicitProtocol && protocol.SelectedIndex != 6)
        {
            word = ((string)protocol.SelectedItem).ToLowerInvariant();
            value = word + " " + value;
            explicitProtocol = true;
        }
        if (explicitProtocol)
        {
            var profile = word switch
            {
                "ssh" => SessionProfile.ParseSsh(value),
                "telnet" => SessionProfile.ParseTelnet(value),
                "rdp" => SessionProfile.ParseRdp(value),
                _ => SessionProfile.TryGetFileTransferProtocol(word, out var transfer)
                    ? SessionProfile.ParseFileTransfer(value, transfer)
                    : throw new InvalidDataException("协议不受支持。")
            };
            var saved = store.Load().Sessions.FirstOrDefault(candidate => RecentConnectionStore.SameSession(candidate, profile));
            if (profile.Protocol == NetworkProtocol.Rdp) profile.RdpClient = RdpClientMode.SuperTerm;
            Connect(saved ?? profile);
        }
        else
        {
            if (ActiveTerminal is not { AtShellPrompt: true } terminal ||
                ActivePane is not { } localTab || !launchCommands.ContainsKey(localTab))
            {
                status.Text = "请先选择空闲的本地终端。";
                return;
            }
            terminal.SendInput(value + "\r");
        }
        target.Clear();
    });

    private void Connect(SessionProfile profile) => Safe(() =>
    {
        if (profile.IsSerial) { OpenSerial(profile.Serial, profile.LocalSerialPort); return; }
        if (profile.Protocol == NetworkProtocol.Ssh) { OpenManagedSsh(profile); return; }
        if (profile.Protocol == NetworkProtocol.Rdp) { OpenRdp(profile); return; }
        if (profile.Protocol == NetworkProtocol.Telnet)
        {
            var (tab, surface) = AddTerminal(profile.Name);
            var connection = new TelnetTerminal(profile);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
            bool recorded = false;
            timer.Tick += (_, _) =>
            {
                surface.Feed(connection.TakeOutput());
                if (connection.Ready && !recorded) { recorded = true; SetTabState(tab, TabState.Ready); RecordRecent(profile); }
                if (!connection.Finished) return;
                timer.Stop();
                connections.Remove(tab);
                surface.Send = null;
                surface.ResizeTerminal = null;
                SetTabState(tab, TabState.Disconnected);
                surface.Feed("\r\n[" + (connection.Error ?? "Telnet 已断开") + "]\r\n");
            };
            surface.Send = text => connection.Send(text.Replace("\r", "\r\n"));
            surface.ResizeTerminal = (columns, rows) => connection.Resize(new System.Drawing.Size(columns, rows));
            connections.Add(tab, new TelnetLease(connection, timer));
            tabProfiles[tab] = profile.Copy();
            SetTabState(tab, TabState.Starting);
            connection.Start(new System.Drawing.Size(surface.Columns, surface.Rows));
            timer.Start();
            return;
        }
        ConnectFiles(profile);
    });

    private sealed class TelnetLease(TelnetTerminal connection, DispatcherTimer timer) : IDisposable
    {
        public void Dispose() { timer.Stop(); connection.Stop(); }
    }

    private void OpenSerial(SerialSettings settings, string preferredPort = null) => SafeAsync(async () =>
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("串口预览需要 macOS。");
        var ports = AvailableSerialPorts();
        if (ports.Length == 0) { status.Text = "未检测到可用的串口设备。"; return; }
        var device = Choices(ports, Math.Max(0, Array.IndexOf(ports, preferredPort)));
        var baud = new TextBox { Text = settings.Baud.ToString(CultureInfo.InvariantCulture), Watermark = "波特率" };
        var error = new TextBlock { Foreground = Brushes.LightSalmon };
        var dialog = Dialog("打开串口", ProfileRow("串口", device), ProfileRow("波特率", baud), error);
        ((StackPanel)dialog.Content).Children.Insert(2, ProfileRow("高级", Button("串口参数…", () =>
            SafeAsync(async () => settings = await EditSerialParameters(dialog, settings) ?? settings))));
        AddDialogActions(dialog, "连接", () =>
        {
            try
            {
                if (!int.TryParse(baud.Text, out int rate) || rate is < 1 or > 4000000) throw new ArgumentException("请输入有效的波特率。");
                string port = (string)device.SelectedItem;
                var connection = new SerialPort(port, rate, settings.Parity, settings.DataBits, settings.StopBits)
                {
                    Handshake = settings.Flow, DtrEnable = settings.Dtr, RtsEnable = settings.Rts,
                    Encoding = settings.Encoding, WriteTimeout = 500
                };
                try { connection.Open(); }
                catch { connection.Dispose(); throw; }
                var (tab, surface) = AddTerminal(Path.GetFileName(port));
                surface.SerialInput = true;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
                void Fail(Exception failure)
                {
                    timer.Stop();
                    surface.Send = null;
                    if (connections.Remove(tab, out var lease)) lease.Dispose();
                    SetTabState(tab, TabState.Disconnected);
                    surface.Feed("\r\n[" + failure.Message + "]\r\n");
                }
                timer.Tick += (_, _) =>
                {
                    try { surface.Feed(connection.ReadExisting()); }
                    catch (Exception failure) when (failure is IOException or InvalidOperationException) { Fail(failure); }
                };
                surface.Send = text =>
                {
                    try
                    {
                        string output = text.Replace("\r", settings.NewLine);
                        connection.Write(output);
                        if (settings.Echo) surface.Feed(text.Replace("\r", "\r\n"));
                    }
                    catch (Exception failure) when (failure is IOException or InvalidOperationException or TimeoutException) { Fail(failure); }
                };
                connections.Add(tab, new SerialLease(connection, timer));
                var opened = new SessionProfile { IsSerial = true, Name = Path.GetFileName(port), ComPort = "COM65535", MacSerialPort = port, Serial = settings.Copy() };
                opened.Serial.Baud = rate;
                tabProfiles[tab] = opened;
                SetTabState(tab, TabState.Ready);
                RecordRecent(opened);
                var backspace = new MenuItem { Header = "发送退格" };
                backspace.Click += (_, _) => surface.SendInput("\x7f");
                surface.ContextMenu.Items.Add(backspace);
                timer.Start();
                dialog.Close();
            }
            catch (Exception failure) { error.Text = failure.Message; }
        });
        await dialog.ShowDialog(this);
    });

    private sealed class SerialLease(SerialPort connection, DispatcherTimer timer) : IDisposable
    {
        public void Dispose() { timer.Stop(); connection.Dispose(); }
    }

    private void OpenRdp(SessionProfile profile) => SafeAsync(() => OpenEmbeddedRdp(profile));

    private static void OpenWithMac(string path)
    {
        var info = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
        info.ArgumentList.Add(path);
        using var process = Process.Start(info);
    }

    private void OpenDataDirectory() => Safe(() =>
    {
        Directory.CreateDirectory(dataDirectory);
        if (OperatingSystem.IsMacOS()) OpenWithMac(dataDirectory);
    });

    private void RefreshSessions()
    {
        var catalog = store.Load();
        string query = sessionSearch.Text?.Trim() ?? "";
        bool Matches(string text) => text?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;
        var visible = catalog.SessionsInTreeOrder().Where(profile => query.Length == 0 ||
            Matches(profile.Name) || Matches(profile.Host) || Matches(profile.User) ||
            Matches(profile.Folder) || Matches(profile.ProtocolName)).ToArray();
        var paths = new HashSet<string>(SessionCatalog.FolderComparer);
        foreach (string path in visible.Select(profile => profile.Folder)
            .Concat(catalog.Folders.Where(Matches)))
        {
            for (string directory = path; !string.IsNullOrEmpty(directory); directory = SessionCatalog.Parent(directory))
                paths.Add(directory);
        }
        var selected = sessions.SelectedItems.OfType<TreeViewItem>().Select(node => node.Tag).ToArray();
        bool HasSelection(object item) => selected.Any(old => old is SessionProfile profile && item is SessionProfile next
            ? profile.Id == next.Id : Equals(old, item));
        var oldFolders = SessionFolderNodes(sessions.Items).ToDictionary(node => (string)node.Tag,
            node => node.IsExpanded, SessionCatalog.FolderComparer);
        sessions.Items.Clear();
        var nodes = new Dictionary<string, TreeViewItem>(SessionCatalog.FolderComparer);
        foreach (string path in catalog.FoldersInTreeOrder())
        {
            if (query.Length != 0 && !paths.Contains(path)) continue;
            var folder = new TreeViewItem
            {
                Header = FolderTreeHeader(SessionCatalog.Leaf(path), path.Count(value => value == '/')),
                Tag = path, IsExpanded = query.Length > 0 || oldFolders.GetValueOrDefault(path, true)
            };
            ToolTip.SetTip(folder, path);
            var menu = new ContextMenu();
            menu.Items.Add(Item("新建会话…", () => EditSession(folder: path)));
            menu.Items.Add(Item("新建子目录…", () => EditFolder(parent: path)));
            menu.Items.Add(Item("重命名…", () => EditFolder(existing: path)));
            menu.Items.Add(Item("导出目录…", () => ExportSessions(new object[] { path })));
            menu.Items.Add(Item("删除目录…", () => DeleteSessionEntry(path, null)));
            menu.Items.Add(Item("删除所选…", DeleteSelectedSessions));
            BindPointerMenu(folder, menu, () => { if (!sessions.SelectedItems.Contains(folder)) sessions.SelectedItem = folder; });
            BindSessionDrag(folder);
            nodes.Add(path, folder);
            string parent = SessionCatalog.Parent(path);
            if (parent.Length == 0) sessions.Items.Add(folder);
            else nodes[parent].Items.Add(folder);
            if (HasSelection(path)) sessions.SelectedItems.Add(folder);
        }
        foreach (var profile in visible)
        {
            var node = new TreeViewItem
            {
                Header = TreeBranchHeader(SessionHeader(profile.Name, SessionIcon(profile)), !string.IsNullOrEmpty(profile.Folder)),
                Tag = profile
            };
            ToolTip.SetTip(node, profile.ProtocolName + "  " + profile.Name);
            var menu = new ContextMenu();
            menu.Items.Add(Item("连接", () => Connect(profile)));
            menu.Items.Add(Item("编辑…", () => EditSession(profile)));
            menu.Items.Add(Item("复制会话…", () => EditSession(profile, saveAs: true)));
            menu.Items.Add(Item("移动到目录…", () => ChooseSessionFolder(profile)));
            if (!profile.IsSerial && (profile.UsesSsh || profile.Protocol == NetworkProtocol.Ftp))
                menu.Items.Add(Item("文件传输", () => ConnectFiles(profile)));
            menu.Items.Add(Item("导出会话…", () => ExportSessions(new object[] { profile })));
            if (profile.Protocol == NetworkProtocol.Rdp)
                menu.Items.Add(Item("导出远程桌面（.rdp）…", () => SafeAsync(() => SaveFile("导出远程桌面",
                    "SuperTerm-RDP_" + TimeStamp() + ".rdp", stream => WindowsRemoteDesktop.Write(stream, profile, "")))));
            menu.Items.Add(Item("删除会话…", () => DeleteSessionEntry(null, profile)));
            menu.Items.Add(Item("删除所选…", DeleteSelectedSessions));
            BindPointerMenu(node, menu, () => { if (!sessions.SelectedItems.Contains(node)) sessions.SelectedItem = node; });
            BindSessionDrag(node);
            if (string.IsNullOrEmpty(profile.Folder)) sessions.Items.Add(node);
            else nodes[profile.Folder].Items.Add(node);
            if (HasSelection(profile)) sessions.SelectedItems.Add(node);
        }
        emptySessions.IsVisible = sessions.Items.Count == 0;
        emptySessions.Text = query.Length == 0 ? "可新建会话或导入会话包。" : "没有符合条件的会话";
    }

    private static Control SessionHeader(string icon, string text) => SessionHeader(text, WorkspaceStyle.Icon(icon));

    private static IEnumerable<TreeViewItem> SessionFolderNodes(ItemCollection nodes)
    {
        foreach (var node in nodes.OfType<TreeViewItem>().Where(item => item.Tag is string))
        {
            yield return node;
            foreach (var child in SessionFolderNodes(node.Items)) yield return child;
        }
    }

    private static Control FolderTreeHeader(string text, int depth)
    {
        var icon = (Avalonia.Controls.Shapes.Path)WorkspaceStyle.Icon(WorkspaceStyle.Folder);
        icon.Stroke = WorkspaceStyle.Brush("#C48928");
        return TreeBranchHeader(SessionHeader(text, icon), depth > 0);
    }

    private static Control TreeBranchHeader(Control header, bool nested)
    {
        if (!nested) return header;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("10,*") };
        var guide = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 2,0 L 2,18 M 2,9 L 8,9"), Stroke = WorkspaceStyle.Brush("#788497"),
            StrokeThickness = 1, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center
        };
        Add(row, guide, 0);
        Add(row, header, 1);
        return row;
    }

    private void ChooseSessionFolder(SessionProfile profile) => SafeAsync(async () =>
    {
        var folders = store.Load().FoldersInTreeOrder().Prepend("").ToArray();
        var choices = Choices(folders.Select(folder => folder.Length == 0 ? "根目录" : folder).ToArray(),
            Math.Max(0, Array.FindIndex(folders, folder => SessionCatalog.FolderComparer.Equals(folder, profile.Folder ?? ""))));
        var dialog = Dialog("移动会话", ProfileRow("目标目录", choices));
        AddDialogActions(dialog, "移动", () => Safe(() =>
        {
            if (choices.SelectedIndex < 0) return;
            string targetFolder = folders[choices.SelectedIndex];
            if (!SessionCatalog.FolderComparer.Equals(targetFolder, profile.Folder ?? ""))
                store.Update(catalog => catalog.MoveSession(profile.Id, targetFolder, null, true));
            RefreshSessions();
            dialog.Close();
        }));
        await dialog.ShowDialog(this);
    });

    private static Control SessionHeader(string text, Control icon, double fontSize = 13)
    {
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 6 };
        Add(header, icon, 0);
        Add(header, new TextBlock { Text = text, FontSize = fontSize, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center }, 1);
        return header;
    }

    private void EditFolder(string parent = "", string existing = null) => SafeAsync(async () =>
    {
        var name = new TextBox { Watermark = "目录名称", Text = existing == null ? "" : SessionCatalog.Leaf(existing) };
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
        var dialog = Dialog(existing == null ? "新建目录" : "重命名目录", name, error);
        ((StackPanel)dialog.Content).Children.Add(Button("保存", () =>
        {
            try
            {
                string leaf = name.Text?.Trim() ?? "";
                if (leaf.Length == 0 || leaf.Contains('/')) throw new InvalidDataException("请输入目录名称，名称不能包含斜杠。");
                store.Update(catalog =>
                {
                    if (existing != null) catalog.RenameFolder(existing, leaf);
                    else
                    {
                        string path = parent.Length == 0 ? leaf : parent + "/" + leaf;
                        if (catalog.Folders.Contains(path, SessionCatalog.FolderComparer)) throw new InvalidDataException("同一位置已有此目录。");
                        catalog.AddFolder(path);
                    }
                });
                RefreshSessions();
                dialog.Close();
            }
            catch (Exception failure) { error.Text = failure.Message; }
        }));
        await dialog.ShowDialog(this);
    });

    private void DeleteSessionEntry(string folder, SessionProfile profile) => SafeAsync(async () =>
    {
        string text = profile == null ? "删除「" + SessionCatalog.Leaf(folder) + "」及其全部子目录和会话？" :
            "删除会话「" + profile.Name + "」？";
        var dialog = Dialog("确认删除", new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(Button("取消", dialog.Close));
        bool confirmed = false;
        actions.Children.Add(Button("删除", () => { confirmed = true; dialog.Close(); }));
        ((StackPanel)dialog.Content).Children.Add(actions);
        await dialog.ShowDialog(this);
        if (!confirmed) return;
        store.Update(catalog =>
        {
            if (profile != null) catalog.Sessions.RemoveAll(item => item.Id == profile.Id);
            else
            {
                catalog.Sessions.RemoveAll(item => SessionCatalog.InFolder(item.Folder, folder));
                catalog.Folders.RemoveAll(path => SessionCatalog.InFolder(path, folder));
            }
        });
        RefreshSessions();
    });

    private void DeleteSelectedSessions() => SafeAsync(async () =>
    {
        var selected = sessions.SelectedItems.OfType<TreeViewItem>().Select(item => item.Tag).ToArray();
        var ids = selected.OfType<SessionProfile>().Select(item => item.Id).ToHashSet();
        var folders = selected.OfType<string>().ToArray();
        if (ids.Count + folders.Length == 0) return;
        var dialog = Dialog("确认删除", new TextBlock { Text = $"删除所选 {ids.Count} 个会话与 {folders.Length} 个目录及其内容？",
            TextWrapping = TextWrapping.Wrap });
        bool confirmed = false;
        AddDialogActions(dialog, "删除", () => { confirmed = true; dialog.Close(); });
        await dialog.ShowDialog(this);
        if (!confirmed) return;
        store.Update(catalog =>
        {
            catalog.Sessions.RemoveAll(item => ids.Contains(item.Id) || folders.Any(path => SessionCatalog.InFolder(item.Folder, path)));
            catalog.Folders.RemoveAll(item => folders.Any(path => SessionCatalog.InFolder(item, path)));
        });
        RefreshSessions();
    });

    private static Window Dialog(string title, params Control[] controls)
    {
        var stack = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        foreach (var control in controls)
        {
            if (control is TextBox) control.Classes.Add("workspace-input");
            stack.Children.Add(control);
        }
        var dialog = new Window { Title = title, Width = 440, SizeToContent = SizeToContent.Height, CanResize = false,
            SystemDecorations = SystemDecorations.Full, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = stack };
        WorkspaceStyle.Install(dialog);
        void UpdateAppearance() => WorkspaceStyle.Update(dialog, dialog.ActualThemeVariant == ThemeVariant.Dark);
        dialog.ActualThemeVariantChanged += (_, _) => UpdateAppearance();
        UpdateAppearance();
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            dialog.Close();
        };
        return dialog;
    }

    private async Task<string> ReadPassword(Window owner = null, string title = "会话包口令", string hint = "输入导出时设置的口令")
    {
        string value = null;
        var input = new TextBox { PasswordChar = '●', Watermark = hint };
        var dialog = Dialog(title, input);
        AddDialogActions(dialog, "继续", () => { value = input.Text ?? ""; dialog.Close(); });
        await dialog.ShowDialog(owner ?? this);
        return value;
    }

    private Task<IReadOnlyList<IStorageFile>> Pick(string title, params string[] patterns) => StorageProvider.OpenFilePickerAsync(
        new FilePickerOpenOptions { Title = title, FileTypeFilter = new[] { new FilePickerFileType(title) { Patterns = patterns } } });

    private void ImportSessions() => SafeAsync(async () =>
    {
        var files = await Pick("导入会话", "*.zip", "*.rdp", "*.xts", "*.xsh", "*.xml", "*.mxtsessions", "*.mobaconf");
        if (files.Count == 0) return;
        var file = files[0];
        using var input = await file.OpenReadAsync();
        string ext = Path.GetExtension(file.Name).ToLowerInvariant();
        string password = null;
        if (ext == ".zip" && SessionArchive.NeedsPassword(input) || ext == ".xts" && XshellSessionImport.NeedsPassword(input))
        {
            password = await ReadPassword();
            if (password == null) return;
        }
        input.Position = 0;
        using var archive = ext switch
        {
            ".zip" => SessionArchive.Read(input, password),
            ".rdp" => WindowsRemoteDesktop.Read(input, Path.GetFileNameWithoutExtension(file.Name)),
            ".xts" or ".xsh" => XshellSessionImport.Read(input, file.Name, password),
            ".xml" or ".mxtsessions" or ".mobaconf" => ExternalSessionImport.Read(input, ext),
            _ => throw new InvalidDataException("当前文件格式无法导入。")
        };
        var mode = await PreviewSessionImport(archive.Catalog);
        if (mode == null) return;
        foreach (var profile in archive.Catalog.Sessions) profile.KeyPath = "";
        SessionImportResult result = null;
        store.Update(catalog => result = SessionCatalogExchange.Import(catalog, archive.Catalog, mode.Value, archive.Apply));
        archive.Commit();
        RefreshSessions();
        status.Text = $"导入完成，新增 {result.Added}，覆盖 {result.Overwritten}，跳过 {result.Skipped}";
    });

    private async Task<SessionImportMode?> PreviewSessionImport(SessionCatalog incoming)
    {
        int conflicts = SessionCatalogExchange.CountConflicts(store.Load(), incoming);
        var list = new ListBox { Height = 215 };
        list.ItemsSource = incoming.SessionsInTreeOrder().Select(profile => $"{profile.ProtocolName}  {profile.Name}  ·  {profile.Host}").ToArray();
        var strategy = new ComboBox { ItemsSource = new[] { "跳过重复会话", "覆盖重复会话", "整批导入新目录" }, SelectedIndex = 0 };
        var dialog = Dialog("导入会话预览", new TextBlock
        {
            Text = $"会话 {incoming.Sessions.Count} 个，目录 {incoming.Folders.Count} 个，重复会话 {conflicts} 个",
            TextWrapping = TextWrapping.Wrap
        }, list, strategy);
        SessionImportMode? chosen = null;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(Button("取消", dialog.Close));
        actions.Children.Add(Button("导入", () => { chosen = (SessionImportMode)strategy.SelectedIndex; dialog.Close(); }));
        ((StackPanel)dialog.Content).Children.Add(actions);
        await dialog.ShowDialog(this);
        return chosen;
    }

    private async Task SaveFile(string title, string name, Action<Stream> write, Window owner = null)
    {
        var file = await (owner ?? this).StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = title,
            SuggestedFileName = name, DefaultExtension = Path.GetExtension(name).TrimStart('.') });
        if (file == null) return;
        using var output = await file.OpenWriteAsync();
        output.SetLength(0);
        write(output);
        status.Text = "已保存 " + file.Name;
    }

    private void RefreshCommands()
    {
        commands.Items.Clear();
        commands.Items.Add(Item("管理快捷命令…", ShowShortcutManager));
        commands.Items.Add(Item("导入快捷命令…", () => SafeAsync(async () =>
        {
            if (await ReadShortcutImport() is { } entries)
            {
                int added = shortcuts.Import(entries);
                RefreshShortcutViews();
                status.Text = $"已导入 {added} 条快捷命令";
            }
        })));
        commands.Items.Add(Item("导出快捷命令…", () => SafeAsync(() => SaveFile("导出快捷命令",
            "SuperTerm快捷命令_" + TimeStamp() + ".json", output => CommandShortcutStore.Write(output, shortcuts.Exportable())))));
        var entries = shortcuts.Load().Where(item => item.IsFolder || CanRunShortcut(item)).ToArray();
        BuildShortcutButtons(entries);
        if (entries.Length > 0)
        {
            commands.Items.Add(new Separator());
            BuildCommands(commands, entries, Guid.Empty);
        }
        if (IsMac) CopyToNativeMenu(macCommands, commands);
    }

    private static void CopyToNativeMenu(NativeMenu targetMenu, MenuItem source)
    {
        targetMenu.Items.Clear();
        foreach (object control in source.Items)
        {
            if (control is Separator) targetMenu.Add(new NativeMenuItemSeparator());
            else if (control is MenuItem item)
            {
                var native = new NativeMenuItem((string)item.Header);
                if (item.Items.Count == 0)
                    native.Click += (_, _) => item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                else
                {
                    native.Menu = new NativeMenu();
                    CopyToNativeMenu(native.Menu, item);
                }
                targetMenu.Add(native);
            }
        }
    }

    private void BuildCommands(MenuItem parent, CommandShortcut[] entries, Guid folder) => BuildCommands(parent.Items, entries, folder);

    private void BuildCommands(ItemCollection items, CommandShortcut[] entries, Guid folder)
    {
        foreach (var entry in entries.Where(entry => entry.ParentId == folder))
        {
            if (entry.IsFolder)
            {
                var sub = new MenuItem { Header = entry.Name };
                BuildCommands(sub, entries, entry.Id);
                if (sub.Items.Count == 0) sub.Items.Add(new MenuItem { Header = "空目录", IsEnabled = false });
                items.Add(sub);
            }
            else items.Add(Item(entry.Title, () => InsertShortcut(entry)));
        }
    }

    private void InsertShortcut(CommandShortcut shortcut, bool focusTerminal = true) => Safe(() =>
    {
        if (shortcut.ShellScript) { status.Text = "请先把旧版脚本改成普通命令或终端流程。"; return; }
        if (ActiveTerminal is not { Send: { } transport } terminal)
        {
            status.Text = "请选择一个可输入的终端。";
            return;
        }
        if (shortcut.ForAuthentication)
        {
            status.Text = terminal.SubmitAuthentication(shortcut.LoadPassword(), true, focusTerminal)
                ? "已向当前终端提交密码。" : "当前终端无法提交密码。";
            return;
        }
        if (!CommandShortcut.TryReadVariables(shortcut.Variables, out var variables)) throw new InvalidDataException("快捷命令变量格式无效。");
        var missing = shortcut.UnfilledVariables(variables);
        if (missing.Length == 0) { SendShortcut(shortcut, terminal, variables, focusTerminal); return; }
        if (variableWindow != null) { variableWindow.Activate(); return; }
        var fields = missing.Select(variable => new TextBox { Watermark = "$" + variable }).ToArray();
        var error = new TextBlock { Foreground = Brushes.LightSalmon };
        var dialog = Dialog("填写快捷命令变量", fields.Cast<Control>().Append(error).ToArray());
        variableWindow = dialog;
        dialog.Closed += (_, _) => variableWindow = null;
        ((StackPanel)dialog.Content).Children.Add(Button(shortcut.StartsAutomatically ? "执行" : "填入", () => Safe(() =>
        {
            if (!ReferenceEquals(terminal.Send, transport) || !surfaces.Values.Contains(terminal))
            {
                error.Text = "原终端的连接已变化，请重新选择快捷命令。";
                return;
            }
            if (fields.Any(field => string.IsNullOrWhiteSpace(field.Text) || !CommandShortcut.IsSingleLine(field.Text)))
            {
                error.Text = "请给每个变量填写一个单行值。";
                return;
            }
            for (int i = 0; i < missing.Length; i++) variables[missing[i]] = fields[i].Text;
            dialog.Close();
            SendShortcut(shortcut, terminal, variables);
        })));
        dialog.Show(this);
        fields[0].Focus();
    });

    private void SendShortcut(CommandShortcut shortcut, TerminalSurface terminal, Dictionary<string, string> variables,
        bool focusTerminal = true)
    {
        var targetTab = surfaces.FirstOrDefault(item => item.Value == terminal).Key;
        if (targetTab == null || terminal.Send == null)
        {
            status.Text = "请在原终端的空闲命令提示符处执行快捷命令。";
            return;
        }
        if (focusTerminal || ActivePane != targetTab) ActivatePane(targetTab);
        if (terminal.AtAuthenticationPrompt && !shortcut.TerminalFlow)
        {
            var authentication = shortcut.ExpandCommands(variables);
            if (authentication is not { Length: 1 }) { status.Text = "认证提示只支持填入一行。"; return; }
            SafeAsync(async () =>
            {
                var transport = terminal.Send;
                var dialog = Dialog("填入认证提示", new TextBlock { Text = "将这条快捷命令填到当前认证提示？请按回车提交。",
                    TextWrapping = TextWrapping.Wrap });
                bool accepted = false;
                AddDialogActions(dialog, "填入", () => { accepted = true; dialog.Close(); });
                await dialog.ShowDialog(this);
                if (accepted && ActiveTerminal == terminal && terminal.AtAuthenticationPrompt && ReferenceEquals(terminal.Send, transport))
                    terminal.SubmitAuthentication(authentication[0], false);
            });
            return;
        }
        if (shortcut.TerminalFlow)
        {
            if (!terminal.StartTerminalFlow(ShortcutTerminalFlow.Parse(shortcut.Command, variables), focusTerminal))
                status.Text = "请在空闲的 POSIX 命令提示符处启动终端流程。";
            return;
        }
        var lines = shortcut.ExpandCommands(variables);
        if (lines == null) { status.Text = "快捷命令变量展开失败。"; return; }
        if (lines.Length > 1)
        {
            if (!terminal.StartShortcutSequence(lines, shortcut.AutoExecute, focusTerminal)) status.Text = "无法启动多行快捷命令。";
            return;
        }
        if (!terminal.AtShellPrompt)
        {
            if (!terminal.CanShowShortcutPreview)
            {
                status.Text = "请先返回命令行提示符。";
                return;
            }
            SafeAsync(async () =>
            {
                var transport = terminal.Send;
                var preview = new SelectableTextBlock { Text = lines[0], TextWrapping = TextWrapping.Wrap };
                var dialog = Dialog("快捷命令预览", new TextBlock { Text = "请确认当前终端已回到空闲命令行。" },
                    new ScrollViewer { Content = preview, MaxHeight = 140 });
                bool accepted = false;
                AddDialogActions(dialog, shortcut.AutoExecute ? "执行" : "填入", () => { accepted = true; dialog.Close(); });
                await dialog.ShowDialog(this);
                if (accepted && ActiveTerminal == terminal && terminal.CanShowShortcutPreview && ReferenceEquals(terminal.Send, transport))
                    terminal.SendInput(lines[0] + (shortcut.AutoExecute ? "\r" : ""));
            });
            return;
        }
        terminal.SendInput(lines[0] + (shortcut.AutoExecute ? "\r" : ""));
    }

    private void HandleShortcut(object sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == (commandModifier | KeyModifiers.Shift) && e.Key is Key.Left or Key.Right)
        {
            int count = tabs.Items.Count;
            if (count == 0) return;
            int direction = e.Key == Key.Right ? 1 : -1;
            ActivatePane((TabItem)tabs.Items[(Math.Max(0, tabs.SelectedIndex) + direction + count) % count]);
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers != commandModifier) return;
        if (!IsMac && e.Key == Key.T) OpenLocal();
        else if (!IsMac && e.Key == Key.W) CloseActiveTabOrWindow();
        else if (!IsMac && e.Key == Key.L) target.Focus();
        else if (e.Key == Key.D0) SwitchTerminal();
        else if (!IsMac && e.Key == Key.F) FindOutput();
        else if (e.Key >= Key.D1 && e.Key <= Key.D9 && e.Key - Key.D1 < tabs.Items.Count)
        {
            ActivatePane((TabItem)tabs.Items[e.Key - Key.D1]);
        }
        else return;
        e.Handled = true;
    }

    private void SwitchTerminal() => SafeAsync(async () =>
    {
        var pages = tabs.Items.OfType<TabItem>().ToArray();
        if (pages.Length == 0) return;
        var search = new TextBox { Watermark = "输入终端编号或名称" };
        var list = new ListBox { Height = 220 };
        var dialog = Dialog("切换终端", search, list);
        void Filter()
        {
            string query = search.Text?.Trim() ?? "";
            bool numbered = int.TryParse(query, out int number);
            list.Items.Clear();
            for (int i = 0; i < pages.Length; i++)
            {
                var title = TabTitle(pages[i]);
                if (numbered ? i + 1 != number : !title.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                    continue;
                list.Items.Add(new ListBoxItem { Tag = pages[i], Content = $"{i + 1}   {title} · {TabStatus(pages[i]).Text}" });
            }
            list.SelectedIndex = list.Items.Count > 0 ? 0 : -1;
        }
        void Select()
        {
            if ((list.SelectedItem as ListBoxItem)?.Tag is not TabItem tab) return;
            dialog.Close();
            ActivatePane(tab);
        }
        search.TextChanged += (_, _) => Filter();
        list.DoubleTapped += (_, _) => Select();
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Select();
        };
        ((StackPanel)dialog.Content).Children.Add(Button("切换", Select));
        dialog.Opened += (_, _) => search.Focus();
        Filter();
        await dialog.ShowDialog(this);
        ActiveTerminal?.Focus();
    });

    private void FindOutput()
    {
        if (ActiveTerminal is { } surface) FindOutput(surface);
    }

    private void FindOutput(TerminalSurface surface)
    {
        var search = new TextBox { Watermark = "输入要查找的文字" };
        var feedback = new TextBlock { Foreground = Brushes.LightSteelBlue };
        var dialog = Dialog("查找终端输出", search, feedback);
        void Find(bool older)
        {
            feedback.Text = surface.FindOutput(search.Text, older) ? "已在终端中选中结果" : "未找到匹配内容";
        }
        search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            Find((e.KeyModifiers & KeyModifiers.Shift) == 0);
            e.Handled = true;
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        actions.Children.Add(Button("查找较早的结果", () => Find(true)));
        actions.Children.Add(Button("查找较新的结果", () => Find(false)));
        ((StackPanel)dialog.Content).Children.Add(actions);
        dialog.Show(this);
        search.Focus();
    }
}

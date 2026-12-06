using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Avalonia.Platform.Storage;

namespace SuperTerm;

internal sealed partial class MainWindow
{
    private Window shortcutManager;
    private Action refreshShortcutManager;

    private void RefreshShortcutViews()
    {
        RefreshCommands();
        refreshShortcutManager?.Invoke();
    }

    private void DeleteShortcutEntry(Window owner, CommandShortcut entry)
    {
        if (!entry.IsFolder)
        {
            DeleteShortcutCommands(owner, [entry.Id], 0);
            return;
        }
        ConfirmShortcutDeletion(owner, "删除所选目录？目录内的项目会移到上一级。", () => shortcuts.RemoveFolder(entry.Id));
    }

    private void DeleteShortcutCommands(Window owner, Guid[] selected, int hidden)
    {
        if (selected.Length == 0) return;
        var ids = selected.ToHashSet();
        string prompt = $"删除所选的 {ids.Count} 条快捷命令？";
        if (hidden > 0) prompt += $" 其中 {hidden} 条位于当前视图之外。";
        ConfirmShortcutDeletion(owner, prompt, () => shortcuts.Update(items =>
            items.RemoveAll(item => !item.IsFolder && ids.Contains(item.Id))));
    }

    private void ConfirmShortcutDeletion(Window owner, string prompt, Action remove) => SafeAsync(async () =>
    {
        var dialog = Dialog("删除快捷命令", new TextBlock
        {
            Text = prompt,
            TextWrapping = TextWrapping.Wrap
        });
        bool confirmed = false;
        AddDialogActions(dialog, "删除", () => { confirmed = true; dialog.Close(); });
        await dialog.ShowDialog(owner);
        if (!confirmed) return;
        remove();
        RefreshShortcutViews();
    });

    private static bool CanRunShortcut(CommandShortcut entry) =>
        !entry.ShellScript;

    private async Task<CommandShortcut[]> ReadShortcutImport(Window owner = null)
    {
        var files = await (owner ?? this).StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "导入快捷命令", FileTypeFilter = [new FilePickerFileType("快捷命令 JSON") { Patterns = ["*.json"] }]
        });
        if (files.Count == 0) return null;
        using var stream = await files[0].OpenReadAsync();
        return CommandShortcutStore.Read(stream);
    }

    private void ShowShortcutManager() => Safe(() =>
    {
        if (shortcutManager != null) { shortcutManager.Activate(); return; }
        var window = new Window
        {
            Title = "快捷命令管理", Width = 760, Height = 510, MinWidth = 570, MinHeight = 375, CanResize = true,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        WorkspaceStyle.Install(window);
        void UpdateAppearance() => WorkspaceStyle.Update(window, window.ActualThemeVariant == ThemeVariant.Dark);
        window.ActualThemeVariantChanged += (_, _) => UpdateAppearance();
        UpdateAppearance();

        var drag = new LocalDrag<CommandShortcut>(window, Safe);
        var folders = new TreeView();
        var commands = new ListBox { SelectionMode = SelectionMode.Multiple };
        var heading = new TextBlock { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis };
        var message = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var search = new TextBox { Watermark = "按名称、命令或目录搜索" };
        search.Classes.Add("workspace-input");
        var perRow = Choices(new[] { "单行" }.Concat(Enumerable.Range(1, 20).Select(i => i.ToString())).ToArray(),
            Math.Clamp(preferences.CommandShortcutsPerRow, 0, 20));
        var showContent = new CheckBox { Content = "悬停显示命令内容", IsChecked = preferences.ShowShortcutCommandContent };
        var previewText = new SelectableTextBlock { FontFamily = new FontFamily("Menlo,monospace"), TextWrapping = TextWrapping.NoWrap };
        var preview = new Expander
        {
            Header = "命令预览", Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new ScrollViewer { Content = previewText, MaxHeight = 120,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto }
        };
        var empty = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.68, IsHitTestVisible = false };
        var commandPane = new Grid();
        commandPane.Children.Add(commands);
        commandPane.Children.Add(empty);
        Guid? scope = null;
        var directoryNodes = new Dictionary<Guid, TreeViewItem>();
        var checkedIds = new HashSet<Guid>();
        CommandShortcut[] entries = [];
        var byId = new Dictionary<Guid, CommandShortcut>();
        bool rebuilding = false;
        Guid Destination() => scope ?? Guid.Empty;
        CommandShortcut[] Selection() => commands.SelectedItems.OfType<ListBoxItem>()
            .Select(row => (CommandShortcut)row.Tag).ToArray();
        CommandShortcut Selected() => Selection() is [var entry] ? entry : null;
        Guid[] SelectedIds() => Selection().Select(item => item.Id).ToArray();
        Guid[] ActionIds() => checkedIds.Count > 0 ? checkedIds.ToArray() : SelectedIds();
        Guid[] ExportIds() => ActionIds().Where(id => byId.GetValueOrDefault(id) is { ForAuthentication: false }).ToArray();
        void DeleteSelected()
        {
            var ids = ActionIds();
            var visible = commands.Items.OfType<ListBoxItem>().Select(row => ((CommandShortcut)row.Tag).Id).ToHashSet();
            DeleteShortcutCommands(window, ids, ids.Count(id => !visible.Contains(id)));
        }
        string FolderPath(Guid id)
        {
            var parts = new Stack<string>();
            while (byId.GetValueOrDefault(id) is { IsFolder: true } folder)
            {
                parts.Push(folder.Title);
                id = folder.ParentId;
            }
            return parts.Count == 0 ? "未归类" : string.Join(" / ", parts);
        }
        void EditSelected()
        {
            if (Selected() is { } item) EditShortcut(window, item, item.ParentId, false, RefreshShortcutViews);
        }
        CommandShortcut Sibling(CommandShortcut selected, int direction)
        {
            if (selected == null) return null;
            var siblings = entries.Where(item => item.IsFolder == selected.IsFolder && item.ParentId == selected.ParentId).ToArray();
            int index = Array.FindIndex(siblings, item => item.Id == selected.Id);
            int next = index + direction;
            return index < 0 || next < 0 || next >= siblings.Length ? null : siblings[next];
        }
        void Move(CommandShortcut selected, int direction)
        {
            if (Sibling(selected, direction) is { } item) MoveShortcut(selected, selected.ParentId, item.Id, direction > 0);
        }
        var edit = Button("编辑", EditSelected);
        var delete = Button("删除所选", DeleteSelected);
        var up = Button("上移", () => Move(Selected(), -1));
        var down = Button("下移", () => Move(Selected(), 1));
        var export = Button("导出", () => { });
        var exportMenu = new MenuFlyout();
        var exportSelected = Item("导出所选…", () => SafeAsync(() => ExportShortcuts(ExportIds(), false, window)));
        var exportAll = Item("导出全部…", () => SafeAsync(() => ExportShortcuts(null, true, window)));
        var exportFolder = Item("导出当前目录…", () => SafeAsync(() => ExportShortcuts([Destination()], true, window)));
        exportMenu.Items.Add(exportSelected);
        exportMenu.Items.Add(exportAll);
        exportMenu.Items.Add(exportFolder);
        export.Flyout = exportMenu;

        void UpdateSelection()
        {
            var entry = Selected();
            edit.IsEnabled = entry != null;
            delete.IsEnabled = checkedIds.Count > 0 || commands.SelectedItems.Count > 0;
            up.IsEnabled = Sibling(entry, -1) != null;
            down.IsEnabled = Sibling(entry, 1) != null;
            exportSelected.IsEnabled = ExportIds().Length > 0;
            string count = checkedIds.Count == 0 ? "" : $" · 已勾选 {checkedIds.Count} 条";
            message.Text = $"{commands.Items.Count} 条命令{count}";
            exportFolder.IsVisible = Destination() != Guid.Empty;
            export.IsEnabled = entries.Any(item => !item.IsFolder && !item.ForAuthentication);
            preview.IsVisible = entry != null;
            FormatShortcutPreview(previewText, entry?.ForAuthentication == true ? "密码认证" : entry?.Command ?? "", entry?.Variables != null);
        }

        void RenderList()
        {
            var selected = SelectedIds().ToHashSet();
            heading.Text = scope == null ? "全部命令" : FolderPath(scope.Value);
            string query = search.Text?.Trim() ?? "";
            bool searching = query.Length != 0;
            var rows = entries.Where(item => !item.IsFolder && (scope == null || item.ParentId == scope))
                .Where(item => !searching || item.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    FolderPath(item.ParentId).Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    (!item.ForAuthentication && item.Command.Contains(query, StringComparison.CurrentCultureIgnoreCase)));
            commands.Items.Clear();
            foreach (var entry in rows)
            {
                string visibleCommand = entry.ForAuthentication ? "密码认证" : entry.ShellScript ? "旧版脚本" : entry.Command;
                var cells = new Grid { ColumnDefinitions = new ColumnDefinitions("28,1.1*,1.6*,.9*"), ColumnSpacing = 8 };
                var check = new CheckBox { IsChecked = checkedIds.Contains(entry.Id),
                    MinWidth = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
                Avalonia.Automation.AutomationProperties.SetName(check, "勾选 " + entry.Title);
                check.IsCheckedChanged += (_, _) =>
                {
                    if (check.IsChecked == true) checkedIds.Add(entry.Id);
                    else checkedIds.Remove(entry.Id);
                    UpdateSelection();
                };
                Add(cells, check, 0);
                Add(cells, SessionHeader(WorkspaceStyle.Bolt, entry.Title), 1);
                Add(cells, Cell(visibleCommand.Split('\n', 2)[0].TrimEnd('\r')), 2);
                Add(cells, Cell(FolderPath(entry.ParentId)), 3);
                var row = new ListBoxItem { Tag = entry, Content = cells, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                ToolTip.SetTip(row, ShortcutTooltip(entry));
                BindPointerMenu(row, ShortcutContext(entry, window, ExportIds, DeleteSelected),
                    () => { if (!commands.SelectedItems.Contains(row)) commands.SelectedItem = row; });
                drag.BindSource(row, entry, e => (e.Source as Visual)?.FindAncestorOfType<CheckBox>(true) == null,
                    captureOnPress: true);
                drag.BindTarget(row, (item, _) => !searching && !item.IsFolder && item.Id != entry.Id &&
                    CanMoveShortcut(entries, item, entry.ParentId),
                    (item, point) => MoveShortcut(item, entry.ParentId, entry.Id, point.Y >= row.Bounds.Height / 2));
                commands.Items.Add(row);
                if (selected.Contains(entry.Id)) commands.SelectedItems.Add(row);
            }
            empty.Text = searching ? "没有符合条件的快捷命令" : "此目录暂无快捷命令";
            empty.IsVisible = commands.Items.Count == 0;
            UpdateSelection();
        }
        static TextBlock Cell(string text) => new()
        {
            Text = text, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        void Render()
        {
            rebuilding = true;
            try
            {
                var oldNodes = directoryNodes.ToDictionary(pair => pair.Key, pair => pair.Value.IsExpanded);
                entries = shortcuts.Load();
                byId = entries.ToDictionary(item => item.Id);
                checkedIds.RemoveWhere(id => !byId.ContainsKey(id));
                directoryNodes.Clear();
                folders.Items.Clear();
                var all = new TreeViewItem { Header = SessionHeader(WorkspaceStyle.Terminal, "全部命令") };
                var root = new TreeViewItem { Header = SessionHeader(WorkspaceStyle.Folder, "未归类"), Tag = Guid.Empty };
                var rootMenu = ShortcutContext(null, window);
                BindPointerMenu(root, rootMenu, () => folders.SelectedItem = root);
                drag.BindTarget(root, (item, _) => CanMoveShortcut(entries, item, Guid.Empty),
                    (item, _) => MoveShortcut(item, Guid.Empty, null, true));
                folders.Items.Add(all);
                folders.Items.Add(root);
                directoryNodes[Guid.Empty] = root;
                var children = entries.Where(item => item.IsFolder).ToLookup(item => item.ParentId);
                AddFolders(folders.Items, Guid.Empty, 0);
                var selectedNode = scope.HasValue ? directoryNodes.GetValueOrDefault(scope.Value) : null;
                if (selectedNode == null) scope = null;
                folders.SelectedItem = selectedNode ?? all;

                void AddFolders(ItemCollection nodes, Guid parent, int depth)
                {
                    foreach (var folder in children[parent])
                    {
                        var header = new Border { Background = Brushes.Transparent, MinHeight = 24,
                            Child = FolderTreeHeader(folder.Title, depth) };
                        var node = new TreeViewItem { Tag = folder.Id, Header = header,
                            IsExpanded = oldNodes.GetValueOrDefault(folder.Id, true) };
                        ToolTip.SetTip(header, FolderPath(folder.Id));
                        directoryNodes.Add(folder.Id, node);
                        nodes.Add(node);
                        var menu = ShortcutContext(folder, window);
                        menu.Items.Insert(3, Item("上移", () => Move(folder, -1)));
                        menu.Items.Insert(4, Item("下移", () => Move(folder, 1)));
                        BindPointerMenu(header, menu, () => folders.SelectedItem = node);
                        drag.BindSource(header, folder, captureOnPress: true);
                        bool Into(CommandShortcut from, Point point) => !from.IsFolder ||
                            point.Y / Math.Max(1, header.Bounds.Height) is >= 0.25 and <= 0.75;
                        drag.BindTarget(header, (item, point) => item.Id != folder.Id &&
                            CanMoveShortcut(entries, item, Into(item, point) ? folder.Id : folder.ParentId), (item, point) =>
                            MoveShortcut(item, Into(item, point) ? folder.Id : folder.ParentId,
                                Into(item, point) ? null : folder.Id, point.Y >= header.Bounds.Height / 2),
                            () => node.IsExpanded = true);
                        AddFolders(node.Items, folder.Id, depth + 1);
                    }
                }
            }
            finally { rebuilding = false; }
            RenderList();
        }
        commands.SelectionChanged += (_, _) => { if (!rebuilding) UpdateSelection(); };
        folders.SelectionChanged += (_, _) =>
        {
            if (rebuilding) return;
            scope = (folders.SelectedItem as TreeViewItem)?.Tag as Guid?;
            RenderList();
        };
        search.TextChanged += (_, _) => Safe(RenderList);
        commands.DoubleTapped += (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true)?.Tag is CommandShortcut item)
                EditShortcut(window, item, item.ParentId, false, RefreshShortcutViews);
        };
        commands.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { EditSelected(); e.Handled = true; }
            else if (e.Key == Key.A && e.KeyModifiers == (IsMac ? KeyModifiers.Meta : KeyModifiers.Control))
            {
                commands.SelectAll();
                e.Handled = true;
            }
        };
        drag.BindTarget(commands, (item, _) => !item.IsFolder && scope.HasValue && CanMoveShortcut(entries, item, Destination()),
            (item, _) => MoveShortcut(item, Destination(), null, true));
        perRow.SelectionChanged += (_, _) => Safe(() =>
        {
            if (perRow.SelectedIndex < 0) return;
            preferences.CommandShortcutsPerRow = perRow.SelectedIndex;
            preferences.Save();
            RefreshCommands();
        });
        bool syncingShowContent = false;
        showContent.IsCheckedChanged += (_, _) =>
        {
            if (syncingShowContent) return;
            bool enabled = showContent.IsChecked == true;
            Safe(() =>
            {
                var saved = AppPreferences.Load();
                saved.ShowShortcutCommandContent = enabled;
                try { saved.Save(); }
                catch
                {
                    syncingShowContent = true;
                    showContent.IsChecked = preferences.ShowShortcutCommandContent;
                    syncingShowContent = false;
                    throw;
                }
                var desktop = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
                foreach (var main in (desktop?.Windows.OfType<MainWindow>() ?? []).Append(this).Distinct())
                {
                    main.preferences.ShowShortcutCommandContent = enabled;
                    main.RefreshShortcutViews();
                }
            });
        };
        void RefreshManager()
        {
            syncingShowContent = true;
            showContent.IsChecked = preferences.ShowShortcutCommandContent;
            syncingShowContent = false;
            Render();
        }

        var searchRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,76"), ColumnSpacing = 8 };
        Add(searchRow, search, 0);
        Add(searchRow, new TextBlock { Text = "每行显示", VerticalAlignment = VerticalAlignment.Center }, 1);
        Add(searchRow, perRow, 2);
        var columnHeadings = new Grid { ColumnDefinitions = new ColumnDefinitions("28,1.1*,1.6*,.9*"),
            ColumnSpacing = 8, Margin = new Thickness(10, 0, 6, 0), Opacity = 0.7 };
        Add(columnHeadings, Cell("勾选"), 0);
        Add(columnHeadings, Cell("名称"), 1);
        Add(columnHeadings, Cell("命令"), 2);
        Add(columnHeadings, Cell("目录"), 3);
        var left = new DockPanel { Margin = new Thickness(7) };
        var directoryHeading = Heading(new TextBlock { Text = "目录", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
            Button("新建", () => EditShortcut(window, null, Destination(), true, RefreshShortcutViews)));
        DockPanel.SetDock(directoryHeading, Dock.Top);
        left.Children.Add(directoryHeading);
        left.Children.Add(folders);
        var right = new DockPanel { Margin = new Thickness(7) };
        var actions = Horizontal(edit, delete, up, down);
        var commandHeading = Heading(heading, Button("添加命令", () => EditShortcut(window, null, Destination(), false, RefreshShortcutViews)));
        foreach (var control in new Control[] { commandHeading, actions, columnHeadings })
        {
            DockPanel.SetDock(control, Dock.Top);
            right.Children.Add(control);
        }
        DockPanel.SetDock(preview, Dock.Bottom);
        right.Children.Add(preview);
        right.Children.Add(commandPane);
        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("185,5,*") };
        split.ColumnDefinitions[0].MinWidth = 135;
        Add(split, left, 0);
        Add(split, new GridSplitter { Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns,
            HorizontalAlignment = HorizontalAlignment.Stretch }, 1);
        Add(split, right, 2);
        var footer = Heading(message, Horizontal(Button("导入", () => SafeAsync(async () =>
        {
            var imported = await ReadShortcutImport(window);
            if (imported == null) return;
            int added = shortcuts.Import(imported);
            RefreshShortcutViews();
            message.Text = $"新增 {added} 条";
        })), export, Button("完成", window.Close)));
        var frame = new Grid { Margin = new Thickness(12), RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), RowSpacing = 6 };
        frame.Children.Add(searchRow);
        Grid.SetRow(showContent, 1);
        frame.Children.Add(showContent);
        Grid.SetRow(split, 2);
        frame.Children.Add(split);
        Grid.SetRow(footer, 3);
        frame.Children.Add(footer);
        window.Content = frame;
        Render();
        shortcutManager = window;
        refreshShortcutManager = RefreshManager;
        window.Closed += (_, _) => { shortcutManager = null; refreshShortcutManager = null; };
        window.Show(this);

        static StackPanel Horizontal(params Control[] items)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 3) };
            foreach (var item in items) panel.Children.Add(item);
            return panel;
        }
        static Grid Heading(Control label, Control action)
        {
            var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            Add(layout, label, 0);
            Add(layout, action, 1);
            return layout;
        }
    });


    private static void FormatShortcutPreview(SelectableTextBlock preview, string text, bool recognize)
    {
        var inlines = preview.Inlines;
        inlines.Clear();
        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) inlines.Add(new LineBreak());
            inlines.Add(new Run($"{i + 1,3}  ") { Foreground = WorkspaceStyle.Brush("#818C9C") });
            string line = lines[i];
            int position = 0;
            if (recognize)
                foreach (System.Text.RegularExpressions.Match match in CommandShortcut.TemplateVariable.Matches(line))
                {
                    inlines.Add(new Run(line[position..match.Index]));
                    inlines.Add(new Run(match.Value) { Foreground = WorkspaceStyle.Brush("#147CCB"), FontWeight = FontWeight.SemiBold });
                    position = match.Index + match.Length;
                }
            inlines.Add(new Run(line[position..]));
        }
    }

    private void EditShortcut(Window owner, CommandShortcut existing, Guid parent, bool folder, Action refresh) => SafeAsync(async () =>
    {
        var name = new TextBox { Watermark = folder ? "目录名称" : "命令名称（可选）", Text = existing?.Name, MaxLength = CommandShortcut.NameLimit };
        var command = new TextBox { Watermark = "命令内容", Text = existing?.Command, MaxLength = CommandShortcut.CommandLimit,
            AcceptsReturn = true, Height = 150, TextWrapping = TextWrapping.NoWrap, FontFamily = new FontFamily("Menlo,Consolas,monospace") };
        ScrollViewer.SetHorizontalScrollBarVisibility(command, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(command, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        var sequence = new CheckBox { Content = "多条命令（按换行、; 或 ；分隔）", IsChecked = existing == null || existing.IsSequence };
        var recognize = new CheckBox { Content = "识别 $变量", IsChecked = existing == null || existing.Variables != null ||
            !CommandShortcut.TemplateVariable.IsMatch(existing.Command) };
        var auto = new CheckBox { Content = "点击后自动回车", IsChecked = existing?.AutoExecute ?? false };
        var flow = new CheckBox { Content = "终端流程", IsChecked = existing?.TerminalFlow ?? false };
        var authenticate = new CheckBox { Content = "用于密码认证", IsChecked = existing?.ForAuthentication ?? false };
        var password = new TextBox { Watermark = existing?.ForAuthentication == true ? "留空保留原密码" : "认证密码",
            PasswordChar = '●', MaxLength = CommandShortcut.CommandLimit };
        CommandShortcut.TryReadVariables(existing?.Variables, out var values);
        var inputs = new Dictionary<string, TextBox>(StringComparer.Ordinal);
        var variables = new StackPanel { Spacing = 4 };
        var variableScroll = new ScrollViewer { Content = variables, MaxHeight = 100 };
        var previewText = new SelectableTextBlock { FontFamily = command.FontFamily, FontSize = 12, TextWrapping = TextWrapping.NoWrap };
        var preview = new ScrollViewer { Content = previewText, MaxHeight = 70, HorizontalScrollBarVisibility =
            Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        var hint = new TextBlock { FontSize = 12, Opacity = 0.78, TextWrapping = TextWrapping.Wrap };
        var options = new WrapPanel { ItemSpacing = 12 };
        foreach (var option in new[] { sequence, recognize, auto, flow }) options.Children.Add(option);
        string CommandText() => (command.Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        string[] VariableNames() => CommandShortcut.TemplateVariable.Matches(CommandText()).Cast<System.Text.RegularExpressions.Match>()
            .Select(CommandShortcut.ReferenceName).Concat(values.Keys.Where(key => !key.All(c => c is >= 'A' and <= 'Z')))
            .Distinct(StringComparer.Ordinal).ToArray();
        void RefreshVariables()
        {
            FormatShortcutPreview(previewText, CommandText(), recognize.IsChecked == true);
            var names = VariableNames();
            if (names.SequenceEqual(inputs.Keys)) return;
            foreach (var (key, input) in inputs) values[key] = input.Text ?? "";
            variables.Children.Clear();
            inputs.Clear();
            foreach (string key in names)
            {
                var input = new TextBox { Text = values.GetValueOrDefault(key), Watermark = "留空时运行前询问", MaxLength = CommandShortcut.CommandLimit };
                inputs.Add(key, input);
                variables.Children.Add(ProfileRow("$" + key, input));
            }
        }
        bool autoBeforeFlow = existing?.AutoExecute == true;
        bool sequenceBeforeFlow = sequence.IsChecked == true;
        void UpdateMode()
        {
            bool secret = authenticate.IsChecked == true;
            bool terminalFlow = flow.IsChecked == true;
            auto.IsEnabled = sequence.IsEnabled = !secret && !terminalFlow;
            recognize.IsEnabled = flow.IsEnabled = !secret;
            authenticate.IsEnabled = !terminalFlow;
            command.IsVisible = options.IsVisible = preview.IsVisible = !secret;
            variableScroll.IsVisible = !secret && recognize.IsChecked == true && inputs.Count > 0;
            password.IsVisible = secret;
            hint.Text = secret ? "点击后向当前终端发送密码并回车。" :
                terminalFlow ? "终端流程自动执行。可用 @if contains、@elif、@else、@endif 和 @stop。" :
                "预览按实际命令行编号。变量值留空时，执行前会弹窗询问。";
        }
        flow.IsCheckedChanged += (_, _) =>
        {
            if (flow.IsChecked == true)
            {
                autoBeforeFlow = auto.IsChecked == true;
                sequenceBeforeFlow = sequence.IsChecked == true;
                auto.IsChecked = true;
                sequence.IsChecked = false;
            }
            else
            {
                auto.IsChecked = autoBeforeFlow;
                sequence.IsChecked = sequenceBeforeFlow || CommandText().Contains('\n');
            }
            UpdateMode();
        };
        if (flow.IsChecked == true) { auto.IsChecked = true; sequence.IsChecked = false; }
        authenticate.IsCheckedChanged += (_, _) => { if (authenticate.IsChecked != true) password.Clear(); UpdateMode(); };
        recognize.IsCheckedChanged += (_, _) => { RefreshVariables(); UpdateMode(); };
        bool previouslyMultiline = CommandText().Contains('\n');
        command.TextChanged += (_, _) =>
        {
            bool multiline = CommandText().Contains('\n');
            if (multiline && !previouslyMultiline && flow.IsChecked != true) sequence.IsChecked = true;
            previouslyMultiline = multiline;
            RefreshVariables();
            UpdateMode();
        };
        RefreshVariables();
        UpdateMode();
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.IndianRed };
        var dialog = folder ? Dialog("快捷命令目录", name, error) :
            Dialog("快捷命令", name, authenticate, command, password, options, variableScroll, preview, hint, error);
        if (!folder) dialog.Width = 650;
        AddDialogActions(dialog, "保存", () =>
        {
            try
            {
                bool secret = !folder && authenticate.IsChecked == true;
                bool terminalFlow = !folder && !secret && flow.IsChecked == true;
                string text = CommandText();
                bool legacy = !folder && !secret && existing?.ShellScript == true && text == existing.Command;
                if (legacy && terminalFlow) throw new InvalidDataException("请先把旧版脚本改为逐行命令和终端流程指令。");
                if (!folder && !secret && !legacy && !terminalFlow && sequence.IsChecked != true && !CommandShortcut.IsSingleLine(text))
                    throw new InvalidDataException("请输入一行命令，或勾选「多条命令」。");
                if (terminalFlow) ShortcutTerminalFlow.Parse(text, null);
                var entry = new CommandShortcut
                {
                    Id = existing?.Id ?? Guid.NewGuid(), ParentId = parent, IsFolder = folder,
                    Name = name.Text?.Trim() ?? "",
                    Command = folder || secret ? "" : !legacy && !terminalFlow && sequence.IsChecked == true
                        ? CommandShortcut.NormalizeSequence(text) : text,
                    AutoExecute = !folder && !secret && (terminalFlow ? autoBeforeFlow : auto.IsChecked == true),
                    TerminalFlow = terminalFlow, ShellScript = legacy,
                    Variables = folder || secret || recognize.IsChecked != true ? null :
                        string.Join('\n', inputs.Select(pair => "$" + pair.Key + "=" + (pair.Value.Text ?? "")))
                };
                if (secret)
                {
                    if (string.IsNullOrEmpty(password.Text)) entry.ProtectedPassword = existing?.ProtectedPassword;
                    else if (CommandShortcut.IsSingleLine(password.Text)) entry.SavePassword(password.Text);
                    if (entry.ProtectedPassword == null) throw new InvalidDataException("请输入有效的单行密码。");
                }
                if (!entry.IsValid()) throw new InvalidDataException(folder ? "请输入有效的目录名称。" : "请检查命令内容及变量格式。");
                shortcuts.Update(items =>
                {
                    if (existing == null) items.Add(entry);
                    else
                    {
                        int index = items.FindIndex(item => item.Id == existing.Id);
                        if (index < 0) throw new InvalidDataException("此项目已被删除。");
                        items[index] = entry;
                    }
                });
                dialog.Close();
                Safe(refresh);
            }
            catch (Exception failure) { error.Text = failure.Message; }
        });
        if (!folder)
        {
            var panel = (StackPanel)dialog.Content;
            dialog.Content = null;
            dialog.Content = new ScrollViewer { Content = panel };
            dialog.SizeToContent = SizeToContent.Manual;
            dialog.Height = 610;
            dialog.MaxHeight = 670;
            dialog.CanResize = true;
            dialog.MinWidth = 440;
            dialog.MinHeight = 330;
        }
        await ShowToolWindow(dialog, owner);
    });
}


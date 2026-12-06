using Avalonia;
using Avalonia.Animation;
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
    private readonly StackPanel shortcutRows = new() { Spacing = 5, Background = Brushes.Transparent };
    private readonly Dictionary<Guid, Flyout> openShortcutFolders = new();
    private LocalDrag<CommandShortcut> shortcutToolbarDrag;

    private sealed class ShortcutFolderFlyout : Flyout
    {
        public ShortcutFolderFlyout()
        {
            Popup.ShouldUseOverlayLayer = true;
            Popup.IsLightDismissEnabled = false;
            ShowMode = FlyoutShowMode.Transient;
        }
    }

    private Control ShortcutButtons()
    {
        var scroll = new ScrollViewer
        {
            Content = shortcutRows, MinHeight = 30, MaxHeight = 65, Background = Brushes.Transparent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden
        };
        var horizontal = new ScrollBar
        {
            Orientation = Orientation.Horizontal, Visibility = ScrollBarVisibility.Visible,
            AllowAutoHide = false, Height = 8, Focusable = false, SmallChange = 36,
            IsVisible = false, IsHitTestVisible = false, Opacity = 0
        };
        horizontal.Resources["ScrollBarSize"] = 8d;
        horizontal.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(120) }];
        Avalonia.Automation.AutomationProperties.SetName(horizontal, "横向滚动快捷命令");
        var strip = new DockPanel { Background = Brushes.Transparent };
        DockPanel.SetDock(horizontal, Dock.Bottom);
        strip.Children.Add(horizontal);
        strip.Children.Add(scroll);
        bool draggingThumb = false;
        bool updatingScroll = false;
        void RevealBar()
        {
            bool reveal = horizontal.IsVisible && (strip.IsPointerOver || draggingThumb);
            horizontal.IsHitTestVisible = reveal;
            horizontal.Opacity = reveal ? 1 : 0;
        }
        strip.PointerEntered += (_, _) => RevealBar();
        strip.PointerExited += (_, _) => RevealBar();
        horizontal.AddHandler(Thumb.DragStartedEvent, (_, _) => { draggingThumb = true; RevealBar(); });
        horizontal.AddHandler(Thumb.DragCompletedEvent, (_, _) => { draggingThumb = false; RevealBar(); });
        scroll.ScrollChanged += (_, _) =>
        {
            updatingScroll = true;
            try
            {
                horizontal.Maximum = Math.Max(0, scroll.Extent.Width - scroll.Viewport.Width);
                horizontal.ViewportSize = horizontal.LargeChange = scroll.Viewport.Width;
                horizontal.Value = scroll.Offset.X;
                horizontal.IsVisible = horizontal.Maximum > 0.5;
                RevealBar();
            }
            finally { updatingScroll = false; }
        };
        horizontal.ValueChanged += (_, _) =>
        {
            if (!updatingScroll) scroll.Offset = new Vector(horizontal.Value, scroll.Offset.Y);
        };
        strip.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (e.Delta.X != 0 || !horizontal.IsVisible ||
                (e.KeyModifiers & KeyModifiers.Shift) == 0 && scroll.Extent.Height > scroll.Viewport.Height)
                return;
            scroll.Offset = new Vector(Math.Clamp(scroll.Offset.X - e.Delta.Y * 36, 0, horizontal.Maximum), scroll.Offset.Y);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        shortcutToolbarDrag = new LocalDrag<CommandShortcut>(this, Safe);
        BindPointerMenu(scroll, ShortcutContext(null));
        shortcutToolbarDrag.BindTarget(scroll, (item, _) => CanMoveShortcut(item, Guid.Empty),
            (item, _) => MoveShortcut(item, Guid.Empty, null, true));
        return strip;
    }

    private void BuildShortcutButtons(CommandShortcut[] entries)
    {
        shortcutRows.Children.Clear();
        int perRow = Math.Clamp(preferences.CommandShortcutsPerRow, 0, 20);
        var items = entries.Where(entry => entry.ParentId == Guid.Empty).ToArray();
        int columns = perRow == 0 ? Math.Max(1, items.Length) : perRow;
        for (int index = 0; index < items.Length; index += columns)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var entry in items.Skip(index).Take(columns))
                row.Children.Add(ShortcutButton(entry, entries, false));
            shortcutRows.Children.Add(row);
        }
    }

    private Button ShortcutButton(CommandShortcut entry, CommandShortcut[] entries, bool nested)
    {
        var button = Button("", () => { if (!entry.IsFolder) InsertShortcut(entry, focusTerminal: !nested); });
        Action openFolder = null;
        button.Padding = new Thickness(7, 3);
        button.MinHeight = nested ? 28 : 30;
        button.Focusable = false;
        var title = new TextBlock
        {
            Text = entry.Title, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 112,
            FontSize = 12, LineHeight = 17, VerticalAlignment = VerticalAlignment.Center
        };
        if (IsMac) title.FontFamily = new FontFamily("PingFang SC, Helvetica Neue, sans-serif");
        ToolTip.SetTip(button, ShortcutTooltip(entry));
        Avalonia.Automation.AutomationProperties.SetName(button, entry.Title);
        if (entry.IsFolder || nested)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(WorkspaceStyle.Icon(entry.IsFolder ? WorkspaceStyle.Folder : WorkspaceStyle.Terminal));
            content.Children.Add(title);
            button.Content = content;
        }
        else button.Content = title;
        if (nested) button.HorizontalContentAlignment = HorizontalAlignment.Left;
        if (entry.IsFolder)
        {
            button.Classes.Add("shortcut-folder");
            var scroll = new ScrollViewer
            {
                MaxHeight = 260, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            var list = new StackPanel { Spacing = 3 };
            foreach (var child in entries.Where(item => item.ParentId == entry.Id))
            {
                var childButton = ShortcutButton(child, entries, true);
                childButton.HorizontalAlignment = HorizontalAlignment.Stretch;
                list.Children.Add(childButton);
            }
            if (list.Children.Count == 0) list.Children.Add(new TextBlock { Text = "空目录" });
            scroll.Content = list;
            var flyout = new ShortcutFolderFlyout
            {
                Content = scroll, Placement = nested ? PlacementMode.RightEdgeAlignedTop : PlacementMode.TopEdgeAlignedLeft,
                ShowMode = FlyoutShowMode.Transient
            };
            button.Flyout = flyout;
            openFolder = () => { if (!flyout.IsOpen && button.IsEffectivelyVisible) flyout.ShowAt(button); };
            var hover = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            hover.Tick += (_, _) =>
            {
                hover.Stop();
                if (!shortcutToolbarDrag.IsActive && button.IsPointerOver) openFolder();
            };
            button.PointerEntered += (_, _) =>
            {
                if (shortcutToolbarDrag.IsActive || button.ContextMenu?.IsOpen == true) return;
                if (nested) hover.Start();
                else openFolder();
            };
            button.PointerExited += (_, _) => hover.Stop();
            bool ContainsPointerOrMenu() => button.IsPointerOver || scroll.IsPointerOver ||
                button.ContextMenu?.IsOpen == true || list.Children.OfType<Button>()
                    .Any(child => child.ContextMenu?.IsOpen == true || child.Flyout?.IsOpen == true);
            long? outsideSince = null;
            var dismiss = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(65) };
            dismiss.Tick += (_, _) =>
            {
                if (shortcutToolbarDrag.IsActive || ContainsPointerOrMenu()) { outsideSince = null; return; }
                long now = Environment.TickCount64;
                outsideSince ??= now;
                if (now - outsideSince >= 550) flyout.Hide();
            };
            flyout.Opened += (_, _) =>
            {
                if (openShortcutFolders.GetValueOrDefault(entry.ParentId) is { } previous && previous != flyout)
                    previous.Hide();
                openShortcutFolders[entry.ParentId] = flyout;
                outsideSince = null;
                dismiss.Start();
            };
            flyout.Closed += (_, _) =>
            {
                dismiss.Stop();
                if (openShortcutFolders.GetValueOrDefault(entry.ParentId) == flyout)
                    openShortcutFolders.Remove(entry.ParentId);
                foreach (var child in list.Children.OfType<Button>())
                {
                    child.ContextMenu?.Close();
                    child.Flyout?.Hide();
                }
            };
            shortcutToolbarDrag.BindTarget(scroll, (item, _) => CanMoveShortcut(entries, item, entry.Id),
                (item, _) => MoveShortcut(item, entry.Id, null, true));
            button.DetachedFromVisualTree += (_, _) => { hover.Stop(); dismiss.Stop(); flyout.Hide(); };
        }
        shortcutToolbarDrag.BindSource(button, entry);
        double Relative(Point point) => nested ? point.Y / Math.Max(1, button.Bounds.Height) : point.X / Math.Max(1, button.Bounds.Width);
        bool Into(Point point) => entry.IsFolder && Relative(point) is >= 0.23 and <= 0.77;
        shortcutToolbarDrag.BindTarget(button, (item, point) => item.Id != entry.Id && CanMoveShortcut(entries, item, Into(point) ? entry.Id : entry.ParentId),
            (item, point) => MoveShortcut(item, Into(point) ? entry.Id : entry.ParentId,
                Into(point) ? null : entry.Id, Relative(point) > 0.5), openFolder);
        BindPointerMenu(button, ShortcutContext(entry));
        return button;
    }

    private bool CanMoveShortcut(CommandShortcut source, Guid parent)
    {
        var entries = shortcuts.Load();
        return CanMoveShortcut(entries, source, parent);
    }

    private string ShortcutTooltip(CommandShortcut entry) =>
        preferences.ShowShortcutCommandContent && !entry.ForAuthentication && !entry.IsFolder
            ? $"{entry.Title}\n{entry.Command}" : entry.Title;

    private static bool CanMoveShortcut(CommandShortcut[] entries, CommandShortcut source, Guid parent)
    {
        int depth = 0;
        while (parent != Guid.Empty)
        {
            if (parent == source.Id || ++depth > CommandShortcutStore.MaxFolderDepth) return false;
            var folder = entries.FirstOrDefault(item => item.Id == parent && item.IsFolder);
            if (folder == null) return false;
            parent = folder.ParentId;
        }
        int Height(Guid id) => entries.Where(item => item.ParentId == id && item.IsFolder)
            .Select(item => 1 + Height(item.Id)).DefaultIfEmpty(0).Max();
        return !source.IsFolder || depth + 1 + Height(source.Id) <= CommandShortcutStore.MaxFolderDepth;
    }

    private void MoveShortcut(CommandShortcut entry, Guid parent, Guid? anchor, bool after)
    {
        shortcuts.MoveTo(entry.Id, parent, anchor, after);
        RefreshShortcutViews();
    }

    private void MoveShortcutUp(CommandShortcut entry) => Safe(() =>
    {
        var parent = shortcuts.Load().FirstOrDefault(folder => folder.Id == entry.ParentId);
        if (parent != null) MoveShortcut(entry, parent.ParentId, parent.Id, true);
    });

    private ContextMenu ShortcutContext(CommandShortcut entry, Window owner = null, Func<Guid[]> exportIds = null,
        Action deleteSelection = null)
    {
        var menu = new ContextMenu();
        void Edit(CommandShortcut item, Guid parent, bool folder)
            => EditShortcut(owner ?? this, item, parent, folder, RefreshShortcutViews);
        if (entry == null)
        {
            menu.Items.Add(Item("新建快捷命令…", () => Edit(null, Guid.Empty, false)));
            menu.Items.Add(Item("新建命令目录…", () => Edit(null, Guid.Empty, true)));
        }
        else
        {
            if (entry.IsFolder)
            {
                menu.Items.Add(Item("在此添加命令…", () => Edit(null, entry.Id, false)));
                menu.Items.Add(Item("在此新建目录…", () => Edit(null, entry.Id, true)));
            }
            else if (!entry.ForAuthentication && !entry.ShellScript)
                menu.Items.Add(Item("批量执行命令…", () => ExecuteShortcutBatch(entry)));
            menu.Items.Add(Item(entry.IsFolder ? "重命名目录…" : "编辑…", () => Edit(entry, entry.ParentId, entry.IsFolder)));
            if (entry.ParentId != Guid.Empty)
                menu.Items.Add(Item("移到上一级", () => MoveShortcutUp(entry)));
            if (!entry.ForAuthentication)
                menu.Items.Add(Item(entry.IsFolder ? "导出目录…" : "导出此快捷命令…", () => ExportShortcutEntry(entry, owner)));
            if (exportIds != null)
            {
                var export = Item("导出所选…", () => SafeAsync(() => ExportShortcuts(exportIds(), false, owner)));
                menu.Items.Add(export);
                menu.Opened += (_, _) => export.IsEnabled = exportIds().Length > 0;
            }
            if (deleteSelection != null) menu.Items.Add(Item("删除所选…", deleteSelection));
            menu.Items.Add(Item(entry.IsFolder ? "删除目录…" : deleteSelection == null ? "删除…" : "删除此快捷命令…",
                () => DeleteShortcutEntry(owner ?? this, entry)));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("快捷命令管理…", ShowShortcutManager));
        return menu;
    }

    private void ExportShortcutEntry(CommandShortcut entry, Window owner = null) => SafeAsync(async () =>
    {
        await ExportShortcuts(new[] { entry.Id }, entry.IsFolder, owner);
    });

    private async Task ExportShortcuts(Guid[] ids, bool batch, Window owner = null)
    {
        var chosen = shortcuts.Exportable(ids == null ? null : ids.ToHashSet());
        if (chosen.Length == 0) { status.Text = "没有可导出的快捷命令。"; return; }
        var entry = !batch && ids?.Length == 1 ? chosen.FirstOrDefault(item => item.Id == ids[0] && !item.IsFolder) : null;
        string name = entry == null ? "SuperTerm" :
            string.Concat(entry.Title.Where(c => !char.IsControl(c) && c is not '/' and not '\\' and not ':'));
        if (name.Length > 64) name = name[..(char.IsHighSurrogate(name[63]) ? 63 : 64)];
        if (string.IsNullOrWhiteSpace(name)) name = "SuperTerm";
        await SaveFile("导出快捷命令", name + "快捷命令_" + TimeStamp() + ".json", output => CommandShortcutStore.Write(output, chosen), owner);
    }

    private void ExecuteShortcutBatch(CommandShortcut entry) => SafeAsync(async () =>
    {
        if (!CommandShortcut.TryReadVariables(entry.Variables, out var variables)) throw new InvalidDataException("快捷命令变量格式无效。");
        string[] required = entry.UnfilledVariables(variables);
        if (required.Length > 0)
        {
            var inputs = required.Select(item => new TextBox { Watermark = "$" + item }).ToArray();
            var dialog = Dialog("填写快捷命令变量", inputs);
            bool confirmed = false;
            AddDialogActions(dialog, "确定", () =>
            {
                if (inputs.Any(item => string.IsNullOrWhiteSpace(item.Text) || !CommandShortcut.IsSingleLine(item.Text))) return;
                confirmed = true;
                dialog.Close();
            });
            await ShowToolWindow(dialog, this);
            if (!confirmed) return;
            for (int index = 0; index < required.Length; index++) variables[required[index]] = inputs[index].Text;
        }
        var selected = await ChooseTerminalTabs("批量执行快捷命令", TerminalTabs().Where(tab => surfaces.GetValueOrDefault(tab)?.Send != null).ToArray());
        int sent = 0;
        foreach (var tab in selected)
        {
            if (surfaces.GetValueOrDefault(tab) is not { AtShellPrompt: true, Send: not null } surface) continue;
            if (entry.TerminalFlow)
            {
                if (!surface.StartTerminalFlow(ShortcutTerminalFlow.Parse(entry.Command, variables), focus: false)) continue;
            }
            else
            {
                var commands = entry.ExpandCommands(variables);
                if (commands == null || commands.Length == 0) continue;
                if (commands.Length == 1) surface.SendInput(commands[0] + "\r");
                else if (!surface.StartShortcutSequence(commands, true, focus: false)) continue;
            }
            sent++;
        }
        if (selected.Length > 0) status.Text = $"已向 {sent} 个终端发送快捷命令。";
    });
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace SuperTerm;

internal sealed partial class MainWindow
{
    private void RecordRecent(SessionProfile profile)
    {
        if (preferences.RecentConnectionCount > 0) Safe(() => new RecentConnectionStore(dataDirectory).Record(profile));
    }

    private void SaveActiveSession()
    {
        if (ActivePane is not TabItem tab || !tabProfiles.TryGetValue(tab, out var active))
        {
            status.Text = "请选择一个连接会话。";
            return;
        }
        SaveSessionCopy(active);
    }

    private void SaveSessionCopy(SessionProfile source)
    {
        var copy = source.Copy();
        copy.Id = Guid.NewGuid();
        copy.Folder = null;
        EditSession(copy, saveAs: true);
    }

    private void ShowRecentConnections() => SafeAsync(async () =>
    {
        var recent = new RecentConnectionStore(dataDirectory);
        var search = new TextBox { Watermark = "搜索会话、地址或协议" };
        var list = new ListBox { Height = 275, SelectionMode = SelectionMode.Multiple };
        list.ItemTemplate = new FuncDataTemplate<RecentRow>((row, _) =>
        {
            var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8 };
            Add(columns, WorkspaceStyle.ProtocolIcon(row.Entry.Profile), 0);
            Add(columns, new TextBlock { Text = row.Entry.DisplayName, TextTrimming = TextTrimming.CharacterEllipsis }, 1);
            Add(columns, new TextBlock { Text = $"{row.Entry.Profile.ProtocolName} · {row.Entry.ConnectedAtUtc.ToLocalTime():MM-dd HH:mm}",
                Opacity = 0.72, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, 2);
            return columns;
        });
        var dialog = Dialog("最近连接", search, list);
        dialog.Width = 530;
        void Refresh()
        {
            string filter = search.Text?.Trim() ?? "";
            list.ItemsSource = recent.Load().Take(Math.Clamp(preferences.RecentConnectionCount, 0, 100)).Where(item =>
                new[] { item.DisplayName, item.Profile.Host, item.Profile.User, item.Profile.ProtocolName, item.Profile.LocalSerialPort }
                    .Any(value => value?.Contains(filter, StringComparison.CurrentCultureIgnoreCase) == true))
                .Select(item => new RecentRow(item)).ToArray();
        }
        RecentConnection Selected() => (list.SelectedItem as RecentRow)?.Entry;
        SessionProfile Resolve(RecentConnection item) => store.Load().Sessions.FirstOrDefault(profile =>
            profile.Id == item.Profile.Id && RecentConnectionStore.SameSession(profile, item.Profile)) ?? item.Profile;
        void Open()
        {
            if (Selected() is not { } item) return;
            dialog.Close();
            Connect(Resolve(item));
        }
        var menu = new ContextMenu();
        menu.Items.Add(Item("打开", Open));
        menu.Items.Add(Item("重命名…", () => SafeAsync(async () =>
        {
            if (Selected() is not { } item) return;
            var name = new TextBox { Text = item.DisplayName };
            var rename = Dialog("重命名连接记录", name);
            bool confirmed = false;
            AddDialogActions(rename, "保存", () => { confirmed = true; rename.Close(); });
            await ShowToolWindow(rename, dialog);
            if (confirmed) { recent.Rename(item.Profile, name.Text?.Trim() ?? ""); Refresh(); }
        })));
        menu.Items.Add(Item("另存为…", () => { if (Selected() is { } item) { dialog.Close(); SaveSessionCopy(Resolve(item)); } }));
        menu.Items.Add(Item("属性", () => SafeAsync(async () =>
        {
            if (Selected() is not { } item) return;
            var profile = Resolve(item);
            var properties = Dialog("会话属性",
                ProfileRow("会话名称", new TextBlock { Text = profile.Name }),
                ProfileRow("协议", new TextBlock { Text = profile.ProtocolName }),
                ProfileRow(profile.IsSerial ? "串口" : "主机", new TextBlock { Text = profile.IsSerial ? profile.LocalSerialPort : profile.Host }),
                ProfileRow(profile.IsSerial ? "波特率" : "端口", new TextBlock { Text = (profile.IsSerial ? profile.Serial.Baud : profile.Port).ToString() }),
                ProfileRow("用户名", new TextBlock { Text = profile.User }));
            ((StackPanel)properties.Content).Children.Add(Button("关闭", properties.Close));
            await ShowToolWindow(properties, dialog);
        })));
        menu.Items.Add(Item("删除记录", () => Safe(() =>
        {
            recent.Remove(list.SelectedItems.OfType<RecentRow>().Select(row => row.Entry.Profile).ToArray());
            Refresh();
        })));
        list.ContextMenu = menu;
        list.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(list).Properties.PointerUpdateKind != PointerUpdateKind.RightButtonPressed ||
                e.Source is not Visual visual ||
                visual.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not RecentRow row ||
                list.SelectedItems.Contains(row)) return;
            list.SelectedItem = row;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        list.DoubleTapped += (_, _) => Open();
        list.KeyDown += (_, e) => { if (e.Key == Key.Enter) Open(); };
        search.TextChanged += (_, _) => Safe(Refresh);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(Button("清空记录…", () => SafeAsync(async () =>
        {
            var clear = Dialog("清空最近连接", new TextBlock { Text = "删除全部最近连接记录？" });
            bool confirmed = false;
            AddDialogActions(clear, "清空", () => { confirmed = true; clear.Close(); });
            await clear.ShowDialog(dialog);
            if (confirmed) { recent.Clear(); Refresh(); }
        })));
        buttons.Children.Add(Button("打开", Open));
        ((StackPanel)dialog.Content).Children.Add(buttons);
        Refresh();
        await ShowToolWindow(dialog, this);
    });

    private sealed record RecentRow(RecentConnection Entry)
    {
        public override string ToString() => $"{Entry.Profile.ProtocolName}   {Entry.DisplayName}   ·   {Entry.ConnectedAtUtc.ToLocalTime():MM-dd HH:mm}";
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace SuperTerm;

internal enum TerminalToolbarVisibility { Expanded, Collapsed, Hidden }

internal sealed partial class MainWindow
{
    private readonly Dictionary<TabItem, Action> terminalToolbars = new();
    private readonly Dictionary<TabItem, Action> toggleTerminalToolbars = new();

    private DockPanel BuildTerminalView(TerminalSurface terminal, TabItem tab)
    {
        var view = new DockPanel();
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        var scroll = new ScrollViewer
        {
            Content = actions, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        scroll.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (scroll.Extent.Width <= scroll.Viewport.Width || e.Delta.X != 0) return;
            scroll.Offset = new Vector(Math.Clamp(scroll.Offset.X - e.Delta.Y * 30, 0, scroll.Extent.Width - scroll.Viewport.Width), 0);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var mode = preferences.TerminalToolbar;
        bool expanded = mode == TerminalToolbarVisibility.Expanded;
        bool hidden = mode == TerminalToolbarVisibility.Hidden;
        var toggle = IconButton(WorkspaceStyle.ChevronDown, "展开终端工具栏");
        DockPanel.SetDock(toggle, Dock.Right);
        bar.Children.Add(toggle);
        bar.Children.Add(scroll);
        DockPanel.SetDock(bar, Dock.Top);
        view.Children.Add(bar);
        var hint = new TextBlock { Margin = new Thickness(4, 2), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
            IsVisible = false };
        DockPanel.SetDock(hint, Dock.Bottom);
        view.Children.Add(hint);
        view.Children.Add(terminal);
        Button Tool(string text, Action run)
        {
            var button = Button(text, () =>
            {
                if (ActivePane != tab) ActivatePane(tab);
                run();
            });
            button.Focusable = false;
            button.FontSize = 11;
            button.Padding = new Thickness(6, 2);
            button.MinHeight = 24;
            actions.Children.Add(button);
            return button;
        }
        var interrupt = Tool("中断命令", () => terminal.SendInput("\x03"));
        var copy = Tool("复制全部", () => SafeAsync(async () =>
        {
            if (await terminal.CopyAll()) status.Text = "已复制终端内容";
        }));
        ToolTip.SetTip(copy, "复制回滚区和当前屏幕");
        Tool("清屏", terminal.ClearScreen);
        var find = Tool("", () => FindOutput(terminal));
        find.Content = WorkspaceStyle.Icon(WorkspaceStyle.Search);
        ToolTip.SetTip(find, "查找终端输出");
        Avalonia.Automation.AutomationProperties.SetName(find, "查找终端输出");
        var ip = Tool("IP", () => ChangeTerminalAppearance(() => preferences.HighlightIp = !preferences.HighlightIp));
        var words = Tool("关键词", () => ChangeTerminalAppearance(() => preferences.HighlightWords = !preferences.HighlightWords));
        Tool("−", () => ChangeTerminalAppearance(() => preferences.TerminalFontSize = Math.Clamp(preferences.TerminalFontSize - 1, 9, 30)));
        var size = Tool("13 pt", () => ChangeTerminalAppearance(() => preferences.TerminalFontSize = 13));
        Tool("＋", () => ChangeTerminalAppearance(() => preferences.TerminalFontSize = Math.Clamp(preferences.TerminalFontSize + 1, 9, 30)));
        Tool("外观", () => ShowPreferences(3));
        void Update()
        {
            bar.IsVisible = !hidden;
            scroll.IsVisible = expanded;
            toggle.RenderTransform = expanded ? new RotateTransform(180) : null;
            toggle.MinHeight = expanded ? 24 : 20;
            toggle.Padding = expanded ? new Thickness(5) : new Thickness(3, 1);
            string label = expanded ? "折叠终端工具栏" : "展开终端工具栏";
            ToolTip.SetTip(toggle, label);
            Avalonia.Automation.AutomationProperties.SetName(toggle, label);
            ip.Classes.Set("primary", preferences.HighlightIp);
            words.Classes.Set("primary", preferences.HighlightWords);
            size.Content = $"{preferences.TerminalFontSize} pt";
            interrupt.IsVisible = !tabProfiles.ContainsKey(tab) || launchCommands.ContainsKey(tab);
            interrupt.IsEnabled = terminal.Send != null;
            Hint();
        }
        void Hint()
        {
            string input = preferences.CommandHints && terminal.Send != null &&
                tabProfiles.GetValueOrDefault(tab)?.UsesSsh == true && !launchCommands.ContainsKey(tab) ? terminal.ShellInput : "";
            string command = QuickCommandHint.CommandWord(input);
            string details = input.Contains(' ') && LinuxExamples.TryGetValue(command, out var text) ? text : "";
            string summary = details.Split('\n', 2)[0].TrimEnd('\r');
            if (hint.Text != summary)
            {
                hint.Text = summary;
                ToolTip.SetTip(hint, details);
            }
            hint.IsVisible = details.Length > 0;
        }
        terminal.LinesChanged += Hint;
        terminal.ConnectionChanged += Update;
        void Toggle()
        {
            expanded = hidden || !expanded;
            hidden = false;
            Update();
            terminal.Focus();
        }
        toggle.Click += (_, _) => Toggle();
        toggleTerminalToolbars.Add(tab, Toggle);
        terminalToolbars.Add(tab, () =>
        {
            if (mode != preferences.TerminalToolbar)
            {
                mode = preferences.TerminalToolbar;
                expanded = mode == TerminalToolbarVisibility.Expanded;
                hidden = mode == TerminalToolbarVisibility.Hidden;
            }
            Update();
        });
        Update();
        return view;
    }

    private void ChangeTerminalAppearance(Action change) => Safe(() =>
    {
        change();
        preferences.Save();
        foreach (var (tab, surface) in surfaces)
        {
            ApplyTerminalAppearance(surface);
            terminalToolbars[tab]();
        }
    });
}

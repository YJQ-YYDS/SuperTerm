using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace SuperTerm;

internal sealed class AppPreferences
{
    public const int MaxRecentConnectionCount = 100;
    private static readonly string PathName = Path.Combine(ProfileStore.DataDirectory, "mac-preferences.json");
    public int RecentConnectionCount { get; set; } = 20;
    public int ScrollbackLines { get; set; } = TerminalBuffer.DefaultHistoryLimit;
    public bool CollapseSessions { get; set; }
    public bool HideQuickCommandBar { get; set; }
    public bool HideOpenConsoleButton { get; set; }
    public bool HideMfaButton { get; set; }
    public bool HideCommandShortcutBar { get; set; }
    public bool TerminalDropUpload { get; set; } = true;
    public bool OpenCaptureFolderAfterSave { get; set; } = true;
    public string LocalTerminalDirectory { get; set; } = "";
    public string TextExportDirectory { get; set; } = "";
    public string RecordingDirectory { get; set; } = "";
    public string DefaultShell { get; set; } = "";
    public int AutoReconnectAttempts { get; set; } = 3;
    public int AutoReconnectSeconds { get; set; } = 3;
    public bool RemoteInputUndo { get; set; } = true;
    public bool CommandHints { get; set; } = true;
    public int CommandShortcutsPerRow { get; set; } = 8;
    public bool ShowShortcutCommandContent { get; set; } = true;
    public bool ShowTerminalTabNumbers { get; set; } = true;
    public bool ShowTerminalTabStatus { get; set; } = true;
    public WindowPreset WindowTheme { get; set; }
    public bool SyncTransparentTheme { get; set; } = true;
    public int TerminalPalette { get; set; }
    public string TerminalBackground { get; set; } = "";
    public string TerminalForeground { get; set; } = "";
    public int TerminalFontSize { get; set; } = 13;
    public bool TerminalBold { get; set; }
    public TerminalToolbarVisibility TerminalToolbar { get; set; }
    public bool HighlightIp { get; set; } = true;
    public bool HighlightWords { get; set; } = true;
    public string TerminalKeywords { get; set; } = "";

    public static AppPreferences Load()
    {
        try
        {
            if (File.Exists(PathName))
                return JsonSerializer.Deserialize<AppPreferences>(File.ReadAllBytes(PathName)) ?? new();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (JsonException) { }
        return new();
    }

    public void Save() => ProfileStore.WriteAtomically(PathName, stream => JsonSerializer.Serialize(stream, this));
}

internal sealed partial class MainWindow
{
    private AppPreferences preferences;
    private Action applyPreferences;
    private Window settings;

    private void ShowPreferences() => ShowPreferences(0);

    private void ShowPreferences(int page) => Safe(() =>
    {
        if (settings != null)
        {
            if (settings.WindowState == WindowState.Minimized) settings.WindowState = WindowState.Normal;
            settings.Activate();
            return;
        }
        var window = new Window { Title = "设置", Width = 690, Height = 520, MinWidth = 550, MinHeight = 390,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var next = AppPreferences.Load();
        var content = new ContentControl();
        var names = new[] { "常规", "连接", "终端操作", "终端外观", "录制与导出", "SSH 密钥", "快捷命令管理", "使用说明" };
        var sections = new ListBox { ItemsSource = names, Width = 143, SelectedIndex = page, Background = Brushes.Transparent };
        var recent = new NumericUpDown { Minimum = 0, Maximum = 100, Value = next.RecentConnectionCount, Increment = 1 };
        var scrollback = new NumericUpDown { Minimum = 0, Maximum = TerminalBuffer.MaxHistoryLimit, Value = next.ScrollbackLines, Increment = 500 };
        var attempts = new NumericUpDown { Minimum = 0, Maximum = 10, Value = next.AutoReconnectAttempts, Increment = 1 };
        var delay = new NumericUpDown { Minimum = 1, Maximum = 30, Value = next.AutoReconnectSeconds, Increment = 1 };
        var perRow = new NumericUpDown { Minimum = 0, Maximum = 20, Value = next.CommandShortcutsPerRow, Increment = 1 };
        CheckBox Check(string text, bool value) => new() { Content = text, IsChecked = value };
        var collapse = Check("启动时收起会话栏", next.CollapseSessions);
        var quickCommandHidden = Check("隐藏顶部快速命令栏", next.HideQuickCommandBar);
        var console = Check("隐藏打开 Console 按钮", next.HideOpenConsoleButton);
        console.IsEnabled = !next.HideQuickCommandBar;
        quickCommandHidden.IsCheckedChanged += (_, _) => console.IsEnabled = quickCommandHidden.IsChecked != true;
        var mfa = Check("隐藏 MFA 按钮", next.HideMfaButton);
        var login = Check("登录 macOS 时打开 SuperTerm", MacLoginItem.IsEnabled);
        login.IsVisible = OperatingSystem.IsMacOS();
        var shortcutsHidden = Check("隐藏快捷命令工具栏", next.HideCommandShortcutBar);
        var drop = Check("允许拖入本地文件快捷上传", next.TerminalDropUpload);
        var openFolder = Check("导出后打开存放目录", next.OpenCaptureFolderAfterSave);
        var undo = Check("启用撤销输入（⌘Z）", next.RemoteInputUndo);
        var commandHints = Check("显示快速命令和终端命令提示", next.CommandHints);
        var tabNumbers = Check("显示标签编号", next.ShowTerminalTabNumbers);
        var tabStatus = Check("显示标签状态", next.ShowTerminalTabStatus);
        var windowTheme = Choices(WorkspaceStyle.PresetNames, Math.Clamp((int)next.WindowTheme, 0, WorkspaceStyle.PresetNames.Length - 1));
        var syncTransparentTheme = Check("同步透明主题", next.SyncTransparentTheme);
        var palette = Choices(new[] { "深蓝", "石墨", "深绿", "浅色", "暖白" }, Math.Clamp(next.TerminalPalette, 0, 4));
        var background = new TextBox { Text = next.TerminalBackground, MaxLength = 7, Watermark = "留空使用配色预设" };
        var foreground = new TextBox { Text = next.TerminalForeground, MaxLength = 7, Watermark = "留空使用配色预设" };
        var sample = new Border { Padding = new Thickness(10), CornerRadius = new CornerRadius(6) };
        var sampleText = new TextBlock { Text = "user@host:~$ ls", FontFamily = new FontFamily("Menlo,monospace") };
        sample.Child = sampleText;
        var fontSize = new NumericUpDown { Minimum = 9, Maximum = 30, Value = next.TerminalFontSize, Increment = 1 };
        var bold = Check("使用加粗字体", next.TerminalBold);
        Color ActiveColor(bool isBackground)
        {
            var colors = TerminalColors(palette.SelectedIndex, background.Text, foreground.Text);
            return isBackground ? colors.Background : colors.Foreground;
        }
        Control ColorField(TextBox field, string label, bool isBackground)
        {
            var swatch = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(3),
                BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Children.Add(swatch);
            content.Children.Add(new TextBlock { Text = "选色…" });
            var button = Button("", () => { });
            button.Content = content;
            Avalonia.Automation.AutomationProperties.SetName(button, "选择" + label);
            var picker = new ColorView { IsAlphaEnabled = false, IsAlphaVisible = false, IsColorPaletteVisible = false };
            var flyout = new Flyout { Content = picker };
            button.Flyout = flyout;
            bool initializing = false;
            flyout.Opening += (_, _) =>
            {
                initializing = true;
                picker.Color = ActiveColor(isBackground);
                initializing = false;
            };
            picker.ColorChanged += (_, _) =>
            {
                if (initializing || !flyout.IsOpen) return;
                var color = picker.Color;
                field.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
            };
            void UpdateSwatch() => swatch.Background = new SolidColorBrush(ActiveColor(isBackground));
            field.TextChanged += (_, _) => UpdateSwatch();
            palette.SelectionChanged += (_, _) => UpdateSwatch();
            UpdateSwatch();
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            Add(row, field, 0);
            Add(row, button, 1);
            return row;
        }
        void UpdateSample()
        {
            var colors = TerminalColors(palette.SelectedIndex, background.Text, foreground.Text);
            sample.Background = new SolidColorBrush(colors.Background);
            sampleText.Foreground = new SolidColorBrush(colors.Foreground);
            sampleText.FontSize = (double)(fontSize.Value ?? 13);
            sampleText.FontWeight = bold.IsChecked == true ? FontWeight.Bold : FontWeight.Normal;
        }
        palette.SelectionChanged += (_, _) => UpdateSample();
        background.TextChanged += (_, _) => UpdateSample();
        foreground.TextChanged += (_, _) => UpdateSample();
        fontSize.ValueChanged += (_, _) => UpdateSample();
        bold.IsCheckedChanged += (_, _) => UpdateSample();
        UpdateSample();
        var highlightIp = Check("高亮 IP 地址", next.HighlightIp);
        var highlightWords = Check("高亮关键词", next.HighlightWords);
        var keywords = new TextBox { Text = next.TerminalKeywords, MaxLength = 600,
            Watermark = "用逗号分隔自定义关键词" };
        var toolbar = Choices(new[] { "展开", "折叠", "隐藏" }, Math.Clamp((int)next.TerminalToolbar, 0, 2));
        var shells = new[] { "系统默认", "/bin/zsh", "/bin/bash", "/bin/sh" };
        var shell = Choices(shells, string.IsNullOrEmpty(next.DefaultShell) ? 0 : Math.Max(0, Array.IndexOf(shells, next.DefaultShell)));
        var local = new TextBox { Text = next.LocalTerminalDirectory, Watermark = "默认使用用户目录" };
        var export = new TextBox { Text = next.TextExportDirectory, Watermark = "导出时询问" };
        var recording = new TextBox { Text = next.RecordingDirectory, Watermark = "录制完成时询问" };
        Control DirectoryPicker(TextBox field)
        {
            field.Classes.Add("workspace-input");
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
            Add(row, field, 0);
            Add(row, Button("选择…", () => SafeAsync(async () =>
            {
                var result = await window.StorageProvider.OpenFolderPickerAsync(new() { Title = "选择目录" });
                if (result.FirstOrDefault()?.TryGetLocalPath() is { } path) field.Text = path;
            })), 1);
            return row;
        }
        StackPanel Panel(params Control[] controls)
        {
            var stack = new StackPanel { Spacing = 9, Margin = new Thickness(13, 0, 0, 0) };
            foreach (var control in controls) stack.Children.Add(control);
            return stack;
        }
        var pages = new Control[]
        {
            Panel(collapse, quickCommandHidden, console, mfa, login, Button("打开数据目录", OpenDataDirectory)),
            Panel(ProfileRow("最近连接条数", recent), ProfileRow("自动重连次数", attempts), ProfileRow("重连间隔（秒）", delay)),
            Panel(ProfileRow("默认本地终端", shell), ProfileRow("默认本地目录", DirectoryPicker(local)),
                ProfileRow("回滚缓冲区", scrollback), ProfileRow("终端工具栏", toolbar), tabNumbers, tabStatus, commandHints, undo, drop),
            Panel(ProfileRow("窗口主题", windowTheme), ProfileRow("终端配色", palette), ProfileRow("背景颜色", ColorField(background, "背景颜色", true)),
                ProfileRow("文字颜色", ColorField(foreground, "文字颜色", false)),
                ProfileRow("字体大小", fontSize), bold, syncTransparentTheme, highlightIp, highlightWords, ProfileRow("自定义关键词", keywords), sample),
            Panel(ProfileRow("录制目录", DirectoryPicker(recording)),
                ProfileRow("TXT 导出目录", DirectoryPicker(export)), openFolder),
            Panel(Button("管理 SSH 私钥…", ShowPrivateKeys), Button("MFA 验证器…", ShowMfa)),
            Panel(shortcutsHidden, ProfileRow("每行快捷命令数", perRow), Button("管理快捷命令…", ShowShortcutManager)),
            MacUsageGuide.Create()
        };
        sections.SelectionChanged += (_, _) => { if (sections.SelectedIndex >= 0) content.Content = pages[sections.SelectedIndex]; };
        content.Content = pages[page];
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
        var save = Button("保存", () =>
        {
            try
            {
                static string ValidateDirectory(TextBox box, string previous, string label)
                {
                    string path = box.Text?.Trim() ?? "";
                    if (path.Length == 0 || path == previous) return path;
                    if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path))
                        throw new InvalidDataException("「" + label + "」请选择存在的目录，或清空以使用默认行为。");
                    return Path.GetFullPath(path);
                }
                string localDirectory = ValidateDirectory(local, next.LocalTerminalDirectory, "默认本地目录");
                string exportDirectory = ValidateDirectory(export, next.TextExportDirectory, "TXT 导出目录");
                string recordingDirectory = ValidateDirectory(recording, next.RecordingDirectory, "录制目录");
                string backgroundColor = ValidateTerminalColor(background.Text, "背景");
                string foregroundColor = ValidateTerminalColor(foreground.Text, "文字");
                next.LocalTerminalDirectory = localDirectory;
                next.TextExportDirectory = exportDirectory;
                next.RecordingDirectory = recordingDirectory;
                next.CollapseSessions = collapse.IsChecked == true;
                next.HideQuickCommandBar = quickCommandHidden.IsChecked == true;
                next.HideOpenConsoleButton = console.IsChecked == true;
                next.HideMfaButton = mfa.IsChecked == true;
                next.HideCommandShortcutBar = shortcutsHidden.IsChecked == true;
                next.TerminalDropUpload = drop.IsChecked == true;
                next.OpenCaptureFolderAfterSave = openFolder.IsChecked == true;
                next.DefaultShell = shell.SelectedIndex == 0 ? "" : (string)shell.SelectedItem;
                next.RecentConnectionCount = (int)(recent.Value ?? 20);
                next.ScrollbackLines = (int)(scrollback.Value ?? TerminalBuffer.DefaultHistoryLimit);
                next.AutoReconnectAttempts = (int)(attempts.Value ?? 3);
                next.AutoReconnectSeconds = (int)(delay.Value ?? 3);
                next.RemoteInputUndo = undo.IsChecked == true;
                next.CommandHints = commandHints.IsChecked == true;
                next.ShowTerminalTabNumbers = tabNumbers.IsChecked == true;
                next.ShowTerminalTabStatus = tabStatus.IsChecked == true;
                next.CommandShortcutsPerRow = (int)(perRow.Value ?? 8);
                next.WindowTheme = (WindowPreset)windowTheme.SelectedIndex;
                next.SyncTransparentTheme = syncTransparentTheme.IsChecked == true;
                next.TerminalPalette = palette.SelectedIndex;
                next.TerminalBackground = backgroundColor;
                next.TerminalForeground = foregroundColor;
                next.TerminalFontSize = (int)(fontSize.Value ?? 13);
                next.TerminalBold = bold.IsChecked == true;
                next.TerminalToolbar = (TerminalToolbarVisibility)toolbar.SelectedIndex;
                next.HighlightIp = highlightIp.IsChecked == true;
                next.HighlightWords = highlightWords.IsChecked == true;
                next.TerminalKeywords = keywords.Text?.Trim() ?? "";
                if (login.IsVisible && (login.IsChecked == true || MacLoginItem.IsEnabled))
                    MacLoginItem.SetEnabled(login.IsChecked == true);
                next.ShowShortcutCommandContent = AppPreferences.Load().ShowShortcutCommandContent;
                next.Save();
            }
            catch (Exception failure) { error.Text = "保存设置失败。 " + failure.Message; return; }
            preferences = next;
            window.Close();
            WorkspaceStyle.SelectPreset(next.WindowTheme);
            if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            {
                foreach (var main in desktop.Windows.OfType<MainWindow>().ToArray())
                    main.ApplySavedPreferences(next);
            }
            else ApplySavedPreferences(next);
        });
        save.Classes.Add("primary");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(Button("取消", window.Close));
        buttons.Children.Add(save);
        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("*,Auto,Auto"),
            Margin = new Thickness(13), RowSpacing = 6 };
        Add(layout, sections, 0);
        Add(layout, new ScrollViewer { Content = content }, 1);
        Grid.SetRow(error, 1); Grid.SetColumnSpan(error, 2); layout.Children.Add(error);
        Grid.SetRow(buttons, 2); Grid.SetColumnSpan(buttons, 2); layout.Children.Add(buttons);
        window.Content = layout;
        WorkspaceStyle.Install(window);
        void Appearance() => WorkspaceStyle.Update(window, window.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark);
        window.ActualThemeVariantChanged += (_, _) => Appearance();
        Appearance();
        window.Closed += (_, _) => settings = null;
        window.Show(this);
        settings = window;
    });

    private static string ValidateTerminalColor(string value, string label)
    {
        value = value?.Trim() ?? "";
        if (value.Length == 0 || (value.Length == 7 && value[0] == '#' && Color.TryParse(value, out _)))
            return value;
        throw new InvalidDataException(label + "颜色请输入 #RRGGBB，或留空使用预设。");
    }

    private static (Color Background, Color Foreground) TerminalColors(int palette, string background, string foreground)
    {
        var presets = palette switch
        {
            1 => ("#242526", "#F1F2F4"),
            2 => ("#101E19", "#DCF5E5"),
            3 => ("#F4F6FA", "#18263C"),
            4 => ("#F9F1E2", "#2F2417"),
            _ => ("#10151D", "#DCE7F5")
        };
        return (Color.TryParse(background ?? "", out var surface) ? surface : Color.Parse(presets.Item1),
            Color.TryParse(foreground ?? "", out var text) ? text : Color.Parse(presets.Item2));
    }

    private void ApplyTerminalAppearance(TerminalSurface terminal)
    {
        var colors = TerminalColors(preferences.TerminalPalette, preferences.TerminalBackground, preferences.TerminalForeground);
        terminal.ApplyAppearance(colors.Background, colors.Foreground, preferences.TerminalFontSize,
            preferences.TerminalBold, preferences.HighlightIp, preferences.HighlightWords, preferences.TerminalKeywords);
        terminal.UseTransparentBackground(WorkspaceStyle.IsTransparent && preferences.SyncTransparentTheme);
    }

    private void ApplySavedPreferences(AppPreferences next)
    {
        preferences = next;
        Safe(applyPreferences);
        Safe(RefreshCommands);
    }
}

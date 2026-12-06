using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace SuperTerm;

internal sealed partial class MainWindow
{
    private TabItem[] TerminalTabs() => tabs.Items.OfType<TabItem>().Where(surfaces.ContainsKey).ToArray();

    private async Task<TabItem[]> ChooseTerminalTabs(string title, TabItem[] available)
    {
        if (available.Length < 2) return available;
        var list = new StackPanel { Spacing = 4 };
        var choices = available.Select(tab => new CheckBox
        {
            Content = new TextBlock { Text = tab.Tag?.ToString(), TextTrimming = TextTrimming.CharacterEllipsis },
            IsChecked = true, HorizontalAlignment = HorizontalAlignment.Stretch
        }).ToArray();
        foreach (var item in choices) list.Children.Add(item);
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        toolbar.Children.Add(Button("全选", () => { foreach (var item in choices) item.IsChecked = true; }));
        toolbar.Children.Add(Button("取消全选", () => { foreach (var item in choices) item.IsChecked = false; }));
        var scroll = new ScrollViewer { MaxHeight = 250, Content = list };
        var dialog = Dialog(title, toolbar, scroll);
        TabItem[] selected = Array.Empty<TabItem>();
        AddDialogActions(dialog, "确定", () =>
        {
            selected = available.Where((tab, index) => choices[index].IsChecked == true).ToArray();
            if (selected.Length != 0) dialog.Close();
        });
        await dialog.ShowDialog(this);
        return selected;
    }

    private void ExportTerminal() => SafeAsync(async () =>
    {
        var chosen = await ChooseTerminalTabs("选择要导出的终端", TerminalTabs());
        if (chosen.Length == 0) return;
        string directory = Directory.Exists(preferences.TextExportDirectory) ? preferences.TextExportDirectory : null;
        if (directory == null)
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "选择终端 TXT 存放目录" });
            directory = folders.FirstOrDefault()?.TryGetLocalPath();
            if (directory == null) return;
        }
        string stamp = TimeStamp();
        int exported = 0;
        foreach (var tab in chosen)
        {
            if (!surfaces.TryGetValue(tab, out var surface)) continue;
            string label = string.Concat((tab.Tag?.ToString() ?? "SuperTerm").Where(c => !char.IsControl(c) && c is not '/' and not '\\' and not ':'));
            if (label.Length > 64) label = label[..(char.IsHighSurrogate(label[63]) ? 63 : 64)];
            if (label.Length == 0) label = "SuperTerm";
            string name = label + "_" + stamp;
            string path = Path.Combine(directory, name + ".txt");
            for (int suffix = 1; File.Exists(path); suffix++) path = Path.Combine(directory, name + $"（{suffix}）.txt");
            using var snapshot = surface.ExportSnapshot();
            await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            await snapshot.Write(file);
            exported++;
        }
        status.Text = $"已导出 {exported} 个终端";
        if (IsMac && preferences.OpenCaptureFolderAfterSave) OpenWithMac(directory);
    });

    private void ExecuteBatch() => SafeAsync(async () =>
    {
        var chosen = await ChooseTerminalTabs("批量执行命令", TerminalTabs().Where(tab => surfaces.GetValueOrDefault(tab)?.Send != null).ToArray());
        if (chosen.Length == 0) return;
        var command = new TextBox { Watermark = "输入要执行的命令", AcceptsReturn = true, Height = 110, TextWrapping = TextWrapping.Wrap };
        var description = new TextBlock { Text = $"将命令发送到 {chosen.Length} 个终端。仅空闲的命令提示符接收命令。" };
        var dialog = Dialog("批量执行命令", description, command);
        string[] lines = null;
        AddDialogActions(dialog, "执行", () =>
        {
            string normalized = CommandShortcut.NormalizeSequence(command.Text ?? "");
            if (normalized.Length == 0) return;
            var value = normalized.Split('\n');
            if (value.Any(line => !CommandShortcut.IsSingleLine(line)))
            {
                description.Text = "命令含有无效字符。";
                return;
            }
            lines = value;
            dialog.Close();
        });
        await ShowToolWindow(dialog, this);
        if (lines == null) return;
        int executed = 0;
        foreach (var terminal in chosen.Select(tab => surfaces.GetValueOrDefault(tab)).OfType<TerminalSurface>())
        {
            if (terminal.Send == null || !terminal.AtShellPrompt) continue;
            if (lines.Length > 1)
            {
                if (!terminal.StartShortcutSequence(lines, true, focus: false)) continue;
            }
            else terminal.SendInput(lines[0] + "\r");
            executed++;
        }
        status.Text = $"已向 {executed} 个终端发送命令，跳过 {chosen.Length - executed} 个。";
    });
}

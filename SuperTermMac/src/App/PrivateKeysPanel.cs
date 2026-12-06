using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace SuperTerm;

internal sealed partial class MainWindow
{
    private void ShowPrivateKeys() => SafeAsync(async () =>
    {
        var search = new TextBox { Watermark = "搜索名称或备注" };
        var list = new ListBox { Height = 220 };
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var dialog = Dialog("SSH 密钥管理", search, list, message);
        dialog.Width = 520;
        void Refresh()
        {
            string query = search.Text?.Trim() ?? "";
            list.ItemsSource = PrivateKeyStore.List().Where(item =>
                item.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                (item.Note ?? "").Contains(query, StringComparison.CurrentCultureIgnoreCase))
                .Select(item => new KeyRow(item)).ToArray();
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(Button("导入私钥…", () => SafeAsync(async () =>
        {
            var files = await dialog.StorageProvider.OpenFilePickerAsync(new() { Title = "导入 SSH 私钥", AllowMultiple = true });
            int imported = 0;
            foreach (var file in files)
            {
                if (file.TryGetLocalPath() is not { } path) continue;
                try { PrivateKeyStore.Import(path); imported++; }
                catch (Exception error) { message.Text = $"已导入 {imported} 个私钥。{error.Message}"; Refresh(); return; }
            }
            Refresh();
            if (files.Count > 0) message.Text = $"已导入 {imported} 个私钥";
        })));
        buttons.Children.Add(Button("编辑备注…", () => SafeAsync(async () =>
        {
            if (list.SelectedItem is not KeyRow row) return;
            var note = new TextBox { Text = row.Key.Note, Watermark = "备注", MaxLength = 160 };
            var edit = Dialog("私钥备注", note);
            bool saved = false;
            AddDialogActions(edit, "保存", () => { saved = true; edit.Close(); });
            await ShowToolWindow(edit, dialog);
            if (!saved) return;
            PrivateKeyStore.SetNote(row.Key.Reference, note.Text ?? "");
            Refresh();
        })));
        buttons.Children.Add(Button("删除…", () => SafeAsync(async () =>
        {
            if (list.SelectedItem is not KeyRow row) return;
            int count = store.Load().Sessions.Count(profile => profile.KeyPath == row.Key.Reference);
            string notice = count == 0 ? $"删除私钥「{row.Key.Name}」？" :
                $"删除私钥「{row.Key.Name}」？正在引用它的 {count} 个会话需要重新选择私钥。";
            var confirm = Dialog("删除 SSH 私钥", new TextBlock { Text = notice, TextWrapping = TextWrapping.Wrap });
            bool accepted = false;
            AddDialogActions(confirm, "删除", () => { accepted = true; confirm.Close(); });
            await confirm.ShowDialog(dialog);
            if (!accepted) return;
            PrivateKeyStore.Remove(row.Key.Reference);
            Refresh();
        })));
        buttons.Children.Add(Button("关闭", dialog.Close));
        ((StackPanel)dialog.Content).Children.Add(buttons);
        search.TextChanged += (_, _) => Safe(Refresh);
        Refresh();
        await ShowToolWindow(dialog, this);
    });

    private sealed record KeyRow(PrivateKeyStore.Entry Key)
    {
        public override string ToString() => string.IsNullOrEmpty(Key.Note) ? Key.Name : Key.Name + " · " + Key.Note;
    }
}

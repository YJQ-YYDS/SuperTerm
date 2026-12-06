using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System.Diagnostics;
using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace SuperTerm;

internal sealed partial class MainWindow
{
    private Window mfaPanel;

    private void ShowMfa() => Safe(() =>
    {
        if (mfaPanel != null) { mfaPanel.Activate(); return; }
        var source = new MfaStore(dataDirectory);
        var list = new StackPanel { Spacing = 8 };
        var status = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var dialog = Dialog("MFA 验证器", new ScrollViewer { Content = list, MinHeight = 105, MaxHeight = 315 }, status);
        dialog.Width = 360;
        MfaAccount[] records = Array.Empty<MfaAccount>();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        var refreshers = new List<Action>();
        void Render()
        {
            MfaStore.Clear(records);
            records = Array.Empty<MfaAccount>();
            refreshers.Clear();
            list.Children.Clear();
            records = source.Load();
            if (records.Length == 0) list.Children.Add(new TextBlock { Text = "尚未添加 MFA 账号" });
            foreach (var account in records)
            {
                var label = new TextBlock { Text = MfaLabel(account), TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
                var card = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 6 };
                string code = "";
                var copy = Button("", () => SafeAsync(async () => await dialog.Clipboard.SetTextAsync(code)));
                copy.HorizontalAlignment = HorizontalAlignment.Stretch;
                var remove = Button("删除", () => SafeAsync(async () =>
                {
                    var confirm = Dialog("删除 MFA 账号", new TextBlock { Text = MfaLabel(account) });
                    bool confirmed = false;
                    AddDialogActions(confirm, "删除", () => { confirmed = true; confirm.Close(); });
                    await confirm.ShowDialog(dialog);
                    if (confirmed) { source.Remove(account.Id); Render(); }
                }));
                void Tick()
                {
                    long time = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    code = account.Code(time);
                    copy.Content = $"{code}   ·   {account.Period - time % account.Period} 秒";
                }
                refreshers.Add(Tick);
                Tick();
                Add(card, copy, 0);
                Add(card, Button("二维码", () => ShowMfaQr(dialog, account)), 1);
                Add(card, remove, 2);
                list.Children.Add(label);
                list.Children.Add(card);
            }
        }
        timer.Tick += (_, _) => { foreach (var refresh in refreshers) refresh(); };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        actions.Children.Add(Button("添加…", () => SafeAsync(async () =>
        {
            var name = new TextBox { Watermark = "账号名称" };
            var issuer = new TextBox { Watermark = "发行方（可选）" };
            var secret = new TextBox { Watermark = "密钥、otpauth 或 Google 迁移链接", PasswordChar = '●' };
            var error = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            var input = Dialog("添加 MFA 账号", name, issuer, secret, error);
            AddDialogActions(input, "添加", () =>
            {
                MfaAccount[] imported = Array.Empty<MfaAccount>();
                try
                {
                    string value = secret.Text?.Trim() ?? "";
                    imported = MfaMigration.IsLink(value) ? MfaMigration.Parse(value).Accounts.ToArray()
                        : new[] { MfaAccount.Parse(value, name.Text ?? "", issuer.Text ?? "") };
                    int added = source.Add(imported);
                    Render();
                    status.Text = $"已添加 {added} 个账号";
                    input.Close();
                }
                catch (Exception failure) { error.Text = failure.Message; }
                finally { MfaStore.Clear(imported); }
            });
            await input.ShowDialog(dialog);
        })));
        actions.Children.Add(Button("扫码…", () => SafeAsync(async () =>
        {
            var method = Choices(new[] { "框选屏幕区域", "选择二维码图片" });
            var chooser = Dialog("扫描 MFA 二维码", method);
            int selected = -1;
            AddDialogActions(chooser, "继续", () => { selected = method.SelectedIndex; chooser.Close(); });
            await chooser.ShowDialog(dialog);
            if (selected < 0) return;
            status.Text = "";
            string screenshot = null;
            try
            {
                if (selected == 0)
                {
                    if (!IsMac) throw new PlatformNotSupportedException("屏幕框选需要 macOS。");
                    screenshot = Path.Combine(Path.GetTempPath(), $"superterm-mfa-{Guid.NewGuid():N}.png");
                    var start = new ProcessStartInfo("/usr/sbin/screencapture") { UseShellExecute = false };
                    foreach (string argument in new[] { "-i", "-s", "-x", "-t", "png", screenshot }) start.ArgumentList.Add(argument);
                    using var capture = Process.Start(start) ?? throw new IOException("无法打开 macOS 屏幕框选工具。");
                    await capture.WaitForExitAsync();
                    if (!File.Exists(screenshot)) return;
                }
                else
                {
                    var files = await dialog.StorageProvider.OpenFilePickerAsync(new() { Title = "选择二维码图片" });
                    if (files.FirstOrDefault()?.TryGetLocalPath() is not { } file) return;
                    screenshot = file;
                }
                var links = await Task.Run(() => ReadMfaQr(screenshot));
                var imported = new List<MfaAccount>();
                try
                {
                    foreach (string link in links.Distinct(StringComparer.Ordinal))
                    {
                        if (MfaMigration.IsLink(link)) imported.AddRange(MfaMigration.Parse(link).Accounts);
                        else if (link.StartsWith("otpauth://", StringComparison.OrdinalIgnoreCase))
                            imported.Add(MfaAccount.Parse(link, "", ""));
                    }
                    if (imported.Count == 0) throw new InvalidDataException("未识别到支持的 MFA 二维码。");
                    int added = source.Add(imported.ToArray());
                    Render();
                    status.Text = $"已添加 {added} 个账号";
                }
                finally { MfaStore.Clear(imported); }
            }
            catch (Exception failure) when (failure is IOException or InvalidDataException)
            {
                status.Text = failure.Message;
            }
            finally { if (selected == 0 && screenshot != null) File.Delete(screenshot); }
        })));
        actions.Children.Add(Button("导入备份…", () => SafeAsync(async () =>
        {
            var files = await dialog.StorageProvider.OpenFilePickerAsync(new() { Title = "导入加密 MFA 备份" });
            if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            var password = await ReadPassword(dialog);
            if (password == null) return;
            var imported = MfaBackup.Import(path, password);
            try { status.Text = $"已添加 {source.Add(imported)} 个账号"; Render(); }
            finally { MfaStore.Clear(imported); }
        })));
        actions.Children.Add(Button("导出备份…", () => SafeAsync(async () =>
        {
            if (records.Length == 0) return;
            var password = await ReadPassword(dialog, "MFA 备份口令", "至少 12 个字符");
            if (password == null) return;
            if (!MfaBackup.ValidPassword(password)) { status.Text = "备份口令须至少 12 个字符。"; return; }
            var file = await dialog.StorageProvider.SaveFilePickerAsync(new()
                { Title = "导出加密 MFA 备份", SuggestedFileName = "SuperTerm-MFA_" + TimeStamp() + ".mfa" });
            if (file?.TryGetLocalPath() is { } path)
                MfaBackup.Export(path, records, password);
        })));
        ((StackPanel)dialog.Content).Children.Add(actions);
        Render();
        dialog.Closed += (_, _) => { timer.Stop(); MfaStore.Clear(records); mfaPanel = null; };
        dialog.Show(this);
        mfaPanel = dialog;
        timer.Start();
    });

    private static async void ShowMfaQr(Window owner, MfaAccount account)
    {
        try
        {
            var writer = new BarcodeWriterPixelData { Format = BarcodeFormat.QR_CODE, Options = new EncodingOptions { Width = 250, Height = 250, Margin = 3 } };
            var code = writer.Write(account.ProvisioningUri());
            try
            {
                using var image = new WriteableBitmap(new PixelSize(code.Width, code.Height), new Vector(96, 96),
                    Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Opaque);
                using (var buffer = image.Lock())
                    for (int row = 0; row < code.Height; row++)
                        System.Runtime.InteropServices.Marshal.Copy(code.Pixels, row * code.Width * 4, buffer.Address + row * buffer.RowBytes, code.Width * 4);
                var qr = Dialog("MFA 二维码", new TextBlock { Text = MfaLabel(account) },
                    new Image { Source = image, Width = 250, Height = 250, HorizontalAlignment = HorizontalAlignment.Center });
                qr.Width = 330;
                ((StackPanel)qr.Content).Children.Add(Button("关闭", qr.Close));
                await qr.ShowDialog(owner);
            }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(code.Pixels); }
        }
        catch (Exception error)
        {
            var dialog = Dialog("MFA 二维码", new TextBlock { Text = error.Message });
            ((StackPanel)dialog.Content).Children.Add(Button("关闭", dialog.Close));
            await dialog.ShowDialog(owner);
        }
    }

    private static string[] ReadMfaQr(string path)
    {
        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(stream);
        if (codec == null || (long)codec.Info.Width * codec.Info.Height > 48_000_000)
            throw new InvalidDataException("无法读取图片，或图片尺寸过大。");
        var alpha = codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul;
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, alpha, codec.Info.ColorSpace);
        using var bitmap = new SKBitmap(info);
        var decoded = codec.GetPixels(bitmap.Info, bitmap.GetPixels());
        if (decoded != SKCodecResult.Success)
        {
            AppDiagnostics.Write($"MFA 图片解码失败（{decoded}）");
            throw new InvalidDataException("无法读取图片像素，请重新截图或另存为 PNG、JPG 后重试。");
        }
        var pixels = bitmap.Bytes;
        try
        {
            if (alpha == SKAlphaType.Premul)
                for (int index = 0; index < pixels.Length; index += 4)
                {
                    int white = 255 - pixels[index + 3];
                    pixels[index] = (byte)(pixels[index] + white);
                    pixels[index + 1] = (byte)(pixels[index + 1] + white);
                    pixels[index + 2] = (byte)(pixels[index + 2] + white);
                    pixels[index + 3] = 255;
                }
            var reader = new BarcodeReaderGeneric();
            reader.Options.TryHarder = true;
            reader.Options.PossibleFormats = new[] { BarcodeFormat.QR_CODE };
            return (reader.DecodeMultiple(pixels, bitmap.Width, bitmap.Height, RGBLuminanceSource.BitmapFormat.BGRA32) ?? Array.Empty<Result>())
                .Select(item => item.Text).ToArray();
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(pixels);
            bitmap.Erase(SKColors.Black);
        }
    }
}


using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace SuperTerm;

internal sealed partial class MainWindow
{
    private static string RdpHelper => Path.Combine(AppContext.BaseDirectory, "superterm-rdp");

    private async Task OpenEmbeddedRdp(SessionProfile profile)
    {
        if (!File.Exists(RdpHelper)) throw new IOException("当前安装包缺少内置远程桌面组件。");
        string user = profile.User?.Trim();
        if (string.IsNullOrEmpty(user)) user = Environment.UserName;
        string password = profile.LoadPassword();
        if (string.IsNullOrEmpty(password)) password = await ReadPassword(this, "远程桌面密码", user + "@" + profile.Host);
        if (password == null || !IsVisible) return;
        var view = new RemoteDesktopWindow(profile, user, password, RdpHelper,
            (owner, details) => ConfirmRdpCertificate(profile, owner, details), () => RecordRecent(profile));
        view.Show(this);
    }

    private async Task<bool> ConfirmRdpCertificate(SessionProfile profile, Window owner, string details)
    {
        string fingerprint = RdpCertificateTrust.Fingerprint(details);
        string previous = RdpCertificateTrust.Read(dataDirectory, profile.Host, profile.Port);
        if (fingerprint != null && fingerprint == previous) return true;
        var remember = new CheckBox
        {
            Content = "记住此服务器的证书", IsChecked = false, IsEnabled = fingerprint != null
        };
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
        var dialog = Dialog("确认远程桌面证书", new TextBlock
        {
            Text = (previous == null ? "系统无法验证此服务器的身份。请核对证书指纹。"
                : "此服务器的证书已变更。请核实新指纹后再连接。") + "\n\n" + details,
            TextWrapping = TextWrapping.Wrap
        }, remember, error);
        bool accepted = false;
        AddDialogActions(dialog, "信任并连接", () =>
        {
            try
            {
                if (remember.IsChecked == true && fingerprint != null)
                    RdpCertificateTrust.Remember(dataDirectory, profile.Host, profile.Port, fingerprint);
                accepted = true;
                dialog.Close();
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                error.Text = "无法保存证书。取消勾选后可信任本次连接。";
            }
        });
        await dialog.ShowDialog(owner);
        return accepted;
    }
}

internal sealed partial class RemoteDesktopWindow : Window
{
    private readonly Image desktop = new() { Stretch = Stretch.Uniform, Focusable = true };
    private readonly Border screen = new() { Background = Brushes.Black, ClipToBounds = true };
    private readonly TextBlock status = new() { Text = "正在连接…", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock connectionInfo = new() { Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap };
    private readonly Border overlay = new() { Background = new SolidColorBrush(Color.FromArgb(195, 15, 19, 26)),
        CornerRadius = new CornerRadius(8), Margin = new Thickness(10), Padding = new Thickness(10),
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false, IsVisible = false };
    private readonly Button disconnect = new() { Content = "断开" };
    private readonly Button showInfo = new() { Content = "ⓘ", IsEnabled = false };
    private readonly DispatcherTimer render = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer resize = new() { Interval = TimeSpan.FromMilliseconds(280) };
    private readonly DispatcherTimer probe = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly Queue<long?> pingSamples = new();
    private Channel<object> commands;
    private CancellationTokenSource stop;
    private readonly SessionProfile profile;
    private byte[] pendingFrame;
    private WriteableBitmap bitmap;
    private bool connected, closed;
    private string networkInfo;
    private PixelSize lastRequested;

    public RemoteDesktopWindow(SessionProfile profile, string username, string password, string helper,
        Func<Window, string, Task<bool>> confirmCertificate, Action record)
    {
        this.profile = profile;
        Title = "远程桌面 · " + profile.Name;
        Width = 990;
        Height = 675;
        MinWidth = 520;
        MinHeight = 370;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WorkspaceStyle.Install(this);
        void Appearance() => WorkspaceStyle.Update(this, ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark);
        ActualThemeVariantChanged += (_, _) => Appearance();
        Appearance();

        var display = new Button { Content = "显示设置" };
        disconnect.Classes.Add("workspace");
        showInfo.Classes.Add("workspace");
        display.Classes.Add("workspace");
        ToolTip.SetTip(showInfo, "连接信息");
        ToolTip.SetTip(display, "窗口大小、显示比例和远程分辨率");
        display.Click += (_, _) => ShowDisplaySettings();
        showInfo.Click += async (_, _) =>
        {
            overlay.IsVisible = !overlay.IsVisible;
            if (overlay.IsVisible)
            {
                probe.Start();
                await SampleLatency();
            }
            else probe.Stop();
        };
        disconnect.Click += (_, _) =>
        {
            if (stop == null) { _ = ConnectAgain(); return; }
            if (!profile.KeepRdpWindowOpenOnDisconnect) Close();
            else { Disconnect(); status.Text = "已断开"; }
        };
        var toolbar = new DockPanel { Margin = new Thickness(10, 6) };
        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        options.Children.Add(showInfo);
        options.Children.Add(display);
        options.Children.Add(disconnect);
        DockPanel.SetDock(options, Dock.Right);
        toolbar.Children.Add(options);
        toolbar.Children.Add(status);
        DockPanel.SetDock(toolbar, Dock.Top);
        viewport.Content = desktop;
        screen.Child = viewport;
        overlay.Child = connectionInfo;
        var area = new Grid();
        area.Children.Add(screen);
        area.Children.Add(overlay);
        var root = new DockPanel();
        root.Children.Add(toolbar);
        root.Children.Add(area);
        Content = root;

        render.Tick += (_, _) => DrawFrame();
        probe.Tick += async (_, _) => await SampleLatency();
        resize.Tick += (_, _) =>
        {
            resize.Stop();
            if (!connected) return;
            var size = RequestedSize();
            if (size == lastRequested) return;
            lastRequested = size;
            Send(new { type = "resize", width = size.Width, height = size.Height });
        };
        screen.SizeChanged += (_, _) => ResizeSoon();
        Deactivated += (_, _) => ReleaseKeys();
        desktop.LostFocus += (_, _) => ReleaseKeys();
        desktop.PointerMoved += (_, e) => Pointer(e);
        desktop.PointerPressed += (_, e) =>
        {
            if (!connected) return;
            desktop.Focus();
            int? button = e.GetCurrentPoint(desktop).Properties.PointerUpdateKind switch
            {
                PointerUpdateKind.LeftButtonPressed => 0, PointerUpdateKind.MiddleButtonPressed => 1,
                PointerUpdateKind.RightButtonPressed => 2, _ => null
            };
            if (button.HasValue)
            {
                e.Pointer.Capture(desktop);
                Pointer(e, button, true);
            }
        };
        desktop.PointerReleased += (_, e) =>
        {
            if (!connected) return;
            int? button = e.InitialPressMouseButton switch
            {
                MouseButton.Left => 0, MouseButton.Middle => 1, MouseButton.Right => 2, _ => null
            };
            if (button.HasValue) Pointer(e, button);
            var properties = e.GetCurrentPoint(desktop).Properties;
            if (!properties.IsLeftButtonPressed && !properties.IsRightButtonPressed && !properties.IsMiddleButtonPressed)
                e.Pointer.Capture(null);
        };
        desktop.PointerWheelChanged += (_, e) =>
        {
            if (!connected || !TryPosition(e, false, out int x, out int y)) return;
            if (e.Delta.Y != 0) Send(new { type = "wheel", x, y, delta = Wheel(e.Delta.Y), vertical = true });
            if (e.Delta.X != 0) Send(new { type = "wheel", x, y, delta = Wheel(e.Delta.X), vertical = false });
            e.Handled = true;
        };
        desktop.KeyDown += async (_, e) =>
        {
            if (connected && e.KeyModifiers == KeyModifiers.Meta &&
                e.PhysicalKey is PhysicalKey.C or PhysicalKey.X or PhysicalKey.V)
            {
                e.Handled = true;
                if (!clipboardKeys.Add(e.PhysicalKey)) return;
                if (e.PhysicalKey == PhysicalKey.V) await PasteText();
                else Send(new { type = "copy", cut = e.PhysicalKey == PhysicalKey.X });
            }
            else Keyboard(e, true);
        };
        desktop.KeyUp += (_, e) =>
        {
            if (clipboardKeys.Remove(e.PhysicalKey)) e.Handled = true;
            else Keyboard(e, false);
        };
        async Task ConnectAgain()
        {
            if (closed || stop != null) return;
            stop = new CancellationTokenSource();
            commands = Channel.CreateBounded<object>(128);
            disconnect.Content = "断开";
            disconnect.IsEnabled = true;
            status.Text = "正在连接…";
            networkInfo = null;
            pingSamples.Clear();
            pendingFrame = null;
            desktop.Source = null;
            bitmap?.Dispose();
            bitmap = null;
            ResetNetworkQuality();
            render.Start();
            lastRequested = RequestedSize();
            try { await Run(helper, username, password, confirmCertificate, record); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!closed) status.Text = error.Message;
            }
            finally
            {
                Disconnect();
                stop.Dispose();
                stop = null;
                if (!closed)
                {
                    disconnect.Content = "重新连接";
                    disconnect.IsEnabled = true;
                }
            }
        }
        Opened += async (_, _) => await ConnectAgain();
        Closed += (_, _) =>
        {
            closed = true;
            Disconnect();
            desktop.Source = null;
            bitmap?.Dispose();
        };
    }

    private void Disconnect()
    {
        if (commands?.Writer.TryComplete() != true) return;
        connected = false;
        stop?.Cancel();
        resize.Stop();
        render.Stop();
        probe.Stop();
        if (!closed)
        {
            disconnect.IsEnabled = false;
            showInfo.IsEnabled = false;
            overlay.IsVisible = false;
        }
    }

    private void Send(object command)
    {
        if (!commands.Writer.TryWrite(command) && connected)
        {
            status.Text = "远程桌面输入暂时无法发送，连接已断开。";
            Disconnect();
        }
    }

    private async Task Run(string helper, string user, string password, Func<Window, string, Task<bool>> confirm, Action record)
    {
        string domain = "";
        int slash = user.IndexOf('\\');
        if (slash > 0) { domain = user[..slash]; user = user[(slash + 1)..]; }
        var start = new ProcessStartInfo(helper) { RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, UseShellExecute = false, StandardInputEncoding = new UTF8Encoding(false) };
        using var process = Process.Start(start) ?? throw new IOException("无法启动内置远程桌面。");
        var errorOutput = process.StandardError.ReadToEndAsync();
        var token = stop.Token;
        using var cancel = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        var input = process.StandardInput;
        await input.WriteLineAsync(JsonSerializer.Serialize(new
        {
            host = profile.Host, port = profile.Port, username = user, password, domain,
            width = lastRequested.Width, height = lastRequested.Height
        }).AsMemory(), token);
        await input.FlushAsync(token);
        var send = Task.Run(async () =>
        {
            try
            {
                await foreach (var command in commands.Reader.ReadAllAsync(token))
                {
                    await input.WriteLineAsync(JsonSerializer.Serialize(command).AsMemory(), token);
                    await input.FlushAsync(token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (IOException) { }
        });
        try
        {
            await Task.Run(() => ReadOutput(process.StandardOutput.BaseStream, confirm, record, token), token);
            if (!token.IsCancellationRequested)
            {
                await process.WaitForExitAsync(token);
                var detail = (await errorOutput).Trim();
                if (!closed && status.Text is "正在连接…" or "已连接" or "已登录")
                    status.Text = detail.Length == 0 ? "远程桌面连接已结束。" : detail;
            }
        }
        finally
        {
            Disconnect();
            await send;
        }
    }

    private async Task ReadOutput(Stream output, Func<Window, string, Task<bool>> confirm, Action record, CancellationToken token)
    {
        var header = new byte[5];
        while (!token.IsCancellationRequested)
        {
            if (await output.ReadAsync(header.AsMemory(0, 1), token) == 0) return;
            await output.ReadExactlyAsync(header.AsMemory(1), token);
            int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1));
            int maximum = header[0] switch { 1 => 4 + 4096 * 2160 * 4, 8 => 32_768 * 3, _ => 16_384 };
            if (length < 0 || length > maximum)
                throw new InvalidDataException("远程桌面返回了无效数据。");
            var body = new byte[length];
            await output.ReadExactlyAsync(body, token);
            if (header[0] == 1) { Interlocked.Exchange(ref pendingFrame, body); continue; }
            var message = Encoding.UTF8.GetString(body);
            switch (header[0])
            {
                case 2:
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (closed) return;
                        connected = true;
                        showInfo.IsEnabled = true;
                        status.Text = "已连接";
                        desktop.Focus();
                        ResizeSoon();
                    });
                    break;
                case 3:
                case 4:
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (!closed) status.Text = message.Length > 0 ? message : "已断开";
                    });
                    return;
                case 5:
                    bool accepted = await Dispatcher.UIThread.InvokeAsync(() => closed ? Task.FromResult(false) : confirm(this, message));
                    await Dispatcher.UIThread.InvokeAsync(() => { if (!closed) Send(new { type = "trust", accept = accepted }); });
                    break;
                case 6:
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (closed) return;
                        status.Text = "已登录";
                        record();
                    });
                    break;
                case 7:
                    using (var metrics = JsonDocument.Parse(body))
                    {
                        var fields = metrics.RootElement;
                        uint latency = fields.GetProperty("latencyMs").GetUInt32();
                        var bandwidth = fields.GetProperty("bandwidthKbps");
                        string summary = $"平均延迟 {latency} ms";
                        if (bandwidth.ValueKind == JsonValueKind.Number)
                            summary += $" · {bandwidth.GetUInt32():N0} kbps";
                        uint? measured = bandwidth.ValueKind == JsonValueKind.Number ? bandwidth.GetUInt32() : null;
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            networkInfo = summary;
                            UpdateNetworkQuality(latency, measured);
                            UpdateConnectionInfo();
                        });
                    }
                    break;
                case 8:
                    await Dispatcher.UIThread.InvokeAsync(async () =>
                    {
                        if (!closed && connected && IsActive && Clipboard != null)
                            await Clipboard.SetTextAsync(message);
                    });
                    break;
                case 9:
                    await Dispatcher.UIThread.InvokeAsync(() => { if (!closed && connected) status.Text = message; });
                    break;
            }
        }
    }

    private void DrawFrame()
    {
        var frame = Interlocked.Exchange(ref pendingFrame, null);
        if (frame == null || frame.Length < 4) return;
        int width = BinaryPrimitives.ReadUInt16LittleEndian(frame);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(2));
        if (width is <= 0 or > 4096 || height is <= 0 or > 2160 || frame.Length != 4 + width * height * 4) return;
        if (bitmap == null || bitmap.PixelSize.Width != width || bitmap.PixelSize.Height != height)
        {
            var previous = bitmap;
            bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            desktop.Source = bitmap;
            previous?.Dispose();
            UpdateZoom();
            UpdateConnectionInfo();
        }
        using var pixels = bitmap.Lock();
        int stride = width * 4;
        for (int y = 0; y < height; y++)
            Marshal.Copy(frame, 4 + y * stride, pixels.Address + y * pixels.RowBytes, stride);
        desktop.InvalidateVisual();
    }

    private void UpdateConnectionInfo()
    {
        var size = bitmap?.PixelSize;
        string resolution = size.HasValue ? $" · {size.Value.Width} × {size.Value.Height}" : "";
        string network = networkInfo == null ? "" : "\n" + networkInfo;
        string ping = "";
        if (pingSamples.Count > 0)
        {
            var replies = pingSamples.OfType<long>().ToArray();
            ping = replies.Length == 0 ? "\nICMP 无应答" :
                $"\nICMP 平均 {replies.Average():F0} ms · 丢包 {1 - replies.Length / (double)pingSamples.Count:P0} · {replies.Length}/{pingSamples.Count} 响应";
        }
        connectionInfo.Text = $"{profile.Host}:{profile.Port}\nRDP{resolution}{network}{ping}";
    }

    private bool probeRunning;
    private async Task SampleLatency()
    {
        if (!connected || !overlay.IsVisible || probeRunning) return;
        var connection = stop;
        probeRunning = true;
        long? sample = null;
        try
        {
            using var ping = new Ping();
            var response = await ping.SendPingAsync(profile.Host, 1200);
            if (response.Status == IPStatus.Success) sample = response.RoundtripTime;
        }
        catch (PingException) { }
        catch (PlatformNotSupportedException) { }
        finally { probeRunning = false; }
        if (!connected || !ReferenceEquals(stop, connection)) return;
        if (pingSamples.Count == 20) pingSamples.Dequeue();
        pingSamples.Enqueue(sample);
        UpdateConnectionInfo();
    }

    private bool TryPosition(PointerEventArgs e, bool clamp, out int x, out int y)
    {
        x = y = 0;
        if (bitmap == null || desktop.Bounds.Width <= 0 || desktop.Bounds.Height <= 0) return false;
        var size = bitmap.PixelSize;
        double scale = Math.Min(desktop.Bounds.Width / size.Width, desktop.Bounds.Height / size.Height);
        var point = e.GetPosition(desktop);
        x = (int)Math.Floor((point.X - (desktop.Bounds.Width - size.Width * scale) / 2) / scale);
        y = (int)Math.Floor((point.Y - (desktop.Bounds.Height - size.Height * scale) / 2) / scale);
        if (!clamp && (x < 0 || y < 0 || x >= size.Width || y >= size.Height)) return false;
        x = Math.Clamp(x, 0, size.Width - 1);
        y = Math.Clamp(y, 0, size.Height - 1);
        return true;
    }

    private void Pointer(PointerEventArgs e, int? button = null, bool down = false)
    {
        if (!connected || !TryPosition(e, e.Pointer.Captured == desktop, out int x, out int y)) return;
        Send(new { type = "pointer", x, y, button, down });
        e.Handled = true;
    }

    private static int Wheel(double delta) => (int)Math.Clamp(delta * 120, -255, 255);

    private bool mapCommand;
    private readonly HashSet<PhysicalKey> clipboardKeys = new();
    private void ReleaseKeys()
    {
        mapCommand = false;
        clipboardKeys.Clear();
        if (connected) Send(new { type = "release" });
    }

    private async Task PasteText()
    {
        try
        {
            if (Clipboard == null) return;
            string value = await Clipboard.TryGetTextAsync();
            if (connected && desktop.IsFocused && !string.IsNullOrEmpty(value))
            {
                if (value.Length > 32_768) status.Text = "剪贴板内容超过 32,768 字符，请分段粘贴。";
                else Send(new { type = "paste", value });
            }
        }
        catch (Exception error) { if (!closed) status.Text = error.Message; }
    }

    private void Keyboard(KeyEventArgs e, bool down)
    {
        if (!connected) return;
        int scan = ScanCode(e.PhysicalKey);
        if (e.PhysicalKey is PhysicalKey.MetaLeft or PhysicalKey.MetaRight)
        {
            mapCommand = down;
            e.Handled = true;
            return;
        }
        if (scan == 0) return;
        bool nativeEdit = mapCommand && e.PhysicalKey is PhysicalKey.A or PhysicalKey.Z;
        if (down && nativeEdit) Send(new { type = "key", scan = 0x1d, down = true });
        Send(new { type = "key", scan, down });
        if (!down && nativeEdit) Send(new { type = "key", scan = 0x1d, down = false });
        e.Handled = true;
    }

    private static int ScanCode(PhysicalKey key) => key switch
    {
        PhysicalKey.Escape => 0x01, PhysicalKey.Backquote => 0x29, PhysicalKey.Backspace => 0x0e,
        PhysicalKey.Tab => 0x0f, PhysicalKey.Enter => 0x1c, PhysicalKey.Space => 0x39,
        PhysicalKey.Minus => 0x0c, PhysicalKey.Equal => 0x0d, PhysicalKey.BracketLeft => 0x1a,
        PhysicalKey.BracketRight => 0x1b, PhysicalKey.Backslash => 0x2b, PhysicalKey.Semicolon => 0x27,
        PhysicalKey.Quote => 0x28, PhysicalKey.Comma => 0x33, PhysicalKey.Period => 0x34, PhysicalKey.Slash => 0x35,
        PhysicalKey.Digit0 => 0x0b, >= PhysicalKey.Digit1 and <= PhysicalKey.Digit9 => 0x02 + (int)key - (int)PhysicalKey.Digit1,
        PhysicalKey.A => 0x1e, PhysicalKey.B => 0x30, PhysicalKey.C => 0x2e, PhysicalKey.D => 0x20,
        PhysicalKey.E => 0x12, PhysicalKey.F => 0x21, PhysicalKey.G => 0x22, PhysicalKey.H => 0x23,
        PhysicalKey.I => 0x17, PhysicalKey.J => 0x24, PhysicalKey.K => 0x25, PhysicalKey.L => 0x26,
        PhysicalKey.M => 0x32, PhysicalKey.N => 0x31, PhysicalKey.O => 0x18, PhysicalKey.P => 0x19,
        PhysicalKey.Q => 0x10, PhysicalKey.R => 0x13, PhysicalKey.S => 0x1f, PhysicalKey.T => 0x14,
        PhysicalKey.U => 0x16, PhysicalKey.V => 0x2f, PhysicalKey.W => 0x11, PhysicalKey.X => 0x2d,
        PhysicalKey.Y => 0x15, PhysicalKey.Z => 0x2c,
        PhysicalKey.ShiftLeft => 0x2a, PhysicalKey.ShiftRight => 0x36, PhysicalKey.CapsLock => 0x3a,
        PhysicalKey.ControlLeft => 0x1d, PhysicalKey.ControlRight => 0xe01d, PhysicalKey.AltLeft => 0x38, PhysicalKey.AltRight => 0xe038,
        PhysicalKey.ArrowUp => 0xe048, PhysicalKey.ArrowDown => 0xe050, PhysicalKey.ArrowLeft => 0xe04b, PhysicalKey.ArrowRight => 0xe04d,
        PhysicalKey.Insert => 0xe052, PhysicalKey.Delete => 0xe053, PhysicalKey.Home => 0xe047, PhysicalKey.End => 0xe04f,
        PhysicalKey.PageUp => 0xe049, PhysicalKey.PageDown => 0xe051,
        >= PhysicalKey.F1 and <= PhysicalKey.F10 => 0x3b + (int)key - (int)PhysicalKey.F1,
        PhysicalKey.F11 => 0x57, PhysicalKey.F12 => 0x58,
        _ => 0
    };
}



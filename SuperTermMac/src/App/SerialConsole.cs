using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;

namespace SuperTerm;

internal sealed partial class MainWindow
{
    private void AttachSerial(string port, int rate, SerialSettings settings, bool useSavedMode)
    {
        var profile = new SessionProfile { IsSerial = true, Name = Path.GetFileName(port), ComPort = "COM65535",
            MacSerialPort = port, Serial = settings.Copy() };
        profile.Serial.Baud = rate;
        if (!useSavedMode) profile.Serial.SizeMode = SerialSizeMode.Auto;
        var (tab, terminal) = AddTerminal(profile.Name);
        terminal.SerialInput = true;
        tabProfiles[tab] = profile;
        SetTabState(tab, TabState.Starting);

        var connection = new SerialSession(port, profile.Serial);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        var repeat = new DispatcherTimer();
        bool announced = false, repeated = false;

        bool Send(string text, bool paced = false, bool reply = false)
        {
            try
            {
                if (connection.Send(text.Replace("\r", profile.Serial.NewLine), paced, reply)) return true;
                status.Text = "串口暂时无法发送。";
            }
            catch (EncoderFallbackException) { status.Text = "当前串口字符编码无法发送此文本。"; }
            return false;
        }
        var sync = new SerialSizeSync(terminal, command => Send(command + "\r", paced: true), message => status.Text = message);
        void SendUserInput(string text, bool paste = false)
        {
            if (!Send(text, paced: paste)) return;
            sync.ObserveInput(text);
            if (!profile.Serial.Echo || text.StartsWith('\x1b')) return;
            terminal.Feed(text == "\x7f" ? "\b \b" : text.Replace("\r", "\r\n"));
        }

        var syncButton = Button("同步终端尺寸", () => { sync.Tick(profile.Serial.SizeMode, true); terminal.Focus(); });
        ToolTip.SetTip(syncButton, "右键选择自动识别、Linux Shell 或网络设备");
        var modes = new ContextMenu();
        foreach (var mode in Enum.GetValues<SerialSizeMode>())
        {
            var option = new MenuItem { Header = mode switch
            {
                SerialSizeMode.Linux => "Linux Shell", SerialSizeMode.Network => "网络设备", _ => "自动识别"
            } };
            option.ToggleType = MenuItemToggleType.Radio;
            modes.Opening += (_, _) => option.IsChecked = profile.Serial.SizeMode == mode;
            option.Click += (_, _) => { profile.Serial.SizeMode = mode; sync.Tick(mode, true); terminal.Focus(); };
            modes.Items.Add(option);
        }
        syncButton.ContextMenu = modes;
        terminal.ContextMenu.Items.Add(Item("同步终端尺寸", () => sync.Tick(profile.Serial.SizeMode, true)));

        var backspace = Button("退格", () =>
        {
            if (!repeated) terminal.SendInput("\x7f");
            repeated = false;
            terminal.Focus();
        });
        backspace.IsEnabled = false;
        ToolTip.SetTip(backspace, "单击退格，按住连续退格");
        backspace.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(backspace).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
            repeated = false;
            repeat.Interval = TimeSpan.FromMilliseconds(420);
            repeat.Start();
        }, RoutingStrategies.Tunnel);
        backspace.AddHandler(PointerReleasedEvent, (_, _) => repeat.Stop(), RoutingStrategies.Tunnel);
        backspace.PointerCaptureLost += (_, _) => repeat.Stop();
        backspace.PointerExited += (_, _) => repeat.Stop();
        backspace.KeyDown += (_, _) => repeated = false;
        repeat.Tick += (_, _) =>
        {
            if (!connection.Open || terminal.Send == null) { repeat.Stop(); return; }
            terminal.SendInput("\x7f");
            repeated = true;
            repeat.Interval = TimeSpan.FromMilliseconds(65);
        };
        terminal.ContextMenu.Items.Add(Item("发送退格", () => terminal.SendInput("\x7f")));

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 3, 3), Spacing = 4, Children = { backspace, syncButton } };
        DockPanel.SetDock(actions, Dock.Top);
        terminalViews[tab].Children.Insert(0, actions);

        timer.Tick += (_, _) =>
        {
            if (!announced && connection.Open)
            {
                announced = true;
                terminal.Send = text => SendUserInput(text);
                terminal.SerialPaste = text => SendUserInput(text, paste: true);
                terminal.SerialReply = text => Send(text, reply: true);
                backspace.IsEnabled = true;
                SetTabState(tab, TabState.Ready);
                RecordRecent(profile);
            }
            string data = connection.TakeReceived(out bool overflow, out bool remaining, out int badBytes);
            if (data.Length > 0) sync.Feed(data, !overflow && badBytes == 0);
            if (!sync.CompleteRequest() && connection.Open && !remaining && !overflow && badBytes == 0)
                sync.Tick(profile.Serial.SizeMode);
            if (overflow) status.Text = "终端接收积压，部分输出已跳过。";
            else if (badBytes != 0) status.Text = $"收到 {badBytes} 个无法按 {profile.Serial.EncodingName} 解码的字节。";
            if (!connection.Finished || remaining) return;
            if (connections.Remove(tab, out var lease)) lease.Dispose();
            terminal.Send = terminal.SerialPaste = terminal.SerialReply = null;
            backspace.IsEnabled = false;
            sync.Reset();
            SetTabState(tab, TabState.Disconnected);
            if (connection.Error != null)
            {
                status.Text = connection.Error;
                terminal.Feed("\r\n[" + connection.Error + "]\r\n");
            }
        };
        connections.Add(tab, new SerialLease(connection, timer, repeat));
        connection.Start();
        timer.Start();
    }

    private sealed class SerialLease(SerialSession connection, DispatcherTimer timer, DispatcherTimer repeat) : IDisposable
    {
        public void Dispose()
        {
            repeat.Stop();
            timer.Stop();
            connection.Stop();
        }
    }
}

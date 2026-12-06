using System;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class SerialSizeSync
    {
        private static readonly Regex LinuxPrompt = new Regex(
            @"\A(?:[\w.-]+@(?<host>[\w.-]+):(?:~|/)[^#$%]*|\[[\w.-]+@(?<host>[\w.-]+) [^\]]+\]|(?:ba|da|a|z|k)?sh-[\d.]+)[#$%] ?\z");
        private static readonly Regex NetworkPrompt = new Regex(
            @"\A(?:[\w.-]+(?:\([\w./-]+\))? ?[>#]|<[-\w./:]+>|\[[-\w./:]+\]) ?\z");
        private static readonly Regex BootBanner = new Regex(
            @"(?:^|[\r\n])(?<ash>BusyBox v[^\r\n]*built-in shell \(ash\))|(?:^|[\r\n])(?:U-Boot \d|(?:\[[ \d.]+\]\s+)?Linux version \d)");
        private readonly TerminalView terminal;
        private readonly Func<string, bool> send;
        private readonly Action<string> status;
        private readonly ContextMenuStrip modes;
        private bool sawOutput, editing, requireNewLine, failed;
        private int? result;
        private SerialSizeEcho echo;
        private SerialSizeMode detected, appliedMode;
        private Size observed, applied, requested, nativeSize;
        private int outputAt, changedAt, requestedAt;
        private string token;
        private string bannerTail = "";
        private string linuxHost;
        private bool busyBoxAsh;

        public SerialSizeSync(TerminalView terminal, Button button, Func<string, bool> send, Action<string> status,
            Func<SerialSizeMode> getMode, Action<SerialSizeMode> setMode)
        {
            this.terminal = terminal;
            this.send = send;
            this.status = status;
            terminal.SerialSizeAcknowledged = delegate(string value)
            {
                int code;
                if (token != null && value.StartsWith(token + ":", StringComparison.Ordinal) &&
                    Int32.TryParse(value.Substring(token.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out code))
                    result = code;
            };
            terminal.SerialNativeSizeReported += delegate(Size size) { nativeSize = size; };
            modes = Ui.FieldMenu(true);
            var labels = new[] { "自动识别", "Linux Shell", "网络设备" };
            for (int index = 0; index < labels.Length; index++)
            {
                var mode = (SerialSizeMode)index;
                var item = new ToolStripMenuItem(labels[index]);
                item.Click += delegate { setMode(mode); failed = false; Tick(mode, true); terminal.Focus(); };
                modes.Opening += delegate { item.Checked = getMode() == mode; };
                modes.Items.Add(item);
            }
            button.ContextMenuStrip = modes;
            button.Click += delegate { Tick(getMode(), true); terminal.Focus(); };
            var menuItem = new ToolStripMenuItem("同步终端尺寸");
            menuItem.Click += delegate { Tick(getMode(), true); terminal.Focus(); };
            terminal.ContextMenuStrip.Items.Add(menuItem);
            terminal.Disposed += delegate { modes.Dispose(); };
        }

        public static SerialSizeMode IdentifyPrompt(TerminalBuffer buffer, out string host)
        {
            host = null;
            string value = ReadPrompt(buffer);
            if (value == null) return SerialSizeMode.Auto;
            var linux = LinuxPrompt.Match(value);
            if (linux.Success)
            {
                if (linux.Groups["host"].Success) host = linux.Groups["host"].Value;
                return SerialSizeMode.Linux;
            }
            return NetworkPrompt.IsMatch(value) ? SerialSizeMode.Network : SerialSizeMode.Auto;
        }

        public static string ReadPrompt(TerminalBuffer buffer)
        {
            if (buffer.Alternate || buffer.ApplicationCursor || !buffer.CursorVisible ||
                !buffer.AtInputBoundary || buffer.AtWrapBoundary || buffer.X == 0)
                return null;
            var row = buffer.GetRow(buffer.HistoryCount + buffer.Y);
            for (int column = buffer.X; column < row.Length; column++)
                if (row[column].Trailing || !String.IsNullOrWhiteSpace(row[column].Text)) return null;
            var text = new StringBuilder(buffer.X);
            for (int column = 0; column < buffer.X; column++)
                if (!row[column].Trailing) text.Append(row[column].Text ?? " ");
            return text.ToString();
        }

        public void Reset()
        {
            FlushEcho();
            sawOutput = editing = requireNewLine = failed = false;
            result = null;
            observed = applied = requested = nativeSize = Size.Empty;
            appliedMode = detected = SerialSizeMode.Auto;
            token = null;
            bannerTail = "";
            busyBoxAsh = false;
            linuxHost = null;
        }

        public void ObserveInput(string input)
        {
            if (input.Length == 0) return;
            char last = input[input.Length - 1];
            editing = last != '\r' && last != '\n' && last != '\x03' && last != '\x04';
            requireNewLine = !editing;
            sawOutput = false;
        }

        public void ObserveOutput(string input, bool clean)
        {
            outputAt = Environment.TickCount;
            string recent = bannerTail + input;
            int oldLength = bannerTail.Length;
            foreach (Match banner in BootBanner.Matches(recent))
            {
                if (banner.Index + banner.Length <= oldLength) continue;
                Reset();
                busyBoxAsh = banner.Groups["ash"].Success;
                if (busyBoxAsh || !BracketedPasteEnabledAfter(recent, banner.Index + banner.Length))
                    terminal.ResetSerialPasteMode();
            }
            bannerTail = recent.Substring(Math.Max(0, recent.Length - 160));
            if (!clean)
            {
                sawOutput = false;
                return;
            }
            if (input.IndexOf('\n') >= 0) requireNewLine = false;
            if (!editing && !requireNewLine)
            {
                string host;
                detected = terminal.IdentifySerialPrompt(out host);
                sawOutput = true;
                if (detected == SerialSizeMode.Network)
                {
                    linuxHost = null;
                    terminal.ResetSerialPasteMode();
                }
                else if (host != null)
                {
                    if (linuxHost != null && !String.Equals(linuxHost, host, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!BracketedPasteEnabledAfter(recent, recent.LastIndexOf('\n') + 1))
                            terminal.ResetSerialPasteMode();
                        busyBoxAsh = false;
                        FlushEcho();
                        token = null;
                        nativeSize = applied = Size.Empty;
                        failed = false;
                    }
                    linuxHost = host;
                }
            }
        }

        public void Feed(string input, bool clean)
        {
            string visible = echo == null ? input : echo.Filter(input);
            if (visible.Length != 0) terminal.Feed(visible);
            ObserveOutput(input, clean);
        }

        private void FlushEcho()
        {
            if (echo == null) return;
            string visible = echo.Flush();
            echo = null;
            if (visible.Length != 0) terminal.Feed(visible);
        }

        public bool CompleteRequest()
        {
            if (token == null) return false;
            if (!result.HasValue && unchecked(Environment.TickCount - requestedAt) < 5000) return true;
            FlushEcho();
            token = null;
            if (result == 0)
            {
                terminal.PinSerialSize(requested);
                applied = requested;
                appliedMode = SerialSizeMode.Linux;
                status(String.Format("Linux 终端尺寸已同步（{0} 列 × {1} 行）", applied.Width, applied.Height));
            }
            else
            {
                failed = true;
                status(result.HasValue ? "设备未能设置终端尺寸" : "设备未回传尺寸确认，可点击重试");
            }
            return true;
        }

        private static bool BracketedPasteEnabledAfter(string text, int start)
        {
            return text.IndexOf("\x001b[?2004h", start, StringComparison.Ordinal) >= 0 ||
                text.IndexOf("\x009b?2004h", start, StringComparison.Ordinal) >= 0;
        }

        public void Tick(SerialSizeMode selected, bool manual = false)
        {
            if (!terminal.IsConnected)
            {
                if (manual) status("连接串口后可同步终端尺寸");
                return;
            }
            int now = Environment.TickCount;
            if (CompleteRequest()) return;
            if (!terminal.Visible) return;
            Size size = terminal.SerialViewportSize;
            if (!TerminalView.IsUsableSerialSize(size)) return;
            if (size != observed)
            {
                observed = size;
                changedAt = now;
            }
            if (!manual && (unchecked(now - changedAt) < 350 || terminal.ContextMenuStrip.Visible || modes.Visible))
                return;

            string currentHost;
            bool promptReady = !editing && !requireNewLine && (sawOutput || manual);
            var current = promptReady && selected != SerialSizeMode.Network
                ? terminal.IdentifySerialPrompt(out currentHost) : SerialSizeMode.Auto;
            var mode = selected == SerialSizeMode.Auto ? (manual ? current : detected) : selected;
            if (mode != SerialSizeMode.Linux && !nativeSize.IsEmpty)
            {
                if (manual)
                    status(String.Format("设备已查询终端尺寸（{0} 列 × {1} 行）", nativeSize.Width, nativeSize.Height));
                return;
            }
            if (mode == SerialSizeMode.Network && (selected == SerialSizeMode.Network ||
                current == SerialSizeMode.Network))
            {
                size.Width = 80;
                if (applied != size || appliedMode != mode || manual)
                {
                    terminal.PinSerialSize(size);
                    applied = size;
                    appliedMode = mode;
                    status("网络设备 · 80 列兼容显示");
                }
                return;
            }
            if (!manual && (failed || appliedMode == SerialSizeMode.Linux && applied == size ||
                unchecked(now - outputAt) < 250))
                return;
            if (mode != SerialSizeMode.Linux || !promptReady || !terminal.CanSynchronizeSerialSize ||
                (selected == SerialSizeMode.Auto && current != SerialSizeMode.Linux) || current == SerialSizeMode.Network)
            {
                if (manual && !failed) status("请在空白 Linux 命令提示符处同步，或右键选择终端类型");
                return;
            }

            string prompt = terminal.ReadSerialPrompt();
            if (prompt == null) return;
            string nextToken = Guid.NewGuid().ToString("N").Substring(0, 12);
            string ttySize = String.Format(CultureInfo.InvariantCulture, "stty rows {0} cols {1} 2>/dev/null",
                size.Height, size.Width);
            string shellSize = String.Format(CultureInfo.InvariantCulture, "export LINES={0} COLUMNS={1}",
                size.Height, size.Width);
            // BusyBox ash reads COLUMNS and LINES for line editing, including builds without the stty applet.
            string setSize = busyBoxAsh ? ttySize + "; " + shellSize
                : "if test /proc/$$/exe -ef /bin/busybox; then " + ttySize + "; " + shellSize +
                    "; else " + ttySize + " && kill -WINCH $$; fi";
            string command = ": " + nextToken + "; " + setSize +
                "; printf '\\033]1337;STSize=" + nextToken + ":%s\\007' \"$?\"";
            if (!send(command)) return;
            echo = new SerialSizeEcho(command, prompt, nextToken);
            requested = size;
            requestedAt = now;
            token = nextToken;
            failed = false;
            result = null;
            requireNewLine = true;
            sawOutput = false;
            if (manual) status("正在同步 Linux 终端尺寸…");
        }
    }

    internal sealed class RepeatBackspace
    {
        private readonly Timer timer = new Timer();
        private bool repeated;

        public RepeatBackspace(Button button, Func<bool> send, Action focusTerminal)
        {
            button.MouseDown += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button != MouseButtons.Left || !button.Enabled) return;
                repeated = false;
                timer.Interval = 420;
                timer.Start();
            };
            button.MouseUp += delegate { timer.Stop(); };
            button.MouseCaptureChanged += delegate { if (!button.Capture) timer.Stop(); };
            button.MouseLeave += delegate { timer.Stop(); };
            button.EnabledChanged += delegate { if (!button.Enabled) timer.Stop(); };
            button.VisibleChanged += delegate { if (!button.Visible) timer.Stop(); };
            button.KeyDown += delegate { repeated = false; };
            button.Click += delegate
            {
                if (!repeated) send();
                repeated = false;
                focusTerminal();
            };
            timer.Tick += delegate
            {
                if (!send()) { timer.Stop(); return; }
                repeated = true;
                timer.Interval = 65;
            };
            button.Disposed += delegate { timer.Dispose(); };
        }
    }
}

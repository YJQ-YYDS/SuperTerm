using System;
using System.Drawing;
using System.Globalization;
using System.IO.Ports;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class SerialPane : UserControl
    {
        private readonly PortField ports = new PortField();
        private readonly BaudField baud = new BaudField();
        private readonly ThemeButton connect = Ui.Button("连接", ButtonKind.Primary, Glyph.Connect);
        private readonly Button settingsButton = Ui.Button("串口设置", ButtonKind.Secondary, Glyph.Settings);
        private readonly Button backspace = Ui.Button("退格", ButtonKind.Secondary);
        private readonly Label status = Ui.Label("", Ui.Muted);
        private readonly Label detail = Ui.Label("", Ui.Muted);
        private readonly Label sessionLabel = Ui.Label("串口终端", Ui.Ink);
        private readonly ThemeButton zoomLabel = Ui.Button("13 pt", ButtonKind.Quiet);
        private readonly ThemeButton ipButton = Ui.Button("IP", ButtonKind.Quiet);
        private readonly ThemeButton wordsButton = Ui.Button("关键词", ButtonKind.Quiet);
        private readonly TerminalView terminal = new TerminalView { RemoteKeyPriority = true };
        private readonly Timer tick = new Timer { Interval = 15 };
        private readonly PortMonitor monitor = PortMonitor.Shared;
        private readonly ToolTip hints = new ToolTip();
        private SerialSettings settings;
        private TerminalAppearance appearance;
        private SerialSession session;
        private string preferredPort, activePort;
        private bool announced, stopping, refreshing, reconnectPending, keepOutputOnConnect, everConnected;
        private bool discoveryFailed;
        private bool compactConnectionBar;
        private string connectLabel = "连接";
        public event Action Connected;
        public SerialPane(SessionProfile profile)
        {
            Dock = DockStyle.Fill;
            BackColor = Ui.Shell;
            settings = SerialSettings.Load(out preferredPort);
            if (profile != null)
            {
                settings = profile.Serial.Copy();
                preferredPort = profile.ComPort;
            }
            appearance = TerminalAppearance.Load();
            ports.Opening += delegate { RefreshPorts(); };
            ports.SelectionCommitted += delegate
            {
                var port = ports.SelectedPort;
                if (port != null)
                    preferredPort = port.Name;
                ShowIdleStatus();
            };
            baud.Value = settings.Baud.ToString(CultureInfo.InvariantCulture);
            baud.Submitted += delegate { ToggleConnection(); };
            connect.Click += delegate { ToggleConnection(); };
            settingsButton.Click += delegate { Configure(); };
            backspace.Enabled = false;
            backspace.Click += delegate { Send("\x7f", settings.Echo); terminal.Focus(); };
            hints.SetToolTip(backspace, "发送退格（Backspace）");
            hints.SetToolTip(ports, "自动扫描已连接的 COM 端口");
            hints.SetToolTip(baud, "可选择常用速率，也可直接输入数值");
            hints.SetToolTip(connect, "Ctrl+Enter");
            hints.SetToolTip(zoomLabel, "点击恢复默认字号");
            terminal.Input += delegate(string input) { Send(input, settings.Echo); };
            terminal.Response += delegate(string input) { Send(input, false); };
            tick.Tick += delegate { PollSession(); };
            monitor.Changed += RefreshPorts;

            Controls.Add(BuildLayout());
            ApplyAppearance(false);
            RefreshPorts();
        }

        public bool IsIdle { get { return session == null || session.Finished; } }
        public bool CanReconnect { get { return !reconnectPending && (session == null || session.Open || session.Finished) &&
            (!String.IsNullOrEmpty(preferredPort) || ports.SelectedPort != null); } }
        public TerminalView Terminal { get { return terminal; } }
        public CollapsibleTerminalBar Toolbar { get; private set; }

        public void SetAppearance(TerminalAppearance value)
        {
            appearance = value.Copy();
            ApplyAppearance(false);
        }
        public string BusyPort { get { return IsIdle ? null : activePort; } }
        public SessionTabState TabState
        {
            get { return IsIdle && !reconnectPending ? (everConnected ? SessionTabState.Disconnected : SessionTabState.Idle) :
                session != null && session.Open && !stopping ? SessionTabState.Ready : SessionTabState.Busy; }
        }
        public string ConnectionDetails
        {
            get
            {
                string port = activePort ?? (ports.SelectedPort == null ? "未选择 COM 口" : ports.SelectedPort.Name);
                string state = reconnectPending ? "正在重新连接" : IsIdle ? (everConnected ? "已断开" : "未连接") :
                    stopping ? "正在断开" : session.Open ? "已连接" : "正在连接";
                return "Console  ·  " + port + "  ·  " + baud.Value + " bps  ·  " + state;
            }
        }

        public void Zoom(int delta) { terminal.ChangeZoom(delta); }

        public SessionProfile CaptureProfile(string title)
        {
            var selected = ports.SelectedPort;
            string name = activePort ?? (selected == null ? null : selected.Name);
            var saved = settings.Copy();
            int value;
            if (Int32.TryParse(baud.Value, out value) && value >= 1 && value <= 4000000)
                saved.Baud = value;
            return new SessionProfile { Name = title == "Console" && name != null ? name : title,
                IsSerial = true, ComPort = name ?? "", Serial = saved };
        }

        public void Stop()
        {
            reconnectPending = false;
            if (session != null)
                Disconnect();
        }

        public void Reconnect()
        {
            if (!CanReconnect) return;
            if (session == null) StartReconnect();
            else
            {
                reconnectPending = true;
                Disconnect();
            }
        }

        private void StartReconnect()
        {
            keepOutputOnConnect = true;
            if (ports.SelectedPort != null) ToggleConnection();
            else ConnectSaved();
            if (session == null) keepOutputOnConnect = false;
        }

        public void ConnectSaved()
        {
            if (ports.SelectedPort == null ||
                !String.Equals(ports.SelectedPort.Name, preferredPort, StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("保存的串口 " + preferredPort + " 当前不可用。", Ui.Red);
                return;
            }
            ToggleConnection();
        }

        public void FocusTerminal()
        {
            if (session != null && session.Open)
                terminal.Focus();
            else if (connect.Enabled)
                connect.Focus();
            else
                ports.Focus();
        }

        private Control BuildLayout()
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
                BackColor = Ui.Shell, Margin = Padding.Empty };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            var connections = BuildConnectionBar();
            layout.Controls.Add(connections, 0, 0);
            var frame = new ThemeFrame { Dock = DockStyle.Fill, Margin = new Padding(15, 0, 15, 0) };
            var console = new Panel { Dock = DockStyle.Fill };
            console.Controls.Add(terminal);
            Toolbar = new CollapsibleTerminalBar(BuildTerminalBar(), terminal, 42, 582, AppPreferences.Load().Toolbar);
            console.Controls.Add(Toolbar);
            frame.Controls.Add(console);
            layout.Controls.Add(frame, 0, 1);
            var footer = BuildStatusBar();
            layout.Controls.Add(footer, 0, 2);
            terminal.Dock = DockStyle.Fill;
            terminal.Margin = Padding.Empty;
            return layout;
        }

        private Control BuildConnectionBar()
        {
            var bar = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Ui.Shell,
                Padding = new Padding(15, 2, 15, 14), ColumnCount = 5, RowCount = 2 };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 124));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 111));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
            bar.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
            bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var portTitle = Ui.Label("COM 端口", Ui.Muted);
            var baudTitle = Ui.Label("波特率", Ui.Muted);
            portTitle.Margin = baudTitle.Margin = Padding.Empty;
            bar.Controls.Add(portTitle, 0, 0);
            bar.Controls.Add(baudTitle, 1, 0);
            PlaceField(bar, ports, 0);
            PlaceField(bar, baud, 1);
            PlaceField(bar, connect, 2);
            PlaceField(bar, settingsButton, 3);
            PlaceField(bar, backspace, 4, 1, 0);
            int[] columnWidths = { 0, 124, 111, 112, 72 };
            bool? lastNarrow = null;
            bar.Resize += delegate
            {
                double scale = Math.Max(1, bar.Height / 74.0);
                bool narrow = bar.Width < 625 * scale;
                bool icons = bar.Width < 255 * scale;
                if (lastNarrow == narrow && compactConnectionBar == icons) return;
                lastNarrow = narrow;
                compactConnectionBar = icons;
                bar.SuspendLayout();
                try
                {
                    foreach (Control control in new Control[] { portTitle, baudTitle, ports, baud, connect, settingsButton, backspace })
                        bar.Controls.Remove(control);
                    portTitle.Visible = baudTitle.Visible = !narrow;
                    bar.Padding = narrow ? new Padding(4, 2, 4, 3) : new Padding((int)(15 * scale), 2, (int)(15 * scale), (int)(14 * scale));
                    bar.RowStyles[0].Height = (int)((narrow ? 35 : 22) * scale);
                    for (int index = 0; index < columnWidths.Length; index++)
                    {
                        bool percent = index == 0 || (narrow && index == 1);
                        var style = bar.ColumnStyles[index];
                        style.SizeType = percent ? SizeType.Percent : SizeType.Absolute;
                        style.Width = percent ? (index == 0 ? 58 : 42) :
                            (int)((narrow ? (index == 2 ? 56 : 0) : columnWidths[index]) * scale);
                    }
                    PlaceField(bar, ports, 0, narrow ? 0 : 1, narrow ? 3 : 10);
                    PlaceField(bar, baud, 1, narrow ? 0 : 1, narrow ? 0 : 10);
                    bar.SetColumnSpan(baud, narrow ? 2 : 1);
                    PlaceField(bar, connect, narrow ? 0 : 2, 1, narrow ? 3 : 10);
                    PlaceField(bar, settingsButton, narrow ? 1 : 3, 1, narrow ? 3 : 10);
                    PlaceField(bar, backspace, narrow ? 2 : 4, 1, 0);
                    if (!narrow)
                    {
                        bar.Controls.Add(portTitle, 0, 0);
                        bar.Controls.Add(baudTitle, 1, 0);
                    }
                    settingsButton.Text = icons ? "" : "串口设置";
                    hints.SetToolTip(settingsButton, "串口设置");
                    SetConnectLabel(connectLabel);
                }
                finally { bar.ResumeLayout(); }
            };
            return bar;
        }

        private static void PlaceField(TableLayoutPanel bar, Control field, int column, int row = 1, int margin = 10)
        {
            if (field is PortField || field is BaudField)
                field.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            else
                field.Dock = DockStyle.Fill;
            field.Margin = new Padding(0, 0, margin, 0);
            bar.Controls.Add(field, column, row);
        }

        private void SetConnectLabel(string label)
        {
            connectLabel = label;
            connect.Text = compactConnectionBar ? "" : label;
            connect.AccessibleName = label;
            hints.SetToolTip(connect, label + " (Ctrl+Enter)");
        }

        private Control BuildTerminalBar()
        {
            var bar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
                BackColor = Ui.Panel, Margin = Padding.Empty, Padding = new Padding(13, 0, 6, 0) };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            sessionLabel.Anchor = AnchorStyles.Left;
            sessionLabel.Margin = Padding.Empty;
            var actions = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, BackColor = Ui.Panel,
                WrapContents = false, Margin = Padding.Empty };
            var smaller = TerminalButton("", "减小字号（Ctrl+-）", Glyph.Minus, 31, delegate { terminal.ChangeZoom(-1); });
            var larger = TerminalButton("", "增大字号（Ctrl++）", Glyph.Plus, 31, delegate { terminal.ChangeZoom(1); });
            var clear = TerminalButton("清屏", "清除终端显示和滚动历史", Glyph.Clear, 70, delegate { terminal.Clear(); terminal.Focus(); });
            var find = TerminalButton("", "查找终端输出（Ctrl+Shift+F）", Glyph.Search, 31, terminal.ShowOutputSearch);
            var customize = TerminalButton("外观", "更换颜色、加粗及自定义关键词", Glyph.Settings, 67, Customize);
            var copyAll = TerminalButton("复制全部", "复制终端及滚动历史", Glyph.Copy, 96,
                delegate { terminal.CopyAll(); terminal.Focus(); });
            copyAll.Margin = new Padding(6, 0, 0, 0);
            clear.Margin = new Padding(10, 0, 0, 0);
            terminal.ClipboardStatus += delegate(string message) { if (copyAll.Visible) hints.Show(message, copyAll, 0, copyAll.Height + 3, 1400); };
            zoomLabel.Size = new Size(52, 30);
            zoomLabel.Margin = Padding.Empty;
            zoomLabel.Click += delegate { terminal.ChangeZoom(0); };
            terminal.ZoomChanged += delegate(int size)
            {
                appearance.Size = size;
                zoomLabel.Text = size + " pt";
                appearance.Save();
            };
            ipButton.Size = new Size(44, 30);
            wordsButton.Size = new Size(62, 30);
            ipButton.Margin = new Padding(7, 0, 2, 0);
            wordsButton.Margin = new Padding(0, 0, 7, 0);
            hints.SetToolTip(ipButton, "开关 IPv4 / IPv6 地址高亮");
            hints.SetToolTip(wordsButton, "开关报错、告警和自定义关键词高亮");
            ipButton.Click += delegate { appearance.HighlightIp = !appearance.HighlightIp; ApplyAppearance(true); terminal.Focus(); };
            wordsButton.Click += delegate { appearance.HighlightWords = !appearance.HighlightWords; ApplyAppearance(true); terminal.Focus(); };
            actions.Controls.AddRange(new Control[] { ipButton, wordsButton, smaller, zoomLabel, larger, customize, copyAll, clear, find });
            bar.Controls.Add(sessionLabel, 0, 0);
            bar.Controls.Add(actions, 1, 0);
            return bar;
        }

        private Button TerminalButton(string text, string tip, Glyph glyph, int width, Action click)
        {
            var button = Ui.Button(text, ButtonKind.Quiet, glyph);
            button.AccessibleName = text.Length == 0 ? tip : text;
            button.Margin = Padding.Empty;
            button.Size = new Size(width, 30);
            button.Click += delegate { click(); };
            hints.SetToolTip(button, tip);
            return button;
        }

        private Control BuildStatusBar()
        {
            var bar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
                Margin = Padding.Empty, Padding = new Padding(16, 0, 16, 0) };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            status.AutoSize = false;
            status.AutoEllipsis = true;
            status.Dock = DockStyle.Fill;
            status.Margin = Padding.Empty;
            var keys = Ui.Label("Ctrl+滚轮  缩放    右键  复制 / 粘贴 / 清屏", Ui.Muted);
            keys.Anchor = AnchorStyles.Right;
            keys.Margin = Padding.Empty;
            detail.Anchor = AnchorStyles.Right;
            detail.Margin = new Padding(10, 0, 0, 0);
            bar.Resize += delegate { keys.Visible = bar.Width >= keys.PreferredWidth + detail.PreferredWidth + 180; };
            bar.Controls.Add(status, 0, 0);
            bar.Controls.Add(keys, 1, 0);
            bar.Controls.Add(detail, 2, 0);
            return bar;
        }

        private void Customize()
        {
            appearance.SyncTransparentTheme = TerminalAppearance.Load().SyncTransparentTheme;
            using (var dialog = new AppearanceWindow(appearance))
            {
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    appearance = dialog.Appearance;
                    appearance.Save(saveTransparency: true);
                    ApplyAppearance(false);
                    ThemeWindow.RefreshTerminalTransparency();
                }
            }
            terminal.Focus();
        }

        private void ApplyAppearance(bool save)
        {
            terminal.ApplyAppearance(appearance);
            zoomLabel.Text = appearance.Size + " pt";
            ipButton.Active = appearance.HighlightIp;
            wordsButton.Active = appearance.HighlightWords;
            ipButton.AccessibleDescription = appearance.HighlightIp ? "IP 高亮已开启" : "IP 高亮已关闭";
            wordsButton.AccessibleDescription = appearance.HighlightWords ? "关键词高亮已开启" : "关键词高亮已关闭";
            if (save)
                appearance.Save();
        }

        private void RefreshPorts()
        {
            if (refreshing)
                return;
            refreshing = true;
            try
            {
                ports.SetPorts(monitor.Ports, activePort ?? preferredPort);
                discoveryFailed = monitor.Failed;
            }
            catch (System.IO.IOException) { discoveryFailed = true; }
            catch (UnauthorizedAccessException) { discoveryFailed = true; }
            catch (System.Security.SecurityException) { discoveryFailed = true; }
            finally { refreshing = false; }
            if (session == null)
            {
                connect.Enabled = ports.SelectedPort != null;
                if (status.ForeColor != Ui.Red || ports.SelectedPort == null)
                    ShowIdleStatus();
            }
        }

        private void ShowIdleStatus()
        {
            detail.Text = settings.Summary;
            if (discoveryFailed)
                SetStatus("无法读取 COM 端口列表", Ui.Red);
            else if (ports.PortCount == 0)
                SetStatus("未检测到 COM 端口。插入串口设备后将自动刷新。", Ui.Muted);
            else
                SetStatus("已检测到 " + ports.PortCount + " 个 COM 端口", Ui.Muted);
        }

        private void SetStatus(string message, Color color)
        {
            status.Text = message;
            status.ForeColor = color;
            hints.SetToolTip(status, message);
        }

        private void ToggleConnection()
        {
            if (session != null)
            {
                Disconnect();
                return;
            }
            var port = ports.SelectedPort;
            if (port == null)
                return;
            int rate;
            if (!Int32.TryParse(baud.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out rate) || rate < 1 || rate > 4000000)
            {
                SetStatus("请输入 1–4000000 范围内的波特率。", Ui.Red);
                baud.SelectAll();
                return;
            }

            settings.Baud = rate;
            activePort = preferredPort = port.Name;
            announced = stopping = false;
            ports.Enabled = baud.Enabled = settingsButton.Enabled = false;
            SetConnectLabel("取消连接");
            connect.IconGlyph = Glyph.Disconnect;
            SetStatus("正在打开 " + activePort + "…", Ui.Muted);
            session = new SerialSession(activePort, settings);
            session.Start();
            tick.Start();
        }

        private void Disconnect()
        {
            if (stopping)
                return;
            stopping = true;
            session.Stop();
            connect.Enabled = false;
            SetConnectLabel("断开中");
            backspace.Enabled = false;
            terminal.SetConnection(false, settings.NewLine, false);
            SetStatus("正在关闭 " + activePort + "…", Ui.Muted);
        }

        private void PollSession()
        {
            if (session == null)
                return;
            bool finished = session.Finished;
            backspace.Enabled = session.Open && !stopping && !finished;
            bool overflow, remaining;
            SerialError errors;
            int badBytes;
            string data = session.TakeReceived(out overflow, out errors, out remaining, out badBytes);
            if (!announced && !stopping && (session.Open || data.Length > 0))
            {
                announced = true;
                everConnected = true;
                if (keepOutputOnConnect) terminal.PrepareReconnect();
                else terminal.Reset();
                keepOutputOnConnect = false;
                terminal.SetConnection(true, settings.NewLine, settings.EnableIme);
                terminal.Focus();
                SetConnectLabel("断开");
                sessionLabel.Text = activePort + "  /  " + settings.Baud;
                SetStatus("●  " + activePort + " 已连接", Ui.Green);
                settings.Save(activePort);
                if (Connected != null) Connected();
            }
            if (data.Length > 0)
                terminal.Feed(data);
            if (overflow)
                SetStatus("终端接收积压，部分输出已跳过。", Ui.Red);
            else if ((errors & (SerialError.Frame | SerialError.RXParity)) != 0)
                SetStatus(activePort + " 收到帧错误或校验错误，请核对波特率、串口参数和接线。", Ui.Red);
            else if ((errors & (SerialError.Overrun | SerialError.RXOver)) != 0)
                SetStatus(activePort + " 驱动接收缓冲区溢出，部分字节可能已丢失。", Ui.Red);
            else if ((errors & SerialError.TXFull) != 0)
                SetStatus(activePort + " 驱动发送缓冲区已满，请核对流控设置。", Ui.Red);
            else if (badBytes > 0)
                SetStatus(activePort + " 收到 " + badBytes + " 个无法按 " + settings.EncodingName +
                    " 解码的字节，请核对设备编码和串口参数。", Ui.Red);
            if (!finished || remaining)
                return;

            string error = session.Error;
            string previous = activePort;
            terminal.SetConnection(false, settings.NewLine, false);
            tick.Stop();
            session = null;
            activePort = null;
            ports.Enabled = baud.Enabled = settingsButton.Enabled = true;
            SetConnectLabel("连接");
            connect.IconGlyph = Glyph.Connect;
            sessionLabel.Text = announced ? previous + "  /  " + settings.Baud : "串口终端";
            RefreshPorts();
            if (!stopping && !String.IsNullOrEmpty(error))
                SetStatus(previous + "  " + error.Replace('\n', ' '), Ui.Red);
            else
                SetStatus(previous + " 已断开", Ui.Muted);
            keepOutputOnConnect = false;
            if (reconnectPending)
            {
                reconnectPending = false;
                StartReconnect();
            }
        }

        private void Send(string input, bool echo)
        {
            if (session == null || stopping)
                return;
            bool sent;
            try { sent = session.Send(input); }
            catch (System.Text.EncoderFallbackException)
            {
                SetStatus("ASCII 模式只发送英文、数字和控制键，请切换输入法或调整串口字符编码。", Ui.Red);
                return;
            }
            if (!sent)
            {
                SetStatus("无法发送。请检查连接状态，或将长文本分段粘贴。", Ui.Red);
                return;
            }
            if (echo && !input.StartsWith("\x1b", StringComparison.Ordinal))
            {
                string display = input.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
                terminal.Feed(display == "\x7f" ? "\b \b" : display);
            }
        }

        private void Configure()
        {
            using (var dialog = new SettingsWindow(settings))
            {
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    settings = dialog.Settings;
                    ShowIdleStatus();
                }
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Enter) && connect.Enabled)
            {
                ToggleConnection();
                return true;
            }
            if (keyData == Keys.Enter && connect.Focused && connect.Enabled)
            {
                ToggleConnection();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (session != null) session.Stop();
                monitor.Changed -= RefreshPorts;
                tick.Dispose();
                hints.Dispose();
            }
            base.Dispose(disposing);
        }

    }
}

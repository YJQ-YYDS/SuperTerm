using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class RemoteDesktopControl : AxHost
    {
        private const string ClassId = "A0C63C30-F08D-4AB4-907C-34905D770C7D";
        private static readonly Guid EventInterface = new Guid("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6");
        [ComImport, Guid("302D8188-0052-4807-806A-362B628F9AC5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ExtendedSettings
        {
            void Put([MarshalAs(UnmanagedType.BStr)] string name, [In, MarshalAs(UnmanagedType.Struct)] ref object value);
        }

        private readonly Dictionary<int, Delegate> handlers = new Dictionary<int, Delegate>();
        private object client;
        private bool explicitZoom;

        public event Action LoggedIn;
        public event Action<int> Disconnected;
        public event Action<int> FatalError;
        public event Action<uint, int> NetworkChanged;
        public event Action<int, int> DesktopSizeChanged;

        public RemoteDesktopControl() : base(ClassId)
        {
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            AccessibleName = "远程桌面";
        }

        protected override void CreateSink()
        {
            client = GetOcx();
            try
            {
                Listen(3, new Action(() => { if (LoggedIn != null) LoggedIn(); }));
                Listen(4, new Action<int>(reason => { if (Disconnected != null) Disconnected(reason); }));
                Listen(10, new Action<int>(reason => { if (FatalError != null) FatalError(reason); }));
                Listen(12, new Action<int, int>((width, height) =>
                {
                    if (DesktopSizeChanged != null) DesktopSizeChanged(width, height);
                }));
                Listen(32, new Action<uint, int, int>((quality, bandwidth, rtt) =>
                {
                    if (NetworkChanged != null) NetworkChanged(quality, rtt);
                }));
            }
            catch
            {
                DetachSink();
                throw;
            }
        }

        private void Listen(int member, Delegate callback)
        {
            ComEventsHelper.Combine(client, EventInterface, member, callback);
            handlers.Add(member, callback);
        }

        protected override void DetachSink()
        {
            if (client == null) return;
            foreach (var handler in handlers)
            {
                try { ComEventsHelper.Remove(client, EventInterface, handler.Key, handler.Value); }
                catch (COMException) { }
                catch (InvalidComObjectException) { }
            }
            handlers.Clear();
            client = null;
        }

        public void Connect(SessionProfile profile, string password, Size desktop, RemoteDesktopQuality preference)
        {
            dynamic rdp = GetOcx();
            rdp.Server = profile.Host;
            rdp.UserName = profile.User;
            rdp.DesktopWidth = desktop.Width;
            rdp.DesktopHeight = desktop.Height;
            rdp.ColorDepth = 32;
            dynamic settings = rdp.AdvancedSettings8;
            settings.RDPPort = profile.Port;
            settings.SmartSizing = true;
            SetExtendedProperty(rdp, "EnableZoom", true);
            settings.BandwidthDetection = true;
            if (preference == RemoteDesktopQuality.Smooth)
            {
                settings.NetworkConnectionType = 2U;
                settings.PerformanceFlags = 7;
            }
            else if (preference == RemoteDesktopQuality.Detailed)
            {
                settings.NetworkConnectionType = 6U;
                settings.PerformanceFlags = 0x80;
            }
            settings.RedirectClipboard = true;
            settings.EnableCredSspSupport = true;
            // Request Windows certificate verification before handing the server any credentials.
            settings.AuthenticationLevel = 2U;
            rdp.SecuredSettings2.KeyboardHookMode = 1;
            if (!String.IsNullOrEmpty(password)) settings.ClearTextPassword = password;
            rdp.Connect();
        }

        public bool RequestDesktopSize(Size size, float dpiX, float dpiY)
        {
            try
            {
                dynamic rdp = GetOcx();
                uint widthMm = (uint)Math.Max(10, Math.Round(size.Width * 25.4 / Math.Max(96, dpiX)));
                uint heightMm = (uint)Math.Max(10, Math.Round(size.Height * 25.4 / Math.Max(96, dpiY)));
                rdp.UpdateSessionDisplaySettings((uint)size.Width, (uint)size.Height, widthMm, heightMm, 0U, 100U, 100U);
                return true;
            }
            catch (COMException) { return false; }
            catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return false; }
        }

        public bool ApplyZoom(int percent)
        {
            dynamic rdp = GetOcx();
            dynamic settings = rdp.AdvancedSettings8;
            if (explicitZoom) return SetExtendedProperty(rdp, "ZoomLevel", (uint)percent);
            try
            {
                settings.SmartSizing = false;
                explicitZoom = SetExtendedProperty(rdp, "ZoomLevel", (uint)percent);
                if (!explicitZoom) settings.SmartSizing = true;
            }
            catch (COMException) { }
            catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
            return explicitZoom;
        }

        private static bool SetExtendedProperty(object rdp, string name, object value)
        {
            try
            {
                ((ExtendedSettings)rdp).Put(name, ref value);
                return true;
            }
            catch (COMException) { }
            catch (InvalidCastException) { }
            return false;
        }

        public string DescribeDisconnect(int reason)
        {
            try
            {
                dynamic rdp = GetOcx();
                string description = rdp.GetErrorDescription((uint)reason, (uint)rdp.ExtendedDisconnectReason);
                if (!String.IsNullOrWhiteSpace(description)) return description;
            }
            catch (COMException) { }
            catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
            return "远程桌面已断开（代码 " + reason + "）";
        }
    }

    internal sealed class RemoteDesktopWindow : ThemeWindow
    {
        private readonly SessionProfile profile;
        private readonly Action loggedIn;
        private readonly Panel surface = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.Black };
        private readonly Label status = Ui.Label("准备连接…", Ui.Muted);
        private readonly ThemeButton info = Ui.Button("", ButtonKind.Quiet, Glyph.Info);
        private readonly ToolTip infoTip = new ToolTip();
        private readonly Label displaySummary = Ui.Label("", Ui.Muted);
        private readonly Panel stateDot = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        private readonly ThemeButton toggle = Ui.Button("连接", ButtonKind.Secondary, Glyph.Connect);
        private readonly Timer probeTimer = new Timer { Interval = 2500 };
        private readonly Timer resizeTimer = new Timer { Interval = 320 };
        private readonly Timer networkResizeTimer = new Timer { Interval = 4000 };
        private readonly Timer displayAckTimer = new Timer { Interval = 3500 };
        private readonly RemoteDesktopDisplayOptions display = new RemoteDesktopDisplayOptions();
        private RemoteDesktopQuality activeQuality;
        private Size remoteSize, requestedSize;
        private bool displayRequestSent;
        private bool zoomRequestRejected;
        private int? appliedZoom;
        private int networkTier, pendingTier;
        private readonly Queue<PingReply> probes = new Queue<PingReply>();
        private RemoteDesktopConnectionOverlay details;
        private RemoteDesktopControl desktop;
        private bool connected, showDetails, probeRunning;
        private int rdpLatency = -1;
        private uint? quality;

        public RemoteDesktopWindow(SessionProfile profile, Action loggedIn) : base(true)
        {
            this.profile = profile.Copy();
            this.loggedIn = loggedIn;
            Text = profile.Name + " · SuperTerm 远程桌面";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(1024, 720);
            MinimumSize = new Size(600, 405);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(Caption(Text, false, null, Glyph.Desktop), 0, 0);
            var toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Margin = Padding.Empty,
                BackColor = Ui.Panel, Padding = new Padding(10, 5, 10, 5) };
            toolbar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 20));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 40));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 106));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
            status.Dock = DockStyle.Fill;
            status.AutoSize = false;
            status.AutoEllipsis = true;
            status.TextAlign = ContentAlignment.MiddleLeft;
            stateDot.Paint += delegate(object sender, PaintEventArgs e)
            {
                int size = Math.Max(6, stateDot.Width / 3);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                Color color = connected ? Ui.Green : desktop != null ? Ui.Accent : status.ForeColor;
                using (var brush = new SolidBrush(color))
                    e.Graphics.FillEllipse(brush, (stateDot.Width - size) / 2, (stateDot.Height - size) / 2, size, size);
            };
            info.AccessibleName = "连接信息";
            info.Enabled = false;
            infoTip.SetToolTip(info, "连接信息");
            var displayButton = Ui.Button("显示设置", ButtonKind.Secondary, Glyph.Settings);
            info.Dock = toggle.Dock = displayButton.Dock = DockStyle.Fill;
            displayButton.Click += delegate { ConfigureDisplay(); };
            info.Click += delegate
            {
                if (!connected) return;
                SetDetailsVisible(!showDetails);
                desktop.Focus();
            };
            toggle.Click += delegate
            {
                if (desktop == null) Connect();
                else if (profile.KeepRdpWindowOpenOnDisconnect) EndConnection("已断开");
                else Close();
            };
            toolbar.Controls.Add(stateDot, 0, 0);
            toolbar.Controls.Add(status, 1, 0);
            toolbar.Controls.Add(info, 2, 0);
            toolbar.Controls.Add(displayButton, 3, 0);
            toolbar.Controls.Add(toggle, 4, 0);
            layout.Controls.Add(toolbar, 0, 1);
            var desktopArea = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            var grip = CreateResizeGrip();
            grip.Dock = DockStyle.Right;
            grip.BackColor = Ui.Panel;
            var gripRow = new Panel { Dock = DockStyle.Bottom, Height = 25, BackColor = Ui.Panel };
            displaySummary.Dock = DockStyle.Fill;
            displaySummary.AutoSize = false;
            displaySummary.AutoEllipsis = true;
            displaySummary.Padding = new Padding(13, 0, 6, 0);
            displaySummary.TextAlign = ContentAlignment.MiddleLeft;
            gripRow.Controls.Add(displaySummary);
            gripRow.Controls.Add(grip);
            desktopArea.Controls.Add(surface);
            desktopArea.Controls.Add(gripRow);
            layout.Controls.Add(desktopArea, 0, 2);
            Controls.Add(layout);
            surface.SizeChanged += delegate { ScheduleDisplayUpdate(); SyncConnectionOverlay(); };
            LocationChanged += delegate { SyncConnectionOverlay(); };
            Resize += delegate { SyncConnectionOverlay(); };
            VisibleChanged += delegate { SyncConnectionOverlay(); };
            resizeTimer.Tick += delegate { resizeTimer.Stop(); UpdateDisplay(); };
            networkResizeTimer.Tick += delegate
            {
                networkResizeTimer.Stop();
                if (!connected || activeQuality != RemoteDesktopQuality.Automatic) return;
                networkTier = pendingTier;
                ScheduleDisplayUpdate();
            };
            displayAckTimer.Tick += delegate
            {
                displayAckTimer.Stop();
                if (remoteSize != requestedSize)
                {
                    displayRequestSent = false;
                    UpdateDiagnostics();
                }
            };
            probeTimer.Tick += async delegate { await Probe(); };
            Shown += delegate { Connect(); };
        }

        private void Connect()
        {
            var control = new RemoteDesktopControl();
            desktop = control;
            activeQuality = display.Quality;
            status.Text = "正在连接 " + MainWindow.SshEndpoint(profile) + "…";
            status.ForeColor = Ui.Accent;
            stateDot.Invalidate();
            toggle.Text = "断开";
            toggle.IconGlyph = Glyph.Disconnect;
            control.LoggedIn += () => Post(control, delegate
            {
                if (connected) return;
                connected = true;
                info.Enabled = true;
                status.Text = "已连接  ·  " + MainWindow.SshEndpoint(profile);
                status.ForeColor = Ui.Ink;
                stateDot.Invalidate();
                control.Focus();
                ScheduleDisplayUpdate();
                UpdateDiagnostics();
                if (loggedIn != null) loggedIn();
            });
            control.Disconnected += code => Post(control, () => EndConnection(control.DescribeDisconnect(code)));
            control.FatalError += code => Post(control, () => EndConnection(control.DescribeDisconnect(code), true));
            control.NetworkChanged += (level, rtt) => Post(control, delegate
            {
                quality = level;
                rdpLatency = rtt;
                if (activeQuality == RemoteDesktopQuality.Automatic && level >= 1 && level <= 4)
                {
                    int tier = level <= 2 ? 1 : 0;
                    if (tier != pendingTier)
                    {
                        pendingTier = tier;
                        networkResizeTimer.Stop();
                        if (pendingTier != networkTier) networkResizeTimer.Start();
                    }
                }
                UpdateDiagnostics();
            });
            control.DesktopSizeChanged += (width, height) => Post(control, delegate
            {
                if (width < 1 || height < 1) return;
                remoteSize = new Size(width, height);
                if (remoteSize == requestedSize) displayAckTimer.Stop();
                ApplyLocalZoom();
                UpdateDiagnostics();
            });
            try
            {
                ((System.ComponentModel.ISupportInitialize)control).BeginInit();
                surface.Controls.Add(control);
                ((System.ComponentModel.ISupportInitialize)control).EndInit();
                requestedSize = display.DesktopSize(surface.ClientSize, false);
                remoteSize = requestedSize;
                displayRequestSent = true;
                control.Connect(profile, profile.LoadPassword(), requestedSize, activeQuality);
            }
            catch (Exception error)
            {
                EndConnection("无法开启 SuperTerm 远程桌面 · " + error.Message, true);
            }
            UpdateDiagnostics();
        }

        private void Post(RemoteDesktopControl control, Action action)
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            BeginInvoke(new Action(() => { if (desktop == control && !IsDisposed && !Disposing) action(); }));
        }

        private void EndConnection(string message, bool error = false)
        {
            var control = desktop;
            desktop = null;
            connected = false;
            info.Enabled = false;
            SetDetailsVisible(false);
            resizeTimer.Stop();
            networkResizeTimer.Stop();
            displayAckTimer.Stop();
            remoteSize = requestedSize = Size.Empty;
            appliedZoom = null;
            displayRequestSent = false;
            zoomRequestRejected = false;
            networkTier = pendingTier = 0;
            probes.Clear();
            quality = null;
            rdpLatency = -1;
            if (control != null)
            {
                surface.Controls.Remove(control);
                control.Dispose();
            }
            status.Text = message;
            status.ForeColor = error ? Ui.Red : Ui.Muted;
            stateDot.Invalidate();
            toggle.Text = "连接";
            toggle.IconGlyph = Glyph.Connect;
            UpdateDiagnostics();
        }

        private RemoteDesktopDisplayDialog displayDialog;

        private void ConfigureDisplay()
        {
            if (displayDialog != null) { displayDialog.Activate(); return; }
            var dialog = new RemoteDesktopDisplayDialog(display);
            displayDialog = dialog;
            dialog.FormClosed += delegate { displayDialog = null; };
            dialog.ShowNonModal(this, delegate
            {
                if (IsDisposed || Disposing) return;
                display.Resolution = dialog.Resolution;
                display.Zoom = dialog.Zoom;
                display.Quality = dialog.Quality;
                if (dialog.Maximize) WindowState = FormWindowState.Maximized;
                else if (!dialog.WindowSize.IsEmpty)
                {
                    WindowState = FormWindowState.Normal;
                    var workArea = Screen.FromControl(this).WorkingArea;
                    Size = new Size(Math.Min(dialog.WindowSize.Width, workArea.Width),
                        Math.Min(dialog.WindowSize.Height, workArea.Height));
                    Location = new Point(Math.Max(workArea.Left, Math.Min(Left, workArea.Right - Width)),
                        Math.Max(workArea.Top, Math.Min(Top, workArea.Bottom - Height)));
                }
                ScheduleDisplayUpdate();
                UpdateDiagnostics();
            });
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            var workArea = Screen.FromControl(Owner ?? this).WorkingArea;
            if (Width > workArea.Width || Height > workArea.Height)
                Size = new Size(Math.Min(Width, workArea.Width), Math.Min(Height, workArea.Height));
        }

        private void ScheduleDisplayUpdate()
        {
            if (!connected || WindowState == FormWindowState.Minimized) return;
            resizeTimer.Stop();
            resizeTimer.Start();
        }

        private void UpdateDisplay()
        {
            if (desktop == null || !connected || WindowState == FormWindowState.Minimized) return;
            var size = display.DesktopSize(surface.ClientSize, networkTier == 1);
            if (size != requestedSize)
            {
                using (var graphics = surface.CreateGraphics())
                    displayRequestSent = desktop.RequestDesktopSize(size, graphics.DpiX, graphics.DpiY);
                requestedSize = size;
                displayAckTimer.Stop();
                if (displayRequestSent && remoteSize != requestedSize) displayAckTimer.Start();
            }
            ApplyLocalZoom();
            UpdateDiagnostics();
        }

        private void ApplyLocalZoom()
        {
            if (desktop == null || !connected || remoteSize.IsEmpty) return;
            int zoom = display.Zoom == 0 ? RemoteDesktopDisplayOptions.FitZoom(surface.ClientSize, remoteSize) : display.Zoom;
            zoomRequestRejected = appliedZoom != zoom && !desktop.ApplyZoom(zoom);
            if (!zoomRequestRejected) appliedZoom = zoom;
        }

        private void SetDetailsVisible(bool visible)
        {
            showDetails = visible;
            info.Active = visible;
            if (visible)
            {
                if (details == null) details = new RemoteDesktopConnectionOverlay();
                UpdateDiagnostics();
            }
            else SyncConnectionOverlay();
        }

        private void SyncConnectionOverlay()
        {
            if (details == null || details.IsDisposed) return;
            if (!showDetails || !Visible || WindowState == FormWindowState.Minimized)
            {
                if (details.Visible) details.Hide();
                probeTimer.Stop();
                return;
            }
            if (!details.PlaceWithin(surface.RectangleToScreen(surface.ClientRectangle), DeviceDpi))
            {
                if (details.Visible) details.Hide();
                probeTimer.Stop();
                return;
            }
            if (!details.Visible) details.Show(this);
            probeTimer.Start();
        }

        private async Task Probe()
        {
            if (probeRunning || !connected || !showDetails || !details.Visible) return;
            var target = desktop;
            probeRunning = true;
            PingReply reply = null;
            try
            {
                using (var ping = new Ping()) reply = await ping.SendPingAsync(profile.Host, 1200);
            }
            catch (Exception error)
            {
                if (!(error is PingException || error is System.Net.Sockets.SocketException ||
                    error is InvalidOperationException || error is ArgumentException)) throw;
            }
            finally { probeRunning = false; }
            if (IsDisposed || desktop != target || !connected || !showDetails) return;
            if (probes.Count == 20) probes.Dequeue();
            probes.Enqueue(reply);
            UpdateDiagnostics();
        }

        private void UpdateDiagnostics()
        {
            string resolution = remoteSize.IsEmpty ? "等待远程桌面" : remoteSize.Width + " × " + remoteSize.Height;
            string scale = appliedZoom.HasValue ? appliedZoom.Value + "%" : "等比适应";
            displaySummary.Text = resolution + "    " + scale + "    " +
                (activeQuality == RemoteDesktopQuality.Smooth ? "流畅优先" :
                    activeQuality == RemoteDesktopQuality.Detailed ? "画质优先" : "网络自适应");
            if (!showDetails) return;
            string rdp = rdpLatency < 0 ? "等待 RDP 连接报告" :
                rdpLatency + " ms  ·  质量等级 " + quality;
            var replies = probes.Where(reply => reply != null && reply.Status == IPStatus.Success).ToArray();
            string ping = probes.Count == 0 ? "等待采样" : replies.Length == 0 ? "暂无应答，无法判断链路丢包" :
                String.Format("平均 {0:F0} ms  ·  丢包 {1:P0}  ·  {2}/{3} 响应",
                    replies.Average(reply => (double)reply.RoundtripTime), (probes.Count - replies.Length) / (double)probes.Count,
                    replies.Length, probes.Count);
            string displaySize = remoteSize.IsEmpty ? "等待连接" : remoteSize.Width + " × " + remoteSize.Height;
            string displayState = !connected || remoteSize == requestedSize ? "" :
                (displayRequestSent ? " · 已请求 " + requestedSize.Width + " × " + requestedSize.Height : " · 当前会话使用本地缩放");
            string zoom = appliedZoom.HasValue ? " · " + appliedZoom.Value + "%" : "";
            if (zoomRequestRejected && display.Zoom != 0) zoom += " · 固定比例未应用";
            string qualityState = connected && activeQuality != display.Quality ? " · 画质设置将在重连后生效" : "";
            details.Message = MainWindow.SshEndpoint(profile) + "\r\nRDP 往返延迟  " + rdp +
                "\r\nICMP 探测  " + ping + "\r\n显示  " + displaySize + zoom + displayState + qualityState +
                "\r\n剪贴板受远程策略控制。\r\nCtrl+C / Ctrl+V   ·   Ctrl+Alt+End";
            SyncConnectionOverlay();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                EndConnection("");
                if (details != null) details.Dispose();
                infoTip.Dispose();
                probeTimer.Dispose();
                resizeTimer.Dispose();
                networkResizeTimer.Dispose();
                displayAckTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class RemoteDesktopConnectionOverlay : Form
    {
        private readonly Label content = Ui.Label("", Color.White);

        public string Message { get { return content.Text; } set { content.Text = value; } }

        public RemoteDesktopConnectionOverlay()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(13, 29, 48);
            Opacity = 0.86;
            Font = Ui.Font;
            content.AutoSize = false;
            content.AutoEllipsis = true;
            content.Dock = DockStyle.Fill;
            content.TextAlign = ContentAlignment.TopLeft;
            content.AccessibleName = "远程桌面连接信息";
            Controls.Add(content);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                // With window opacity enabled, WS_EX_TRANSPARENT routes mouse input to the desktop beneath.
                const int transparent = 0x20, toolWindow = 0x80, noActivate = 0x08000000;
                parameters.ExStyle |= transparent | toolWindow | noActivate;
                return parameters;
            }
        }

        public bool PlaceWithin(Rectangle viewport, int dpi)
        {
            int inset = 12 * dpi / 96;
            int width = Math.Min(350 * dpi / 96, viewport.Width - 2 * inset);
            int maxHeight = viewport.Height - 2 * inset;
            if (width < 2 * inset + 1 || maxHeight < 2 * inset + 1) return false;
            if (Padding.Left != inset) Padding = new Padding(inset);
            int height = Math.Min(maxHeight, content.GetPreferredSize(new Size(width - 2 * inset, 0)).Height + 2 * inset);
            Bounds = new Rectangle(viewport.Right - inset - width, viewport.Top + inset, width, height);
            return true;
        }
    }
}

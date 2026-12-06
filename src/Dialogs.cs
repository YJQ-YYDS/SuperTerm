using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows.Forms;
using CancellationTokenSource = System.Threading.CancellationTokenSource;

namespace SuperTerm
{
    internal sealed class ProfileDialog : ThemeWindow
    {
        public SessionProfile Profile { get; private set; }

        private readonly PortMonitor monitor = PortMonitor.Shared;
        private readonly Action refreshPorts;

        public ProfileDialog(SessionProfile original) : this(original, null) { }

        public ProfileDialog(SessionProfile original, Func<string, bool> availablePort) : this(original, availablePort, null) { }

        public ProfileDialog(SessionProfile original, Func<string, bool> availablePort, string title)
            : this(original, availablePort, title, false) { }

        public ProfileDialog(SessionProfile original, Func<string, bool> availablePort, string title, bool readOnly) : base(false)
        {
            bool duplicateSerial = availablePort != null;
            Profile = original.Copy();
            Text = title ?? (duplicateSerial ? "复制 Console 会话" : "会话设置");
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(505, 535);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 15, Padding = new Padding(15, 0, 15, 12) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 125));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            const int fieldHeight = 45;
            for (int row = 1; row <= 10; row++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, row == 2 ? fieldHeight + 6 : fieldHeight));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            var caption = Caption(Text, false);
            layout.Controls.Add(caption, 0, 0);
            layout.SetColumnSpan(caption, 2);

            var name = Box(Profile.Name, "会话名称");
            var protocol = Ui.Choice("SSH", "Serial", "Telnet", "SFTP", "FTP", "SCP", "RDP");
            protocol.SelectedIndex = Profile.IsSerial ? 1 : Profile.Protocol == NetworkProtocol.Ssh ? 0 : (int)Profile.Protocol + 1;
            protocol.Enabled = !duplicateSerial;
            var com = new PortField();
            string preferredCom = Profile.ComPort;
            string savedCom = original.IsSerial && !duplicateSerial ? original.ComPort : null;
            var baud = new BaudField { Value = Profile.Serial.Baud.ToString(CultureInfo.InvariantCulture) };
            refreshPorts = delegate
            {
                PortItem[] available = monitor.Ports;
                if (availablePort != null)
                    available = available.Where(item => availablePort(item.Name)).ToArray();
                com.SetPorts(available, preferredCom, !duplicateSerial);
            };
            com.Opening += delegate { refreshPorts(); };
            com.SelectionCommitted += delegate { preferredCom = com.SelectedPort.Name; };
            monitor.Changed += refreshPorts;
            refreshPorts();
            var more = Ui.Button("串口参数…", ButtonKind.Secondary);
            more.Size = new Size(125, 31);
            more.Click += delegate
            {
                using (var settings = new SettingsWindow(Profile.Serial, readOnly))
                    if (settings.ShowDialog(this) == DialogResult.OK)
                        Profile.Serial = settings.Settings;
            };
            var host = Box(Profile.Host, "主机");
            var port = Box(Profile.Port.ToString(CultureInfo.InvariantCulture), "端口");
            var user = Box(Profile.User, "用户名");
            var telnetEncoding = Ui.Choice("UTF-8", "GB18030");
            telnetEncoding.AccessibleName = "Telnet 编码";
            telnetEncoding.SelectedIndex = Profile.TelnetEncodingName == "GB18030" ? 1 : 0;
            int previousPort = SessionProfile.DefaultPort(Profile.Protocol);
            Func<NetworkProtocol> selectedProtocol = () => protocol.SelectedIndex < 2 ? NetworkProtocol.Ssh :
                (NetworkProtocol)(protocol.SelectedIndex - 1);
            var rdpClient = Ui.Choice("Windows 远程桌面", "SuperTerm 远程桌面");
            rdpClient.SelectedIndex = (int)(!Profile.IsSerial && Profile.Protocol == NetworkProtocol.Rdp
                ? Profile.RdpClient : RdpClientMode.SuperTerm);
            rdpClient.AccessibleName = "RDP 连接窗口";
            var closeRdpWindow = new ThemeCheck { Text = "断开并关闭窗口", Checked = !Profile.KeepRdpWindowOpenOnDisconnect,
                Height = 30, Anchor = AnchorStyles.Left | AnchorStyles.Right };
            Action updateRdpDisconnect = () => closeRdpWindow.Enabled = !readOnly && rdpClient.SelectedIndex == (int)RdpClientMode.SuperTerm;
            rdpClient.SelectedIndexChanged += delegate { updateRdpDisconnect(); };
            updateRdpDisconnect();
            var auth = Ui.Choice("密码", "私钥", SshAuthenticationDiscovery.Interactive);
            auth.SelectedIndex = Profile.KeyboardInteractive ? 2 : String.IsNullOrEmpty(Profile.KeyPath) ? 0 : 1;
            var keyRow = new PrivateKeyPicker(Profile.KeyPath);
            var keyMode = Ui.Choice("有私钥口令", "无私钥口令");
            keyMode.AccessibleName = "私钥口令设置";
            keyMode.SelectedIndex = Profile.KeyWithoutPassphrase ? 1 : 0;
            var keySecret = new TextBox { Text = readOnly ? (Profile.ProtectedKeyPassphrase == null ? "未保存" : "已保存") :
                Profile.LoadKeyPassphrase(), MaxLength = 1024, UseSystemPasswordChar = !readOnly, ReadOnly = readOnly,
                AccessibleName = "私钥口令（可留空）" };
            var password = new TextBox { Text = readOnly ? (Profile.ProtectedPassword == null ? "未保存" : "已保存") :
                Profile.LoadPassword(), MaxLength = 1024, UseSystemPasswordChar = !readOnly, ReadOnly = readOnly,
                AccessibleName = "密码（可留空）" };
            var keySecretField = new DialogField(keySecret) { Dock = DockStyle.Fill };
            var passwordField = new DialogField(password) { Dock = DockStyle.Fill };
            var secretRow = new Panel { Height = 34, Margin = new Padding(3, 2, 3, 2) };
            secretRow.Controls.AddRange(new Control[] { keySecretField, passwordField });
            keyRow.KeyChanged += delegate { keySecret.Clear(); keyMode.SelectedIndex = 0; };
            SettingsWindow.AddRow(layout, 1, "会话名称", new DialogField(name));
            SettingsWindow.AddRow(layout, 2, "协议", protocol);

            var skipHostKey = new ThemeCheck { Text = "跳过主机指纹确认", Checked = Profile.SkipHostKeyPrompt, Height = 30,
                AccessibleDescription = "自动接受此会话连接时收到的服务器主机指纹" };
            var mfaEnabled = new ThemeCheck { Text = "是否有 MFA 交互认证", Checked = Profile.MfaAccountId != Guid.Empty, Height = 30,
                AccessibleDescription = "使用所选 MFA 账号自动填写动态验证码。首次连接时确认服务器指纹。" };
            var mfaAccounts = Ui.Choice();
            mfaAccounts.MaxDropDownItems = 8;
            mfaAccounts.Margin = protocol.Margin;
            SettingsWindow.AddRow(layout, 11, "MFA", mfaEnabled);
            SettingsWindow.AddRow(layout, 12, "MFA 账号", mfaAccounts);
            var mfaLabel = layout.GetControlFromPosition(0, 11);
            var mfaAccountLabel = layout.GetControlFromPosition(0, 12);
            Action loadMfaAccounts = delegate
            {
                var selectedChoice = mfaAccounts.SelectedItem as MfaChoice;
                Guid selected = selectedChoice == null ? original.MfaAccountId : selectedChoice.Id;
                mfaAccounts.Items.Clear();
                try
                {
                    var accounts = new MfaStore(ProfileStore.DataDirectory).Load();
                    try
                    {
                        foreach (var account in accounts)
                            mfaAccounts.Items.Add(new MfaChoice(account.Id, String.IsNullOrWhiteSpace(account.Issuer)
                                ? account.Name : account.Name + " · " + account.Issuer, true));
                    }
                    finally { MfaStore.Clear(accounts); }
                    mfaAccounts.Items.Insert(0, new MfaChoice(Guid.Empty,
                        mfaAccounts.Items.Count == 0 ? "请先添加 MFA 账号" : "请选择 MFA 账号", false));
                }
                catch (Exception failure)
                {
                    if (!MfaStore.IsReadError(failure)) throw;
                    mfaAccounts.Items.Add(new MfaChoice(Guid.Empty, "无法读取本机 MFA 账号", false));
                }
                var choice = mfaAccounts.Items.Cast<MfaChoice>().FirstOrDefault(item => item.Id == selected);
                if (choice == null && selected != Guid.Empty)
                {
                    choice = new MfaChoice(selected, "原账号不可用，请重新选择", false);
                    mfaAccounts.Items.Insert(1, choice);
                }
                mfaAccounts.SelectedItem = choice ?? mfaAccounts.Items[0];
            };
            if (mfaEnabled.Checked) loadMfaAccounts();
            var anonymousFtp = new ThemeCheck { Text = "匿名登录", Checked = Profile.UsesAnonymousFtp, Height = 30,
                Anchor = AnchorStyles.Left | AnchorStyles.Right };
            var labels = Enumerable.Range(0, 8).Select(index => Ui.Label("", Ui.Muted)).ToArray();
            for (int index = 0; index < labels.Length; index++)
            {
                labels[index].Anchor = AnchorStyles.Left;
                layout.Controls.Add(labels[index], 0, index + 3);
            }
            var sshFields = new Control[] { new DialogField(host), new DialogField(port), new DialogField(user), auth,
                skipHostKey, keyRow, keyMode, secretRow };
            var serialFields = new Control[] { com, baud, more };
            Action<int> sizeForRows = rows =>
            {
                float rowHeight = layout.RowStyles[1].Height;
                float protocolGap = layout.RowStyles[2].Height - rowHeight;
                ClientSize = new Size(ClientSize.Width, (int)Math.Round((145f / fieldHeight + rows) * rowHeight + protocolGap));
            };
            Action<bool, bool, int> showExtraOptions = (ssh, rdp, rows) =>
            {
                bool selectAccount = ssh && mfaEnabled.Checked;
                mfaLabel.Visible = mfaEnabled.Visible = ssh;
                mfaAccountLabel.Visible = mfaAccounts.Visible = selectAccount;
                skipHostKey.Enabled = !readOnly && !selectAccount;
                closeRdpWindow.Visible = rdp;
                layout.RowStyles[11].Height = ssh || rdp ? layout.RowStyles[1].Height : 0;
                layout.RowStyles[12].Height = selectAccount ? layout.RowStyles[1].Height : 0;
                sizeForRows(rows + (ssh || rdp ? 1 : 0) + (selectAccount ? 1 : 0));
            };
            Action showKey = delegate
            {
                bool serial = protocol.SelectedIndex == 1;
                var transport = selectedProtocol();
                bool ftp = transport == NetworkProtocol.Ftp;
                bool telnet = !serial && transport == NetworkProtocol.Telnet;
                bool anonymous = ftp && anonymousFtp.Checked;
                bool rdp = transport == NetworkProtocol.Rdp;
                bool ssh = !serial && transport != NetworkProtocol.Telnet && !ftp && !rdp;
                bool selected = ssh && auth.SelectedIndex == 1;
                bool showPassword = !anonymous && (ftp || rdp || (ssh && !selected));
                sshFields[2].Visible = !serial && !telnet && !anonymous;
                labels[2].Visible = telnet || sshFields[2].Visible;
                telnetEncoding.Visible = telnet;
                sshFields[3].Visible = sshFields[4].Visible = labels[4].Visible = ssh;
                anonymousFtp.Visible = ftp;
                labels[3].Text = rdp ? "连接窗口" : ftp ? "登录方式" : "认证";
                labels[3].Visible = ssh || ftp || rdp;
                keyRow.Visible = keyMode.Visible = labels[5].Visible = labels[6].Visible = selected;
                keySecretField.Visible = selected && keyMode.SelectedIndex == 0;
                passwordField.Visible = showPassword;
                secretRow.Visible = labels[7].Visible = showPassword || (selected && keyMode.SelectedIndex == 0);
                labels[7].Text = showPassword ? password.AccessibleName : keySecret.AccessibleName;
                int visibleRows = telnet ? 5 : ftp || rdp ? 6 :
                    selected ? (keyMode.SelectedIndex == 0 ? 10 : 9) : 7;
                float rowHeight = layout.RowStyles[1].Height;
                for (int row = 3; row <= 10; row++)
                    layout.RowStyles[row].Height = row <= visibleRows && !(anonymous && row == 5) ? rowHeight : 0;
                if (showPassword) layout.RowStyles[10].Height = rowHeight;
                int rows = visibleRows + (showPassword ? 1 : 0) - (anonymous ? 1 : 0);
                showExtraOptions(ssh, rdp, rows);
            };
            Action update = delegate
            {
                foreach (Control control in sshFields) layout.Controls.Remove(control);
                foreach (Control control in serialFields) layout.Controls.Remove(control);
                layout.Controls.Remove(anonymousFtp);
                layout.Controls.Remove(rdpClient);
                layout.Controls.Remove(closeRdpWindow);
                layout.Controls.Remove(telnetEncoding);
                bool serial = protocol.SelectedIndex == 1;
                bool ftp = selectedProtocol() == NetworkProtocol.Ftp;
                bool rdp = selectedProtocol() == NetworkProtocol.Rdp;
                bool telnet = !serial && selectedProtocol() == NetworkProtocol.Telnet;
                string[] titles = serial ? new[] { "COM 端口", "波特率", "高级" } :
                    new[] { "主机", "端口", "用户名", "认证", "主机指纹", "私钥", "口令设置", "私钥口令（可留空）" };
                Control[] fields = serial ? serialFields : sshFields;
                for (int index = 0; index < labels.Length; index++) labels[index].Visible = index < fields.Length;
                for (int index = 0; index < fields.Length; index++)
                {
                    labels[index].Text = telnet && index == 2 ? "编码" : titles[index];
                    Control field = index == 3 && rdp ? rdpClient : index == 3 && ftp ? anonymousFtp : fields[index];
                    field.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                    field.Margin = protocol.Margin;
                    layout.Controls.Add(field, 1, index + 3);
                    if (telnet && index == 2)
                    {
                        telnetEncoding.Anchor = field.Anchor;
                        telnetEncoding.Margin = field.Margin;
                        layout.Controls.Add(telnetEncoding, 1, index + 3);
                    }
                }
                if (serial)
                {
                    anonymousFtp.Visible = false;
                    float rowHeight = layout.RowStyles[1].Height;
                    for (int row = 3; row <= 10; row++) layout.RowStyles[row].Height = row <= 5 ? rowHeight : 0;
                    showExtraOptions(false, false, 5);
                }
                else
                {
                    if (rdp) layout.Controls.Add(closeRdpWindow, 1, 11);
                    showKey();
                }
            };
            protocol.SelectedIndexChanged += delegate
            {
                int next = SessionProfile.DefaultPort(selectedProtocol());
                if (String.IsNullOrWhiteSpace(port.Text) || port.Text == previousPort.ToString(CultureInfo.InvariantCulture))
                    port.Text = next.ToString(CultureInfo.InvariantCulture);
                previousPort = next;
                update();
            };
            auth.SelectedIndexChanged += delegate { if (protocol.SelectedIndex != 1) showKey(); };
            keyMode.SelectedIndexChanged += delegate { if (protocol.SelectedIndex != 1) showKey(); };
            anonymousFtp.CheckedChanged += delegate { if (selectedProtocol() == NetworkProtocol.Ftp) showKey(); };
            mfaEnabled.CheckedChanged += delegate
            {
                if (mfaEnabled.Checked) loadMfaAccounts();
                if (protocol.SelectedIndex != 1) showKey();
            };
            update();
            var error = Ui.Label("", Ui.Red);
            layout.Controls.Add(error, 0, 13);
            layout.SetColumnSpan(error, 2);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var okay = Ui.Button(duplicateSerial ? "连接" : "保存", ButtonKind.Primary);
            var cancel = Ui.Button(readOnly ? "关闭" : "取消", ButtonKind.Secondary);
            okay.Size = cancel.Size = new Size(88, 30);
            cancel.DialogResult = DialogResult.Cancel;
            okay.Click += delegate
            {
                try
                {
                    Profile.Name = name.Text.Trim();
                    Profile.IsSerial = protocol.SelectedIndex == 1;
                    Profile.Protocol = selectedProtocol();
                    Profile.RdpClient = !Profile.IsSerial && Profile.Protocol == NetworkProtocol.Rdp
                        ? (RdpClientMode)rdpClient.SelectedIndex : RdpClientMode.Windows;
                    Profile.KeepRdpWindowOpenOnDisconnect = !Profile.IsSerial && Profile.Protocol == NetworkProtocol.Rdp && !closeRdpWindow.Checked;
                    Profile.TelnetEncodingName = !Profile.IsSerial && Profile.Protocol == NetworkProtocol.Telnet &&
                        telnetEncoding.SelectedIndex == 1 ? "GB18030" : null;
                    Profile.FtpAnonymous = !Profile.IsSerial && Profile.Protocol == NetworkProtocol.Ftp && anonymousFtp.Checked;
                    Profile.SkipHostKeyPrompt = !Profile.IsSerial && Profile.UsesSsh && skipHostKey.Checked;
                    Profile.KeyboardInteractive = !Profile.IsSerial && Profile.UsesSsh && auth.SelectedIndex == 2;
                    Profile.ClearMfaBinding();
                    if (Profile.IsSerial)
                    {
                        Profile.KeyPath = "";
                        Profile.KeyWithoutPassphrase = false;
                        Profile.SaveKeyPassphrase("");
                        Profile.SavePassword("");
                        string chosenCom = com.SelectedPort == null ? null : com.SelectedPort.Name;
                        if (chosenCom == null && !String.IsNullOrEmpty(savedCom) &&
                            String.Equals(preferredCom, savedCom, StringComparison.OrdinalIgnoreCase)) chosenCom = savedCom;
                        if (chosenCom == null || (availablePort != null && !availablePort(chosenCom)))
                            throw new InvalidDataException("请选择当前可用的 COM 端口。");
                        Profile.ComPort = chosenCom;
                        if (!Int32.TryParse(baud.Value, out Profile.Serial.Baud))
                            throw new InvalidDataException("请输入有效的波特率。");
                    }
                    else
                    {
                        Profile.Host = host.Text.Trim().Trim('[', ']');
                        Profile.User = user.Text.Trim();
                        if (!Int32.TryParse(port.Text, out Profile.Port))
                            throw new InvalidDataException("请输入有效的端口。");
                        if (Profile.UsesSsh && mfaEnabled.Checked)
                        {
                            var choice = mfaAccounts.SelectedItem as MfaChoice;
                            bool sameBinding = choice != null && choice.Id != Guid.Empty && choice.Id == original.MfaAccountId &&
                                String.Equals(Profile.Host, original.Host, StringComparison.OrdinalIgnoreCase) &&
                                Profile.Port == original.Port && Profile.User == original.User;
                            if (choice == null || (!choice.Available && !sameBinding))
                                throw new InvalidDataException("请先添加并选择一个 MFA 账号。");
                            Profile.MfaAccountId = choice.Id;
                            if (sameBinding) Profile.MfaHostFingerprint = original.MfaHostFingerprint;
                        }
                        bool usesKey = Profile.UsesSsh && auth.SelectedIndex == 1;
                        Profile.KeyPath = usesKey ? keyRow.Value : "";
                        Profile.KeyWithoutPassphrase = usesKey && keyMode.SelectedIndex == 1;
                        Profile.SaveKeyPassphrase(usesKey && !Profile.KeyWithoutPassphrase ? keySecret.Text : "");
                        Profile.ValidateRdpPassword(password.Text);
                        Profile.SavePassword(Profile.CanSavePassword ? password.Text : "");
                        if (usesKey && Profile.KeyPath.Length == 0)
                            throw new InvalidDataException("请选择私钥文件。");
                    }
                    Profile.Validate();
                    DialogResult = DialogResult.OK;
                }
                catch (InvalidDataException invalid) { error.Text = invalid.Message; }
                catch (CryptographicException) { error.Text = "无法加密会话凭据，请检查 Windows 用户配置。"; }
            };
            actions.Controls.AddRange(new Control[] { okay, cancel });
            if (readOnly)
            {
                foreach (Control field in layout.Controls)
                {
                    if (field == more || field == caption || field is Label) continue;
                    var input = field.Controls.OfType<TextBox>().FirstOrDefault();
                    if (input != null) input.ReadOnly = true;
                    else if (field != secretRow) field.Enabled = false;
                }
                okay.Visible = false;
            }
            layout.Controls.Add(actions, 0, 14);
            layout.SetColumnSpan(actions, 2);
            Controls.Add(layout);
            AcceptButton = readOnly ? cancel : okay;
            CancelButton = cancel;
            if (!readOnly) baud.Submitted += delegate { okay.PerformClick(); };
        }

        private sealed class MfaChoice
        {
            public readonly Guid Id;
            public readonly bool Available;
            private readonly string name;
            public MfaChoice(Guid id, string name, bool available) { Id = id; this.name = name; Available = available; }
            public override string ToString() { return name; }
        }

        private static TextBox Box(string text, string name)
        {
            return new TextBox { Text = text ?? "", AccessibleName = name };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && refreshPorts != null)
                monitor.Changed -= refreshPorts;
            base.Dispose(disposing);
        }
    }

    internal sealed class CredentialDialog : ThemeWindow
    {
        private readonly TextBox secret = new TextBox { UseSystemPasswordChar = true };
        private readonly ThemeCheck remember = new ThemeCheck { Text = "连接成功后保存密码", Height = 29,
            Anchor = AnchorStyles.Left | AnchorStyles.Right };
        public string Secret { get { return secret.Text; } }
        public bool RememberPassword { get { return remember.Checked && Profile.CanSavePassword; } }
        public SessionProfile Profile { get; private set; }

        public CredentialDialog(SessionProfile profile) : this(profile, false) { }

        public CredentialDialog(SessionProfile profile, bool detectSshMethods) : this(profile, detectSshMethods, false) { }

        public CredentialDialog(SessionProfile profile, bool detectSshMethods, bool offerPasswordSave) : base(false)
        {
            Profile = profile.Copy();
            Text = profile.ProtocolName + " 认证";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ClientSize = new Size(594, offerPasswordSave ? 398 : 363);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 9, ColumnCount = 2,
                Padding = new Padding(16, 0, 16, 12) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 45, 30, 44, 46, 54, 45, offerPasswordSave ? 35 : 0, 40, 41 })
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            var caption = Caption(Text, false);
            layout.Controls.Add(caption, 0, 0);
            layout.SetColumnSpan(caption, 2);
            var destination = Ui.Label(profile.Host + "  ·  " + profile.Port, Ui.Muted);
            destination.AutoSize = false;
            destination.Dock = DockStyle.Fill;
            destination.AutoEllipsis = true;
            layout.Controls.Add(destination, 0, 1);
            layout.SetColumnSpan(destination, 2);

            var user = new TextBox { Text = profile.User ?? "", MaxLength = 128, AccessibleName = "用户名" };
            string[] methods = { "密码", "私钥", SshAuthenticationDiscovery.Interactive };
            var method = Ui.Choice(methods);
            method.AccessibleName = "认证方式";
            method.SelectedIndex = profile.KeyboardInteractive ? 2 : String.IsNullOrWhiteSpace(profile.KeyPath) ? 0 : 1;
            Func<bool> usesKey = () => profile.UsesSsh && Equals(method.SelectedItem, "私钥");
            Func<bool> interactive = () => profile.UsesSsh && Equals(method.SelectedItem, SshAuthenticationDiscovery.Interactive);
            bool updatingMethods = false;
            var keyRow = new PrivateKeyPicker(profile.KeyPath, true);
            keyRow.KeyChanged += delegate { secret.Clear(); };
            var keyLabel = Ui.Label("私钥文件", Ui.Muted);
            var secretLabel = Ui.Label("密码", Ui.Muted);
            keyLabel.Anchor = secretLabel.Anchor = AnchorStyles.Left;
            SettingsWindow.AddRow(layout, 2, "用户名", new DialogField(user));
            if (profile.UsesSsh) SettingsWindow.AddRow(layout, 3, "认证方式", method);
            layout.Controls.Add(keyLabel, 0, 4);
            keyRow.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            layout.Controls.Add(keyRow, 1, 4);
            layout.Controls.Add(secretLabel, 0, 5);
            var secretField = new DialogField(secret);
            layout.Controls.Add(secretField, 1, 5);
            layout.Controls.Add(remember, 1, 6);
            remember.AccessibleDescription = "仅在此会话连接成功后，加密保存到当前 Windows 用户的 SuperTerm 设置。";
            var error = Ui.Label("", Ui.Red);
            error.AutoSize = false;
            error.Dock = DockStyle.Fill;
            layout.Controls.Add(error, 0, 7);
            layout.SetColumnSpan(error, 2);
            Action update = delegate
            {
                bool useKey = usesKey();
                keyLabel.Visible = keyRow.Visible = useKey;
                secretLabel.Visible = secretField.Visible = !interactive();
                remember.Visible = offerPasswordSave && !useKey && !interactive();
                secretLabel.Text = useKey ? "口令（可空）" : "密码";
                secret.AccessibleName = secretLabel.Text;
                error.Text = interactive() ? "连接后按服务器提示输入密码或验证码。" : "";
                error.ForeColor = interactive() ? Ui.Muted : Ui.Red;
            };
            method.SelectedIndexChanged += delegate { if (!updatingMethods) { secret.Clear(); update(); } };
            update();

            var commands = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var okay = Ui.Button("连接", ButtonKind.Primary);
            var cancel = Ui.Button("取消", ButtonKind.Secondary);
            okay.Size = cancel.Size = new Size(80, 30);
            okay.Click += delegate
            {
                try
                {
                    Profile.User = user.Text.Trim();
                    if (Profile.User.Length == 0) throw new InvalidDataException("请输入用户名。");
                    if (Profile.User != profile.User) Profile.ClearMfaBinding();
                    Profile.KeyPath = usesKey() ? keyRow.Value : "";
                    Profile.KeyboardInteractive = interactive();
                    Profile.KeyWithoutPassphrase = false;
                    Profile.ProtectedKeyPassphrase = null;
                    Profile.ProtectedPassword = null;
                    if (usesKey() && !PrivateKeyStore.Exists(Profile.KeyPath))
                        throw new InvalidDataException("请选择可读取的私钥文件。");
                    if (profile.Name == profile.Host)
                        Profile.Name = Profile.User + "@" + Profile.Host;
                    Profile.Validate();
                    DialogResult = DialogResult.OK;
                }
                catch (InvalidDataException invalid) { error.ForeColor = Ui.Red; error.Text = invalid.Message; }
            };
            cancel.DialogResult = DialogResult.Cancel;
            commands.Controls.AddRange(new Control[] { okay, cancel });
            layout.Controls.Add(commands, 0, 8);
            layout.SetColumnSpan(commands, 2);
            Controls.Add(layout);
            AcceptButton = okay;
            CancelButton = cancel;
            Shown += delegate
            {
                if (String.IsNullOrWhiteSpace(user.Text)) user.Focus();
                else if (usesKey() && !PrivateKeyStore.Exists(keyRow.Value)) keyRow.SelectNextControl(null, true, true, true, false);
                else if (interactive()) okay.Focus();
                else secret.Focus();
            };
            if (detectSshMethods && profile.UsesSsh)
            {
                var debounce = new Timer { Interval = 300 };
                CancellationTokenSource discovery = null;
                string preferred = (string)method.SelectedItem;
                Func<string, bool> validLogin = login => login.Length != 0 &&
                    !login.Any(c => Char.IsWhiteSpace(c) || Char.IsControl(c) || c == '@');
                Action<string[]> applyMethods = delegate(string[] offered)
                {
                    string selected = (string)method.SelectedItem ?? preferred;
                    updatingMethods = true;
                    method.Items.Clear();
                    method.Items.AddRange(offered);
                    if (method.Items.Contains(selected)) method.SelectedItem = selected;
                    else if (method.Items.Count != 0) method.SelectedIndex = 0;
                    updatingMethods = false;
                    if (!Equals(selected, method.SelectedItem)) secret.Clear();
                    update();
                    method.Enabled = method.Items.Count > 1;
                    okay.Enabled = method.Items.Count != 0;
                    if (!okay.Enabled) error.Text = "服务器未提供 SuperTerm 支持的 SSH 认证方式。";
                };
                Action detect = async delegate
                {
                    string login = user.Text.Trim();
                    if (!validLogin(login)) return;
                    using (var attempt = new CancellationTokenSource())
                    {
                        discovery = attempt;
                        method.Enabled = okay.Enabled = false;
                        error.Text = "正在识别服务器支持的认证方式…";
                        string[] offered = await SshAuthenticationDiscovery.Detect(profile.Host, profile.Port, login, attempt.Token);
                        if (attempt.IsCancellationRequested || IsDisposed) return;
                        discovery = null;
                        applyMethods(offered ?? methods);
                        if (usesKey() && !user.Focused && !PrivateKeyStore.Exists(keyRow.Value))
                            keyRow.SelectNextControl(null, true, true, true, false);
                    }
                };
                debounce.Tick += delegate { debounce.Stop(); detect(); };
                user.TextChanged += delegate
                {
                    if (discovery != null) { discovery.Cancel(); discovery = null; }
                    debounce.Stop();
                    if (!validLogin(user.Text.Trim())) applyMethods(methods);
                    else
                    {
                        okay.Enabled = false;
                        debounce.Start();
                    }
                };
                Shown += delegate { detect(); };
                Disposed += delegate
                {
                    debounce.Dispose();
                    if (discovery != null) { discovery.Cancel(); discovery = null; }
                };
            }
        }
    }
}

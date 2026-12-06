using System.Globalization;
using System.IO.Ports;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace SuperTerm;

internal sealed partial class MainWindow
{
    private static ComboBox Choices<T>(T[] values, int selected = 0) => new()
    {
        ItemsSource = values, SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 30,
        CornerRadius = new CornerRadius(7), FontSize = 13, MaxDropDownHeight = 252
    };

    private void EditSession(SessionProfile existing = null, string folder = "", bool saveAs = false) => SafeAsync(async () =>
    {
        if (existing != null && !saveAs)
            existing = store.Load().Sessions.Find(item => item.Id == existing.Id) ?? existing;
        var profile = existing?.Copy() ?? new SessionProfile { Folder = folder };
        var name = new TextBox { Text = profile.Name, MaxLength = SessionProfile.MaxNameLength };
        var modes = Choices(new[] { "SSH", "Serial", "Telnet", "SFTP", "FTP", "SCP", "RDP" },
            profile.IsSerial ? 1 : profile.Protocol == NetworkProtocol.Ssh ? 0 : (int)profile.Protocol + 1);
        var host = new TextBox { Text = profile.Host, Watermark = "主机名或 IP 地址" };
        var port = new TextBox { Text = profile.Port.ToString(CultureInfo.InvariantCulture), MaxLength = 5 };
        var user = new TextBox { Text = profile.User, MaxLength = 128 };
        var auth = Choices(new[] { "密码", "私钥", "键盘交互认证" }, profile.KeyboardInteractive ? 2 :
            string.IsNullOrEmpty(profile.KeyPath) ? 0 : 1);
        var skip = new CheckBox { Content = "跳过主机指纹确认", IsChecked = profile.SkipHostKeyPrompt };
        var fingerprint = new TextBox { Text = profile.MfaHostFingerprint, MaxLength = 128, Watermark = "SHA256:…（留空时首次连接核对）" };
        ToolTip.SetTip(skip, "启用 MFA 时使用已信任的指纹。可在下方预填，也可在首次连接时核对并保存。");
        ToolTip.SetTip(fingerprint, "填写从服务器管理员核实的完整指纹。服务器更换密钥后，可在这里更新。");
        var anonymous = new CheckBox { Content = "匿名登录", IsChecked = profile.FtpAnonymous };
        var telnetEncoding = Choices(new[] { "UTF-8", "GB18030" }, profile.TelnetEncodingName == "GB18030" ? 1 : 0);
        var rdpClose = new CheckBox { Content = "断开并关闭窗口", IsChecked = !profile.KeepRdpWindowOpenOnDisconnect };
        var password = new TextBox { Text = profile.LoadPassword(), PasswordChar = '●', MaxLength = 1024, Watermark = "可留空" };
        var passphrase = new TextBox { Text = profile.LoadKeyPassphrase(), PasswordChar = '●', MaxLength = 1024, Watermark = "可留空" };
        var keyMode = Choices(new[] { "有私钥口令", "无私钥口令" }, profile.KeyWithoutPassphrase ? 1 : 0);
        var emptyKey = new KeyChoice("", "请选择私钥");
        KeyChoice[] keyChoices = Array.Empty<KeyChoice>();
        var keyPicker = Choices(Array.Empty<KeyChoice>());
        void LoadKeys(string selected)
        {
            keyChoices = PrivateKeyStore.List().Select(item => new KeyChoice(item.Reference, item.Name)).Prepend(emptyKey).ToArray();
            if (!string.IsNullOrEmpty(selected) && !keyChoices.Any(item => item.Reference == selected))
                keyChoices = keyChoices.Append(new KeyChoice(selected, Path.GetFileName(selected) + "（原私钥）")).ToArray();
            keyPicker.ItemsSource = keyChoices;
            keyPicker.SelectedIndex = Math.Max(0, Array.FindIndex(keyChoices, item => item.Reference == selected));
        }
        LoadKeys(profile.KeyPath);
        var keyRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        var mfaEnabled = new CheckBox { Content = "是否有 MFA 交互认证", IsChecked = profile.MfaAccountId != Guid.Empty };
        var mfa = Choices(Array.Empty<MfaChoice>());
        void LoadAccounts()
        {
            Guid selected = (mfa.SelectedItem as MfaChoice)?.Id ?? profile.MfaAccountId;
            var accounts = new MfaStore(dataDirectory).Load();
            try
            {
                var choices = accounts.Select(item => new MfaChoice(item.Id, MfaLabel(item)))
                    .Prepend(new MfaChoice(Guid.Empty, accounts.Length == 0 ? "请先添加 MFA 账号" : "请选择 MFA 账号")).ToArray();
                mfa.ItemsSource = choices;
                mfa.SelectedIndex = Math.Max(0, Array.FindIndex(choices, item => item.Id == selected));
            }
            finally { MfaStore.Clear(accounts); }
        }
        var physicalPorts = AvailableSerialPorts();
        var serialPorts = physicalPorts.Concat(new[] { profile.LocalSerialPort })
            .Where(value => value?.StartsWith("/dev/cu.", StringComparison.Ordinal) == true).Distinct().ToArray();
        var device = Choices(serialPorts, profile.IsSerial && serialPorts.Contains(profile.LocalSerialPort) ?
            Array.IndexOf(serialPorts, profile.LocalSerialPort) : serialPorts.Length == 0 ? -1 : 0);
        var baud = new TextBox { Text = profile.Serial.Baud.ToString(CultureInfo.InvariantCulture) };
        var serial = profile.Serial.Copy();
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
        var fields = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 6, 0) };
        var scroll = new ScrollViewer { Content = fields, MaxHeight = 460 };
        var dialog = Dialog("会话设置", scroll, error);
        dialog.Width = 515;
        var addKey = Button("导入…", () => SafeAsync(async () =>
        {
            var selected = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "导入 SSH 私钥" });
            if (selected.FirstOrDefault()?.TryGetLocalPath() is { } path) LoadKeys(PrivateKeyStore.Import(path).Reference);
        }));
        Add(keyRow, keyPicker, 0);
        Add(keyRow, addKey, 1);
        keyPicker.SelectionChanged += (_, _) =>
        {
            if ((keyPicker.SelectedItem as KeyChoice)?.Reference == profile.KeyPath) return;
            passphrase.Clear();
            keyMode.SelectedIndex = 0;
        };
        NetworkProtocol Transport() => modes.SelectedIndex < 2 ? NetworkProtocol.Ssh : (NetworkProtocol)(modes.SelectedIndex - 1);
        void BuildRows()
        {
            foreach (var row in fields.Children.OfType<Grid>()) row.Children.Clear();
            fields.Children.Clear();
            void Row(string label, Control field)
            {
                if (field is TextBox && !field.Classes.Contains("workspace-input")) field.Classes.Add("workspace-input");
                fields.Children.Add(ProfileRow(label, field));
            }
            Row("会话名称", name);
            Row("协议", modes);
            if (modes.SelectedIndex == 1)
            {
                Row("串口", device);
                Row("波特率", baud);
                Row("高级", Button("串口参数…", () => SafeAsync(async () => serial = await EditSerialParameters(dialog, serial) ?? serial)));
                return;
            }
            var protocol = Transport();
            bool useSsh = protocol is NetworkProtocol.Ssh or NetworkProtocol.Sftp or NetworkProtocol.Scp;
            bool useFtp = protocol == NetworkProtocol.Ftp;
            bool useRdp = protocol == NetworkProtocol.Rdp;
            bool useMfa = useSsh && mfaEnabled.IsChecked == true;
            Row("主机", host);
            Row("端口", port);
            if (protocol == NetworkProtocol.Telnet) { Row("编码", telnetEncoding); return; }
            if (!useFtp || anonymous.IsChecked != true) Row("用户名", user);
            if (useSsh)
            {
                Row("认证", auth);
                Row("主机指纹", skip);
                if (useMfa) Row("已信任指纹", fingerprint);
                if (auth.SelectedIndex == 1)
                {
                    Row("私钥", keyRow);
                    Row("口令设置", keyMode);
                    if (keyMode.SelectedIndex == 0) Row("私钥口令（可留空）", passphrase);
                }
                else Row("密码（可留空）", password);
                Row("MFA", mfaEnabled);
                if (useMfa) Row("MFA 账号", mfa);
            }
            else if (useFtp)
            {
                Row("登录方式", anonymous);
                if (anonymous.IsChecked != true) Row("密码（可留空）", password);
            }
            else if (useRdp)
            {
                Row("密码（可留空）", password);
                Row("断开", rdpClose);
            }
        }

        int previousDefault = SessionProfile.DefaultPort(profile.Protocol);
        modes.SelectionChanged += (_, _) =>
        {
            int next = SessionProfile.DefaultPort(Transport());
            if (string.IsNullOrWhiteSpace(port.Text) || port.Text == previousDefault.ToString(CultureInfo.InvariantCulture))
                port.Text = next.ToString(CultureInfo.InvariantCulture);
            previousDefault = next;
            BuildRows();
        };
        auth.SelectionChanged += (_, _) => BuildRows();
        keyMode.SelectionChanged += (_, _) => BuildRows();
        anonymous.IsCheckedChanged += (_, _) => BuildRows();
        mfaEnabled.IsCheckedChanged += (_, _) => Safe(() => { if (mfaEnabled.IsChecked == true) LoadAccounts(); BuildRows(); });
        if (mfaEnabled.IsChecked == true) LoadAccounts();
        BuildRows();

        AddDialogActions(dialog, "保存", () =>
        {
            try
            {
                var updated = profile.Copy();
                string enteredFingerprint = fingerprint.Text?.Trim() ?? "";
                bool changedFingerprint = enteredFingerprint != (profile.MfaHostFingerprint ?? "");
                updated.Name = name.Text?.Trim() ?? "";
                updated.IsSerial = modes.SelectedIndex == 1;
                updated.Protocol = Transport();
                updated.ProtectedPassword = null;
                updated.ProtectedKeyPassphrase = null;
                updated.KeyboardInteractive = updated.SkipHostKeyPrompt = updated.KeyWithoutPassphrase = false;
                updated.FtpAnonymous = false;
                updated.KeyPath = "";
                if (updated.IsSerial)
                {
                    if (string.IsNullOrEmpty(updated.ComPort) || updated.ComPort.StartsWith("/dev/", StringComparison.Ordinal))
                        updated.ComPort = "COM65535";
                    updated.MacSerialPort = device.SelectedItem as string;
                    updated.Serial = serial.Copy();
                    if (!int.TryParse(baud.Text, out updated.Serial.Baud)) throw new InvalidDataException("请输入有效的波特率。");
                    updated.ClearMfaBinding();
                }
                else
                {
                    updated.Host = host.Text?.Trim().Trim('[', ']') ?? "";
                    updated.User = user.Text?.Trim() ?? "";
                    if (!int.TryParse(port.Text, out updated.Port)) throw new InvalidDataException("请输入有效的端口。");
                    updated.TelnetEncodingName = updated.Protocol == NetworkProtocol.Telnet && telnetEncoding.SelectedIndex == 1 ? "GB18030" : null;
                    updated.RdpClient = updated.Protocol == NetworkProtocol.Rdp ? RdpClientMode.SuperTerm : RdpClientMode.Windows;
                    updated.KeepRdpWindowOpenOnDisconnect = updated.Protocol == NetworkProtocol.Rdp && rdpClose.IsChecked == false;
                    updated.FtpAnonymous = updated.Protocol == NetworkProtocol.Ftp && anonymous.IsChecked == true;
                    updated.KeyboardInteractive = updated.UsesSsh && auth.SelectedIndex == 2;
                    if (updated.UsesSsh && auth.SelectedIndex == 1)
                    {
                        updated.KeyPath = (keyPicker.SelectedItem as KeyChoice)?.Reference ?? "";
                        if (updated.KeyPath.Length == 0) throw new InvalidDataException("请选择 SSH 私钥。");
                        updated.KeyWithoutPassphrase = keyMode.SelectedIndex == 1;
                    }
                    Guid id = updated.UsesSsh && mfaEnabled.IsChecked == true ? (mfa.SelectedItem as MfaChoice)?.Id ?? Guid.Empty : Guid.Empty;
                    if (updated.UsesSsh && mfaEnabled.IsChecked == true && id == Guid.Empty) throw new InvalidDataException("请选择 MFA 账号。");
                    updated.MfaAccountId = id;
                    updated.SkipHostKeyPrompt = updated.UsesSsh && skip.IsChecked == true;
                    if (id == Guid.Empty) updated.MfaHostFingerprint = null;
                    else if (changedFingerprint) updated.MfaHostFingerprint = SshAccess.NormalizeHostFingerprint(enteredFingerprint);
                    else if (!SshAccess.SameMfaBinding(updated, profile)) updated.MfaHostFingerprint = null;
                }
                updated.ValidateRdpPassword(password.Text);
                updated.Validate();
                if (updated.CanSavePassword) updated.SavePassword(password.Text);
                if (!updated.IsSerial && updated.UsesSsh && !updated.KeyWithoutPassphrase && updated.KeyPath.Length != 0)
                    updated.SaveKeyPassphrase(passphrase.Text);
                store.Update(catalog =>
                {
                    int index = catalog.Sessions.FindIndex(item => item.Id == updated.Id);
                    if (index < 0 && existing != null && !saveAs) throw new InvalidOperationException("此会话已被删除。");
                    if (index >= 0 && SshAccess.SameMfaBinding(updated, profile) &&
                        SshAccess.SameMfaBinding(updated, catalog.Sessions[index]) &&
                        !changedFingerprint)
                        updated.MfaHostFingerprint = catalog.Sessions[index].MfaHostFingerprint;
                    if (index < 0) catalog.Sessions.Add(updated);
                    else catalog.Sessions[index] = updated;
                });
                RefreshSessions();
                dialog.Close();
            }
            catch (Exception failure) { error.Text = failure.Message; }
        });
        await ShowToolWindow(dialog, this);
    });

    private static string[] AvailableSerialPorts() => OperatingSystem.IsMacOS()
        ? Directory.GetFiles("/dev", "cu.*").Order(StringComparer.Ordinal).ToArray() : Array.Empty<string>();

    private static Grid ProfileRow(string label, Control field)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("128,*"), ColumnSpacing = 8, MinHeight = 31 };
        Add(row, new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 13, TextWrapping = TextWrapping.Wrap }, 0);
        Add(row, field, 1);
        Avalonia.Automation.AutomationProperties.SetName(field, label);
        return row;
    }

    private static void AddDialogActions(Window dialog, string label, Action confirm)
    {
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(Button("取消", dialog.Close));
        var button = Button(label, confirm);
        button.Classes.Add("primary");
        actions.Children.Add(button);
        ((StackPanel)dialog.Content).Children.Add(actions);
    }

    private static async Task<SerialSettings> EditSerialParameters(Window owner, SerialSettings original)
    {
        var bits = Choices(new[] { 5, 6, 7, 8 }, original.DataBits - 5);
        var parity = Choices(Enum.GetValues<Parity>(), (int)original.Parity);
        var stop = Choices(new[] { StopBits.One, StopBits.OnePointFive, StopBits.Two }, original.StopBits switch
        {
            StopBits.Two => 2, StopBits.OnePointFive => 1, _ => 0
        });
        var flow = Choices(Enum.GetValues<Handshake>(), (int)original.Flow);
        var encodings = new[] { "UTF-8", "GB18030", "ASCII" };
        var encoding = Choices(encodings, Array.IndexOf(encodings, original.EncodingName));
        var endings = new[] { "CR", "LF", "CRLF" };
        var ending = Choices(endings, Array.IndexOf(endings, original.Enter));
        var echo = new CheckBox { Content = "本地回显", IsChecked = original.Echo };
        var dtr = new CheckBox { Content = "DTR", IsChecked = original.Dtr };
        var rts = new CheckBox { Content = "RTS", IsChecked = original.Rts };
        var dialog = Dialog("串口参数", ProfileRow("数据位", bits), ProfileRow("校验位", parity), ProfileRow("停止位", stop),
            ProfileRow("流控制", flow), ProfileRow("字符编码", encoding), ProfileRow("回车发送", ending), echo, dtr, rts);
        SerialSettings saved = null;
        AddDialogActions(dialog, "保存", () =>
        {
            saved = new SerialSettings { Baud = original.Baud, DataBits = (int)bits.SelectedItem, Parity = (Parity)parity.SelectedItem,
                StopBits = (StopBits)stop.SelectedItem, Flow = (Handshake)flow.SelectedItem, EncodingName = (string)encoding.SelectedItem,
                Enter = (string)ending.SelectedItem, Echo = echo.IsChecked == true, Dtr = dtr.IsChecked == true, Rts = rts.IsChecked == true,
                EnableIme = original.EnableIme, SizeMode = original.SizeMode };
            dialog.Close();
        });
        await ShowToolWindow(dialog, owner);
        return saved;
    }

    private sealed record KeyChoice(string Reference, string Label) { public override string ToString() => Label; }
    private sealed record MfaChoice(Guid Id, string Label) { public override string ToString() => Label; }
    private static string MfaLabel(MfaAccount account) => string.IsNullOrWhiteSpace(account.Issuer) ? account.Name : account.Name + " · " + account.Issuer;
}

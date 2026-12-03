using System;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed partial class MainWindow
    {
        private static void TrackJumpCommand(Workspace workspace, string command)
        {
            var ssh = workspace.Process as SshTerminal;
            if (ssh == null || !ssh.Ready || workspace.Fallback != null || ssh.Zmodem != null) return;
            string text = command.Trim();
            if (!Regex.IsMatch(text, @"\Assh\s") || text.IndexOfAny(new[] { ';', '&', '|', '<', '>' }) >= 0) return;
            try
            {
                workspace.JumpTarget = SessionProfile.ParseSsh(text);
                workspace.JumpOutputTail = null;
            }
            catch (InvalidDataException) { }
        }

        private static void CheckJumpOutput(Workspace workspace, string output)
        {
            const int tailLength = 512;
            string text = workspace.JumpOutputTail + output;
            string host = workspace.JumpTarget.Host;
            if (ContainsJumpNotice(text, "Connection to " + host + " closed") ||
                ContainsJumpNotice(text, "Could not resolve hostname " + host + ":") ||
                ContainsJumpNotice(text, "ssh: connect to host " + host + " port ") ||
                ContainsJumpNotice(text, "Connection closed by " + host + " port ") ||
                ContainsJumpNotice(text, "Connection reset by " + host + " port ") ||
                (workspace.JumpTarget.User.Length != 0 &&
                    ContainsJumpNotice(text, workspace.JumpTarget.User + "@" + host + ": Permission denied")))
            {
                workspace.JumpTarget = null;
                workspace.JumpOutputTail = null;
            }
            else
            {
                workspace.JumpOutputTail = text.Length <= tailLength ? text : text.Substring(text.Length - tailLength);
            }
        }

        private static bool ContainsJumpNotice(string output, string message)
        {
            return output.IndexOf(message, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void OpenJumpFiles(Workspace workspace)
        {
            var ssh = workspace.Process as SshTerminal;
            if (!CanOpenFiles(workspace) || ssh == null) return;
            var saved = workspace.JumpTarget;
            string address = saved == null ? "" : saved.ConnectionAddress();
            using (var choice = new JumpTransferWindow(address, SshEndpoint(workspace.Profile)))
            {
                if (choice.ShowDialog(this) != DialogResult.OK) return;
                if (choice.Original) { OpenOriginalFiles(workspace); return; }
                if (!CanOpenFiles(workspace) || workspace.Process != ssh) return;
                var profile = choice.Target;
                ApplyLastAuthentication(profile);
                using (var credentials = new CredentialDialog(profile))
                {
                    if (credentials.ShowDialog(this) != DialogResult.OK || workspace.Closing || workspace.Process != ssh) return;
                    SshAccess destination = null;
                    SshAccess source = null;
                    try
                    {
                        profile = credentials.Profile;
                        var gatewayAccess = workspace.Access;
                        Func<SshTerminal> gateway = () => ReferenceEquals(workspace.Access, gatewayAccess) &&
                            workspace.PendingProfile == null ? workspace.Process as SshTerminal : null;
                        destination = new SshAccess(profile, credentials.Secret, ConfirmHost, RequestSshChallenge,
                            RequestSshPasswordRetry, gateway);
                        if (choice.ServerToServer) source = gatewayAccess.Retain();
                        var left = source == null ? null : new RemoteFiles(source, true).ReuseSftp(gateway, true);
                        string endpoint = SshEndpoint(profile);
                        var pane = new FileTransferPane(new RemoteFiles(destination, true).ReuseSftp(null), endpoint, NetworkProtocol.Sftp,
                            left, SshEndpoint(workspace.Profile));
                        AddTab(new Workspace { FilePane = pane, Access = destination, SecondFileAccess = source, Profile = profile },
                            profile.Name + " · 跳转文件", pane);
                        destination = source = null;
                        pane.LoadDirectory();
                    }
                    catch (Exception error) { Warn(error.Message); }
                    finally
                    {
                        if (destination != null) destination.Dispose();
                        if (source != null) source.Dispose();
                    }
                }
            }
        }
    }

    internal sealed class JumpTransferWindow : ThemeWindow
    {
        public SessionProfile Target { get; private set; }
        public bool Original { get; private set; }
        public bool ServerToServer { get; private set; }

        public JumpTransferWindow(string address, string gateway) : base(false)
        {
            Text = "跳转后文件传输";
            ClientSize = new Size(660, 249);
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 5,
                Padding = new Padding(12, 0, 12, 8) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var height in new[] { 45, 42, 42, 52, 46 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            var caption = Caption(Text, false);
            layout.Controls.Add(caption, 0, 0);
            layout.SetColumnSpan(caption, 2);
            const string addressHint = "用户名@主机地址 端口（默认 22）";
            var target = new CommandTextBox { Text = address, AccessibleName = "目标 SSH 地址",
                AccessibleDescription = addressHint, MaxLength = 320 };
            target.SetPlaceholder(addressHint);
            var targetField = new DialogField(target);
            SettingsWindow.AddRow(layout, 1, "目标地址", targetField);
            var options = new[] { "本机 ↔ 目标服务器", "首台服务器 ↔ 目标服务器", "本机 ↔ 首台服务器" };
            var paths = new[] { "本机 ↔ 跳板 ↔ 目标服务器（SFTP）", "跳板 ↔ 目标服务器（SFTP）", "本机 ↔ 首台服务器" };
            var details = Ui.Label("", Ui.Muted);
            details.AutoSize = false;
            details.AutoEllipsis = true;
            details.Dock = DockStyle.Fill;
            layout.Controls.Add(details, 1, 3);
            var modes = Ui.Button(options[0], ButtonKind.Secondary, Glyph.Chevron);
            modes.TextAlign = ContentAlignment.MiddleLeft;
            modes.AccessibleName = "传输两端";
            int selected = 0;
            Action showPath = delegate
            {
                details.Text = "路径  " + paths[selected] + "\r\n" +
                    (selected == 2 ? "首台服务器  " : "跳板  ") + gateway;
                details.ForeColor = Ui.Muted;
            };
            showPath();
            target.TextChanged += delegate { showPath(); };
            var modeMenu = Ui.FieldMenu(true);
            modeMenu.Name = "JumpTransferModeMenu";
            for (int index = 0; index < options.Length; index++)
            {
                int choice = index;
                modeMenu.Items.Add(options[index], null, delegate
                {
                    selected = choice;
                    modes.Text = options[choice];
                    modes.AccessibleDescription = modes.Text;
                    targetField.Enabled = choice != 2;
                    showPath();
                });
            }
            modes.AccessibleDescription = modes.Text;
            modes.Click += delegate
            {
                for (int i = 0; i < options.Length; i++)
                    ((ToolStripMenuItem)modeMenu.Items[i]).Checked = i == selected;
                modeMenu.MinimumSize = new Size(modes.Width, 0);
                modeMenu.Show(modes, new Point(0, modes.Height), ToolStripDropDownDirection.BelowRight);
            };
            modes.KeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.KeyCode != Keys.Down) return;
                args.SuppressKeyPress = true;
                modes.PerformClick();
            };
            Disposed += delegate { modeMenu.Dispose(); };
            SettingsWindow.AddRow(layout, 2, "传输两端", modes);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var open = Ui.Button("打开", ButtonKind.Primary);
            var cancel = Ui.Button("取消", ButtonKind.Secondary);
            open.Size = cancel.Size = new Size(84, 30);
            cancel.DialogResult = DialogResult.Cancel;
            open.Click += delegate
            {
                Original = selected == 2;
                ServerToServer = selected == 1;
                if (!Original)
                {
                    try
                    {
                        string text = target.Text.Trim();
                        Target = SessionProfile.ParseSsh(Regex.IsMatch(text, @"\Assh\s", RegexOptions.IgnoreCase) ? text : "ssh " + text);
                    }
                    catch (InvalidDataException)
                    {
                        details.Text = "请检查目标地址和端口。\r\n例如  user@example.com 2222";
                        details.ForeColor = Ui.Red;
                        target.Focus();
                        return;
                    }
                }
                DialogResult = DialogResult.OK;
            };
            buttons.Controls.AddRange(new Control[] { open, cancel });
            layout.Controls.Add(buttons, 1, 4);
            Controls.Add(layout);
            AcceptButton = open;
            CancelButton = cancel;
            Shown += delegate { target.Focus(); };
        }
    }
}

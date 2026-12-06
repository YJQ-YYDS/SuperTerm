using System;
using System.Drawing;
using System.IO;
using System.Linq;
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
            if (workspace.JumpServer == null) workspace.JumpServer = new JumpServerSession();
            if (workspace.JumpServer.Observe(output))
            {
                workspace.JumpTarget = null;
                workspace.JumpOutputTail = null;
            }
            if (workspace.JumpTarget == null) return;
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

        private bool CanDropUpload(Workspace workspace, DragEventArgs e)
        {
            return terminalDropUploadEnabled && (e.AllowedEffect & DragDropEffects.Copy) != 0 &&
                CanOpenFiles(workspace) && workspace.Process is SshTerminal && workspace.Fallback == null &&
                ((SshTerminal)workspace.Process).Zmodem == null;
        }

        private void OpenTerminalDropUpload(Workspace workspace, string[] paths)
        {
            if (paths.Any(path => String.IsNullOrEmpty(path) || Directory.Exists(path)))
            {
                Warn("请拖入本地文件。上传目录可使用文件传输标签。");
                return;
            }
            var terminal = (SshTerminal)workspace.Process;
            string directory = workspace.View.RemoteWorkingDirectory;
            if (workspace.JumpTarget != null || (workspace.JumpServer != null && workspace.JumpServer.IsGateway))
                OpenJumpFiles(workspace, paths, directory);
            else
                OpenDirectDropUpload(workspace, terminal, paths, directory);
        }

        private void OpenDirectDropUpload(Workspace workspace, SshTerminal terminal, string[] paths, string directory)
        {
            var access = workspace.Access.Retain();
            FileTransferPane pane = null;
            try
            {
                var remote = new RemoteFiles(access, true).ReuseSftp(() =>
                    workspace.Process == terminal && !workspace.Closing ? terminal : null, true);
                pane = new FileTransferPane(remote, SshEndpoint(workspace.Profile), NetworkProtocol.Sftp);
                AddTab(new Workspace { FilePane = pane, Access = access }, workspace.Pane.Text + " · 上传", pane);
            }
            catch (Exception error)
            {
                if (pane != null) pane.Dispose();
                access.Dispose();
                Warn(error.Message);
                return;
            }
            pane.LoadDroppedFiles(paths, directory);
        }

        private void OpenJumpFiles(Workspace workspace)
        {
            OpenJumpFiles(workspace, null, null);
        }

        private void OpenJumpFiles(Workspace workspace, string[] paths, string directory)
        {
            var ssh = workspace.Process as SshTerminal;
            if (!CanOpenFiles(workspace) || ssh == null) return;
            var saved = workspace.JumpTarget;
            var detected = workspace.JumpServer == null ? null : workspace.JumpServer.Target;
            bool jumpServerActive = workspace.JumpServer != null && workspace.JumpServer.HasSshTarget;
            string address = saved == null ? "" : saved.ConnectionAddress();
            RemoteFiles prepared = null;
            try
            {
                using (var choice = new JumpTransferWindow(address, SshEndpoint(workspace.Profile), detected, jumpServerActive,
                    paths != null, paths != null && detected == null && saved == null))
                {
                    if (detected != null && String.IsNullOrEmpty(address) &&
                        FindJumpFileWorkspace(ssh, detected, paths != null) == null)
                        choice.Shown += delegate
                        {
                            prepared = CreateJumpServerFiles(workspace, ssh, detected);
                            prepared.PrepareJumpDirectory();
                        };
                    if (choice.ShowDialog(this) != DialogResult.OK) return;
                    if (!CanOpenFiles(workspace) || workspace.Process != ssh) return;
                    if (choice.Original)
                    {
                        if (paths == null) OpenOriginalFiles(workspace);
                        else OpenDirectDropUpload(workspace, ssh, paths, null);
                        return;
                    }
                    if (choice.ViaJumpServer)
                    {
                        if (workspace.JumpServer == null || !ReferenceEquals(workspace.JumpServer.Target, detected))
                        {
                            Warn("JumpServer 的目标已变更，请重新打开文件传输。");
                            return;
                        }
                        if (OpenJumpServerFiles(workspace, ssh, detected, paths, prepared)) prepared = null;
                        return;
                    }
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
                            if (paths == null) pane.LoadDirectory();
                            else pane.LoadDroppedFiles(paths, directory);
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
            finally { if (prepared != null) prepared.CloseSftp(); }
        }

        private Workspace FindJumpFileWorkspace(SshTerminal terminal, JumpServerTarget target, bool upload)
        {
            return workspaces.Values.FirstOrDefault(item => !item.Closing && item.JumpFileTerminal == terminal &&
                ReferenceEquals(item.JumpFileTarget, target) && (!upload || item.FilePane.CanLoadDroppedFiles));
        }

        private static RemoteFiles CreateJumpServerFiles(Workspace workspace, SshTerminal terminal, JumpServerTarget target)
        {
            return new RemoteFiles(workspace.Access, true).ReuseJumpServer(target,
                () => workspace.Process == terminal && !workspace.Closing ? terminal : null);
        }

        private bool OpenJumpServerFiles(Workspace workspace, SshTerminal terminal, JumpServerTarget target, string[] paths,
            RemoteFiles prepared)
        {
            var existing = FindJumpFileWorkspace(terminal, target, paths != null);
            if (existing != null)
            {
                ActivateWorkspace(existing);
                if (paths != null) existing.FilePane.LoadDroppedFiles(paths, null);
                else if (existing.FilePane.ShouldReconnectOnOpen) existing.FilePane.Reconnect();
                return false;
            }
            var access = workspace.Access.Retain();
            FileTransferPane pane = null;
            try
            {
                var remote = prepared ?? CreateJumpServerFiles(workspace, terminal, target);
                string endpoint = target.Account + " @ " + target.Hostname + "（经 JumpServer）";
                pane = new FileTransferPane(remote, endpoint, NetworkProtocol.Sftp);
                var transfer = new Workspace { FilePane = pane, Access = access, JumpFileTerminal = terminal, JumpFileTarget = target };
                AddTab(transfer, target.Hostname + (paths == null ? " · 文件" : " · 上传"), pane);
            }
            catch (Exception error)
            {
                if (pane != null) pane.Dispose();
                access.Dispose();
                Warn(error.Message);
                return false;
            }
            if (paths == null) pane.LoadDirectory();
            else pane.LoadDroppedFiles(paths, null);
            return true;
        }
    }

    internal sealed class JumpTransferWindow : ThemeWindow
    {
        public SessionProfile Target { get; private set; }
        public bool Original { get; private set; }
        public bool ServerToServer { get; private set; }
        public bool ViaJumpServer { get; private set; }

        public JumpTransferWindow(string address, string gateway) : this(address, gateway, null, false) { }

        public JumpTransferWindow(string address, string gateway, JumpServerTarget detected, bool jumpServerActive)
            : this(address, gateway, detected, jumpServerActive, false, false) { }

        public JumpTransferWindow(string address, string gateway, JumpServerTarget detected, bool jumpServerActive,
            bool upload, bool originalOnly) : base(false)
        {
            Text = upload ? "选择上传目标" : "跳转后文件传输";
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
            var options = new[] { "本机 ↔ 目标服务器", "首台服务器 ↔ 目标服务器", "本机 ↔ 首台服务器", "本机 ↔ JumpServer 当前目标" };
            var paths = new[] { "本机 ↔ 跳板 ↔ 目标服务器（SFTP）", "跳板 ↔ 目标服务器（SFTP）", "本机 ↔ 首台服务器" };
            var details = Ui.Label("", Ui.Muted);
            details.AutoSize = false;
            details.AutoEllipsis = true;
            details.Dock = DockStyle.Fill;
            layout.Controls.Add(details, 1, 3);
            if (upload)
            {
                options[0] = "上传到目标服务器";
                options[2] = "上传到首台服务器";
                options[3] = "上传到 JumpServer 当前目标";
            }
            int selected = originalOnly ? 2 : detected != null && String.IsNullOrEmpty(address) ? 3 : 0;
            var modes = Ui.Button(options[selected], ButtonKind.Secondary, Glyph.Chevron);
            modes.TextAlign = ContentAlignment.MiddleLeft;
            modes.AccessibleName = upload ? "上传到" : "传输两端";
            Action showPath = delegate
            {
                targetField.Enabled = selected < 2;
                if (selected == 3)
                    details.Text = "检测到  " + detected.Hostname + "  ·  " + detected.Account +
                        "\r\n复用当前 JumpServer 连接，目标端口由 JumpServer 管理。";
                else if (jumpServerActive && detected == null && selected == 0)
                    details.Text = "目标 SSH 已连接，但未识别出唯一主机名。\r\n可返回 JumpServer 菜单，输入完整主机名重新选择。";
                else
                    details.Text = "路径  " + paths[selected] + "\r\n" +
                        (selected == 2 ? "首台服务器  " : "跳板  ") + gateway;
                details.ForeColor = Ui.Muted;
            };
            showPath();
            target.TextChanged += delegate { showPath(); };
            var modeMenu = Ui.FieldMenu(true);
            modeMenu.Name = "JumpTransferModeMenu";
            for (int index = 0; index < (detected == null ? 3 : options.Length); index++)
            {
                if ((originalOnly && index != 2) || (upload && index == 1) || (upload && detected != null && index == 0)) continue;
                int choice = index;
                var item = modeMenu.Items.Add(options[index], null, delegate
                {
                    selected = choice;
                    modes.Text = options[choice];
                    modes.AccessibleDescription = modes.Text;
                    showPath();
                });
                item.Tag = choice;
            }
            modes.AccessibleDescription = modes.Text;
            modes.Click += delegate
            {
                foreach (ToolStripMenuItem option in modeMenu.Items) option.Checked = (int)option.Tag == selected;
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
            SettingsWindow.AddRow(layout, 2, upload ? "上传到" : "传输两端", modes);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var open = Ui.Button(upload ? "上传" : "连接", ButtonKind.Primary);
            var cancel = Ui.Button("取消", ButtonKind.Secondary);
            open.Size = cancel.Size = new Size(84, 30);
            cancel.DialogResult = DialogResult.Cancel;
            open.Click += delegate
            {
                Original = selected == 2;
                ServerToServer = selected == 1;
                ViaJumpServer = selected == 3;
                if (!Original && !ViaJumpServer)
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
            Shown += delegate { if (targetField.Enabled) target.Focus(); else open.Focus(); };
        }
    }
}

using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed partial class MainWindow
    {
        private readonly string tabDisplayPath = Path.Combine(ProfileStore.DataDirectory, "tab-display.txt");

        private void TabMenu(Panel page, Point at)
        {
            var group = (PaneLayout)page;
            var workspace = CurrentWorkspace(group);
            if (workspace == null) return;
            var menu = Ui.FieldMenu(true);
            menu.Name = "SuperTermTabMenu";
            menu.AccessibleName = "标签操作";
            if (!workspace.Local)
                MenuItem(menu, "重新连接", delegate { ReconnectWorkspace(workspace); }, CanReconnectWorkspace(workspace));
            if (workspace.AutoReconnecting)
                MenuItem(menu, "停止自动重连", delegate { CancelAutoReconnect(workspace); });
            if (workspace.FilePane == null)
            {
                MenuItem(menu, workspace.Serial != null ? "复制 Console 会话" : workspace.Local ? "复制本地终端" :
                    "复制 " + workspace.Profile.ProtocolName + " 会话",
                    delegate { DuplicateWorkspace(workspace); }, !workspace.Closing);
                if (workspace.Access != null)
                {
                    MenuItem(menu, "文件传输", delegate { OpenFiles(workspace); }, CanOpenFiles(workspace));
                    MenuItem(menu, "跳转后文件传输…", delegate { OpenJumpFiles(workspace); }, CanOpenFiles(workspace));
                }
                MenuItem(menu, "会话另存为…", delegate { SaveWorkspaceAs(workspace); }, CanSaveWorkspace(workspace));
                menu.Items.Add(new ToolStripSeparator());
            }
            else if (workspace.Profile != null)
                MenuItem(menu, "会话另存为…", delegate { SaveWorkspaceAs(workspace); }, CanSaveWorkspace(workspace));
            menu.Items.Add(TabArrangementMenu(group));
            MenuItem(menu, "移到独立分屏", delegate
            {
                tabs.MoveToOwnGroup(group);
                FocusWorkspace(Active);
                UpdateActions();
            }, tabs.CanMoveToOwnGroup(group));
            MenuItem(menu, "关闭标签", delegate { CloseTab(group); }, group.Panes.Any(pane => !workspaces[pane].Closing));
            menu.Items.Add(new ToolStripSeparator());
            TabDisplayItem(menu, "显示标签编号", SessionTabDisplay.Numbers);
            TabDisplayItem(menu, "显示状态图标", SessionTabDisplay.Status);
            ShowMenu(menu, tabs, at);
        }

        private bool CanReconnectWorkspace(Workspace workspace)
        {
            if (closing || workspace.Closing || workspace.Reconnecting || workspace.PendingProfile != null || workspace.AskingCredentials || workspace.Local) return false;
            if (workspace.Serial != null) return workspace.Serial.CanReconnect;
            if (workspace.FilePane != null) return !workspace.FilePane.IsBusy;
            return workspace.WaitingForAutoReconnect || workspace.Fallback != null || workspace.Process.Ready || workspace.Process.Finished;
        }

        private void ReconnectWorkspace(Workspace workspace)
        {
            if (!CanReconnectWorkspace(workspace)) return;
            ActivateWorkspace(workspace);
            if (workspace.Serial != null) workspace.Serial.Reconnect();
            else if (workspace.FilePane != null) workspace.FilePane.Reconnect();
            else if (workspace.SshCredentialsRejected && workspace.Fallback != null)
            {
                ReplaceFromFallback(workspace, workspace.Profile, true);
            }
            else
            {
                workspace.ManualReconnectAttempt = true;
                if (workspace.WaitingForAutoReconnect)
                {
                    workspace.AutoReconnectAttempt = 0;
                    RestartProcess(workspace);
                }
                else
                {
                    workspace.Reconnecting = true;
                    workspace.InputProcess.Stop();
                    workspace.View.SetConnection(false, "\r", false, false);
                    if (workspace.CommandHints != null) workspace.CommandHints.Hide();
                }
                FocusWorkspace(workspace);
            }
            Poll();
        }

        private void RestartProcess(Workspace workspace)
        {
            workspace.JumpTarget = null;
            workspace.JumpOutputTail = null;
            workspace.JumpServer = null;
            workspace.WaitingForAutoReconnect = false;
            workspace.Reconnecting = workspace.Ended = workspace.AuthenticationSaved = false;
            workspace.Fallback = null;
            var profile = workspace.PendingProfile ?? workspace.Profile;
            workspace.Process = profile.Protocol == NetworkProtocol.Telnet ? (InteractiveSession)new TelnetTerminal(profile)
                : new SshTerminal(workspace.PendingAccess ?? workspace.Access);
            workspace.View.PrepareReconnect();
            workspace.View.RemoteKeyPriority = true;
            workspace.View.TrackPromptInput = true;
            UpdateCommandHints(workspace);
            workspace.View.SetConnection(true, workspace.Process is TelnetTerminal ? "\r\n" : "\r", true, false);
            StartInteractiveProcess(workspace, profile);
        }

        private void CancelAutoReconnect(Workspace workspace)
        {
            if (workspace.AutoReconnecting) CancelReconnect(workspace);
        }

        private bool CancelReconnect(Workspace workspace)
        {
            if (closing || workspace.Closing || (!workspace.AutoReconnecting &&
                (!workspace.ManualReconnectAttempt || (!workspace.Reconnecting && workspace.Process.WasReady)))) return false;
            bool automatic = workspace.AutoReconnecting;
            workspace.ManualReconnectAttempt = workspace.Reconnecting = false;
            workspace.WaitingForAutoReconnect = false;
            workspace.AutoReconnectAttempt = 0;
            workspace.Process.Stop();
            ClearPendingConnection(workspace);
            if (workspace.Fallback != null)
            {
                workspace.Fallback.Stop();
                workspace.Fallback = null;
            }
            workspace.Ended = true;
            workspace.ConnectionError = null;
            workspace.View.ResetSessionInputModes();
            workspace.View.Feed(automatic ? "\r\n[已停止自动重连]\r\n" : "\r\n[已取消重新连接]\r\n");
            BeginLocalPrompt(workspace);
            if (Active == workspace) UpdateActions();
            return true;
        }

        private bool ConnectFromFallback(Workspace workspace, SessionProfile profile)
        {
            if (workspace.Fallback == null || !CanReconnectWorkspace(workspace)) return false;
            if (profile.Protocol == NetworkProtocol.Ssh && workspace.Access != null && workspace.EverConnected &&
                workspace.Process.CanRetryConnection &&
                SameSshHost(workspace.Profile, profile) &&
                (String.IsNullOrEmpty(profile.User) || profile.User == workspace.Profile.User))
            {
                workspace.LastConnectionCommand = workspace.Profile.ConnectionCommand();
                ReconnectWorkspace(workspace);
                return true;
            }
            workspace.LastConnectionCommand = profile.ConnectionCommand();
            if (profile.Protocol == NetworkProtocol.Ssh) ApplyLastAuthentication(profile);
            return ReplaceFromFallback(workspace, profile, false);
        }

        private bool ReplaceFromFallback(Workspace workspace, SessionProfile profile, bool reauthenticate)
        {
            workspace.AskingCredentials = true;
            try
            {
                if (profile.Protocol == NetworkProtocol.Telnet) workspace.PendingProfile = profile;
                else
                {
                    var saved = reauthenticate ? LoadSavedPasswordSession(profile) : null;
                    using (var dialog = new CredentialDialog(profile, true, saved != null))
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK || closing || workspace.Closing) return false;
                        var save = CreatePasswordSave(saved, dialog);
                        var access = new SshAccess(dialog.Profile, dialog.Secret, ConfirmHost, RequestSshChallenge, RequestSshPasswordRetry);
                        workspace.PendingAccess = access;
                        workspace.ConnectionVerified = save == null ? null : (Action)(() => save(access.VerifiedPassword));
                        workspace.PendingProfile = dialog.Profile;
                    }
                }
                if (reauthenticate) workspace.ManualReconnectAttempt = true;
                workspace.Reconnecting = true;
                workspace.Fallback.Stop();
                workspace.View.SetConnection(false, "\r", false, false);
                workspace.View.Focus();
                return true;
            }
            catch (Exception failure)
            {
                ClearPendingConnection(workspace);
                Warn(failure.Message);
                return false;
            }
            finally { workspace.AskingCredentials = false; }
        }

        private SessionProfile LoadSavedPasswordSession(SessionProfile profile)
        {
            try
            {
                return store.Load().Sessions.FirstOrDefault(saved => saved.Id == profile.Id && saved.CanSavePassword &&
                    SameSshHost(saved, profile) && saved.User == profile.User);
            }
            catch (Exception ex)
            {
                status.Text = "读取会话失败 · " + ex.Message;
                return null;
            }
        }

        private static void ClearPendingConnection(Workspace workspace)
        {
            if (workspace.PendingAccess != null) workspace.PendingAccess.Dispose();
            workspace.PendingAccess = null;
            workspace.PendingProfile = null;
            workspace.ConnectionVerified = null;
        }

        private void ConfirmReplacement(Workspace workspace)
        {
            if (workspace.Transfer != null) workspace.Transfer.Stop();
            if (workspace.Access != null) workspace.Access.Dispose();
            workspace.Access = workspace.PendingAccess;
            workspace.Profile = workspace.PendingProfile;
            workspace.LastConnectionCommand = workspace.Profile.ConnectionCommand();
            workspace.PendingAccess = null;
            workspace.PendingProfile = null;
            workspace.SshCredentialsRejected = false;
            workspace.Pane.Text = workspace.Profile.Name;
            if (workspace.Page.ActivePane == workspace.Pane) workspace.Page.Text = workspace.Pane.Text;
        }

        private bool CanSaveWorkspace(Workspace workspace)
        {
            return !closing && workspace != null && !workspace.Closing &&
                (workspace.Profile != null || workspace.Serial != null);
        }

        private void SaveWorkspaceAs(Workspace workspace)
        {
            if (!CanSaveWorkspace(workspace)) return;
            var profile = workspace.Serial == null ? workspace.Profile.Copy() : workspace.Serial.CaptureProfile(workspace.Pane.Text);
            profile.Id = Guid.NewGuid();
            profile.Folder = SelectedFolder;
            Edit(profile, "会话另存为", this, true);
        }

        private SessionTabDisplay LoadTabDisplay()
        {
            try
            {
                SessionTabDisplay display;
                if (Enum.TryParse(File.ReadAllText(tabDisplayPath), out display) && (display & ~SessionTabDisplay.Default) == 0)
                    return display;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return SessionTabDisplay.Default;
        }

        private void TabDisplayItem(ContextMenuStrip menu, string label, SessionTabDisplay flag)
        {
            var item = new ToolStripMenuItem(label) { Checked = (tabs.Display & flag) != 0, CheckOnClick = true };
            item.Click += delegate
            {
                var display = item.Checked ? tabs.Display | flag : tabs.Display & ~flag;
                foreach (var window in Application.OpenForms.OfType<MainWindow>()) window.tabs.Display = display;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(tabDisplayPath));
                    File.WriteAllText(tabDisplayPath, display.ToString());
                }
                catch (IOException ex) { status.Text = "保存标签显示设置失败 · " + ex.Message; }
                catch (UnauthorizedAccessException ex) { status.Text = "保存标签显示设置失败 · " + ex.Message; }
            };
            menu.Items.Add(item);
        }

        private void DuplicateWorkspace(Workspace workspace)
        {
            if (closing || workspace.Closing) return;
            try
            {
                if (workspace.Local) OpenLocalShell(((LocalTerminal)workspace.Process).ActiveShell());
                else if (workspace.Serial != null)
                {
                    var profile = workspace.Serial.CaptureProfile(workspace.Pane.Text);
                    using (var dialog = new ProfileDialog(profile, IsAvailablePort))
                        if (dialog.ShowDialog(this) == DialogResult.OK) OpenSerial(dialog.Profile);
                }
                else if (workspace.Access != null)
                {
                    var ssh = workspace.Process as SshTerminal;
                    if (ssh == null || !ssh.Ready || workspace.Reconnecting || workspace.PendingProfile != null)
                    {
                        OpenProfile(workspace.Profile);
                        return;
                    }
                    var access = workspace.Access.Retain();
                    try { OpenProcess(workspace.Profile.Name, ssh.Duplicate(), access, workspace.Profile.Copy()); }
                    catch { access.Dispose(); throw; }
                }
                else if (workspace.Process is TelnetTerminal)
                    OpenProcess(workspace.Profile.Name, new TelnetTerminal(workspace.Profile), null, workspace.Profile.Copy());
            }
            catch (Exception ex) { Warn(ex.Message); }
        }

        private static bool IsAvailablePort(string name)
        {
            return !Application.OpenForms.OfType<MainWindow>().SelectMany(window => window.workspaces.Values)
                .Any(workspace => workspace.Serial != null &&
                    String.Equals(workspace.Serial.BusyPort, name, StringComparison.OrdinalIgnoreCase));
        }

        private bool CanOpenFiles(Workspace workspace)
        {
            return !closing && workspace != null && !workspace.Closing && !workspace.Reconnecting && workspace.PendingProfile == null && workspace.Process != null &&
                workspace.Access != null && workspace.Process.Ready &&
                (workspace.Transfer == null || !workspace.Transfer.Closing);
        }

        private void OpenFiles(Workspace workspace)
        {
            if (!CanOpenFiles(workspace)) return;
            if (workspace.JumpTarget != null || (workspace.JumpServer != null && workspace.JumpServer.HasSshTarget))
            {
                OpenJumpFiles(workspace);
                return;
            }
            OpenOriginalFiles(workspace);
        }

        private void OpenOriginalFiles(Workspace workspace)
        {
            if (!CanOpenFiles(workspace)) return;
            if (workspace.Transfer != null)
            {
                tabs.SelectedTab = workspace.Transfer.Page;
                return;
            }
            try
            {
                var access = workspace.Access;
                var endpoint = new RemoteFiles(access, true).ReuseSftp(() =>
                    ReferenceEquals(workspace.Access, access) && workspace.PendingProfile == null ? workspace.Process as SshTerminal : null);
                var pane = new FileTransferPane(endpoint, SshEndpoint(workspace.Profile), null);
                var transfer = new Workspace { FilePane = pane, Access = workspace.Access.Retain(), TransferOwner = workspace };
                workspace.Transfer = transfer;
                AddTab(transfer, workspace.Pane.Text + " · 文件", pane);
                pane.LoadDirectory();
            }
            catch (Exception ex) { Warn(ex.Message); }
        }

        internal static string SshEndpoint(SessionProfile profile)
        {
            string host = profile.Host.Contains(":") ? "[" + profile.Host + "]" : profile.Host;
            string user = profile.UsesAnonymousFtp ? "anonymous" : profile.User;
            return (String.IsNullOrEmpty(user) ? "" : user + "@") + host + ":" + profile.Port;
        }

        private void OpenStandaloneFiles(SessionProfile profile, RemoteFiles endpoint, SshAccess access)
        {
            OpenStandaloneFiles(profile, endpoint, access, null);
        }

        private void OpenStandaloneFiles(SessionProfile profile, RemoteFiles endpoint, SshAccess access, Action connected)
        {
            bool fromSsh = profile.Protocol == NetworkProtocol.Ssh;
            var pane = new FileTransferPane(endpoint, SshEndpoint(profile), fromSsh ? (NetworkProtocol?)null : profile.Protocol);
            pane.ConnectionVerified = connected;
            pane.ConnectionEstablished += delegate { RecordRecentConnection(profile); };
            string title = fromSsh ? profile.Name + " · 文件" : profile.Name;
            AddTab(new Workspace { FilePane = pane, Profile = profile, Access = access }, title, pane);
            pane.LoadDirectory();
        }

        private static string ConnectionDetails(Workspace workspace)
        {
            if (workspace == null) return "未打开会话";
            if (workspace.Serial != null) return workspace.Serial.ConnectionDetails;
            if (workspace.FilePane != null)
                return workspace.FilePane.ConnectionDetails;
            var process = workspace.Process;
            string state = workspace.Closing ? "正在断开" :
                workspace.AskingCredentials ? "等待认证信息" :
                workspace.PendingProfile != null ? "正在连接 " + SshEndpoint(workspace.PendingProfile) :
                workspace.WaitingForAutoReconnect ? "等待自动重连" :
                workspace.AutoReconnecting ? "正在自动重连" :
                workspace.Reconnecting || workspace.ManualReconnectAttempt ? "正在重新连接" :
                workspace.Fallback != null ? (String.IsNullOrEmpty(workspace.ConnectionError)
                    ? (workspace.EverConnected ? "已断开" : "未连接") : "连接失败") + " · 本地终端" :
                process.Finished ? (String.IsNullOrEmpty(process.Error) ? "已断开" : "连接失败") :
                process.Ready ? (workspace.Local ? "运行中" : "已连接") : (workspace.Local ? "正在启动" : "正在连接");
            return workspace.Local ? "本地终端  ·  " + state : workspace.Profile.ProtocolName + "  ·  " + SshEndpoint(workspace.Profile) + "  ·  " + state;
        }

        private static bool SameSshHost(SessionProfile previous, SessionProfile next)
        {
            return !previous.IsSerial && previous.Protocol == next.Protocol && previous.Port == next.Port &&
                String.Equals(previous.Host, next.Host, StringComparison.OrdinalIgnoreCase);
        }

        private void ApplyLastAuthentication(SessionProfile profile)
        {
            var history = LoadAuthenticationHistory();
            var previous = history.FirstOrDefault(item => SameSshHost(item, profile) &&
                (String.IsNullOrEmpty(profile.User) || item.User == profile.User));
            if (previous == null)
            {
                try
                {
                    previous = store.Load().Sessions.FirstOrDefault(item => SameSshHost(item, profile) &&
                        (String.IsNullOrEmpty(profile.User) || item.User == profile.User));
                }
                catch (Exception ex) { status.Text = "读取会话失败 · " + ex.Message; }
            }
            if (previous != null)
            {
                profile.User = previous.User;
                profile.KeyPath = previous.KeyPath;
                profile.KeyboardInteractive = previous.KeyboardInteractive;
            }
        }

        private SessionProfile[] LoadAuthenticationHistory()
        {
            try { return authHistory.Load(); }
            catch (Exception ex) { status.Text = "读取 SSH 认证历史失败 · " + ex.Message; return new SessionProfile[0]; }
        }

        private void RememberAuthentication(SessionProfile profile)
        {
            try
            {
                var recent = profile.CopyWithoutCredentials();
                recent.Folder = null;
                recent.SkipHostKeyPrompt = false;
                var previous = LoadAuthenticationHistory().Where(item => !(SameSshHost(item, profile) && item.User == profile.User)
                    && item.Id != profile.Id);
                authHistory.Save(new[] { recent }.Concat(previous).Take(100));
            }
            catch (Exception ex) { status.Text = "保存 SSH 认证历史失败 · " + ex.Message; }
        }
    }
}

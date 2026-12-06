using System.Drawing;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Renci.SshNet.Common;

namespace SuperTerm;

internal sealed partial class MainWindow
{
    private SshAccess CreateSshAccess(SessionProfile source, CancellationToken token,
        Func<SshTerminal> gateway = null)
    {
        var profile = source.Copy();
        if (string.IsNullOrEmpty(profile.User)) profile.User = Environment.UserName;
        string secret = string.IsNullOrEmpty(profile.KeyPath) ? profile.LoadPassword() : profile.LoadKeyPassphrase();
        if (!string.IsNullOrEmpty(profile.KeyPath) && !profile.KeyWithoutPassphrase && string.IsNullOrEmpty(secret))
        {
            try { using var key = PrivateKeyStore.Open(profile.KeyPath, ""); }
            catch (SshPassPhraseNullOrEmptyException)
            {
                secret = AskFromWorker(new[] { ("私钥口令", false) }, "SSH 私钥", profile.Name, "连接", token)?.First();
                if (secret == null) throw new OperationCanceledException(token);
            }
        }
        else if (string.IsNullOrEmpty(profile.KeyPath) && !profile.KeyboardInteractive && string.IsNullOrEmpty(secret))
        {
            secret = AskFromWorker(new[] { ("密码", false) }, "SSH 密码认证", profile.User + "@" + profile.Host, "连接", token)?.First();
            if (secret == null) throw new OperationCanceledException(token);
        }
        return new SshAccess(profile, secret,
            (endpoint, fingerprint) => AskFromWorker(Array.Empty<(string, bool)>(),
                "确认服务器指纹", endpoint + "\n" + fingerprint + (profile.MfaAccountId == Guid.Empty
                    ? "" : "\n\n已保存的 MFA 会话会记住核对过的指纹。"), "信任并连接", token) != null,
            (settings, challenge, cancel) =>
            {
                var prompts = challenge.Prompts.ToArray();
                string description = string.Join("\n", new[] { settings.MfaPromptNotice, challenge.Instruction }
                    .Where(line => !string.IsNullOrWhiteSpace(line)));
                var answers = AskFromWorker(prompts.Select(item => (item.Request, item.IsEchoed)).ToArray(),
                    "SSH 交互认证", description, "验证", cancel);
                if (answers == null) return false;
                for (int i = 0; i < prompts.Length; i++) prompts[i].Response = answers[i];
                return true;
            },
            (settings, remaining, cancel) => AskFromWorker(new[] { ("密码", false) }, "SSH 密码认证",
                $"认证失败，还可重试 {remaining} 次。", "重试", cancel)?.First(), gateway);
    }

    private string[] AskFromWorker((string Label, bool Echo)[] questions, string title, string description,
        string confirm, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var answer = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() =>
        {
            if (token.IsCancellationRequested || !IsVisible) { answer.TrySetResult(null); return; }
            try
            {
                var inputs = questions.Select(question => new TextBox
                {
                    PasswordChar = question.Echo ? '\0' : '●', MaxLength = 1024
                }).ToArray();
                var controls = new List<Control>();
                if (!string.IsNullOrEmpty(description))
                    controls.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap });
                controls.AddRange(inputs.Select((input, index) => ProfileRow(questions[index].Label, input)));
                var dialog = Dialog(title, controls.ToArray());
                if (questions.Any(question => question.Label.Contains("验证码") ||
                    question.Label.Contains("code", StringComparison.OrdinalIgnoreCase) || question.Label.Contains("mfa", StringComparison.OrdinalIgnoreCase)))
                    ((StackPanel)dialog.Content).Children.Add(Button("打开 MFA 验证器", ShowMfa));
                AddDialogActions(dialog, confirm, () =>
                {
                    answer.TrySetResult(inputs.Select(input => input.Text ?? "").ToArray());
                    dialog.Close();
                });
                var registration = token.Register(() => Dispatcher.UIThread.Post(() =>
                {
                    if (dialog.IsVisible) dialog.Close();
                }));
                dialog.Closed += (_, _) => { registration.Dispose(); answer.TrySetResult(null); };
                dialog.Show(this);
                inputs.FirstOrDefault()?.Focus();
            }
            catch (Exception error) { answer.TrySetException(error); }
        });
        return answer.Task.WaitAsync(token).GetAwaiter().GetResult();
    }

    private void OpenManagedSsh(SessionProfile profile, SshTerminal existing = null) => SafeAsync(async () =>
    {
        var (tab, surface) = AddTerminal(profile.Name);
        tabProfiles[tab] = profile.Copy();
        SetTabState(tab, TabState.Starting);
        var jump = new JumpServerSession();
        jumpSessions[tab] = jump;
        DragDrop.SetAllowDrop(surface, true);
        surface.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = preferences.TerminalDropUpload && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        });
        surface.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            var paths = e.DataTransfer.TryGetFiles()?.Select(file => file.TryGetLocalPath()).OfType<string>().Where(File.Exists).ToArray();
            if (preferences.TerminalDropUpload && paths?.Length > 0) { ActivatePane(tab); OpenActiveFiles(paths); }
        });
        var pending = new PendingSshConnection();
        connections.Add(tab, pending);
        surface.Feed("[正在连接 " + profile.Host + "]\r\n");
        int reconnectAttempts = 0;
        bool connectedBefore = false;
        await StartSession(existing);

        async Task StartSession(SshTerminal duplicateFrom = null)
        {
            try
            {
                using var access = duplicateFrom == null ? await Task.Run(() => CreateSshAccess(profile, pending.Token)) : null;
                nestedSsh.Remove(tab);
                string outputTail = "";
                if (!connections.TryGetValue(tab, out var current) || !ReferenceEquals(current, pending)) return;
                var session = duplicateFrom?.Duplicate() ?? new SshTerminal(access);
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
                ZmodemRequest shown = null;
                bool recorded = false;
                timer.Tick += async (_, _) =>
                {
                    if (!recorded && session.Authenticated)
                    {
                        recorded = true;
                        connectedBefore = true;
                        if (reconnectAttempts > 0) surface.Feed("[自动重连成功]\r\n");
                        reconnectAttempts = 0;
                        if (session.Ready) SetTabState(tab, TabState.Ready);
                        RecordRecent(profile);
                    }
                    string output = session.TakeOutput();
                    if (output.Length > 0)
                    {
                        var previousJumpTarget = jump.Target;
                        if (jump.Observe(output)) nestedSsh.Remove(tab);
                        else if (nestedSsh.TryGetValue(tab, out var target))
                        {
                            string combined = outputTail + output;
                            string host = target.Host;
                            if (new[] { $"Connection to {host} closed", $"Could not resolve hostname {host}:",
                                $"ssh: connect to host {host} port ", $"Connection closed by {host} port ",
                                $"Connection reset by {host} port ", $"{target.User}@{host}: Permission denied" }
                                .Any(notice => combined.Contains(notice, StringComparison.OrdinalIgnoreCase)))
                                nestedSsh.Remove(tab);
                            outputTail = combined.Length <= 512 ? combined : combined[^512..];
                        }
                        surface.Feed(output);
                        if (ActivePane == tab && !ReferenceEquals(previousJumpTarget, jump.Target))
                            UpdateConnectionInfo();
                    }
                    if (session.Zmodem is { } request && !ReferenceEquals(request, shown))
                    {
                        shown = request;
                        SelectZmodemFiles(request);
                    }
                    if (!session.Finished) return;
                    timer.Stop();
                    surface.Send = null;
                    surface.ResizeTerminal = null;
                    surface.Feed("\r\n[" + (session.Error ?? "SSH 已断开") + "]\r\n");
                    if (!session.CanRetryConnection || !(session.TransportLost || reconnectAttempts > 0) ||
                        reconnectAttempts >= Math.Clamp(preferences.AutoReconnectAttempts, 0, 10))
                    {
                        Finish();
                        return;
                    }
                    connections[tab] = pending;
                    reconnectAttempts++;
                    jump = new JumpServerSession();
                    jumpSessions[tab] = jump;
                    SetTabState(tab, TabState.Reconnecting);
                    int seconds = Math.Clamp(preferences.AutoReconnectSeconds, 1, 30);
                    surface.Feed($"[{seconds} 秒后自动重连，第 {reconnectAttempts} 次，按 Ctrl+C 取消]\r\n");
                    surface.Send = text => { if (text == "\x03") Finish(); };
                    try { await Task.Delay(TimeSpan.FromSeconds(seconds), pending.Token); }
                    catch (OperationCanceledException) { return; }
                    surface.Send = null;
                    await StartSession();
                };
                surface.Send = text =>
                {
                    if (!session.Ready) return;
                    if (text.EndsWith('\r') && session.Zmodem == null)
                    {
                        string command = (surface.ShellInput + text[..^1]).Trim();
                        if (command.StartsWith("ssh ", StringComparison.Ordinal) &&
                            command.IndexOfAny([';', '&', '|', '<', '>', '\r', '\n']) < 0)
                        {
                            try
                            {
                                var target = SessionProfile.ParseSsh(command);
                                if (target.User.Length == 0) target.User = profile.User;
                                nestedSsh[tab] = target;
                                outputTail = "";
                            }
                            catch (InvalidDataException) { }
                        }
                    }
                    session.Send(text);
                };
                surface.ResizeTerminal = (columns, rows) => session.Resize(new Size(columns, rows));
                session.Start(new Size(surface.Columns, surface.Rows));
                connections[tab] = new SshConnection(session, timer, pending);
                timer.Start();
            }
            catch (Exception error)
            {
                if (!connections.ContainsKey(tab)) return;
                Finish();
                surface.Feed("\r\n[" + (error is OperationCanceledException ? "已取消连接" : error.Message) + "]\r\n");
            }
        }

        void Finish()
        {
            if (!connections.Remove(tab)) return;
            surface.Send = null;
            pending.Dispose();
            SetTabState(tab, TabState.Disconnected);
            if (connectedBefore && surfaces.ContainsKey(tab))
            {
                surface.ReturnToLocalMode();
                surface.Feed("[已返回本地终端]\r\n");
                string shell = LocalShell();
                StartPty(tab, surface, shell, new[] { "-l" });
                if (ActivePane == tab) surface.Focus();
            }
        }
    });

    private async void SelectZmodemFiles(ZmodemRequest request)
    {
        try
        {
            if (request.Upload)
            {
                var files = await StorageProvider.OpenFilePickerAsync(new() { Title = "ZMODEM 上传", AllowMultiple = true });
                var paths = files.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray();
                if (paths.Length > 0) request.Selection = paths;
            }
            else
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "ZMODEM 下载位置" });
                if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) request.Selection = new[] { path };
            }
        }
        catch (Exception error) { status.Text = error.Message; }
        finally { if (request.Selection == null) request.Cancelled = true; }
    }

    private sealed class PendingSshConnection : IDisposable
    {
        private readonly CancellationTokenSource cancellation = new();
        public CancellationToken Token { get; }
        public PendingSshConnection() { Token = cancellation.Token; }
        public void Dispose()
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }
    }

    private sealed class SshConnection(SshTerminal session, DispatcherTimer timer, PendingSshConnection pending) : IDisposable
    {
        public SshTerminal Session => session;
        public void Dispose() { timer.Stop(); pending.Dispose(); session.Stop(); }
    }
}

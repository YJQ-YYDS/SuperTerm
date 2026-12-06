using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Renci.SshNet.Common;

namespace SuperTerm;

internal sealed partial class MainWindow
{
    private readonly Dictionary<TabItem, JumpServerSession> jumpSessions = new();
    private readonly Dictionary<TabItem, SessionProfile> nestedSsh = new();
    private readonly Dictionary<TabItem, FileTransferView> fileTransferViews = new();
    private LocalDrag<FileTransferDrag> fileTransferDrag;
    private sealed record FileTransferView(NetworkProtocol Protocol, Func<Task> Release);
    private sealed record FileTransferDrag(ListBox Source, FileRow Row);

    private void OpenActiveFiles(string[] upload = null, bool chooseRoute = false) => SafeAsync(async () =>
    {
        if (ActivePane is not TabItem tab || !tabProfiles.TryGetValue(tab, out var profile) || !profile.UsesSsh)
        {
            status.Text = "请先选中已连接的 SSH 会话，或在会话列表右击打开文件传输。";
            return;
        }
        var session = (connections.GetValueOrDefault(tab) as SshConnection)?.Session;
        var target = jumpSessions.GetValueOrDefault(tab)?.Target;
        if (session?.Ready != true) { status.Text = "SSH 尚未连接。"; return; }
        if (target != null)
        {
            var routes = upload == null
                ? new[] { "本机 ↔ 跳板服务器", $"本机 ↔ {target.Hostname}（经 JumpServer）", $"跳板服务器 ↔ {target.Hostname}" }
                : new[] { "本机 ↔ 跳板服务器", $"本机 ↔ {target.Hostname}（经 JumpServer）" };
            var route = Choices(routes, 1);
            var chooser = Dialog("选择文件传输目标", ProfileRow("已检测到", new TextBlock { Text = target.Account + "@" + target.Hostname }),
                ProfileRow("传输两端", route));
            int selected = -1;
            AddDialogActions(chooser, "打开", () => { selected = route.SelectedIndex; chooser.Close(); });
            await chooser.ShowDialog(this);
            if (selected < 0) return;
            if ((connections.GetValueOrDefault(tab) as SshConnection)?.Session != session || !session.Ready ||
                !ReferenceEquals(jumpSessions.GetValueOrDefault(tab)?.Target, target))
            {
                status.Text = "原 SSH 连接或跳转目标已变化，请重新打开文件传输。";
                return;
            }
            if (selected > 0)
            {
                var remote = new RemoteFiles(null, true).ReuseJumpServer(target, () => session);
                var gateway = selected == 2 ? new RemoteFiles(null, true).ReuseSftp(() => session, true) : null;
                ShowFiles(remote, null, NetworkProtocol.Sftp, target.Hostname, upload, null, gateway, profile.Name);
                return;
            }
        }
        else if (chooseRoute || nestedSsh.ContainsKey(tab))
        {
            var choice = await ChooseForwardedFiles(nestedSsh.GetValueOrDefault(tab), upload != null);
            if (choice.Route < 0) return;
            if (choice.Route > 0)
            {
                SshTerminal Gateway() => session.Ready &&
                    (connections.GetValueOrDefault(tab) as SshConnection)?.Session == session ? session : null;
                if (Gateway() == null) throw new IOException("原 SSH 连接已断开，请重新打开文件传输。");
                var cancel = new CancellationTokenSource();
                TransferAccess lease = null;
                try
                {
                    var access = await Task.Run(() => CreateSshAccess(choice.Profile, cancel.Token, () => session.Ready ? session : null));
                    lease = new TransferAccess(access, cancel);
                    if (Gateway() == null) throw new IOException("原 SSH 连接已断开，请重新打开文件传输。");
                    var right = new RemoteFiles(access, true).ReuseSftp(null);
                    var left = choice.Route == 2 ? new RemoteFiles(null, true).ReuseSftp(() => session, true) : null;
                    ShowFiles(right, lease, NetworkProtocol.Sftp, choice.Profile.Name, upload, null, left, profile.Name);
                    return;
                }
                catch
                {
                    if (lease == null) cancel.Dispose();
                    else lease.Dispose();
                    throw;
                }
            }
        }
        ShowFiles(new RemoteFiles(null, true).ReuseSftp(() => session, true), null, NetworkProtocol.Sftp, profile.Name, upload,
            target == null && !nestedSsh.ContainsKey(tab) ? surfaces.GetValueOrDefault(tab)?.RemoteWorkingDirectory : null);
    });

    private async Task<(int Route, SessionProfile Profile)> ChooseForwardedFiles(SessionProfile detected, bool uploading)
    {
        var routes = uploading
            ? new[] { "本机 ↔ 首台服务器", "本机 ↔ 目标服务器（经首台服务器转发）" }
            : new[] { "本机 ↔ 首台服务器", "本机 ↔ 目标服务器（经首台服务器转发）", "首台服务器 ↔ 目标服务器" };
        var route = Choices(routes, 1);
        var address = new TextBox { Text = detected?.ConnectionAddress(), Watermark = "用户名@主机地址 端口" };
        route.SelectionChanged += (_, _) => address.IsEnabled = route.SelectedIndex > 0;
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var dialog = Dialog("跳转后文件传输", ProfileRow("传输两端", route), ProfileRow("目标 SSH", address), message);
        (int Route, SessionProfile Profile) result = (-1, null);
        AddDialogActions(dialog, "连接", () =>
        {
            try
            {
                int selected = route.SelectedIndex;
                SessionProfile profile = null;
                if (selected > 0)
                {
                    profile = SessionProfile.ParseSsh("ssh " + address.Text);
                    var saved = store.Load().Sessions.FirstOrDefault(item => item.UsesSsh && item.Port == profile.Port &&
                        item.Host.Equals(profile.Host, StringComparison.OrdinalIgnoreCase) && item.User == profile.User);
                    profile = saved?.Copy() ?? profile;
                }
                result = (selected, profile);
                dialog.Close();
            }
            catch (InvalidDataException error) { message.Text = error.Message; }
        });
        await dialog.ShowDialog(this);
        return result;
    }

    private void ConnectFiles(SessionProfile profile) => SafeAsync(async () =>
    {
        var transport = profile.Protocol == NetworkProtocol.Ssh ? NetworkProtocol.Sftp : profile.Protocol;
        if (transport == NetworkProtocol.Ftp)
        {
            string password = profile.LoadPassword();
            if (!profile.UsesAnonymousFtp && string.IsNullOrEmpty(password)) password = await ReadPassword(this, "FTP 密码", "密码");
            if (password == null) return;
            ShowFiles(new RemoteFiles(profile, password), null, transport, profile.Name, null, null);
            return;
        }
        if (!profile.UsesSsh) return;
        var cancel = new CancellationTokenSource();
        TransferAccess lease = null;
        try
        {
            SshAccess access = await Task.Run(() => CreateSshAccess(profile, cancel.Token));
            lease = new TransferAccess(access, cancel);
            ShowFiles(new RemoteFiles(access, false).ReuseSftp(null), lease, transport, profile.Name, null, null);
        }
        catch
        {
            if (lease == null) cancel.Dispose();
            else lease.Dispose();
            throw;
        }
    });

    private sealed class TransferAccess(SshAccess access, CancellationTokenSource cancel) : IDisposable
    {
        private int released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) != 0) return;
            try { cancel.Cancel(); }
            finally
            {
                try { access.Dispose(); }
                finally { cancel.Dispose(); }
            }
        }
    }

    private void ShowFiles(RemoteFiles remote, IDisposable access, NetworkProtocol protocol, string caption,
        string[] initialUpload, string initialDirectory, RemoteFiles leftServer = null, string leftName = null)
    {
        AppDiagnostics.Write("正在构建文件传输标签");
        var tab = new TabItem { Tag = $"文件传输 · {caption}" };

        var localPath = new TextBox { Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
        if (leftServer != null) { localPath.Text = ""; localPath.Watermark = "跳板服务器目录"; }
        var serverPath = new TextBox { Text = initialDirectory ?? "", Watermark = "远端目录" };
        var local = new ListBox { SelectionMode = SelectionMode.Multiple };
        var server = new ListBox { SelectionMode = SelectionMode.Multiple };
        fileTransferDrag ??= new LocalDrag<FileTransferDrag>(this, Safe);
        foreach (var list in new[] { local, server })
        {
            list.ItemTemplate = new FuncDataTemplate<FileRow>((item, _) =>
            {
                if (item == null) return new TextBlock();
                var row = FileListRow(item);
                fileTransferDrag.BindSource(row, new FileTransferDrag(list, item), captureOnPress: true);
                return row;
            });
            list.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
            {
                Setters =
                {
                    new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                    new Setter(TemplatedControl.PaddingProperty, new Thickness(7, 2, 14, 2))
                }
            });
        }
        var localCount = new TextBlock { FontSize = 11 };
        var serverCount = new TextBlock { FontSize = 11 };
        var localFilter = new TextBox { Watermark = "筛选名称" };
        var serverFilter = new TextBox { Watermark = "筛选名称" };
        var localSort = new FileSort();
        var serverSort = new FileSort();
        FileRow[] localRows = [], remoteRows = [];
        var tasks = new ListBox { Height = 102, IsVisible = false };
        var queueToggle = new ToggleButton
        {
            Content = SessionHeader("传输队列", WorkspaceStyle.Icon(WorkspaceStyle.Folder), fontSize: 11), FontSize = 11, MinHeight = 25,
            MinWidth = 110, Padding = new Thickness(8, 2), HorizontalContentAlignment = HorizontalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Avalonia.Automation.AutomationProperties.SetName(queueToggle, "传输队列");
        queueToggle.IsCheckedChanged += (_, _) => tasks.IsVisible = queueToggle.IsChecked == true;
        var message = new TextBlock { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center };
        var lifetime = new CancellationTokenSource();
        var serial = new SemaphoreSlim(1);
        var jobs = new List<Task>();
        string directory = "";
        string localDirectory = localPath.Text ?? "";
        RemoteFile[] listed = Array.Empty<RemoteFile>();
        FileRow[] copiedRemote = Array.Empty<FileRow>(), copiedLocal = Array.Empty<FileRow>();
        bool closed = false;
        int localRead = 0;

        static string Summary(IEnumerable<FileRow> items)
        {
            var entries = items.ToArray();
            return $"{entries.Count(item => item.Directory)} 个目录   ·   {entries.Count(item => !item.Directory)} 个文件   ·   " +
                FileSize(entries.Where(item => !item.Directory && item.Length >= 0).Sum(item => (decimal)item.Length));
        }
        void RefreshFileList(ListBox list, TextBox search, FileSort sort, FileRow[] rows, TextBlock count)
        {
            string filter = search.Text?.Trim() ?? "";
            var result = rows.Where(row => row.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToArray();
            Array.Sort(result, sort.Compare);
            var selected = list.SelectedItems.OfType<FileRow>().Select(row => row.Path).ToHashSet(StringComparer.Ordinal);
            list.ItemsSource = result;
            foreach (var row in result.Where(row => selected.Contains(row.Path))) list.SelectedItems.Add(row);
            count.Text = filter.Length == 0 ? Summary(result) : $"{Summary(result)}   ·   共 {rows.Length} 项";
        }
        void RefreshLocalList() => RefreshFileList(local, localFilter, localSort, localRows, localCount);
        void RefreshRemoteList() => RefreshFileList(server, serverFilter, serverSort, remoteRows, serverCount);
        var localHeader = localSort.BuildHeader(() => Safe(RefreshLocalList));
        var serverHeader = serverSort.BuildHeader(() => Safe(RefreshRemoteList));
        localFilter.TextChanged += (_, _) => Safe(RefreshLocalList);
        serverFilter.TextChanged += (_, _) => Safe(RefreshRemoteList);
        void ReadLocal(string path) => SafeAsync(async () =>
        {
            if (closed) return;
            if (leftServer != null)
            {
                Queue("读取跳板服务器目录", (token, _) => ApplyLeftListing(path, token), reveal: false);
                return;
            }
            int request = ++localRead;
            var token = lifetime.Token;
            try
            {
                var entries = await Task.Run(() =>
                {
                    var rows = new List<FileRow>();
                    foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        long length = 0;
                        if (info is FileInfo file)
                        {
                            try { length = file.Length; }
                            catch (FileNotFoundException) { continue; }
                        }
                        bool link = (info.Attributes & FileAttributes.ReparsePoint) != 0;
                        rows.Add(new FileRow(info.Name, info.FullName, info is DirectoryInfo, length, null,
                            info.LastWriteTime, link));
                    }
                    return rows.ToArray();
                }, token);
                if (closed || request != localRead) return;
                localDirectory = Path.GetFullPath(path);
                localPath.Text = localDirectory;
                localRows = entries;
                RefreshLocalList();
                AppDiagnostics.Write("本机文件目录已显示");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                AppDiagnostics.Write("读取本机文件目录失败", error);
                if (!closed && request == localRead) message.Text = error.Message;
            }
        });

        async Task ApplyLeftListing(string path, CancellationToken token)
        {
            var listing = await Task.Run(() => leftServer.List(path, NetworkProtocol.Sftp, token), token);
            if (closed) return;
            localDirectory = listing.Path;
            localPath.Text = localDirectory;
            localRows = listing.Files.Select(file => new FileRow(file.Name, file.Path, file.Directory, file.Length, file)).ToArray();
            RefreshLocalList();
        }

        async Task ApplyListing(string path, CancellationToken cancel, bool uploadDestination = false)
        {
            var result = await Task.Run(() => uploadDestination && protocol == NetworkProtocol.Sftp
                ? remote.ListUploadDestination(path, cancel)
                : remote.List(path, protocol, cancel), cancel);
            if (closed) return;
            directory = result.Path;
            listed = result.Files;
            serverPath.Text = directory;
            remoteRows = listed.Select(file => new FileRow(file.Name, file.Path, file.Directory, file.Length, file)).ToArray();
            RefreshRemoteList();
            SetTabState(tab, TabState.Ready);
            AppDiagnostics.Write("远端文件目录已显示");
        }

        async Task OpenInitialRemote(CancellationToken token)
        {
            try
            {
                await ApplyListing(initialDirectory, token, uploadDestination: initialUpload != null);
            }
            catch (Exception error) when (initialUpload == null && !remote.IsJumpServer &&
                !string.IsNullOrWhiteSpace(initialDirectory) &&
                error is SftpPathNotFoundException or SftpPermissionDeniedException)
            {
                await ApplyListing(null, token);
            }
            catch (Exception error) when (CanRetryInitialListing(error, remote.IsJumpServer))
            {
                token.ThrowIfCancellationRequested();
                if (protocol is NetworkProtocol.Sftp or NetworkProtocol.Scp)
                    await Task.Run(() => remote.ReconnectSftp(token), token);
                await Task.Delay(350, token);
                await ApplyListing(initialDirectory, token, uploadDestination: initialUpload != null);
            }
        }

        void Queue(string label, Func<CancellationToken, Action<long, long>, Task> action, bool retryable = false, bool reveal = true)
        {
            if (closed) return;
            var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var text = new TextBlock { Text = label + " · 等待", FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var metrics = new TextBlock { FontSize = 11, Opacity = 0.72, TextTrimming = TextTrimming.CharacterEllipsis };
            var description = new StackPanel { Spacing = 2 };
            description.Children.Add(text);
            description.Children.Add(metrics);
            var progress = new ProgressBar { Minimum = 0, Maximum = 100, Width = 90, VerticalAlignment = VerticalAlignment.Center };
            var stop = TransferButton(Button("取消", cancel.Cancel));
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
            Add(row, description, 0); Add(row, progress, 1); Add(row, stop, 2);
            var context = new ContextMenu();
            var cancelItem = Item("取消此任务", cancel.Cancel);
            context.Items.Add(cancelItem);
            var retry = Item("重试任务", () =>
            {
                if (closed) return;
                Queue(label, action, retryable);
                tasks.Items.Remove(row);
            });
            retry.IsEnabled = false;
            if (retryable) context.Items.Add(retry);
            row.ContextMenu = context;
            tasks.Items.Insert(0, row);
            if (reveal) queueToggle.IsChecked = true;
            jobs.RemoveAll(job => job.IsCompleted);
            jobs.Add(Run());

            async Task Run()
            {
                try
                {
                    await serial.WaitAsync(cancel.Token);
                    try
                    {
                        text.Text = label + " · 进行中";
                        long started = Environment.TickCount64;
                        long last = 0;
                        await action(cancel.Token, (done, total) =>
                        {
                            long now = Environment.TickCount64;
                            if (done < total && now - last < 100) return;
                            last = now;
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (!stop.IsEnabled) return;
                                progress.Value = total > 0 ? Math.Clamp(done * 100d / total, 0, 100) : 0;
                                long elapsed = Math.Max(1, now - started);
                                string volume = total > 0 ? $"{FileSize(done)} / {FileSize(total)}" : FileSize(done);
                                metrics.Text = $"{volume}   ·   {FileSize(done * 1000m / elapsed)}/s   ·   {TimeSpan.FromMilliseconds(elapsed):g}";
                            });
                        });
                        text.Text = label + " · 完成";
                        progress.Value = 100;
                    }
                    finally { serial.Release(); }
                }
                catch (Exception error)
                {
                    bool cancelled = cancel.IsCancellationRequested || error is OperationCanceledException;
                    if (!cancelled) AppDiagnostics.Write("文件传输任务失败", error);
                    text.Text = label + (cancelled ? " · 已取消" : " · " + error.Message);
                    ToolTip.SetTip(text, text.Text);
                    if (!closed && !cancelled) message.Text = error.Message;
                    retry.IsEnabled = retryable && !closed;
                }
                finally { stop.IsEnabled = cancelItem.IsEnabled = false; cancel.Dispose(); }
            }
        }

        async Task<bool> Confirm(string text, string action, CancellationToken token = default)
        {
            if (closed || token.IsCancellationRequested) return false;
            var dialog = Dialog("文件传输", new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
            bool yes = false;
            AddDialogActions(dialog, action, () => { yes = true; dialog.Close(); });
            using var registration = token.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (dialog.IsVisible) dialog.Close();
            }));
            await dialog.ShowDialog(this);
            return yes && !token.IsCancellationRequested;
        }

        void Upload(IEnumerable<string> paths)
        {
            foreach (string original in paths)
            {
                string path = Path.TrimEndingDirectorySeparator(original);
                string name = Path.GetFileName(path);
                if (name.Length == 0) continue;
                string destination = directory;
                Queue("上传 " + name, async (token, progress) =>
                {
                    string targetDirectory = destination.Length == 0 ? directory : destination;
                    if (targetDirectory.Length == 0) throw new IOException("请先成功打开对端目录。");
                    if (Directory.Exists(path))
                    {
                        int skipped = await Task.Run(() => UploadDirectory(remote, path, targetDirectory, protocol, progress, token), token);
                        if (skipped > 0) message.Text = $"已跳过 {skipped} 个符号链接。";
                        if (targetDirectory == directory) await ApplyListing(directory, token);
                        return;
                    }
                    var comparison = protocol == NetworkProtocol.Ftp ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                    var current = targetDirectory == directory ? listed :
                        (await Task.Run(() => remote.List(targetDirectory, protocol, token), token)).Files;
                    var matches = current.Where(file => file.Name.Equals(name, comparison)).ToArray();
                    bool duplicate = matches.Length > 0;
                    if (matches.Any(item => item.Directory))
                        throw new IOException("对端目录已有同名项目。");
                    if (duplicate && !await Confirm($"覆盖对端的「{name}」？", "覆盖", token))
                        throw new OperationCanceledException("已跳过同名文件。");
                    await Task.Run(() => remote.Upload(new[] { path }, targetDirectory, protocol, progress, token, duplicate), token);
                    if (targetDirectory == directory) await ApplyListing(directory, token);
                }, retryable: true);
            }
        }

        void Download(FileRow item)
        {
            if (item.Remote.Link) { message.Text = "请先打开链接目标。"; return; }
            if (!ValidTransferName(item.Name)) { message.Text = "远端返回了无效文件名。"; return; }
            string destination = localDirectory;
            Queue("下载 " + item.Name, async (token, progress) =>
            {
                string path = Path.Combine(destination, item.Name);
                if (item.Directory)
                {
                    int skipped = await Task.Run(() => DownloadDirectory(remote, item.Remote, path, protocol, progress, token), token);
                    if (skipped > 0) message.Text = $"已跳过 {skipped} 个符号链接。";
                    if (localDirectory == destination) ReadLocal(destination);
                    return;
                }
                bool overwrite = File.Exists(path);
                if (overwrite && !await Confirm($"覆盖本机的「{item.Name}」？", "覆盖", token))
                    throw new OperationCanceledException("已跳过同名文件。");
                string staging = Path.Combine(destination, ".superterm-" + Guid.NewGuid().ToString("N") + ".part");
                try
                {
                    await Task.Run(() =>
                    {
                        using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write))
                            remote.Download(item.Path, stream, protocol, progress, token);
                        token.ThrowIfCancellationRequested();
                        File.Move(staging, path, overwrite);
                    }, token);
                }
                finally { File.Delete(staging); }
                if (localDirectory == destination) ReadLocal(destination);
            }, retryable: true);
        }

        void OpenRemote(string path) => Queue("读取对端目录", (token, _) => ApplyListing(path, token), retryable: true, reveal: false);
        string ParentRemote(string path) => path[..Math.Max(0, path.LastIndexOf('/'))] is { Length: > 0 } parent ? parent : "/";
        void Relay(FileRow item, bool toTarget)
        {
            string destination = toTarget ? directory : localDirectory;
            if (destination.Length == 0 || item.Remote == null) return;
            var source = toTarget ? leftServer : remote;
            var sink = toTarget ? remote : leftServer;
            Queue("复制 " + item.Name, async (token, progress) =>
            {
                await Task.Run(() => sink.CopyFrom(source, item.Remote, destination, progress, token), token);
                if (toTarget) await ApplyListing(directory, token);
                else await ApplyLeftListing(localDirectory, token);
            });
        }
        localPath.KeyDown += (_, e) => { if (e.Key == Key.Enter) ReadLocal(localPath.Text); };
        serverPath.KeyDown += (_, e) => { if (e.Key == Key.Enter) OpenRemote(serverPath.Text); };
        local.DoubleTapped += (_, _) => OpenSelected(local, leftServer, NetworkProtocol.Sftp, ReadLocal);
        server.DoubleTapped += (_, _) => OpenSelected(server, remote, protocol, OpenRemote);
        void UpLocal() => ReadLocal(leftServer == null ? Path.GetDirectoryName(localDirectory) ?? localDirectory : ParentRemote(localDirectory));
        void UpServer() => OpenRemote(ParentRemote(directory));
        void TransferRight(IEnumerable<FileRow> rows)
        {
            if (leftServer == null) Upload(rows.Select(item => item.Path));
            else foreach (var row in rows) Relay(row, true);
        }
        void CopyRight() => TransferRight(local.SelectedItems.OfType<FileRow>());
        void ChooseUpload() => SafeAsync(async () =>
        {
            if (directory.Length == 0) return;
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择要上传的文件", AllowMultiple = true
            });
            if (!closed) Upload(files.Select(file => file.TryGetLocalPath()).OfType<string>());
        });
        var sendRight = Button(leftServer == null ? "上传到服务器" : "复制到右侧", () =>
        {
            if (local.SelectedItems.Count > 0 || leftServer != null) CopyRight();
            else ChooseUpload();
        });
        void TransferLeft(IEnumerable<FileRow> rows)
        {
            foreach (var item in rows)
                if (leftServer == null) Download(item);
                else Relay(item, false);
        }
        void CopyLeft() => TransferLeft(server.SelectedItems.OfType<FileRow>());
        static FileRow[] DragRows(FileTransferDrag drag) => drag.Source.SelectedItems.Contains(drag.Row)
            ? drag.Source.SelectedItems.OfType<FileRow>().ToArray() : [drag.Row];
        fileTransferDrag.BindTarget(server, (drag, _) => drag.Source == local && directory.Length > 0,
            (drag, _) => TransferRight(DragRows(drag)));
        fileTransferDrag.BindTarget(local, (drag, _) => drag.Source == server && localDirectory.Length > 0,
            (drag, _) => TransferLeft(DragRows(drag)));
        var sendLeft = Button(leftServer == null ? "下载到本地" : "复制到左侧", CopyLeft);
        var serverMenu = new ContextMenu();
        serverMenu.Items.Add(Item("打开", () => OpenSelected(server, remote, protocol, OpenRemote)));
        serverMenu.Items.Add(Item(leftServer == null ? "下载" : "复制到左侧", CopyLeft));
        serverMenu.Items.Add(Item("新建目录…", () => ChangeRemote(null, true)));
        serverMenu.Items.Add(Item("新建空文件…", () => ChangeRemote(null, true, false)));
        var edit = Item("编辑文本…", () => EditSelected(server, remote, protocol));
        serverMenu.Items.Add(edit);
        void RemoteProperties() { if (server.SelectedItems.Count == 1 && server.SelectedItem is FileRow row) ShowFileProperties(row, remoteSide: true); }
        serverMenu.Items.Add(Item("属性…", RemoteProperties));
        var copyRemote = Item("复制", () => copiedRemote = server.SelectedItems.OfType<FileRow>().ToArray());
        var pasteRemote = Item("粘贴", () => PasteFiles(true));
        serverMenu.Items.Add(copyRemote);
        serverMenu.Items.Add(pasteRemote);
        void RenameRemote() { if (server.SelectedItems.Count == 1 && server.SelectedItem is FileRow item) ChangeRemote(item, false); }
        serverMenu.Items.Add(Item("重命名…", RenameRemote));
        void DeleteRemote() => SafeAsync(async () =>
        {
            var selection = server.SelectedItems.OfType<FileRow>().Select(row => row.Remote).ToArray();
            if (selection.Length == 0 || !await Confirm($"删除所选 {selection.Length} 个项目（包括子目录内容）？", "删除")) return;
            Queue("删除对端项目", async (token, _) =>
            {
                await Task.Run(() => { foreach (var item in selection) { token.ThrowIfCancellationRequested(); remote.Delete(item, protocol); } }, token);
                await ApplyListing(directory, token);
            });
        });
        serverMenu.Items.Add(Item("删除…", DeleteRemote));
        serverMenu.Opening += (_, _) =>
        {
            edit.IsEnabled = server.SelectedItems.Count == 1 && server.SelectedItem is FileRow { Directory: false, Link: false };
            copyRemote.IsEnabled = server.SelectedItems.Count > 0;
            pasteRemote.IsEnabled = directory.Length > 0 && copiedRemote.Length > 0;
        };
        server.ContextMenu = serverMenu;
        var localMenu = new ContextMenu();
        localMenu.Items.Add(Item("打开", () => OpenSelected(local, leftServer, NetworkProtocol.Sftp, ReadLocal)));
        var editLocal = Item("编辑文本…", () => EditSelected(local, leftServer, NetworkProtocol.Sftp));
        localMenu.Items.Add(editLocal);
        localMenu.Items.Add(Item(leftServer == null ? "上传" : "复制到右侧", CopyRight));
        localMenu.Items.Add(Item("新建目录…", () => ChangeLeft(null, true)));
        localMenu.Items.Add(Item("新建空文件…", () => ChangeLeft(null, false)));
        void RenameLocal() { if (local.SelectedItems.Count == 1 && local.SelectedItem is FileRow row) ChangeLeft(row, row.Directory); }
        localMenu.Items.Add(Item("重命名…", RenameLocal));
        void DeleteLocal() => SafeAsync(async () =>
        {
            var selected = local.SelectedItems.OfType<FileRow>().ToArray();
            if (selected.Length == 0 || !await Confirm($"删除所选 {selected.Length} 个项目（包括子目录内容）？", "删除")) return;
            Queue("删除左侧项目", async (token, _) =>
            {
                await Task.Run(() =>
                {
                    foreach (var row in selected)
                    {
                        token.ThrowIfCancellationRequested();
                        if (leftServer != null) leftServer.Delete(row.Remote, NetworkProtocol.Sftp);
                        else if (row.Directory)
                            Directory.Delete(row.Path, recursive: (File.GetAttributes(row.Path) & FileAttributes.ReparsePoint) == 0);
                        else File.Delete(row.Path);
                    }
                }, token);
                await RefreshLeft();
            });
        });
        localMenu.Items.Add(Item("删除…", DeleteLocal));
        void LocalProperties() { if (local.SelectedItems.Count == 1 && local.SelectedItem is FileRow row) ShowFileProperties(row, remoteSide: leftServer != null); }
        localMenu.Items.Add(Item("属性…", LocalProperties));
        var copyLocal = Item("复制", CopyLocal);
        var pasteLocal = Item("粘贴", () => PasteFiles(false));
        localMenu.Items.Add(copyLocal);
        localMenu.Items.Add(pasteLocal);
        localMenu.Opening += (_, _) =>
        {
            editLocal.IsEnabled = local.SelectedItems.Count == 1 && local.SelectedItem is FileRow { Directory: false, Link: false };
            copyLocal.IsEnabled = local.SelectedItems.Count > 0;
            pasteLocal.IsEnabled = localDirectory.Length > 0 && (leftServer == null || copiedLocal.Length > 0);
        };
        if (leftServer == null)
        {
            localMenu.Items.Add(Item("选择本机目录…", () => SafeAsync(async () =>
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择本机目录" });
                if (folders.FirstOrDefault()?.TryGetLocalPath() is { } folder) ReadLocal(folder);
            })));
            localMenu.Items.Add(Item("在 Finder 中打开目录", () => Safe(() => OpenWithMac(localDirectory))));
        }
        local.ContextMenu = localMenu;
        void ChangeLeft(FileRow item, bool folder) => SafeAsync(async () =>
        {
            string parent = localDirectory;
            var field = new TextBox { Text = item?.Name, Watermark = "名称" };
            var dialog = Dialog(item == null ? (folder ? "新建目录" : "新建空文件") : "重命名", field);
            string chosen = null;
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            ((StackPanel)dialog.Content).Children.Add(error);
            AddDialogActions(dialog, "保存", () =>
            {
                string name = field.Text?.Trim();
                if (!ValidTransferName(name) || name.Any(char.IsControl))
                {
                    error.Text = "请输入有效的名称。";
                    return;
                }
                chosen = name;
                dialog.Close();
            });
            await dialog.ShowDialog(this);
            if (chosen == null || parent.Length == 0 || chosen == item?.Name) return;
            Queue(item == null ? (folder ? "新建目录" : "新建空文件") : "重命名", async (token, _) =>
            {
                await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    if (leftServer != null)
                    {
                        if (item == null) leftServer.CreateEntry(parent, chosen, folder, NetworkProtocol.Sftp);
                        else leftServer.Rename(item.Remote, parent, chosen, NetworkProtocol.Sftp);
                        return;
                    }
                    string path = Path.Combine(parent, chosen);
                    if (File.Exists(path) || Directory.Exists(path)) throw new IOException("本机目录已有同名项目。");
                    if (item != null)
                    {
                        if (folder) Directory.Move(item.Path, path);
                        else File.Move(item.Path, path);
                    }
                    else if (folder) Directory.CreateDirectory(path);
                    else using (File.Open(path, FileMode.CreateNew)) { }
                }, token);
                await RefreshLeft();
            });
        });
        Task RefreshLeft()
        {
            if (leftServer != null) return ApplyLeftListing(localDirectory, lifetime.Token);
            ReadLocal(localDirectory);
            return Task.CompletedTask;
        }
        void CopyLocal() => SafeAsync(async () =>
        {
            var selection = local.SelectedItems.OfType<FileRow>().ToArray();
            if (selection.Length == 0) return;
            if (leftServer != null || Clipboard == null)
            {
                copiedLocal = selection;
                return;
            }
            var items = new List<IStorageItem>();
            foreach (var row in selection)
            {
                if (closed) return;
                IStorageItem item = row.Directory
                    ? await StorageProvider.TryGetFolderFromPathAsync(row.Path)
                    : await StorageProvider.TryGetFileFromPathAsync(row.Path);
                if (item != null) items.Add(item);
            }
            if (!closed && items.Count > 0)
            {
                await Clipboard.SetFilesAsync(items);
                message.Text = $"已复制 {items.Count} 项";
            }
        });

        void PasteFiles(bool remoteSide) => SafeAsync(async () =>
        {
            var rows = remoteSide ? copiedRemote : copiedLocal;
            var endpoint = remoteSide ? remote : leftServer;
            var transport = remoteSide ? protocol : NetworkProtocol.Sftp;
            string destination = remoteSide ? directory : localDirectory;
            if (destination.Length == 0) return;
            if (endpoint == null && Clipboard != null)
            {
                var items = await Clipboard.TryGetFilesAsync();
                rows = items?.Select(item => item.TryGetLocalPath()).OfType<string>()
                    .Select(path => new FileRow(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), path, false, 0, null))
                    .Where(row => !string.IsNullOrEmpty(row.Name)).ToArray() ?? Array.Empty<FileRow>();
                if (rows.Length == 0) message.Text = "剪贴板中没有文件或目录。";
            }
            foreach (var row in rows)
            {
                Queue("粘贴 " + row.Name, async (token, _) =>
                {
                    if (endpoint == null)
                        await Task.Run(() => CopyLocalEntry(row.Path, Path.Combine(destination, row.Name), token), token);
                    else await Task.Run(() => endpoint.Copy(row.Remote, destination, transport), token);
                    if (remoteSide && directory == destination) await ApplyListing(destination, token);
                    else if (!remoteSide && localDirectory == destination)
                    {
                        if (leftServer == null) ReadLocal(destination);
                        else await ApplyLeftListing(destination, token);
                    }
                });
            }
        });
        void BindFileKeys(ListBox list, RemoteFiles endpoint, NetworkProtocol transport, Action<string> browse,
            Action rename, Action transfer, Action delete, Action properties, Action copy, Action paste)
        {
            list.KeyDown += (_, e) =>
            {
                Action action = (e.KeyModifiers, e.Key) switch
                {
                    (KeyModifiers.None, Key.Enter) => () => OpenSelected(list, endpoint, transport, browse),
                    (KeyModifiers.None, Key.F2) => rename,
                    (KeyModifiers.None, Key.F5) => transfer,
                    (KeyModifiers.None, Key.F8) => delete,
                    (KeyModifiers.None, Key.F9) => properties,
                    (KeyModifiers.Shift, Key.F4) => () => EditSelected(list, endpoint, transport),
                    (var modifier, Key.C) when modifier == commandModifier => copy,
                    (var modifier, Key.V) when modifier == commandModifier => paste,
                    _ => null
                };
                if (action == null) return;
                e.Handled = true;
                action();
            };
        }
        BindFileKeys(local, leftServer, NetworkProtocol.Sftp, ReadLocal, RenameLocal, CopyRight, DeleteLocal, LocalProperties,
            CopyLocal, () => PasteFiles(false));
        BindFileKeys(server, remote, protocol, OpenRemote, RenameRemote, CopyLeft, DeleteRemote, RemoteProperties,
            () => copiedRemote = server.SelectedItems.OfType<FileRow>().ToArray(), () => PasteFiles(true));
        foreach (var list in new[] { local, server })
            list.AddHandler(PointerPressedEvent, (_, e) =>
            {
                if (e.GetCurrentPoint(list).Properties.PointerUpdateKind != PointerUpdateKind.RightButtonPressed ||
                    e.Source is not Avalonia.Visual visual ||
                    visual.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not FileRow item ||
                    list.SelectedItems.Contains(item)) return;
                list.SelectedItem = item;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        if (leftServer == null)
        {
            DragDrop.SetAllowDrop(server, true);
            server.AddHandler(DragDrop.DragOverEvent, (_, e) =>
            {
                e.DragEffects = directory.Length > 0 && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            });
            server.AddHandler(DragDrop.DropEvent, (_, e) =>
            {
                var files = e.DataTransfer.TryGetFiles()?.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray();
                if (directory.Length > 0 && files?.Length > 0) Upload(files);
                e.Handled = true;
            });
        }
        void ShowFileProperties(FileRow row, bool remoteSide) => SafeAsync(async () =>
        {
            var details = new List<Control>
            {
                ProfileRow("名称", new TextBlock { Text = row.Name, TextWrapping = TextWrapping.Wrap }),
                ProfileRow("位置", new TextBlock { Text = row.Path, TextWrapping = TextWrapping.Wrap }),
                ProfileRow("类型", new TextBlock { Text = row.Type }),
                ProfileRow("大小", new TextBlock { Text = row.Directory || row.Length < 0 ? "—" : $"{row.Length:N0} 字节" }),
                ProfileRow("修改时间", new TextBlock { Text = row.Modified?.ToString("yyyy-MM-dd HH:mm:ss") ?? "—" })
            };
            if (remoteSide && row.Remote is { } entry)
                foreach (var (label, value) in new[] { ("权限", entry.Permissions), ("所有者", entry.Owner), ("组", entry.Group), ("属性", entry.Attributes) })
                    if (!string.IsNullOrWhiteSpace(value)) details.Add(ProfileRow(label, new TextBlock { Text = value }));
            var properties = Dialog("文件属性", details.ToArray());
            ((StackPanel)properties.Content).Children.Add(Button("关闭", properties.Close));
            await ShowToolWindow(properties, this);
        });
        void OpenSelected(ListBox list, RemoteFiles endpoint, NetworkProtocol transport, Action<string> browse)
        {
            if (list.SelectedItems.Count != 1 || list.SelectedItem is not FileRow row) return;
            if (row.Directory) browse(row.Path);
            else if (endpoint == null) Safe(() => OpenWithMac(row.Path));
            else if (!row.Link && ValidTransferName(row.Name))
                Queue("预览 " + row.Name, async (token, progress) =>
                {
                    string folder = Path.Combine(Path.GetTempPath(), "SuperTerm", Guid.NewGuid().ToString("N"));
                    string copy = Path.Combine(folder, row.Name);
                    Directory.CreateDirectory(folder);
                    try
                    {
                        await Task.Run(() =>
                        {
                            using var file = new FileStream(copy, FileMode.CreateNew, FileAccess.Write);
                            endpoint.Download(row.Path, file, transport, progress, token);
                        }, token);
                        // Quick Look previews the staged copy without launching it as an application.
                        token.ThrowIfCancellationRequested();
                        var start = new System.Diagnostics.ProcessStartInfo("/usr/bin/qlmanage") { UseShellExecute = false };
                        start.ArgumentList.Add("-p");
                        start.ArgumentList.Add(copy);
                        var process = System.Diagnostics.Process.Start(start) ?? throw new IOException("无法打开快速查看。");
                        _ = CleanupPreviewAsync(process, copy, folder);
                    }
                    catch
                    {
                        RemovePreviewCopy(copy, folder);
                        throw;
                    }
                });
        }

        void EditSelected(ListBox list, RemoteFiles endpoint, NetworkProtocol transport)
        {
            if (list.SelectedItems.Count != 1 || list.SelectedItem is not FileRow { Directory: false, Link: false } row) return;
            byte[] ReadLocalText()
            {
                using var file = File.OpenRead(row.Path);
                using var buffer = new EditableFileBuffer();
                file.CopyTo(buffer);
                return buffer.ToArray();
            }
            Queue("读取文本 " + row.Name, async (token, progress) =>
            {
                byte[] original = await Task.Run(() =>
                {
                    if (endpoint == null) return ReadLocalText();
                    using var buffer = new EditableFileBuffer();
                    endpoint.Download(row.Path, buffer, transport, progress, token);
                    return buffer.ToArray();
                }, token);
                if (closed || token.IsCancellationRequested) return;
                var encoding = FileTextEncoding(original);
                byte[] preamble = encoding.GetPreamble();
                string content = encoding.GetString(original, preamble.Length, original.Length - preamble.Length);
                if (content.Contains('\0')) throw new InvalidDataException("只能编辑 UTF-8 或带 BOM 的 UTF-16 文本。");
                var field = new TextBox { Text = content, AcceptsReturn = true, Height = 300, TextWrapping = TextWrapping.NoWrap,
                    FontFamily = new FontFamily("Menlo,Consolas,monospace") };
                var editor = Dialog("编辑文件 · " + row.Name, field);
                editor.Width = 650;
                string next = null;
                AddDialogActions(editor, "保存", () => { next = field.Text ?? ""; editor.Close(); });
                using var closeOnCancel = token.Register(() => Dispatcher.UIThread.Post(() => { if (editor.IsVisible) editor.Close(); }));
                await editor.ShowDialog(this);
                if (next == null || next == content || closed) return;
                token.ThrowIfCancellationRequested();
                var result = preamble.Concat(encoding.GetBytes(next)).ToArray();
                if (result.Length > EditableFileBuffer.MaximumBytes) throw new InvalidDataException("保存的文本不能超过 2 MB。");
                await Task.Run(() =>
                {
                    if (endpoint != null) endpoint.SaveEdit(row.Remote, original, result, transport);
                    else
                    {
                        if ((File.GetAttributes(row.Path) & FileAttributes.ReparsePoint) != 0 ||
                            !original.SequenceEqual(ReadLocalText())) throw new IOException("本机文件已更改，请重新打开后再编辑。");
                        ProfileStore.WriteAtomically(row.Path, stream => stream.Write(result, 0, result.Length));
                    }
                }, token);
                if (endpoint == remote) await ApplyListing(directory, token);
                else await RefreshLeft();
            });
        }
        void ChangeRemote(FileRow item, bool create, bool folder = true) => SafeAsync(async () =>
        {
            var name = new TextBox { Text = item?.Name, Watermark = "名称" };
            var dialog = Dialog(create ? (folder ? "新建远端目录" : "新建远端空文件") : "重命名远端项目", name);
            string chosen = null;
            AddDialogActions(dialog, "保存", () => { chosen = name.Text?.Trim(); dialog.Close(); });
            await dialog.ShowDialog(this);
            if (string.IsNullOrEmpty(chosen) || chosen is "." or ".." || chosen.Contains('/') || chosen.Any(char.IsControl)) return;
            string parent = directory;
            Queue(create ? (folder ? "新建目录" : "新建空文件") : "重命名", async (token, _) =>
            {
                await Task.Run(() =>
                {
                    if (create) remote.CreateEntry(parent, chosen, folder, protocol);
                    else remote.Rename(item.Remote, parent, chosen, protocol);
                }, token);
                await ApplyListing(directory, token);
            });
        });

        var panels = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
        Add(panels, TransferPane(leftServer == null ? "本地" : leftName, localPath, ReadLocal, UpLocal,
            () => ReadLocal(localDirectory), sendRight, NewFileButton(folder => ChangeLeft(null, folder)),
            local, localCount, localFilter, localHeader), 0);
        Add(panels, new GridSplitter { ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent }, 1);
        Add(panels, TransferPane("服务器", serverPath, OpenRemote, UpServer, () => OpenRemote(directory),
            sendLeft, NewFileButton(folder => ChangeRemote(null, true, folder)),
            server, serverCount, serverFilter, serverHeader), 2);
        var connection = new StackPanel { Spacing = 3, Margin = new Thickness(2, 0, 2, 5) };
        connection.Children.Add(new TextBlock { Text = caption, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        var protocolLabel = new Border { Padding = new Thickness(8, 3), CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1), BorderBrush = WorkspaceStyle.Border(ActualThemeVariant == ThemeVariant.Dark),
            Child = new TextBlock { Text = protocol.ToString().ToUpperInvariant(), FontSize = 11 } };
        tools.Children.Add(protocolLabel);
        if (leftServer == null) tools.Children.Add(TransferButton(Button("选择文件上传…", ChooseUpload)));
        connection.Children.Add(tools);
        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6,
            Margin = new Thickness(2, 5, 2, 0) };
        Add(footer, message, 0);
        Add(footer, queueToggle, 1);
        var root = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(connection, Dock.Top); root.Children.Add(connection);
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        DockPanel.SetDock(tasks, Dock.Bottom); root.Children.Add(tasks);
        root.Children.Add(panels);
        async Task Release()
        {
            if (closed) return;
            closed = true;
            try
            {
                lifetime.Cancel();
                await Task.WhenAll(jobs.ToArray());
            }
            finally
            {
                try { remote.CloseSftp(); }
                finally
                {
                    try { leftServer?.CloseSftp(); }
                    finally
                    {
                        try { access?.Dispose(); }
                        finally { lifetime.Dispose(); serial.Dispose(); }
                    }
                }
            }
        }
        try
        {
            AppDiagnostics.Write("正在打开文件传输标签");
            terminalViews.Add(tab, root);
            fileTransferViews.Add(tab, new FileTransferView(protocol, Release));
            tabs.Items.Add(tab);
            ActivatePane(tab);
            AppDiagnostics.Write("文件传输标签已打开");
            Dispatcher.UIThread.Post(() => Safe(() =>
            {
                if (closed) return;
                serverCount.Text = "正在读取对端目录…";
                Queue(initialUpload == null ? "读取对端目录" : "读取上传目录",
                    async (token, _) =>
                    {
                        try { await OpenInitialRemote(token); }
                        catch
                        {
                            if (!closed && directory.Length == 0)
                                serverCount.Text = token.IsCancellationRequested ? "已取消读取对端目录" : "未能读取对端目录";
                            throw;
                        }
                    }, retryable: true, reveal: false);
                ReadLocal(localDirectory);
                if (initialUpload != null) Upload(initialUpload);
            }));
        }
        catch
        {
            if (tabs.Items.Contains(tab)) CloseTab(tab);
            else
            {
                terminalViews.Remove(tab);
                fileTransferViews.Remove(tab);
                SafeAsync(Release);
            }
            throw;
        }
    }

    private static bool CanRetryInitialListing(Exception error, bool jumpServer)
    {
        while (error is IOException { InnerException: { } cause }) error = cause;
        return error is SshConnectionException or SshOperationTimeoutException or System.Net.Sockets.SocketException ||
            error is System.Net.WebException { Status: System.Net.WebExceptionStatus.Timeout or
                System.Net.WebExceptionStatus.ConnectionClosed or System.Net.WebExceptionStatus.ReceiveFailure } ||
            error.GetType() == typeof(SftpException) || (jumpServer && error is SftpPathNotFoundException);
    }

    private static System.Text.Encoding FileTextEncoding(byte[] bytes)
    {
        if (bytes is [0xff, 0xfe, ..]) return new System.Text.UnicodeEncoding(false, true, true);
        if (bytes is [0xfe, 0xff, ..]) return new System.Text.UnicodeEncoding(true, true, true);
        return new System.Text.UTF8Encoding(bytes.AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble), true);
    }

    private static async Task CleanupPreviewAsync(System.Diagnostics.Process process, string copy, string folder)
    {
        using (process)
        {
            try { await process.WaitForExitAsync().ConfigureAwait(false); }
            catch (InvalidOperationException error) { AppDiagnostics.Write("等待快速查看结束失败", error); }
            finally { RemovePreviewCopy(copy, folder); }
        }
    }

    private static void RemovePreviewCopy(string copy, string folder)
    {
        try
        {
            File.Delete(copy);
            Directory.Delete(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppDiagnostics.Write("清理文件预览副本失败", error);
        }
    }

    private static Button NewFileButton(Action<bool> create)
    {
        var button = Button("新建 ▾", () => { });
        var menu = new MenuFlyout();
        menu.Items.Add(Item("目录…", () => create(true)));
        menu.Items.Add(Item("空文件…", () => create(false)));
        button.Flyout = menu;
        return button;
    }

    private static Button TransferButton(Button button)
    {
        button.Classes.Add("compact-toolbar");
        button.FontSize = 11;
        button.MinHeight = 24;
        return button;
    }

    private static Control TransferPane(string name, TextBox path, Action<string> browse, Action up, Action refresh,
        Button transfer, Button create, ListBox list,
        TextBlock summary, TextBox filter, Grid columns)
    {
        var pane = new DockPanel { Margin = new Thickness(2) };
        var header = new StackPanel { Spacing = 3, Margin = new Thickness(0, 0, 0, 3) };
        var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 4 };
        Add(heading, new TextBlock { Text = name, FontSize = 11, FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, 0);
        Add(heading, TransferButton(transfer), 1);
        Add(heading, TransferButton(create), 2);
        header.Children.Add(heading);
        var pathRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), ColumnSpacing = 4 };
        foreach (var field in new[] { path, filter })
        {
            field.Classes.Add("workspace-input");
            field.FontSize = 11;
            field.MinHeight = 24;
            field.Padding = new Thickness(6, 2);
        }
        Add(pathRow, path, 0);
        Add(pathRow, TransferButton(IconButton(WorkspaceStyle.ChevronUp, "上一级", up)), 1);
        Add(pathRow, TransferButton(IconButton(WorkspaceStyle.Refresh, "刷新目录", refresh)), 2);
        Add(pathRow, TransferButton(Button("转到", () => browse(path.Text))), 3);
        header.Children.Add(pathRow);
        var filterBar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 4 };
        Add(filterBar, new TextBlock { Text = "筛选", FontSize = 11, VerticalAlignment = VerticalAlignment.Center }, 0);
        Add(filterBar, filter, 1);
        var clear = TransferButton(IconButton(WorkspaceStyle.Close, "清空筛选", filter.Clear));
        clear.IsEnabled = !string.IsNullOrEmpty(filter.Text);
        filter.TextChanged += (_, _) => clear.IsEnabled = !string.IsNullOrEmpty(filter.Text);
        Add(filterBar, clear, 2);
        header.Children.Add(filterBar);
        header.Children.Add(columns);
        DockPanel.SetDock(header, Dock.Top); pane.Children.Add(header);
        DockPanel.SetDock(summary, Dock.Bottom); pane.Children.Add(summary);
        pane.Children.Add(list);
        return pane;
    }

    private sealed record FileRow(string Name, string Path, bool Directory, long Length, RemoteFile Remote,
        DateTime? LocalModified = null, bool LocalLink = false)
    {
        public bool Link => Remote?.Link ?? LocalLink;
        public DateTime? Modified => Remote?.Modified is { } timestamp
            ? timestamp.Kind == DateTimeKind.Utc ? timestamp.ToLocalTime() : timestamp
            : LocalModified;
        public string Type => Remote?.Type ?? (Link ? "链接" : Directory ? "目录" :
            System.IO.Path.GetExtension(Name) is { Length: > 1 } extension && extension.Length < Name.Length
                ? extension[1..].ToUpperInvariant() + " 文件" : "文件");
        public override string ToString() => Name;
    }

    private static void CopyLocalEntry(string source, string destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var attributes = File.GetAttributes(source);
        if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("请打开链接目标后再复制。");
        if ((attributes & FileAttributes.Directory) == 0)
        {
            File.Copy(source, destination, overwrite: false);
            return;
        }
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("当前目录已有同名项目。");
        var directory = new DirectoryInfo(Path.GetDirectoryName(destination));
        string sourcePath = Path.GetFullPath(source);
        while (directory != null)
        {
            if (string.Equals(directory.FullName, sourcePath, StringComparison.OrdinalIgnoreCase))
                throw new IOException("不能将目录复制到自身的子目录。");
            var realPath = directory.ResolveLinkTarget(returnFinalTarget: true);
            directory = realPath == null ? directory.Parent : new DirectoryInfo(realPath.FullName);
        }
        var children = Directory.GetFileSystemEntries(source);
        Directory.CreateDirectory(destination);
        foreach (string child in children)
            CopyLocalEntry(child, Path.Combine(destination, Path.GetFileName(child)), token);
    }
}

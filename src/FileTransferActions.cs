using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;
using Renci.SshNet.Common;

namespace SuperTerm
{
    internal sealed partial class FileTransferPane
    {
        private RemoteFile[] copiedRemote = new RemoteFile[0];
        private NetworkProtocol copiedProtocol;

        private static bool IsConnectionFailure(Exception error)
        {
            var ftp = error as WebException;
            var response = ftp == null ? null : ftp.Response as FtpWebResponse;
            return error is SocketException || error is SshConnectionException || error is SshAuthenticationException ||
                error is SshOperationTimeoutException ||
                (ftp != null && (ftp.Status != WebExceptionStatus.ProtocolError ||
                    (response != null && (response.StatusCode == FtpStatusCode.NotLoggedIn || response.StatusCode == FtpStatusCode.ServiceNotAvailable))));
        }

        private void BindFileMenu(ListView list, bool server)
        {
            var menu = Ui.FieldMenu(false);
            list.ContextMenuStrip = menu;
            list.Disposed += delegate { menu.Dispose(); };
            list.MouseDown += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button != MouseButtons.Right) return;
                var item = list.GetItemAt(args.X, args.Y);
                if (item == null || !item.Selected)
                    foreach (ListViewItem selected in list.SelectedItems.Cast<ListViewItem>().ToArray()) selected.Selected = false;
                if (item != null) { item.Selected = true; item.Focused = true; }
            };
            var open = FileItem(menu, "打开", Keys.None, () => OpenEntry(server, false));
            var edit = FileItem(menu, "编辑…", Keys.Shift | Keys.F4, () => OpenEntry(server, true));
            var transfer = FileItem(menu, server ? "下载" : "上传", Keys.F5, () => TransferSelected(server));
            menu.Items.Add(new ToolStripSeparator());
            var delete = FileItem(menu, "删除…", Keys.F8, () => DeleteEntries(server));
            var rename = FileItem(menu, "重命名…", Keys.F2, () => RenameEntry(server));
            var copy = FileItem(menu, "复制", Keys.Control | Keys.C, () => CopyEntries(server));
            var paste = FileItem(menu, "粘贴", Keys.Control | Keys.V, () => PasteEntries(server));
            menu.Items.Add(new ToolStripSeparator());
            var properties = FileItem(menu, "属性…", Keys.F9, () => ShowEntryProperties(server));
            if (server)
                FileItem(menu, "清理预览副本…", Keys.None, async () => await CleanPreviewCopies());
            menu.Opening += delegate
            {
                bool ready = !closing && (!server || (remoteConnected && !busy));
                var selected = SelectedEntries(server);
                bool single = ready && selected.Length == 1;
                open.Enabled = properties.Enabled = rename.Enabled = single;
                edit.Enabled = single && !selected[0].Directory && !selected[0].Link;
                delete.Enabled = copy.Enabled = ready && selected.Length != 0;
                transfer.Enabled = !closing && remoteConnected && current != null && localDirectory != null && selected.Length != 0;
                paste.Enabled = ready && (server ? copiedRemote.Length != 0 && copiedProtocol == SelectedProtocol : localDirectory != null);
            };
        }

        private static ToolStripMenuItem FileItem(ContextMenuStrip menu, string text, Keys shortcut, Action action)
        {
            var item = new ToolStripMenuItem(text) { ShortcutKeys = shortcut };
            item.Click += delegate { action(); };
            menu.Items.Add(item);
            return item;
        }

        private RemoteFile[] SelectedEntries(bool server)
        {
            var selected = (server ? files : localList).SelectedItems.Cast<ListViewItem>();
            return selected.Select(item => (RemoteFile)item.Tag).ToArray();
        }

        private async void OpenEntry(bool server, bool edit)
        {
            var selected = SelectedEntries(server);
            if (selected.Length != 1 || closing || (server && busy)) return;
            var item = selected[0];
            if (item.Directory)
            {
                if (server) await Browse(item.Path);
                else BrowseLocal(item.Path);
                return;
            }

            try
            {
                if (!server && !edit)
                {
                    using (Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true })) { }
                    return;
                }
                if (server && !edit)
                {
                    await OpenRemoteFile(item);
                    return;
                }

                byte[] original = null;
                var transport = SelectedProtocol;
                string directory = current;
                if (server)
                    await Run("正在打开文件…", delegate
                    {
                        using (var content = new EditableFileBuffer())
                        {
                            remote.Download(item.Path, content, transport);
                            return content.ToArray();
                        }
                    }, result => { original = result; status.Text = "已读取 " + item.Name; });
                else original = ReadEditableFile(item.Path);

                if (original == null || closing || IsDisposed) return;
                byte[] changed;
                using (var editor = new FileTextWindow(item.Name, original, edit))
                {
                    if (editor.ShowDialog(this) != DialogResult.OK || closing) return;
                    changed = editor.GetBytes();
                }
                if (original.SequenceEqual(changed)) return;

                if (server)
                    await ChangeRemote("正在保存文件…", directory, transport, () => remote.SaveEdit(item, original, changed, transport));
                else
                    ChangeLocal("正在保存文件…", localDirectory, delegate
                    {
                        if (!original.SequenceEqual(ReadEditableFile(item.Path)))
                            throw new IOException("本地文件已更改，请重新打开后再编辑。");
                        ProfileStore.WriteAtomically(item.Path, stream => stream.Write(changed, 0, changed.Length));
                    });
            }
            catch (Exception error) { ShowError(error); }
        }

        private Task OpenRemoteFile(RemoteFile item)
        {
            var transport = SelectedProtocol;
            return Run("正在下载供查看…", () => StageRemoteFile(item, transport), path =>
            {
                try
                {
                    using (Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })) { }
                    status.Text = "已打开下载的副本";
                }
                catch (Exception error) { ShowError(error); }
            });
        }

        private string StageRemoteFile(RemoteFile item, NetworkProtocol transport)
        {
            string folder = Path.Combine(PreviewRoot, Guid.NewGuid().ToString("N"));
            string path = Path.Combine(folder, SafeFileName(item.Name));
            Directory.CreateDirectory(folder);
            try
            {
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) remote.Download(item.Path, file, transport);
                using (var zone = CreateFile(path + ":Zone.Identifier", 0x40000000, 1, IntPtr.Zero, 2, 0, IntPtr.Zero))
                {
                    if (zone.IsInvalid) throw new Win32Exception();
                    using (var stream = new FileStream(zone, FileAccess.Write))
                    {
                        var marker = Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
                        stream.Write(marker, 0, marker.Length);
                    }
                }
                return path;
            }
            catch
            {
                if (File.Exists(path)) File.Delete(path);
                Directory.Delete(folder);
                throw;
            }
        }

        private static string PreviewRoot { get { return Path.Combine(Path.GetTempPath(), "SuperTerm", "Open"); } }

        private async Task CleanPreviewCopies()
        {
            if (MessageBox.Show(this, "请先关闭打开的预览文件。是否清理临时预览副本？", "清理预览副本",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try
            {
                var counts = await Task.Run(() => RemovePreviewCopies(PreviewRoot));
                if (!IsDisposed && !closing)
                {
                    status.ForeColor = Ui.Muted;
                    status.Text = idleText = "已清理 " + counts.Item1 + " 个预览副本" +
                        (counts.Item2 == 0 ? "" : " · 跳过 " + counts.Item2 + " 个正在使用或无法清理的目录");
                }
            }
            catch (Exception error) { if (!IsDisposed && !closing) ShowError(error); }
        }

        internal static Tuple<int, int> RemovePreviewCopies(string path)
        {
            var root = new DirectoryInfo(path);
            if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0 ||
                (root.Parent.Attributes & FileAttributes.ReparsePoint) != 0) return Tuple.Create(0, 0);
            int removed = 0, skipped = 0;
            foreach (var directory in root.EnumerateDirectories())
            {
                Guid id;
                if (!Guid.TryParseExact(directory.Name, "N", out id) || (directory.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                try
                {
                    var entries = directory.GetFileSystemInfos();
                    if (entries.Length != 1 || !(entries[0] is FileInfo) ||
                        (entries[0].Attributes & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
                    string file = entries[0].FullName;
                    using (var marked = CreateFile(file + ":Zone.Identifier", 0x80000000, 1, IntPtr.Zero, 3, 0, IntPtr.Zero))
                        if (marked.IsInvalid) { skipped++; continue; }
                    using (var unlocked = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                    File.Delete(file);
                    directory.Delete();
                    removed++;
                }
                catch (IOException) { skipped++; }
                catch (UnauthorizedAccessException) { skipped++; }
            }
            return Tuple.Create(removed, skipped);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint sharing, IntPtr security,
            uint creation, uint attributes, IntPtr template);

        private static byte[] ReadEditableFile(string path)
        {
            using (var input = File.OpenRead(path))
            using (var buffer = new EditableFileBuffer())
            {
                input.CopyTo(buffer);
                return buffer.ToArray();
            }
        }

        private async void RenameEntry(bool server)
        {
            var selection = SelectedEntries(server);
            if (selection.Length != 1 || closing || (server && busy)) return;
            var item = selection[0];
            string directory = server ? current : localDirectory;
            string name;
            using (var input = new TextBox { Text = item.Name, MaxLength = 255, AccessibleName = "新名称" })
            using (var prompt = new FolderDialog("重命名", item.Path, new DialogField(input), "保存"))
            {
                prompt.Shown += delegate { input.Focus(); input.SelectAll(); };
                prompt.Submit = () => ValidateEntryName(input.Text, server, prompt);
                if (prompt.ShowDialog(this) != DialogResult.OK || closing || input.Text == item.Name) return;
                name = input.Text;
            }

            if (server)
            {
                var transport = SelectedProtocol;
                await ChangeRemote("正在重命名…", directory, transport, () => remote.Rename(item, directory, name, transport));
            }
            else
                ChangeLocal("正在重命名…", directory, delegate
                {
                    string target = Path.Combine(directory, name);
                    if (item.Directory) Directory.Move(item.Path, target);
                    else File.Move(item.Path, target);
                });
        }

        private async void DeleteEntries(bool server)
        {
            var selection = SelectedEntries(server);
            if (selection.Length == 0 || closing || (server && busy)) return;
            string display = selection.Length == 1 ? selection[0].Path : selection.Length + " 个选中项目";
            if (MessageBox.Show(this, "删除 " + display + "？\r\n选中的目录及其内容将一并删除。", "确认删除",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            if (server)
            {
                var transport = SelectedProtocol;
                await ChangeRemote("正在删除…", current, transport, delegate
                {
                    foreach (var item in selection) remote.Delete(item, transport);
                });
            }
            else ChangeLocal("正在删除…", localDirectory, delegate
            {
                foreach (var item in selection) DeleteLocal(item.Path);
            });
        }

        private static void DeleteLocal(string path)
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) == 0) { File.Delete(path); return; }
            if ((attributes & FileAttributes.ReparsePoint) == 0)
                foreach (string child in Directory.EnumerateFileSystemEntries(path)) DeleteLocal(child);
            Directory.Delete(path);
        }

        private void CopyEntries(bool server)
        {
            var selection = SelectedEntries(server);
            if (selection.Length == 0 || closing) return;
            if (server)
            {
                copiedRemote = selection;
                copiedProtocol = SelectedProtocol;
            }
            else
            {
                try
                {
                    var paths = new StringCollection();
                    paths.AddRange(selection.Select(item => item.Path).ToArray());
                    Clipboard.SetFileDropList(paths);
                }
                catch (Exception error) { ShowError(error); return; }
            }
            status.ForeColor = Ui.Muted;
            status.Text = idleText = "已复制 " + selection.Length + " 项";
        }

        private async void PasteEntries(bool server)
        {
            if (closing || (server && busy)) return;
            if (server)
            {
                var transport = SelectedProtocol;
                if (copiedRemote.Length == 0 || copiedProtocol != transport || current == null) return;
                string directory = current;
                var copied = copiedRemote;
                await ChangeRemote("正在复制…", directory, transport, delegate
                {
                    foreach (var item in copied) remote.Copy(item, directory, transport);
                });
            }
            else
            {
                string directory = localDirectory;
                if (directory == null) return;
                try
                {
                    var paths = Clipboard.GetFileDropList().Cast<string>().ToArray();
                    if (paths.Length == 0) { status.Text = idleText = "剪贴板中没有文件或目录。"; return; }
                    ChangeLocal("正在复制…", directory, delegate
                    {
                        foreach (var path in paths)
                            CopyLocal(path, Path.Combine(directory, Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar))));
                    });
                }
                catch (Exception error) { ShowError(error); }
            }
        }

        private static void CopyLocal(string source, string target)
        {
            var attributes = File.GetAttributes(source);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("请选择链接指向的文件或目录。");
            if ((attributes & FileAttributes.Directory) == 0) { File.Copy(source, target); return; }
            if (Path.GetFullPath(target).StartsWith(Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase)) throw new IOException("不能将目录复制到自身的子目录。");
            if (Directory.Exists(target) || File.Exists(target)) throw new IOException("目标目录已有同名文件或目录。");
            Directory.CreateDirectory(target);
            foreach (var child in Directory.EnumerateFileSystemEntries(source))
                CopyLocal(child, Path.Combine(target, Path.GetFileName(child)));
        }

        private async void TransferSelected(bool server)
        {
            var selection = SelectedEntries(server);
            if (selection.Length == 0 || closing || current == null || localDirectory == null) return;
            if (leftRemote != null) await Relay(selection, !server);
            else if (server) await Download(selection);
            else await Upload(selection.Select(item => item.Path).ToArray(), true);
        }

        private void DownloadFolder(RemoteFile item, string destination, NetworkProtocol transport, TransferJob job)
        {
            if (item.Link) throw new IOException("请选择目录链接指向的目录。");
            string staging = LocalDownloadPath(Path.Combine(Path.GetDirectoryName(destination), FolderTransferName()));
            destination = LocalDownloadPath(destination);
            if (Directory.Exists(destination) || File.Exists(destination))
                throw new IOException("本地目录已有同名文件或目录。");
            Directory.CreateDirectory(staging);
            try
            {
                DownloadFolderContents(item, staging, transport, job);
                job.Cancellation.ThrowIfCancellationRequested();
                Directory.Move(staging, destination);
            }
            finally
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private void DownloadFolderContents(RemoteFile item, string directory, NetworkProtocol transport, TransferJob job)
        {
            foreach (var child in remote.List(item.Path, transport, job.Cancellation).Files)
                DownloadTree(child, directory, transport, job);
        }

        private void DownloadTree(RemoteFile item, string directory, NetworkProtocol transport, TransferJob job)
        {
            job.Cancellation.ThrowIfCancellationRequested();
            if (item.Link) { job.SkipLink(item.Path); return; }
            string path = LocalDownloadPath(Path.Combine(directory, SafeFileName(item.Name)));
            if (item.Directory)
            {
                if (Directory.Exists(path) || File.Exists(path)) throw new IOException("本地目录已有同名文件或目录。");
                Directory.CreateDirectory(path);
                DownloadFolderContents(item, path, transport, job);
            }
            else
            {
                string temporary = LocalDownloadTemporaryPath(directory);
                try
                {
                    using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                    {
                        var progress = job.FileProgress(true);
                        remote.Download(item.Path, output, transport, progress, job.Cancellation);
                        progress(output.Length, -1);
                    }
                    job.Cancellation.ThrowIfCancellationRequested();
                    File.Move(temporary, path);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
        }

        private void UploadFolder(string source, string directory, NetworkProtocol transport, TransferJob job)
        {
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("请选择目录链接指向的目录。");
            string name = Path.GetFileName(source);
            if (remote.List(directory, transport, job.Cancellation).Files.Any(item => String.Equals(item.Name, name,
                transport == NetworkProtocol.Ftp ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
                throw new IOException("对端目录已有同名文件或目录。");
            string stagingName = FolderTransferName();
            string staging = RemoteFiles.Join(directory, stagingName);
            job.Cancellation.ThrowIfCancellationRequested();
            remote.CreateEntry(directory, stagingName, true, transport);
            bool published = false;
            try
            {
                foreach (var child in Directory.EnumerateFileSystemEntries(source)) UploadTree(child, staging, transport, job);
                job.Cancellation.ThrowIfCancellationRequested();
                remote.Rename(new RemoteFile(stagingName, staging, true, -1, false), directory, name, transport);
                published = true;
            }
            finally
            {
                if (!published)
                {
                    try { remote.Delete(new RemoteFile(stagingName, staging, true, -1, false), transport); }
                    catch (Exception) { /* A lost connection can leave a temporary directory on the server. */ }
                }
            }
        }

        private static string FolderTransferName()
        {
            return ".superterm-folder-" + Guid.NewGuid().ToString("N") + ".part";
        }

        private void UploadTree(string source, string directory, NetworkProtocol transport, TransferJob job)
        {
            job.Cancellation.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(source);
            if ((attributes & FileAttributes.ReparsePoint) != 0) { job.SkipLink(source); return; }
            if ((attributes & FileAttributes.Directory) == 0)
            {
                remote.Upload(new[] { source }, directory, transport, job.FileProgress(true), job.Cancellation);
                return;
            }
            string name = Path.GetFileName(source);
            remote.CreateEntry(directory, name, true, transport);
            string target = RemoteFiles.Join(directory, name);
            foreach (var child in Directory.EnumerateFileSystemEntries(source)) UploadTree(child, target, transport, job);
        }

        private void ShowEntryProperties(bool server)
        {
            var selection = SelectedEntries(server);
            if (selection.Length != 1) return;
            var item = selection[0];
            try
            {
                if (!server && leftRemote == null)
                {
                    FileSystemInfo info = item.Directory ? (FileSystemInfo)new DirectoryInfo(item.Path) : new FileInfo(item.Path);
                    if (!info.Exists) throw new IOException("本地项目已不存在，请刷新目录。");
                    item = FromLocal(info);
                }
                var details = new TextBox { ReadOnly = true, Multiline = true, WordWrap = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical,
                    Text = PropertiesText(item, server || leftRemote != null) };
                using (var dialog = new FileTextWindow("属性 · " + item.Name, details))
                    dialog.ShowDialog(this);
            }
            catch (Exception error) { ShowError(error); }
        }

        private static string PropertiesText(RemoteFile item, bool server)
        {
            var rows = new System.Collections.Generic.List<string> { "名称　" + item.Name, "类型　" + item.Type, "路径　" + item.Path };
            if (!item.Directory)
                rows.Add("大小　" + (item.Length < 0 ? "服务器未提供" : item.Length.ToString("N0") + " 字节"));
            if (item.Modified.HasValue)
            {
                DateTime time = item.Modified.Value;
                string source = server && time.Kind == DateTimeKind.Unspecified ? "（服务器时间）" : "";
                rows.Add("修改时间　" + (time.Kind == DateTimeKind.Utc ? time.ToLocalTime() : time).ToString("yyyy-MM-dd HH:mm:ss") + source);
            }
            if (!String.IsNullOrEmpty(item.Permissions)) rows.Add("权限　" + item.Permissions);
            if (!String.IsNullOrEmpty(item.Owner)) rows.Add("所有者　" + item.Owner);
            if (!String.IsNullOrEmpty(item.Group)) rows.Add("所属组　" + item.Group);
            if (!String.IsNullOrEmpty(item.Attributes)) rows.Add("属性　" + item.Attributes);
            return String.Join("\r\n", rows);
        }

        private Task ChangeRemote(string message, string directory, NetworkProtocol transport, Action change)
        {
            if (directory == null) return Task.FromResult(0);
            return Run(message, delegate
            {
                change();
                return remote.List(directory, transport);
            }, ApplyDirectory);
        }

        private void ChangeLocal(string message, string directory, Action change)
        {
            status.ForeColor = Ui.Muted;
            status.Text = message;
            Queue(delegate { change(); return true; }, (result, error) =>
            {
                if (closing) return;
                if (error != null) { ShowError(error); return; }
                status.Text = idleText = "操作完成。";
                if (localDirectory == directory) BrowseLocal(directory);
            });
        }

        private static bool ValidateEntryName(string name, bool server, FolderDialog prompt)
        {
            if (!String.IsNullOrWhiteSpace(name) && name != "." && name != ".." &&
                !name.Any(c => Char.IsControl(c) || c == '/' || c == '\\') &&
                (server || (name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
                    !name.EndsWith(".", StringComparison.Ordinal) && !name.EndsWith(" ", StringComparison.Ordinal)))) return true;
            prompt.ShowError("请输入有效的文件或目录名称。");
            return false;
        }
    }

    internal sealed class FileTextWindow : ThemeWindow
    {
        private readonly TextBox input;
        private readonly Encoding encoding;
        private readonly byte[] preamble;
        private readonly string originalText;

        public FileTextWindow(string title, TextBox input) : base(true)
        {
            this.input = input;
            Build(title, false);
        }

        public FileTextWindow(string title, byte[] data, bool editable) : base(true)
        {
            encoding = FindEncoding(data);
            preamble = encoding.GetPreamble();
            int start = preamble.Length;
            try { originalText = encoding.GetString(data, start, data.Length - start); }
            catch (DecoderFallbackException) { throw new IOException("此文件并非 UTF-8 或带 BOM 的 UTF-16 文本。"); }
            if (originalText.IndexOf('\0') >= 0) throw new IOException("此文件无法在文本编辑器中打开。");
            input = new TextBox { Multiline = true, ReadOnly = !editable, WordWrap = false, ScrollBars = ScrollBars.Both,
                AcceptsReturn = true, AcceptsTab = true, Text = originalText };
            Build(title, editable);
        }

        private static Encoding FindEncoding(byte[] data)
        {
            if (data.Length >= 2)
            {
                if (data[0] == 0xff && data[1] == 0xfe) return new UnicodeEncoding(false, true, true);
                if (data[0] == 0xfe && data[1] == 0xff) return new UnicodeEncoding(true, true, true);
            }
            bool bom = data.Length >= 3 && data[0] == 0xef && data[1] == 0xbb && data[2] == 0xbf;
            return new UTF8Encoding(bom, true);
        }

        private void Build(string title, bool editable)
        {
            Text = title;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            Size = new Size(650, 460);
            MinimumSize = new Size(380, 240);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
                Padding = new Padding(12, 0, 12, 8) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.Controls.Add(Caption(title, false), 0, 0);
            input.BorderStyle = BorderStyle.None;
            input.Dock = DockStyle.Fill;
            var frame = new ThemeFrame { Dock = DockStyle.Fill, Padding = new Padding(6) };
            frame.Controls.Add(input);
            layout.Controls.Add(frame, 0, 1);
            var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var close = Ui.Button(editable ? "取消" : "关闭", ButtonKind.Secondary);
            close.Size = new Size(82, 30);
            close.DialogResult = DialogResult.Cancel;
            if (editable)
            {
                var save = Ui.Button("保存", ButtonKind.Primary);
                save.Size = new Size(82, 30);
                save.DialogResult = DialogResult.OK;
                footer.Controls.Add(save);
            }
            footer.Controls.Add(close);
            layout.Controls.Add(footer, 0, 2);
            CancelButton = close;
            Controls.Add(layout);
        }

        public byte[] GetBytes()
        {
            string text = input.Text;
            if (originalText.Contains("\n") && !originalText.Contains("\r\n"))
                text = text.Replace("\r\n", "\n");
            var body = encoding.GetBytes(text);
            return preamble.Length == 0 ? body : preamble.Concat(body).ToArray();
        }
    }
}

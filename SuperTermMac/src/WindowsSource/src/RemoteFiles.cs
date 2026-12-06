using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace SuperTerm
{
    internal sealed partial class RemoteFiles
    {
        private readonly SshAccess ssh;
        private readonly SessionProfile profile;
        private readonly NetworkCredential ftpCredential;
        private readonly bool browseScpOverSftp;
        private SftpConnectionCache sftpCache;

        public RemoteFiles(SshAccess ssh, bool browseScpOverSftp)
        {
            this.ssh = ssh;
            this.browseScpOverSftp = browseScpOverSftp;
        }

        public RemoteFiles ReuseSftp(Func<SshTerminal> getTerminal, bool requireTerminal = false)
        {
            sftpCache = new SftpConnectionCache(token =>
            {
                token.ThrowIfCancellationRequested();
                var terminal = getTerminal == null ? null : getTerminal();
                if (requireTerminal)
                {
                    if (terminal == null || !terminal.Ready)
                        throw new SshConnectionException("跳板 SSH 连接不可用，请先恢复首台服务器的连接。");
                    return terminal.OpenSftpChannel();
                }
                if (terminal != null)
                {
                    try { return terminal.OpenSftpChannel(); }
                    catch (Exception error)
                    {
                        if (!(error is SshException || error is IOException)) throw;
                        token.ThrowIfCancellationRequested();
                    }
                }
                return ssh.OpenSftp(token);
            });
            return this;
        }

        public void CloseSftp()
        {
            var preparation = Interlocked.Exchange(ref jumpPreparation, null);
            if (preparation != null) preparation.Abandon();
            if (sftpCache != null) sftpCache.Dispose();
        }

        public void ReconnectSftp(CancellationToken cancellation)
        {
            if (sftpCache != null) sftpCache.Reset(cancellation);
        }

        private SftpUse OpenSftp(CancellationToken cancellation)
        {
            if (sftpCache != null) return sftpCache.Open(cancellation);
            var client = ssh.OpenSftp(cancellation);
            return new SftpUse(client, discard => client.Dispose());
        }

        public RemoteFiles(SessionProfile profile, string password)
        {
            this.profile = profile.Copy();
            ftpCredential = profile.UsesAnonymousFtp
                ? new NetworkCredential("anonymous", "anonymous@superterm.invalid")
                : new NetworkCredential(profile.User, password);
        }

        public RemoteDirectory List(string directory, NetworkProtocol protocol)
        {
            return List(directory, protocol, CancellationToken.None);
        }

        public RemoteDirectory List(string directory, NetworkProtocol protocol, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (protocol == NetworkProtocol.Ftp)
            {
                var path = NormalizePath(directory);
                var request = FtpRequest(path, WebRequestMethods.Ftp.ListDirectoryDetails, true);
                using (cancellation.Register(request.Abort))
                using (var response = (FtpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    return new RemoteDirectory(path, reader.ReadToEnd().Split(new[] { '\r', '\n' },
                        StringSplitOptions.RemoveEmptyEntries).Select(line => ParseFtpLine(path, line))
                        .Where(item => item != null).ToArray());
            }
            if (protocol == NetworkProtocol.Scp && !browseScpOverSftp)
                return ListScp(directory, cancellation);
            if (jumpServerSftp)
            {
                try
                {
                    return ListPreparedJumpDirectory(directory, cancellation);
                }
                catch (SshException error)
                {
                    throw new IOException("无法通过现有 JumpServer 连接读取目标。请确认 SFTP 已开启，且当前账号有文件传输权限。 " +
                        error.Message, error);
                }
            }
            using (var lease = OpenSftp(cancellation))
            using (cancellation.Register(lease.Interrupt))
            {
                var sftp = lease.Client;
                bool home = String.IsNullOrWhiteSpace(directory);
                try { return ListSftp(sftp, home ? sftp.WorkingDirectory : directory); }
                catch (Exception error)
                {
                    if (!home || sftp.WorkingDirectory == "/" ||
                        !(error is SftpPermissionDeniedException || error is SftpPathNotFoundException)) throw;
                    return ListSftp(sftp, "/");
                }
            }
        }

        private static RemoteDirectory ListSftp(SftpClient sftp, string path)
        {
            sftp.ChangeDirectory(path);
            return new RemoteDirectory(sftp.WorkingDirectory, sftp.ListDirectory(sftp.WorkingDirectory)
                    .Where(item => item.Name != "." && item.Name != "..")
                    .Select(FromSftp).ToArray());
        }

        private static RemoteFile FromSftp(ISftpFile item)
        {
            string permissions = new string(new[] { item.IsDirectory ? 'd' : item.IsSymbolicLink ? 'l' : '-',
                item.OwnerCanRead ? 'r' : '-', item.OwnerCanWrite ? 'w' : '-', item.OwnerCanExecute ? 'x' : '-',
                item.GroupCanRead ? 'r' : '-', item.GroupCanWrite ? 'w' : '-', item.GroupCanExecute ? 'x' : '-',
                item.OthersCanRead ? 'r' : '-', item.OthersCanWrite ? 'w' : '-', item.OthersCanExecute ? 'x' : '-' });
            return new RemoteFile(item.Name, item.FullName, item.IsDirectory, item.Length, item.IsSymbolicLink)
            {
                Modified = item.LastWriteTimeUtc > Epoch ? (DateTime?)item.LastWriteTimeUtc : null,
                Permissions = permissions,
                Owner = item.UserId < 0 ? null : item.UserId.ToString(CultureInfo.InvariantCulture),
                Group = item.GroupId < 0 ? null : item.GroupId.ToString(CultureInfo.InvariantCulture)
            };
        }

        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private RemoteDirectory ListScp(string directory, CancellationToken cancellation)
        {
            string go = String.IsNullOrEmpty(directory) ? "" : "cd " + Quote(directory.StartsWith("-", StringComparison.Ordinal) ? "./" + directory : directory) + " || exit 1; ";
            const string list = "LC_ALL=C; export LC_ALL; printf '%s\\000' \"$PWD\"; " +
                "if find . -prune -printf '' >/dev/null 2>&1; then " +
                "find . ! -name . -prune \\( -type d -o -type l -o -type f \\) -printf '%y\\0%f\\0%s|%T@|%M|%U|%G\\0'; " +
                "else fmt=; if stat -c '%s' . >/dev/null 2>&1; then fmt=gnu; elif stat -f '%z' . >/dev/null 2>&1; then fmt=bsd; fi; " +
                "for f in .[!.]* ..?* *; do if [ -L \"$f\" ]; then t=l; elif [ -d \"$f\" ]; then t=d; elif [ -f \"$f\" ]; then t=f; else continue; fi; " +
                "m=; case $fmt in gnu) m=$(stat -c '%s|%Y|%A|%u|%g' \"./$f\" 2>/dev/null) || m=;; " +
                "bsd) m=$(stat -f '%z|%m|%Sp|%u|%g' \"./$f\" 2>/dev/null) || m=;; esac; " +
                "printf '%s\\000%s\\000%s\\000' \"$t\" \"$f\" \"$m\"; done; fi";
            using (var client = ssh.OpenShell(cancellation))
            using (var command = client.CreateCommand(go + list, Encoding.UTF8))
            {
                command.CommandTimeout = TimeSpan.FromSeconds(20);
                command.ExecuteAsync(cancellation).GetAwaiter().GetResult();
                string output = command.Result;
                if (command.ExitStatus != 0) throw new IOException(String.IsNullOrWhiteSpace(command.Error) ? "服务器无法读取此目录。" : command.Error.Trim());
                var fields = output.Split('\0');
                if (fields.Length < 2 || (fields.Length - 2) % 3 != 0 || fields[fields.Length - 1] != "" ||
                    !fields[0].StartsWith("/", StringComparison.Ordinal))
                    throw new IOException("SCP 服务器未返回可识别的目录。");
                var entries = new RemoteFile[(fields.Length - 2) / 3];
                for (int index = 0; index < entries.Length; index++)
                {
                    int start = 1 + index * 3;
                    string type = fields[start], name = fields[start + 1];
                    if ((type != "d" && type != "l" && type != "f") || name.Length == 0 || name.IndexOf('/') >= 0 || name == "." || name == "..")
                        throw new IOException("SCP 服务器返回了无效的目录项目。");
                    var metadata = fields[start + 2].Split('|');
                    long length;
                    if (!Int64.TryParse(metadata[0], NumberStyles.None, CultureInfo.InvariantCulture, out length)) length = -1;
                    var entry = new RemoteFile(name, Join(fields[0], name), type == "d", length, type == "l");
                    if (metadata.Length == 5)
                    {
                        double seconds;
                        if (Double.TryParse(metadata[1], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                            CultureInfo.InvariantCulture, out seconds) && seconds >= -62135596800d && seconds < 253402300799d)
                            entry.Modified = Epoch.AddSeconds(seconds);
                        entry.Permissions = metadata[2];
                        entry.Owner = metadata[3];
                        entry.Group = metadata[4];
                    }
                    entries[index] = entry;
                }
                return new RemoteDirectory(fields[0], entries);
            }
        }

        public void Upload(string[] localPaths, string remoteDirectory, NetworkProtocol protocol)
        {
            Upload(localPaths, remoteDirectory, protocol, null, CancellationToken.None);
        }

        public void Upload(string[] localPaths, string remoteDirectory, NetworkProtocol protocol, Action<long, long> progress,
            CancellationToken cancellationToken)
        {
            Upload(localPaths, remoteDirectory, protocol, progress, cancellationToken, false);
        }

        public void Upload(string[] localPaths, string remoteDirectory, NetworkProtocol protocol, Action<long, long> progress,
            CancellationToken cancellationToken, bool overwrite)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (protocol == NetworkProtocol.Sftp)
            {
                using (var lease = OpenSftp(cancellationToken))
                {
                    var client = lease.Client;
                    if (!overwrite && localPaths.Length > 1 && localPaths.Any(local => client.Exists(Join(remoteDirectory, Path.GetFileName(local)))))
                        throw new IOException("对端目录已有同名文件，请更换文件名或目标目录。");
                    foreach (string local in localPaths)
                        UploadSftpFile(client, local, remoteDirectory, progress, cancellationToken, overwrite ? (Func<string, bool>)(_ => true) : null);
                }
                return;
            }

            var files = List(remoteDirectory, protocol);
            if (localPaths.Any(local => files.Files.Any(remote => (!overwrite || remote.Directory) &&
                String.Equals(remote.Name, Path.GetFileName(local),
                protocol == NetworkProtocol.Ftp ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))))
                throw new IOException("对端目录已有同名文件，请更换文件名或目标目录。");
            if (protocol == NetworkProtocol.Scp && localPaths.Any(path => Path.GetFileName(path).Any(Char.IsControl)))
                throw new IOException("SCP 文件名不能包含控制字符。");

            foreach (var local in localPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string name = Path.GetFileName(local), staging = UploadTemporaryPath(remoteDirectory);
                try
                {
                    using (var stream = File.OpenRead(local))
                    {
                        if (progress != null) progress(0, stream.Length);
                        if (protocol == NetworkProtocol.Scp)
                        {
                            using (var client = ssh.OpenScp(cancellationToken))
                            using (cancellationToken.Register(() => InterruptScp(client)))
                            {
                                if (progress != null) client.Uploading += (sender, change) => progress(change.Uploaded, change.Size);
                                client.Upload(stream, staging);
                            }
                        }
                        else
                        {
                            var request = FtpRequest(staging, WebRequestMethods.Ftp.UploadFile, false);
                            request.ContentLength = stream.Length;
                            using (cancellationToken.Register(request.Abort))
                            {
                                using (var destination = request.GetRequestStream()) CopyTransfer(stream, destination, stream.Length, progress);
                                using (request.GetResponse()) { }
                            }
                        }
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!overwrite) EnsureAvailable(remoteDirectory, name, protocol);
                    cancellationToken.ThrowIfCancellationRequested();
                    Move(staging, Join(remoteDirectory, name), protocol, overwrite);
                }
                catch
                {
                    try { Delete(new RemoteFile("", staging, false, -1, false), protocol); }
                    catch (Exception) { /* Preserve the original transfer error. */ }
                    throw;
                }
            }
        }

        public RemoteDirectory ListUploadDestination(string directory, CancellationToken cancellation)
        {
            if (jumpServerSftp) return List(null, NetworkProtocol.Sftp, cancellation);
            using (var lease = OpenSftp(cancellation))
            using (cancellation.Register(lease.Interrupt))
            {
                var client = lease.Client;
                if (!String.IsNullOrEmpty(directory))
                {
                    string target = directory == "~" ? client.WorkingDirectory :
                        directory.StartsWith("~/", StringComparison.Ordinal) ? Join(client.WorkingDirectory, directory.Substring(2)) : directory;
                    try { return ListSftp(client, target); }
                    catch (SftpPathNotFoundException) { }
                    catch (SftpPermissionDeniedException) { }
                }
                return ListSftp(client, "/");
            }
        }

        public bool UploadSftpFile(string local, string directory, Action<long, long> progress,
            CancellationToken cancellation, Func<string, bool> confirmOverwrite)
        {
            using (var lease = OpenSftp(cancellation))
                return UploadSftpFile(lease.Client, local, directory, progress, cancellation, confirmOverwrite);
        }

        private bool UploadSftpFile(SftpClient client, string local, string directory, Action<long, long> progress,
            CancellationToken cancellation, Func<string, bool> confirmOverwrite)
        {
            cancellation.ThrowIfCancellationRequested();
            string target = Join(directory, Path.GetFileName(local));
            var original = FindSftpFile(client, target);
            if (original != null && !ConfirmSftpOverwrite(original, target, confirmOverwrite)) return false;

            // Koko installations may filter hidden files and restrict operations on their names.
            string staging = UploadTemporaryPath(directory, jumpServerSftp);
            bool published = false;
            long length;
            string phase = "写入临时文件";
            try
            {
                using (var stream = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    length = stream.Length;
                    if (progress != null) progress(0, length);
                    bool uploaded = false;
                    if (jumpServerSftp)
                    {
                        try { uploaded = JumpServerSftpTransfer.TryUpload(client, stream, staging, length, progress, cancellation).GetAwaiter().GetResult(); }
                        catch (SftpException error)
                        {
                            if (!client.IsConnected || cancellation.IsCancellationRequested ||
                                (error.StatusCode != StatusCode.OperationUnsupported && error.StatusCode != StatusCode.BadMessage)) throw;
                            CleanupSftpUpload(client, staging);
                            staging = UploadTemporaryPath(directory, true);
                            stream.Position = 0;
                        }
                    }
                    if (!uploaded)
                    {
                        var report = progress == null ? null : new TransferProgress<UploadFileProgressReport>(
                            change => progress((long)change.TotalBytesUploaded, length));
                        client.UploadFileAsync(stream, staging, false, report, cancellation).GetAwaiter().GetResult();
                    }
                }
                phase = "保存为目标文件";
                cancellation.ThrowIfCancellationRequested();
                var existing = FindSftpFile(client, target);
                if (existing != null && (original == null || existing.Length != original.Length ||
                    existing.LastWriteTimeUtc != original.LastWriteTimeUtc) &&
                    !ConfirmSftpOverwrite(existing, target, confirmOverwrite)) return false;
                cancellation.ThrowIfCancellationRequested();
                PublishSftpUpload(client, staging, target, existing, length);
                published = true;
                if (progress != null) progress(length, length);
                return true;
            }
            catch (SftpException error)
            {
                if (!jumpServerSftp || !client.IsConnected || cancellation.IsCancellationRequested) throw;
                throw new IOException("JumpServer 上传失败（" + phase + "） · " + target + "\r\n" + error.Message, error);
            }
            finally
            {
                if (!published) CleanupSftpUpload(client, staging);
            }
        }

        private static void CleanupSftpUpload(SftpClient client, string staging)
        {
            try { if (client.IsConnected) client.DeleteFile(staging); }
            catch (Exception) { /* A lost connection can leave the temporary name on the server. */ }
        }

        private static ISftpFile FindSftpFile(SftpClient client, string path)
        {
            try { return client.Get(path); }
            catch (SftpPathNotFoundException) { return null; }
        }

        private static bool ConfirmSftpOverwrite(ISftpFile existing, string target, Func<string, bool> confirmOverwrite)
        {
            if (!existing.IsRegularFile || existing.IsSymbolicLink)
                throw new IOException("同名项目不是普通文件，无法覆盖 · " + target);
            if (confirmOverwrite == null)
                throw new IOException("对端目录已有同名文件，请更换文件名或目标目录。");
            return confirmOverwrite(target);
        }

        private void PublishSftpUpload(SftpClient client, string staging, string target, ISftpFile existing, long length)
        {
            if (existing == null)
            {
                RenameSftpUpload(client, staging, target, length);
                return;
            }
            if (!existing.IsRegularFile || existing.IsSymbolicLink)
                throw new IOException("同名项目不是普通文件，无法覆盖 · " + target);

            // Some Koko versions acknowledge the POSIX extension without forwarding the rename.
            if (!jumpServerSftp)
            {
                try { client.RenameFile(staging, target, true); return; }
                catch (NotSupportedException) { }
            }
            string backup = staging + ".backup";
            RenameSftpUpload(client, target, backup, existing.Length);
            try { RenameSftpUpload(client, staging, target, length); }
            catch
            {
                try { RenameSftpUpload(client, backup, target, existing.Length); }
                catch (Exception restoreError)
                {
                    throw new IOException("覆盖失败，原文件保留在 " + backup, restoreError);
                }
                throw;
            }
            try { client.DeleteFile(backup); }
            catch (Exception cleanupError)
            {
                throw new IOException("新文件已上传，原文件副本仍保留在 " + backup, cleanupError);
            }
        }

        private void RenameSftpUpload(SftpClient client, string source, string target, long length)
        {
            SftpException responseError = null;
            try { client.RenameFile(source, target); }
            catch (SftpException error)
            {
                if (!jumpServerSftp || !client.IsConnected) throw;
                responseError = error;
            }
            if (!jumpServerSftp) return;
            var sourceExists = client.ExistsAsync(source);
            var targetFile = FindSftpFileAsync(client, target);
            System.Threading.Tasks.Task.WhenAll(sourceExists, targetFile).GetAwaiter().GetResult();
            var published = targetFile.Result;
            if (!sourceExists.Result && published != null && published.IsRegularFile && !published.IsSymbolicLink && published.Length == length)
                return;
            if (responseError != null) throw responseError;
            throw new IOException("JumpServer 未确认目标文件已保存 · " + target);
        }

        private static async System.Threading.Tasks.Task<ISftpFile> FindSftpFileAsync(SftpClient client, string path)
        {
            try { return await client.GetAsync(path, CancellationToken.None).ConfigureAwait(false); }
            catch (SftpPathNotFoundException) { return null; }
        }

        private static string UploadTemporaryPath(string directory, bool visible = false)
        {
            return Join(directory, (visible ? "superterm-upload-" : ".superterm-upload-") + Guid.NewGuid().ToString("N") + ".part");
        }

        public void Download(string path, Stream destination, NetworkProtocol protocol)
        {
            Download(path, destination, protocol, null, CancellationToken.None);
        }

        public void Download(string path, Stream destination, NetworkProtocol protocol, Action<long, long> progress,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (protocol == NetworkProtocol.Scp)
            {
                if (path.Any(Char.IsControl)) throw new IOException("SCP 文件名不能包含控制字符。");
                using (var client = ssh.OpenScp(cancellationToken))
                using (cancellationToken.Register(() => InterruptScp(client)))
                {
                    if (progress != null) client.Downloading += (sender, change) => progress(change.Downloaded, change.Size);
                    client.Download(path, destination);
                }
            }
            else if (protocol == NetworkProtocol.Sftp)
                using (var lease = OpenSftp(cancellationToken))
                {
                    var client = lease.Client;
                    if (jumpServerSftp && jumpServerRoot != null && path.StartsWith(jumpServerRoot + "/", StringComparison.Ordinal) &&
                        String.Equals(NormalizePath(path), path, StringComparison.Ordinal) &&
                        JumpServerSftpTransfer.TryDownload(client, path, destination, progress, cancellationToken).GetAwaiter().GetResult()) return;
                    var report = progress == null ? null : new TransferProgress<DownloadFileProgressReport>(
                        change => progress((long)change.TotalBytesDownloaded, -1));
                    client.DownloadFileAsync(path, destination, report, cancellationToken).GetAwaiter().GetResult();
                }
            else
            {
                var request = FtpRequest(path, WebRequestMethods.Ftp.DownloadFile, false);
                using (cancellationToken.Register(request.Abort))
                using (var response = (FtpWebResponse)request.GetResponse())
                using (var source = response.GetResponseStream())
                    CopyTransfer(source, destination, response.ContentLength > 0 ? response.ContentLength : -1, progress);
            }
        }

        private static void InterruptScp(ScpClient client)
        {
            try { client.Disconnect(); }
            catch (Exception) { /* The transfer also observes cancellation after the channel closes. */ }
        }

        private sealed class TransferProgress<T> : IProgress<T>
        {
            private readonly Action<T> report;
            public TransferProgress(Action<T> report) { this.report = report; }
            public void Report(T value) { report(value); }
        }

        private static void CopyTransfer(Stream source, Stream destination, long length, Action<long, long> progress)
        {
            if (progress == null) { source.CopyTo(destination); return; }
            var buffer = new byte[65536];
            long transferred = 0;
            int count;
            while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
            {
                destination.Write(buffer, 0, count);
                transferred += count;
                progress(transferred, length);
            }
        }

        public void CreateEntry(string directory, string name, bool folder, NetworkProtocol protocol)
        {
            string path = Join(directory, name);
            if (protocol == NetworkProtocol.Ftp)
            {
                if (List(directory, protocol).Files.Any(item => String.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("当前目录已有同名文件或目录。");
                var request = FtpRequest(path, folder ? WebRequestMethods.Ftp.MakeDirectory : WebRequestMethods.Ftp.AppendFile, false);
                if (!folder)
                {
                    request.ContentLength = 0;
                    // A zero-byte append leaves an existing file intact if another client creates it first.
                    using (request.GetRequestStream()) { }
                }
                using (request.GetResponse()) { }
            }
            else if (protocol == NetworkProtocol.Scp && !browseScpOverSftp)
            {
                string quoted = Quote(path);
                string instruction = folder ? "mkdir " + quoted :
                    "[ ! -e " + quoted + " ] && [ ! -L " + quoted + " ] && (set -C; : > " + quoted + ")";
                using (var client = ssh.OpenShell())
                using (var command = client.CreateCommand(instruction, Encoding.UTF8))
                {
                    command.CommandTimeout = TimeSpan.FromSeconds(20);
                    command.Execute();
                    if (command.ExitStatus != 0)
                        throw new IOException(String.IsNullOrWhiteSpace(command.Error) ?
                            "无法新建，请检查目录权限和名称是否重复。" : command.Error.Trim());
                }
            }
            else
            {
                using (var lease = OpenSftp(CancellationToken.None))
                {
                    var client = lease.Client;
                    if (folder) client.CreateDirectory(path);
                    else using (client.Open(path, FileMode.CreateNew, FileAccess.Write)) { }
                }
            }
        }

        private FtpWebRequest FtpRequest(string path, string method, bool directory)
        {
            var parts = NormalizePath(path).Split('/').Skip(1).Select(Uri.EscapeDataString).ToArray();
            var uri = new UriBuilder(Uri.UriSchemeFtp, profile.Host, profile.Port) { Path = "/" + String.Join("/", parts) };
            if (directory && uri.Path != "/") uri.Path += "/";
            var request = (FtpWebRequest)WebRequest.Create(uri.Uri);
            request.Credentials = ftpCredential;
            request.Method = method;
            request.UsePassive = true;
            request.UseBinary = true;
            request.KeepAlive = false;
            request.Timeout = 12000;
            request.ReadWriteTimeout = 20000;
            request.Proxy = null;
            return request;
        }

        private static RemoteFile ParseFtpLine(string path, string line)
        {
            var unix = Regex.Match(line, @"^([dl-][rwxstST-]{9})[+@.]?\s+\d+\s+(\S+)\s+(\S+)\s+(\d+)\s+(\S+\s+\S+\s+\S+)\s+(.+)$");
            var windows = Regex.Match(line, @"^(\d{2}-\d{2}-\d{2,4}\s+\d{1,2}:\d{2}(?:\s?[AP]M)?)\s+(<DIR>|\d+)\s+(.+)$", RegexOptions.IgnoreCase);
            if (!unix.Success && !windows.Success)
            {
                if (Regex.IsMatch(line, @"^\s*(?:total\s+\d+)?\s*$", RegexOptions.IgnoreCase)) return null;
                throw new IOException("FTP 服务器的目录列表格式无法识别。");
            }
            bool link = unix.Success && unix.Groups[1].Value[0] == 'l';
            bool folder = unix.Success ? unix.Groups[1].Value[0] == 'd' : windows.Groups[2].Value.Equals("<DIR>", StringComparison.OrdinalIgnoreCase);
            string name = unix.Success ? unix.Groups[6].Value : windows.Groups[3].Value;
            int arrow = link ? name.IndexOf(" -> ", StringComparison.Ordinal) : -1;
            if (arrow >= 0) name = name.Substring(0, arrow);
            if (name == "." || name == "..") return null;
            long length;
            if (!Int64.TryParse(unix.Success ? unix.Groups[4].Value : windows.Groups[2].Value, out length)) length = -1;
            var result = new RemoteFile(name, Join(path, name), folder, length, link);
            if (unix.Success)
            {
                result.Modified = FtpTimestamp(unix.Groups[5].Value, true);
                result.Permissions = unix.Groups[1].Value;
                result.Owner = unix.Groups[2].Value;
                result.Group = unix.Groups[3].Value;
            }
            else result.Modified = FtpTimestamp(windows.Groups[1].Value, false);
            return result;
        }

        private static DateTime? FtpTimestamp(string value, bool unix)
        {
            var culture = CultureInfo.InvariantCulture;
            const DateTimeStyles styles = DateTimeStyles.AllowWhiteSpaces;
            DateTime updated;
            if (!unix)
                return DateTime.TryParseExact(value, new[] { "MM-dd-yy h:mmtt", "MM-dd-yyyy h:mmtt", "MM-dd-yy H:mm", "MM-dd-yyyy H:mm" },
                    culture, styles, out updated) ? (DateTime?)updated : null;
            if (DateTime.TryParseExact(value, "MMM d yyyy", culture, styles, out updated)) return updated;
            DateTime now = DateTime.Now;
            if (!DateTime.TryParseExact(value + " " + now.Year.ToString(culture), "MMM d H:mm yyyy", culture, styles, out updated)) return null;
            return updated > now.AddDays(1) ? updated.AddYears(-1) : updated;
        }

        public static string Join(string directory, string name) { return directory.TrimEnd('/') + "/" + name; }

        private static string NormalizePath(string path)
        {
            var segments = new System.Collections.Generic.List<string>();
            foreach (string part in (path ?? "").Split('/'))
            {
                if (part.Length == 0 || part == ".") continue;
                if (part == "..")
                {
                    if (segments.Count != 0) segments.RemoveAt(segments.Count - 1);
                }
                else segments.Add(part);
            }
            return "/" + String.Join("/", segments);
        }

        private static string Quote(string value) { return "'" + value.Replace("'", "'\\''") + "'"; }
    }

    internal sealed class RemoteDirectory
    {
        public readonly string Path;
        public readonly RemoteFile[] Files;
        public RemoteDirectory(string path, RemoteFile[] files) { Path = path; Files = files; }
    }

    internal sealed class RemoteFile
    {
        public readonly string Name, Path;
        public readonly bool Directory, Link;
        public readonly long Length;
        public DateTime? Modified;
        public string Permissions, Owner, Group, Attributes;
        public readonly string Type;
        public RemoteFile(string name, string path, bool directory, long length, bool link)
        {
            Name = name;
            Path = path;
            Directory = directory;
            Length = length;
            Link = link;
            int extension = name.LastIndexOf('.');
            Type = link ? "链接" : directory ? "目录" : extension > 0 && extension < name.Length - 1
                ? name.Substring(extension + 1).ToUpperInvariant() + " 文件" : "文件";
        }
    }
}

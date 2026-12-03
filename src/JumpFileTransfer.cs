using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;

namespace SuperTerm
{
    internal sealed partial class FileTransferPane
    {
        private void QueueLeftRemote<T>(Func<T> action, Action<T, Exception> completed)
        {
            leftRemoteOperations++;
            Queue(action, (result, error) =>
            {
                leftRemoteOperations--;
                completed(result, error);
            });
        }

        private void BindLeftRemoteFileMenu()
        {
            var menu = Ui.FieldMenu(false);
            var transfer = FileItem(menu, "复制到右侧", Keys.F5, async () => await UploadSelected());
            FileItem(menu, "属性…", Keys.F9, () => ShowEntryProperties(false));
            menu.Opening += delegate { transfer.Enabled = upload.Enabled; };
            localList.ContextMenuStrip = menu;
            localList.Disposed += delegate { menu.Dispose(); };
        }

        private Task Relay(RemoteFile[] entries, bool toRight)
        {
            string directory = toRight ? current : localDirectory;
            if (closing || directory == null || !remoteConnected || entries.Length == 0) return Task.FromResult(0);
            var source = toRight ? leftRemote : remote;
            var destination = toRight ? remote : leftRemote;
            return EnqueueTransfers(entries.Select(entry => new TransferJob(toRight, entry.Name, entry.Path,
                RemoteFiles.Join(directory, entry.Name), entry.Directory ? -1 : entry.Length, job =>
                {
                    destination.CopyFrom(source, entry, directory, job.FileProgress(), job.Cancellation);
                })).ToArray());
        }
    }

    internal sealed partial class RemoteFiles
    {
        public void CopyFrom(RemoteFiles source, RemoteFile file, string directory, Action<long, long> progress,
            CancellationToken cancellation)
        {
            var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            var result = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            source.ssh.Retain();
            ssh.Retain();
            Task.Run(delegate
            {
                using (lifetime)
                using (source.ssh)
                using (ssh)
                {
                    try
                    {
                        CopyFromCore(source, file, directory, progress, lifetime.Token, result);
                        result.TrySetResult(0);
                    }
                    catch (OperationCanceledException) { result.TrySetCanceled(); }
                    catch (Exception error) { result.TrySetException(error); }
                }
            });
            result.Task.GetAwaiter().GetResult();
        }

        private void CopyFromCore(RemoteFiles source, RemoteFile file, string directory, Action<long, long> progress,
            CancellationToken cancellation, TaskCompletionSource<int> result)
        {
            string target = Join(directory, CheckedRemoteName(file.Name));
            string staging = UploadTemporaryPath(directory);
            // File handles and the staging path may still need server acknowledgements during cleanup.
            var registration = cancellation.Register(() => result.TrySetCanceled());
            try
            {
                using (var sourceLease = source.OpenSftp(cancellation))
                using (var targetLease = OpenSftp(cancellation))
                {
                    var input = sourceLease.Client;
                    var output = targetLease.Client;
                    if (output.ExistsAsync(target, cancellation).GetAwaiter().GetResult())
                        throw new IOException("目标目录已有同名文件或目录。");
                    try
                    {
                        CopyRemoteEntry(input, output, file, staging, progress, cancellation);
                        if (output.ExistsAsync(target, cancellation).GetAwaiter().GetResult())
                            throw new IOException("目标目录已有同名文件或目录。");
                        // Once the rename starts, its outcome determines the queue status.
                        registration.Dispose();
                        cancellation.ThrowIfCancellationRequested();
                        output.RenameFile(staging, target);
                    }
                    finally
                    {
                        try { if (output.Exists(staging)) RemoveRemoteCopy(output, staging); }
                        catch (Exception) { }
                    }
                }
            }
            finally { registration.Dispose(); }
        }

        private static string CheckedRemoteName(string name)
        {
            if (String.IsNullOrEmpty(name) || name == "." || name == ".." || name.IndexOfAny(new[] { '/', '\0' }) >= 0)
                throw new IOException("SFTP 文件名无效。");
            return name;
        }

        private static void CopyRemoteEntry(SftpClient input, SftpClient output, RemoteFile entry, string target,
            Action<long, long> progress, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (entry.Link) throw new IOException("远程复制不支持符号链接。");
            if (entry.Directory)
            {
                output.CreateDirectoryAsync(target, cancellation).GetAwaiter().GetResult();
                foreach (var child in input.ListDirectory(entry.Path).Where(item => item.Name != "." && item.Name != ".."))
                    CopyRemoteEntry(input, output, FromSftp(child), Join(target, CheckedRemoteName(child.Name)), progress, cancellation);
            }
            else
            {
                using (var stream = input.OpenAsync(entry.Path, FileMode.Open, FileAccess.Read, cancellation).GetAwaiter().GetResult())
                using (var targetStream = output.OpenAsync(target, FileMode.CreateNew, FileAccess.Write, cancellation).GetAwaiter().GetResult())
                {
                    var buffer = new byte[65536];
                    long copied = 0;
                    if (progress != null) progress(copied, entry.Length);
                    while (true)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        int count = stream.ReadAsync(buffer, 0, buffer.Length, cancellation).GetAwaiter().GetResult();
                        if (count == 0) break;
                        targetStream.WriteAsync(buffer, 0, count, cancellation).GetAwaiter().GetResult();
                        copied += count;
                        if (progress != null) progress(copied, entry.Length);
                    }
                    targetStream.FlushAsync(cancellation).GetAwaiter().GetResult();
                }
            }
        }

        private static void RemoveRemoteCopy(SftpClient client, string path)
        {
            if (!client.GetAttributes(path).IsDirectory) { client.DeleteFile(path); return; }
            foreach (var child in client.ListDirectory(path).Where(item => item.Name != "." && item.Name != ".."))
                RemoveRemoteCopy(client, Join(path, CheckedRemoteName(child.Name)));
            client.DeleteDirectory(path);
        }
    }
}

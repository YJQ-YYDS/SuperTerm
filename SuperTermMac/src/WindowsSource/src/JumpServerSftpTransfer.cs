using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace SuperTerm
{
    internal static class JumpServerSftpTransfer
    {
        private const int WriteChunkSize = 128 * 1024;
        private const int PendingWrites = 12;
        private static readonly FieldInfo SessionField = typeof(SftpClient).GetField("_sftpSession",
            BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo WriteMethod = SessionField == null ? null : SessionField.FieldType.GetMethod("RequestWriteAsync");
        private static readonly MethodInfo OpenMethod = SessionField == null ? null : typeof(SftpFileStream).GetMethod("OpenAsync",
            BindingFlags.Static | BindingFlags.NonPublic, null,
            new[] { SessionField.FieldType, typeof(string), typeof(FileMode), typeof(FileAccess), typeof(int),
                typeof(CancellationToken), typeof(bool) }, null);
        private delegate Task WriteRequest(byte[] handle, ulong position, byte[] buffer, int offset, int length, CancellationToken token);

        // The pinned SSH.NET transport splits this SFTP message across SSH channel packets.
        // The typical Koko SFTP server accepts messages up to 256 KiB.
        public static async Task<bool> TryUpload(SftpClient client, Stream source, string path, long length,
            Action<long, long> progress, CancellationToken cancellation)
        {
            if (length <= WriteChunkSize || WriteMethod == null) return false;
            var session = SessionField.GetValue(client);
            if (session == null) return false;
            var write = (WriteRequest)Delegate.CreateDelegate(typeof(WriteRequest), session, WriteMethod, false);
            if (write == null) return false;

            using (var file = await client.OpenAsync(path, FileMode.CreateNew, FileAccess.Write, cancellation).ConfigureAwait(false))
            {
                var buffer = new byte[WriteChunkSize];
                var pending = new Queue<KeyValuePair<long, Task>>(PendingWrites);
                ExceptionDispatchInfo transferError = null;
                try
                {
                    long position = 0;
                    while (position < length || pending.Count != 0)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (pending.Count == PendingWrites || position == length)
                        {
                            var completed = pending.Dequeue();
                            await completed.Value.ConfigureAwait(false);
                            if (progress != null) progress(completed.Key, length);
                            continue;
                        }
                        int size = (int)Math.Min(buffer.Length, length - position);
                        int read = 0;
                        while (read < size)
                        {
                            int received = await source.ReadAsync(buffer, read, size - read, cancellation).ConfigureAwait(false);
                            if (received == 0) throw new EndOfStreamException("上传期间本地文件长度发生变化。");
                            read += received;
                        }
                        var request = write(file.Handle, (ulong)position, buffer, 0, size, cancellation);
                        position += size;
                        pending.Enqueue(new KeyValuePair<long, Task>(position, request));
                    }
                }
                catch (Exception error) { transferError = ExceptionDispatchInfo.Capture(error); }
                // Observe all dispatched writes before closing the handle.
                while (pending.Count != 0)
                {
                    try { await pending.Dequeue().Value.ConfigureAwait(false); }
                    catch (Exception) { /* Preserve the error that stopped the transfer. */ }
                }
                if (transferError != null) transferError.Throw();
            }
            return true;
        }

        public static async Task<bool> TryDownload(SftpClient client, string path, Stream destination,
            Action<long, long> progress, CancellationToken cancellation)
        {
            if (OpenMethod == null) return false;
            var session = SessionField.GetValue(client);
            if (session == null) return false;
            // The JumpServer route already supplies an absolute path in its virtual filesystem.
            var open = (Task<SftpFileStream>)OpenMethod.Invoke(null, new object[] {
                session, path, FileMode.Open, FileAccess.Read, (int)client.BufferSize, cancellation, true });
            using (var file = await open.ConfigureAwait(false))
            {
                var buffer = new byte[128 * 1024];
                long copied = 0;
                int read;
                while ((read = await file.ReadAsync(buffer, 0, buffer.Length, cancellation).ConfigureAwait(false)) != 0)
                {
                    await destination.WriteAsync(buffer, 0, read, cancellation).ConfigureAwait(false);
                    copied += read;
                    if (progress != null) progress(copied, -1);
                }
            }
            return true;
        }
    }
}

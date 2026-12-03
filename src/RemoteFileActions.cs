using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;

namespace SuperTerm
{
    internal sealed partial class RemoteFiles
    {
        private bool UseSftp(NetworkProtocol protocol)
        {
            return protocol == NetworkProtocol.Sftp || (protocol == NetworkProtocol.Scp && browseScpOverSftp);
        }

        public void Rename(RemoteFile item, string directory, string name, NetworkProtocol protocol)
        {
            if (item.Name == name) return;
            EnsureAvailable(directory, name, protocol);
            Move(item.Path, Join(directory, name), protocol, false);
        }

        private void Move(string source, string target, NetworkProtocol protocol, bool replace)
        {
            if (UseSftp(protocol))
            {
                using (var lease = OpenSftp(CancellationToken.None)) lease.Client.RenameFile(source, target, replace);
            }
            else if (protocol == NetworkProtocol.Ftp)
            {
                var request = FtpRequest(source, WebRequestMethods.Ftp.Rename, false);
                request.RenameTo = target;
                using (request.GetResponse()) { }
            }
            else
            {
                string destination = Quote(target);
                string guard = replace ? "" : "test ! -e " + destination + " && test ! -L " + destination + " && ";
                ExecuteFileCommand(guard + "mv " + (replace ? "-f " : "") + Quote(source) + " " + destination);
            }
        }

        public void Delete(RemoteFile item, NetworkProtocol protocol)
        {
            if (UseSftp(protocol))
            {
                using (var lease = OpenSftp(CancellationToken.None)) DeleteSftp(lease.Client, item.Path, item.Directory && !item.Link);
                return;
            }
            if (protocol == NetworkProtocol.Scp)
            {
                ExecuteFileCommand("rm " + (item.Directory && !item.Link ? "-r " : "") + Quote(item.Path));
                return;
            }
            if (item.Directory && !item.Link)
                foreach (var child in List(item.Path, protocol).Files)
                    Delete(child, protocol);
            string method = item.Directory && !item.Link ? WebRequestMethods.Ftp.RemoveDirectory : WebRequestMethods.Ftp.DeleteFile;
            using (FtpRequest(item.Path, method, false).GetResponse()) { }
        }

        private static void DeleteSftp(Renci.SshNet.SftpClient client, string path, bool folder)
        {
            if (!folder) { client.DeleteFile(path); return; }
            foreach (var child in client.ListDirectory(path).Where(item => item.Name != "." && item.Name != ".."))
                DeleteSftp(client, child.FullName, child.IsDirectory && !child.IsSymbolicLink);
            client.DeleteDirectory(path);
        }

        public void Copy(RemoteFile item, string directory, NetworkProtocol protocol)
        {
            EnsureAvailable(directory, item.Name, protocol);
            if (item.Link) throw new IOException("复制链接前请先打开其目标。");
            if (item.Directory)
            {
                string target = Join(directory, item.Name);
                if (target.StartsWith(item.Path.TrimEnd('/') + "/", StringComparison.Ordinal))
                    throw new IOException("不能将目录复制到自身的子目录。");
                CreateEntry(directory, item.Name, true, protocol);
                foreach (var child in List(item.Path, protocol).Files.Where(file => !file.Link)) Copy(child, target, protocol);
                return;
            }
            string staging = Path.GetTempFileName();
            try
            {
                using (var output = new FileStream(staging, FileMode.Truncate, FileAccess.Write))
                    Download(item.Path, output, protocol);
                using (var input = File.OpenRead(staging))
                    UploadStream(input, Join(directory, item.Name), protocol);
            }
            finally { File.Delete(staging); }
        }

        public void SaveEdit(RemoteFile item, byte[] original, byte[] changed, NetworkProtocol protocol)
        {
            using (var current = new EditableFileBuffer())
            {
                Download(item.Path, current, protocol);
                if (!original.SequenceEqual(current.ToArray())) throw new IOException("服务器文件已更改，请重新打开后再编辑。");
            }
            int slash = item.Path.LastIndexOf('/');
            string temporary = item.Path.Substring(0, slash + 1) + ".superterm-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var content = new MemoryStream(changed, false)) UploadStream(content, temporary, protocol);
                if (protocol == NetworkProtocol.Ftp) ReplaceUsingBackup(temporary, item.Path, protocol);
                else
                {
                    try { Move(temporary, item.Path, protocol, true); }
                    catch (NotSupportedException)
                    {
                        if (!UseSftp(protocol)) throw;
                        ReplaceUsingBackup(temporary, item.Path, protocol);
                    }
                }
            }
            catch
            {
                try { Delete(new RemoteFile("", temporary, false, -1, false), protocol); }
                catch { }
                throw;
            }
        }

        private void ReplaceUsingBackup(string temporary, string destination, NetworkProtocol protocol)
        {
            string backup = temporary + "-original";
            Move(destination, backup, protocol, false);
            try { Move(temporary, destination, protocol, false); }
            catch
            {
                try { Move(backup, destination, protocol, false); }
                catch (Exception recovery)
                {
                    throw new IOException("保存和恢复均失败，原文件保存在 " + backup, recovery);
                }
                throw;
            }
            try { Delete(new RemoteFile("", backup, false, -1, false), protocol); }
            catch (Exception error)
            {
                throw new IOException("文件已保存，服务器保留了原文件备份 " + backup, error);
            }
        }

        private void UploadStream(Stream stream, string path, NetworkProtocol protocol)
        {
            if (UseSftp(protocol))
            {
                using (var lease = OpenSftp(CancellationToken.None)) lease.Client.UploadFile(stream, path, false);
            }
            else if (protocol == NetworkProtocol.Scp)
            {
                if (path.Any(Char.IsControl)) throw new IOException("SCP 文件名不能包含控制字符。");
                using (var client = ssh.OpenScp()) client.Upload(stream, path);
            }
            else
            {
                var request = FtpRequest(path, WebRequestMethods.Ftp.UploadFile, false);
                request.ContentLength = stream.Length - stream.Position;
                using (var destination = request.GetRequestStream()) stream.CopyTo(destination);
                using (request.GetResponse()) { }
            }
        }

        private void EnsureAvailable(string directory, string name, NetworkProtocol protocol)
        {
            var comparison = protocol == NetworkProtocol.Ftp ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (List(directory, protocol).Files.Any(item => String.Equals(item.Name, name, comparison)))
                throw new IOException("当前目录已有同名文件或目录。");
        }

        private void ExecuteFileCommand(string instruction)
        {
            using (var client = ssh.OpenShell())
            using (var command = client.CreateCommand(instruction, Encoding.UTF8))
            {
                command.CommandTimeout = TimeSpan.FromSeconds(20);
                command.Execute();
                if (command.ExitStatus != 0)
                    throw new IOException(String.IsNullOrWhiteSpace(command.Error) ? "服务器拒绝了操作，请检查文件或目录权限。" : command.Error.Trim());
            }
        }
    }

    internal sealed class EditableFileBuffer : MemoryStream
    {
        internal const int MaximumBytes = 2 * 1024 * 1024;

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Position + count > MaximumBytes) throw new IOException("内置编辑器支持不超过 2 MB 的文本文件。");
            base.Write(buffer, offset, count);
        }
    }
}

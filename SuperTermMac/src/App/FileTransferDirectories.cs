namespace SuperTerm;

internal sealed partial class MainWindow
{
    private static bool ValidTransferName(string name) => !string.IsNullOrEmpty(name) &&
        name is not ("." or "..") && name == Path.GetFileName(name) &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static int DownloadDirectory(RemoteFiles remote, RemoteFile source, string destination,
        NetworkProtocol protocol, Action<long, long> progress, CancellationToken token)
    {
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("本地目录已有同名文件或目录。");
        string temporary = Path.Combine(Path.GetDirectoryName(destination), TransferDirectoryName());
        Directory.CreateDirectory(temporary);
        int skipped = 0;
        try
        {
            DownloadChildren(source.Path, temporary, 0);
            token.ThrowIfCancellationRequested();
            Directory.Move(temporary, destination);
        }
        finally
        {
            try { if (Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return skipped;

        void DownloadChildren(string remotePath, string localPath, int depth)
        {
            if (depth >= 128) throw new IOException("文件目录嵌套过深。");
            foreach (var child in remote.List(remotePath, protocol, token).Files)
            {
                token.ThrowIfCancellationRequested();
                if (child.Link) { skipped++; continue; }
                if (!ValidTransferName(child.Name)) throw new IOException("远端返回了无效文件名。");
                string target = Path.Combine(localPath, child.Name);
                if (child.Directory)
                {
                    if (Directory.Exists(target)) throw new IOException("远端目录包含同名项目。");
                    Directory.CreateDirectory(target);
                    DownloadChildren(child.Path, target, depth + 1);
                }
                else
                {
                    using var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
                    remote.Download(child.Path, stream, protocol, progress, token);
                }
            }
        }
    }

    private static int UploadDirectory(RemoteFiles remote, string source, string destination,
        NetworkProtocol protocol, Action<long, long> progress, CancellationToken token)
    {
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("请先打开链接目标。");
        string comparisonName = Path.GetFileName(source);
        var comparison = protocol == NetworkProtocol.Ftp ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (remote.List(destination, protocol, token).Files.Any(item => item.Name.Equals(comparisonName, comparison)))
            throw new IOException("对端目录已有同名文件或目录。");
        string temporaryName = TransferDirectoryName();
        string temporary = RemoteFiles.Join(destination, temporaryName);
        var staging = new RemoteFile(temporaryName, temporary, true, -1, false);
        int skipped = 0;
        token.ThrowIfCancellationRequested();
        remote.CreateEntry(destination, temporaryName, true, protocol);
        try
        {
            UploadChildren(source, temporary, 0);
            token.ThrowIfCancellationRequested();
            remote.Rename(staging, destination, comparisonName, protocol);
        }
        catch
        {
            try { remote.Delete(staging, protocol); }
            catch (Exception error) { AppDiagnostics.Write("清理临时传输目录", error); }
            throw;
        }
        return skipped;

        void UploadChildren(string localPath, string remotePath, int depth)
        {
            if (depth >= 128) throw new IOException("文件目录嵌套过深。");
            foreach (var child in Directory.EnumerateFileSystemEntries(localPath))
            {
                token.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(child);
                if ((attributes & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    string name = Path.GetFileName(child);
                    remote.CreateEntry(remotePath, name, true, protocol);
                    UploadChildren(child, RemoteFiles.Join(remotePath, name), depth + 1);
                }
                else remote.Upload(new[] { child }, remotePath, protocol, progress, token);
            }
        }
    }

    private static string TransferDirectoryName() => ".superterm-folder-" + Guid.NewGuid().ToString("N") + ".part";
}

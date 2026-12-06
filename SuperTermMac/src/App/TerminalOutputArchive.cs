using System.Text;

namespace SuperTerm;

internal sealed class TerminalOutputArchive : IDisposable
{
    private string path;
    private StreamWriter writer;
    private Exception failure;

    public void Add(Cell[] row, bool wraps)
    {
        if (failure != null) return;
        try
        {
            if (writer == null)
            {
                path = Path.Combine(Path.GetTempPath(), $"SuperTerm-output-{Guid.NewGuid():N}.tmp");
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read | FileShare.Delete,
                    BufferSize = 65536, Options = FileOptions.DeleteOnClose
                };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                writer = new StreamWriter(new FileStream(path, options), new UTF8Encoding(false), 16384);
            }
            int end = row.Length;
            while (end > 0 && (row[end - 1].Trailing || row[end - 1].Text == null || (!wraps && row[end - 1].Text == " "))) end--;
            for (int index = 0; index < end; index++)
                if (!row[index].Trailing) writer.Write(row[index].Text ?? " ");
            if (!wraps) writer.WriteLine();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failure = error; }
    }

    public TerminalOutputSnapshot Snapshot(string current)
    {
        if (failure != null) throw new IOException("无法读取已归档的终端输出。", failure);
        writer?.Flush();
        var prefix = writer == null ? null : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            65536, FileOptions.SequentialScan | FileOptions.Asynchronous);
        return new TerminalOutputSnapshot(prefix, current);
    }

    public void Dispose() { writer?.Dispose(); }
}

internal sealed class TerminalOutputSnapshot(FileStream prefix, string current) : IDisposable
{
    private readonly long savedLength = prefix?.Length ?? 0;

    public async Task Write(Stream destination)
    {
        if (prefix != null)
        {
            byte[] block = new byte[65536];
            long remaining = savedLength;
            while (remaining > 0)
            {
                int count = await prefix.ReadAsync(block.AsMemory(0, (int)Math.Min(remaining, block.Length)));
                if (count == 0) throw new EndOfStreamException("终端输出归档提前结束。");
                await destination.WriteAsync(block.AsMemory(0, count));
                remaining -= count;
            }
        }
        await using var output = new StreamWriter(destination, new UTF8Encoding(false), 16384, leaveOpen: true);
        await output.WriteAsync(current);
    }

    public void Dispose() { prefix?.Dispose(); }
}

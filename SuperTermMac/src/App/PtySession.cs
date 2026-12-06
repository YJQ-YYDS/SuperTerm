using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Avalonia.Threading;

namespace SuperTerm;

internal sealed class PtySession : IDisposable
{
    private readonly Process process;
    private readonly Stream input;
    private readonly Action<string> received;
    private readonly Channel<byte[]> frames = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(48)
    {
        SingleReader = true,
        SingleWriter = true
    });
    private bool disposed;

    public PtySession(string executable, IEnumerable<string> arguments, string directory, Action<string> received,
        Action<int> closed, Action<string> shellChanged)
    {
        this.received = received;
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "superterm-pty"))
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = directory
        };
        start.ArgumentList.Add("80");
        start.ArgumentList.Add("24");
        start.ArgumentList.Add(executable);
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        process = Process.Start(start) ?? throw new IOException("无法启动终端进程。");
        input = process.StandardInput.BaseStream;
        _ = SendFrames();
        _ = ReadOutput(closed, shellChanged);
    }

    private async Task ReadOutput(Action<int> closed, Action<string> shellChanged)
    {
        int code = -1;
        try
        {
            Task<string> error = ReadStatus(shellChanged);
            using var reader = new StreamReader(process.StandardOutput.BaseStream, Encoding.UTF8);
            var buffer = new char[8192];
            int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) != 0)
            {
                string text = new(buffer, 0, count);
                await Dispatcher.UIThread.InvokeAsync(() => { if (!disposed) received(text); });
            }
            await process.WaitForExitAsync().ConfigureAwait(false);
            code = process.ExitCode;
            string textError = await error.ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(textError))
                Dispatcher.UIThread.Post(() => { if (!disposed) received(textError.Replace("\n", "\r\n")); });
        }
        catch (Exception error) when (error is IOException or InvalidOperationException) { }
        finally
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!disposed) closed(code);
                Dispose();
                process.Dispose();
            });
        }
    }

    private async Task<string> ReadStatus(Action<string> shellChanged)
    {
        const string prefix = "superterm-shell:";
        var error = new StringBuilder();
        while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                string path = line[prefix.Length..];
                Dispatcher.UIThread.Post(() => { if (!disposed) shellChanged(path); });
            }
            else if (error.Length < 8_192) error.AppendLine(line);
        }
        return error.ToString();
    }

    public void Send(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        for (int offset = 0; offset < bytes.Length; offset += 64 * 1024)
            WriteFrame(1, bytes.AsSpan(offset, Math.Min(64 * 1024, bytes.Length - offset)));
    }

    public void Resize(int columns, int rows)
    {
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(size, (ushort)columns);
        BinaryPrimitives.WriteUInt16LittleEndian(size[2..], (ushort)rows);
        WriteFrame(2, size);
    }

    private void WriteFrame(byte kind, ReadOnlySpan<byte> data)
    {
        if (disposed) return;
        var frame = new byte[5 + data.Length];
        frame[0] = kind;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(1, 4), (uint)data.Length);
        data.CopyTo(frame.AsSpan(5));
        if (!frames.Writer.TryWrite(frame))
            received("\r\n[终端输入队列已满，请稍后重试。]\r\n");
    }

    private async Task SendFrames()
    {
        try
        {
            await foreach (var frame in frames.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                await input.WriteAsync(frame).ConfigureAwait(false);
                await input.FlushAsync().ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        frames.Writer.TryComplete();
        input.Dispose();
    }
}

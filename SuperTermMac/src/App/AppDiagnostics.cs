namespace SuperTerm;

internal static class AppDiagnostics
{
    private static readonly object Gate = new();

    public static void Write(string operation, Exception error = null)
    {
        if (!OperatingSystem.IsMacOS()) return;
        lock (Gate)
        {
            try
            {
                string directory = ProfileStore.DataDirectory;
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, "diagnostics.log");
                if (new FileInfo(path) is { Exists: true, Length: > 65536 }) File.WriteAllText(path, "");
                string detail = error == null ? "" : $" {error.GetType().FullName}{Environment.NewLine}{error.StackTrace}";
                File.AppendAllText(path, $"{DateTimeOffset.Now:O} {operation}{detail}{Environment.NewLine}");
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
        }
    }
}

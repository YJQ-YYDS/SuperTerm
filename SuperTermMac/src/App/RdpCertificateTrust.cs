using System.Security.Cryptography;
using System.Text;

namespace SuperTerm;

internal static class RdpCertificateTrust
{
    private const string Prefix = "SHA-256 ";

    public static string Fingerprint(string details)
    {
        var lines = details.Split('\n', 3);
        if (lines.Length != 3 || !lines[1].StartsWith(Prefix, StringComparison.Ordinal)) return null;
        string value = lines[1][Prefix.Length..].Trim();
        return value.Length == 64 && value.All(Uri.IsHexDigit) ? value.ToLowerInvariant() : null;
    }

    public static string Read(string directory, string host, int port)
    {
        try { return File.ReadAllText(PathFor(directory, host, port)).Trim(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void Remember(string directory, string host, int port, string fingerprint)
    {
        ProfileStore.WriteAtomically(PathFor(directory, host, port),
            stream => stream.Write(Encoding.ASCII.GetBytes(fingerprint)));
    }

    private static string PathFor(string directory, string host, int port)
    {
        string address = FormattableString.Invariant($"{host.Trim().ToLowerInvariant()}\n{port}");
        return Path.Combine(directory, "rdp-trust", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address))));
    }
}

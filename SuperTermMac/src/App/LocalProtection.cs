using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace SuperTerm;

internal static class LocalProtection
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string Service = "app.superterm.desktop";
    private const string Account = "local-data-key-v1";
    private const int KeySize = 32, NonceSize = 12, TagSize = 16;
    private const int ItemNotFound = -25300, DuplicateItem = -25299;
    private static readonly object Gate = new();

    public static byte[] Protect(byte[] data, byte[] entropy, DataProtectionScope scope)
    {
        if (!OperatingSystem.IsMacOS()) return ProtectedData.Protect(data, entropy, scope);
        byte[] result = new byte[1 + NonceSize + TagSize + data.Length];
        result[0] = 1;
        var nonce = result.AsSpan(1, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        var key = ReadKey(create: true);
        try
        {
            using var cipher = new AesGcm(key, TagSize);
            cipher.Encrypt(nonce, data, result.AsSpan(1 + NonceSize + TagSize), result.AsSpan(1 + NonceSize, TagSize), entropy);
            return result;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public static byte[] Unprotect(byte[] data, byte[] entropy, DataProtectionScope scope)
    {
        if (!OperatingSystem.IsMacOS()) return ProtectedData.Unprotect(data, entropy, scope);
        if (data.Length < 1 + NonceSize + TagSize || data[0] != 1)
            throw new CryptographicException("凭据格式无效。");
        var key = ReadKey(create: false);
        byte[] result = new byte[data.Length - 1 - NonceSize - TagSize];
        try
        {
            using var cipher = new AesGcm(key, TagSize);
            cipher.Decrypt(data.AsSpan(1, NonceSize), data.AsSpan(1 + NonceSize + TagSize),
                data.AsSpan(1 + NonceSize, TagSize), result, entropy);
            return result;
        }
        catch { CryptographicOperations.ZeroMemory(result); throw; }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static byte[] ReadKey(bool create)
    {
        lock (Gate)
        {
            int status = FindKey(out var key);
            if (status == 0) return key;
            if (status != ItemNotFound || !create) throw KeychainError(status);
            byte[] candidate = RandomNumberGenerator.GetBytes(KeySize);
            try
            {
                status = SecKeychainAddGenericPassword(IntPtr.Zero, Service.Length, Service, Account.Length, Account,
                    candidate.Length, candidate, IntPtr.Zero);
                if (status == 0) return (byte[])candidate.Clone();
                if (status == DuplicateItem && (status = FindKey(out key)) == 0) return key;
                throw KeychainError(status);
            }
            finally { CryptographicOperations.ZeroMemory(candidate); }
        }
    }

    private static int FindKey(out byte[] key)
    {
        key = null;
        int status = SecKeychainFindGenericPassword(IntPtr.Zero, Service.Length, Service, Account.Length, Account,
            out int length, out IntPtr pointer, IntPtr.Zero);
        if (status != 0) return status;
        try
        {
            if (length != KeySize) throw new IOException("系统钥匙串中的 SuperTerm 密钥格式无效。");
            key = new byte[KeySize];
            Marshal.Copy(pointer, key, 0, KeySize);
            return 0;
        }
        finally { SecKeychainItemFreeContent(IntPtr.Zero, pointer); }
    }

    private static IOException KeychainError(int status) => new($"无法访问 SuperTerm 的系统钥匙串项目（{status}）。");

    [DllImport(Security, CharSet = CharSet.Ansi)]
    private static extern int SecKeychainFindGenericPassword(IntPtr keychains, int serviceLength, string service,
        int accountLength, string account, out int length, out IntPtr data, IntPtr item);

    [DllImport(Security, CharSet = CharSet.Ansi)]
    private static extern int SecKeychainAddGenericPassword(IntPtr keychain, int serviceLength, string service,
        int accountLength, string account, int length, byte[] data, IntPtr item);

    [DllImport(Security)]
    private static extern int SecKeychainItemFreeContent(IntPtr attributes, IntPtr data);
}

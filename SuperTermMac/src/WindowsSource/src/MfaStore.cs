using ProtectedData = SuperTerm.LocalProtection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace SuperTerm
{
    [DataContract]
    internal sealed class MfaAccount
    {
        [DataMember] public Guid Id = Guid.NewGuid();
        [DataMember] public string Name;
        [DataMember] public string Issuer;
        [DataMember] public byte[] Secret;
        [DataMember] public string Algorithm = "SHA1";
        [DataMember] public int Digits = 6;
        [DataMember] public int Period = 30;

        public static MfaAccount Parse(string value, string name, string issuer)
        {
            var account = new MfaAccount { Name = name.Trim(), Issuer = issuer.Trim() };
            value = value.Trim();
            if (value.Length > 4096) throw new InvalidDataException("MFA 输入过长。");
            if (value.StartsWith("otpauth:", StringComparison.OrdinalIgnoreCase))
            {
                Uri uri;
                if (!Uri.TryCreate(value, UriKind.Absolute, out uri) ||
                    !String.Equals(uri.Host, "totp", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请选择 TOTP 类型的 otpauth 链接。");
                string label = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
                int split = label.IndexOf(':');
                if (account.Name.Length == 0) account.Name = label.Substring(split + 1).Trim();
                if (account.Issuer.Length == 0 && split >= 0) account.Issuer = label.Substring(0, split).Trim();
                var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string option in uri.Query.TrimStart('?').Split('&'))
                {
                    int equals = option.IndexOf('=');
                    if (equals <= 0) continue;
                    string key = Uri.UnescapeDataString(option.Substring(0, equals));
                    if (options.ContainsKey(key)) throw new InvalidDataException("MFA 链接包含重复参数。");
                    options.Add(key, Uri.UnescapeDataString(option.Substring(equals + 1).Replace("+", " ")));
                }
                string setting;
                if (issuer.Trim().Length == 0 && options.TryGetValue("issuer", out setting)) account.Issuer = setting.Trim();
                if (options.TryGetValue("algorithm", out setting)) account.Algorithm = setting.ToUpperInvariant();
                if (options.TryGetValue("digits", out setting) && !Int32.TryParse(setting, NumberStyles.None, CultureInfo.InvariantCulture, out account.Digits))
                    throw new InvalidDataException("验证码位数无效。");
                if (options.TryGetValue("period", out setting) && !Int32.TryParse(setting, NumberStyles.None, CultureInfo.InvariantCulture, out account.Period))
                    throw new InvalidDataException("验证码更新间隔无效。");
                if (!options.TryGetValue("secret", out value)) throw new InvalidDataException("MFA 链接缺少密钥。");
            }
            account.Secret = DecodeBase32(value);
            try { account.Validate(); return account; }
            catch { account.Clear(); throw; }
        }

        private static byte[] DecodeBase32(string value)
        {
            string text = Regex.Replace(value, @"\s", "").TrimEnd('=').ToUpperInvariant();
            if (text.Length < 8 || text.Length > 205 || text.Length % 8 == 1 || text.Length % 8 == 3 || text.Length % 8 == 6)
                throw new InvalidDataException("请输入有效的 Base32 密钥。");
            var result = new byte[text.Length * 5 / 8];
            int offset = 0, bits = 0, buffer = 0;
            foreach (char c in text)
            {
                int digit = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(c);
                if (digit < 0) throw new InvalidDataException("请输入有效的 Base32 密钥。");
                buffer = (buffer << 5) | digit;
                bits += 5;
                if (bits < 8) continue;
                bits -= 8;
                result[offset++] = (byte)(buffer >> bits);
            }
            if ((buffer & ((1 << bits) - 1)) != 0) throw new InvalidDataException("Base32 密钥末尾无效。");
            return result;
        }

        public void Validate()
        {
            if (Id == Guid.Empty || String.IsNullOrWhiteSpace(Name) || Name.Length > 120 ||
                Name.Any(Char.IsControl) || Issuer == null || Issuer.Length > 120 || Issuer.Any(Char.IsControl) ||
                Secret == null || Secret.Length < 5 || Secret.Length > 128 ||
                (Algorithm != "SHA1" && Algorithm != "SHA256" && Algorithm != "SHA512") ||
                (Digits != 6 && Digits != 8) || Period < 5 || Period > 300)
                throw new InvalidDataException("MFA 账号参数无效。请填写账号名称，并检查密钥、算法、位数和更新间隔。");
        }

        public string Code(long unixSeconds)
        {
            var counter = new byte[8];
            long step = unixSeconds / Period;
            for (int i = counter.Length - 1; i >= 0; i--)
            {
                counter[i] = (byte)step;
                step >>= 8;
            }
            using (HMAC hash = Algorithm == "SHA1" ? (HMAC)new HMACSHA1(Secret) :
                Algorithm == "SHA256" ? (HMAC)new HMACSHA256(Secret) : new HMACSHA512(Secret))
            {
                byte[] digest = hash.ComputeHash(counter);
                int offset = digest[digest.Length - 1] & 15;
                int number = ((digest[offset] & 127) << 24) | (digest[offset + 1] << 16) |
                    (digest[offset + 2] << 8) | digest[offset + 3];
                Array.Clear(digest, 0, digest.Length);
                return (number % (Digits == 6 ? 1000000 : 100000000)).ToString("D" + Digits, CultureInfo.InvariantCulture);
            }
        }

        public string ProvisioningUri()
        {
            const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
            var encoded = new System.Text.StringBuilder((Secret.Length * 8 + 4) / 5);
            int bits = 0, buffer = 0;
            foreach (byte value in Secret)
            {
                buffer = (buffer << 8) | value;
                bits += 8;
                while (bits >= 5)
                {
                    bits -= 5;
                    encoded.Append(alphabet[(buffer >> bits) & 31]);
                }
            }
            if (bits != 0) encoded.Append(alphabet[(buffer << (5 - bits)) & 31]);
            string label = Uri.EscapeDataString(Name);
            if (Issuer.Length != 0) label = Uri.EscapeDataString(Issuer) + ":" + label;
            return "otpauth://totp/" + label + "?secret=" + encoded +
                (Issuer.Length == 0 ? "" : "&issuer=" + Uri.EscapeDataString(Issuer)) + "&algorithm=" + Algorithm +
                "&digits=" + Digits.ToString(CultureInfo.InvariantCulture) + "&period=" + Period.ToString(CultureInfo.InvariantCulture);
        }

        public void Clear()
        {
            if (Secret != null) Array.Clear(Secret, 0, Secret.Length);
        }
    }

    internal sealed class MfaStore
    {
        internal const int MaxFileSize = 2 * 1024 * 1024;
        private const int MaxAccounts = 256;
        private readonly string path;

        public MfaStore(string directory) { path = Path.Combine(directory, "mfa.dat"); }

        internal static bool IsReadError(Exception error)
        {
            return error is IOException || error is UnauthorizedAccessException || error is CryptographicException ||
                error is SerializationException || error is System.Xml.XmlException;
        }

        internal string ReadCurrentCode(Guid id, CancellationToken token, out string notice)
        {
            notice = null;
            MfaAccount[] accounts;
            try { accounts = Load(); }
            catch (Exception error)
            {
                if (!IsReadError(error)) throw;
                notice = "无法读取本机 MFA 账号，请手动完成认证。";
                return null;
            }
            try
            {
                var account = accounts.FirstOrDefault(item => item.Id == id);
                if (account == null)
                {
                    notice = "所绑定的 MFA 账号已不存在，请手动输入验证码或重新绑定。";
                    return null;
                }
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                long remaining = account.Period - now % account.Period;
                if (remaining <= 2) token.WaitHandle.WaitOne(TimeSpan.FromSeconds(remaining));
                token.ThrowIfCancellationRequested();
                return account.Code(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
            finally { Clear(accounts); }
        }

        public MfaAccount[] Load()
        {
            byte[] encrypted;
            try { encrypted = ReadFile(path); }
            catch (FileNotFoundException) { return new MfaAccount[0]; }
            catch (DirectoryNotFoundException) { return new MfaAccount[0]; }
            byte[] clear = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            try { return Decode(clear); }
            finally { Array.Clear(clear, 0, clear.Length); }
        }

        public int Add(MfaAccount[] imported)
        {
            int added = 0;
            Update(accounts =>
            {
                foreach (var item in imported)
                {
                    item.Validate();
                    if (accounts.Any(account => account.Algorithm == item.Algorithm && account.Period == item.Period &&
                        account.Digits == item.Digits && account.Secret.SequenceEqual(item.Secret))) continue;
                    item.Id = Guid.NewGuid();
                    accounts.Add(item);
                    added++;
                }
                return added != 0;
            });
            return added;
        }

        public void Remove(Guid id)
        {
            Update(accounts =>
            {
                var account = accounts.FirstOrDefault(item => item.Id == id);
                if (account == null) return false;
                accounts.Remove(account);
                account.Clear();
                return true;
            });
        }

        private void Update(Func<List<MfaAccount>, bool> update)
        {
            using (var gate = new Mutex(false, @"Local\SuperTerm.Mfa"))
            {
                try
                {
                    if (!gate.WaitOne(3000)) throw new IOException("MFA 数据正在更新，请稍后重试。");
                }
                catch (AbandonedMutexException) { }
                try
                {
                    var existing = Load();
                    try
                    {
                        var accounts = existing.ToList();
                        if (!update(accounts)) return;
                        byte[] clear = Encode(accounts.ToArray());
                        try
                        {
                            byte[] encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
                            ProfileStore.WriteAtomically(path, stream => stream.Write(encrypted, 0, encrypted.Length));
                        }
                        finally { Array.Clear(clear, 0, clear.Length); }
                    }
                    finally { Clear(existing); }
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        internal static void Clear(IEnumerable<MfaAccount> accounts)
        {
            foreach (var account in accounts) if (account != null) account.Clear();
        }

        internal static byte[] ReadFile(string path)
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (file.Length < 1 || file.Length > MaxFileSize) throw new InvalidDataException("MFA 文件大小无效。");
                using (var reader = new BinaryReader(file)) return reader.ReadBytes((int)file.Length);
            }
        }

        internal static byte[] Encode(MfaAccount[] accounts)
        {
            Validate(accounts);
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(MfaAccount[])).WriteObject(stream, accounts);
                try { return stream.ToArray(); }
                finally { Array.Clear(stream.GetBuffer(), 0, (int)stream.Length); }
            }
        }

        internal static MfaAccount[] Decode(byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes, false))
            {
                var accounts = (MfaAccount[])new DataContractJsonSerializer(typeof(MfaAccount[])).ReadObject(stream);
                try { Validate(accounts); return accounts; }
                catch { if (accounts != null) Clear(accounts); throw; }
            }
        }

        private static void Validate(MfaAccount[] accounts)
        {
            if (accounts == null || accounts.Length > MaxAccounts || accounts.Any(account => account == null))
                throw new InvalidDataException("MFA 账号列表无效，最多支持 256 个账号。");
            foreach (var account in accounts) account.Validate();
            if (accounts.Select(account => account.Id).Distinct().Count() != accounts.Length)
                throw new InvalidDataException("MFA 数据包含重复账号标识。");
        }
    }

    internal static class MfaBackup
    {
        private static readonly byte[] Signature = System.Text.Encoding.ASCII.GetBytes("STMFA001");
        private const int SaltLength = 16, NonceLength = 12, TagBits = 128, Iterations = 600000;

        internal static bool ValidPassword(string password)
        {
            return !String.IsNullOrWhiteSpace(password) && password.Trim().Length >= 12 && password.Length <= 128;
        }

        public static void Export(string path, MfaAccount[] accounts, string password)
        {
            if (!ValidPassword(password)) throw new InvalidDataException("MFA 备份口令须至少 12 个字符。");
            byte[] header = new byte[Signature.Length + SaltLength + NonceLength];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(header);
            Buffer.BlockCopy(Signature, 0, header, 0, Signature.Length);
            byte[] clear = MfaStore.Encode(accounts);
            try
            {
                byte[] encrypted = Transform(true, header, clear, password);
                ProfileStore.WriteAtomically(path, stream =>
                {
                    stream.Write(header, 0, header.Length);
                    stream.Write(encrypted, 0, encrypted.Length);
                });
            }
            finally { Array.Clear(clear, 0, clear.Length); }
        }

        public static MfaAccount[] Import(string path, string password)
        {
            byte[] file = MfaStore.ReadFile(path);
            int headerLength = Signature.Length + SaltLength + NonceLength;
            if (file.Length <= headerLength + TagBits / 8 || !file.Take(Signature.Length).SequenceEqual(Signature))
                throw new InvalidDataException("无法识别这个 SuperTerm MFA 加密备份。");
            byte[] clear;
            try { clear = Transform(false, file.Take(headerLength).ToArray(), file.Skip(headerLength).ToArray(), password); }
            catch (InvalidCipherTextException) { throw new InvalidDataException("口令错误，或 MFA 备份文件已损坏。"); }
            try { return MfaStore.Decode(clear); }
            finally { Array.Clear(clear, 0, clear.Length); }
        }

        private static byte[] Transform(bool encrypt, byte[] header, byte[] data, string password)
        {
            byte[] salt = header.Skip(Signature.Length).Take(SaltLength).ToArray();
            byte[] nonce = header.Skip(Signature.Length + SaltLength).ToArray();
            using (var kdf = new Rfc2898DeriveBytes(password, salt, Iterations, HashAlgorithmName.SHA256))
            {
                byte[] key = kdf.GetBytes(32);
                try
                {
                    var cipher = new GcmBlockCipher(new AesEngine());
                    cipher.Init(encrypt, new AeadParameters(new KeyParameter(key), TagBits, nonce, header));
                    byte[] output = new byte[cipher.GetOutputSize(data.Length)];
                    try
                    {
                        int length = cipher.ProcessBytes(data, 0, data.Length, output, 0);
                        cipher.DoFinal(output, length);
                        return output;
                    }
                    catch { Array.Clear(output, 0, output.Length); throw; }
                }
                finally { Array.Clear(key, 0, key.Length); }
            }
        }
    }
}

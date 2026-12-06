using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SuperTerm
{
    internal sealed class MfaMigration
    {
        private const string Prefix = "otpauth-migration://offline";
        public readonly List<MfaAccount> Accounts = new List<MfaAccount>();
        public int Skipped { get; private set; }
        public int BatchSize { get; private set; }
        public int BatchIndex { get; private set; }

        public static bool IsLink(string value)
        {
            return value.TrimStart().StartsWith(Prefix + "?", StringComparison.OrdinalIgnoreCase);
        }

        public static MfaMigration Parse(string value)
        {
            Uri link;
            if (value.Length > 16384 || !IsLink(value) || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out link))
                throw InvalidCode();
            string data = null;
            foreach (string parameter in link.Query.TrimStart('?').Split('&'))
            {
                if (!parameter.StartsWith("data=", StringComparison.Ordinal)) continue;
                if (data != null) throw InvalidCode();
                data = Uri.UnescapeDataString(parameter.Substring(5));
            }
            if (String.IsNullOrEmpty(data)) throw InvalidCode();
            byte[] bytes;
            try { bytes = Convert.FromBase64String(data); }
            catch (FormatException) { throw InvalidCode(); }
            var result = new MfaMigration { BatchSize = 1 };
            try
            {
                var reader = new WireReader(bytes, 0, bytes.Length);
                int field, wire, version = 1;
                while (reader.TryTag(out field, out wire))
                {
                    if (field == 1 && wire == 2)
                    {
                        if (result.Accounts.Count + result.Skipped >= 256) throw InvalidCode();
                        var account = ReadAccount(reader.ReadMessage());
                        if (account == null) result.Skipped++;
                        else result.Accounts.Add(account);
                    }
                    else if (field == 2 && wire == 0) version = reader.ReadNumber();
                    else if (field == 3 && wire == 0) result.BatchSize = reader.ReadNumber();
                    else if (field == 4 && wire == 0) result.BatchIndex = reader.ReadNumber();
                    else reader.Skip(wire);
                }
                if (version != 1 || result.BatchSize < 1 || result.BatchIndex >= result.BatchSize) throw InvalidCode();
                if (result.Accounts.Count == 0) throw new InvalidDataException("此迁移码没有可导入的 TOTP 账号。HOTP 计数型账号暂不支持。");
                return result;
            }
            catch { MfaStore.Clear(result.Accounts); throw; }
            finally { Array.Clear(bytes, 0, bytes.Length); }
        }

        private static MfaAccount ReadAccount(WireReader reader)
        {
            var account = new MfaAccount { Name = "", Issuer = "" };
            int algorithm = 0, digits = 0, kind = 0, field, wire;
            bool valid = false;
            try
            {
                while (reader.TryTag(out field, out wire))
                {
                    if (field == 1 && wire == 2)
                    {
                        account.Clear();
                        account.Secret = reader.ReadBytes(128);
                    }
                    else if (field == 2 && wire == 2) account.Name = reader.ReadText();
                    else if (field == 3 && wire == 2) account.Issuer = reader.ReadText();
                    else if (field == 4 && wire == 0) algorithm = reader.ReadNumber();
                    else if (field == 5 && wire == 0) digits = reader.ReadNumber();
                    else if (field == 6 && wire == 0) kind = reader.ReadNumber();
                    else reader.Skip(wire);
                }
                if (kind != 2 || algorithm > 3 || digits > 2) return null;
                string issuerPrefix = account.Issuer + ":";
                if (account.Issuer.Length != 0 && account.Name.StartsWith(issuerPrefix, StringComparison.OrdinalIgnoreCase))
                    account.Name = account.Name.Substring(issuerPrefix.Length).Trim();
                account.Algorithm = algorithm == 2 ? "SHA256" : algorithm == 3 ? "SHA512" : "SHA1";
                account.Digits = digits == 2 ? 8 : 6;
                account.Validate();
                valid = true;
                return account;
            }
            catch (InvalidDataException) { return null; }
            finally { if (!valid) account.Clear(); }
        }

        private static InvalidDataException InvalidCode()
        {
            return new InvalidDataException("Google 验证器迁移码无效或版本不受支持，请重新扫描。");
        }

        private sealed class WireReader
        {
            private static readonly Encoding TextEncoding = new UTF8Encoding(false, true);
            private readonly byte[] buffer;
            private readonly int end;
            private int offset;

            public WireReader(byte[] buffer, int offset, int end) { this.buffer = buffer; this.offset = offset; this.end = end; }

            public bool TryTag(out int field, out int wire)
            {
                if (offset == end) { field = wire = 0; return false; }
                int tag = ReadNumber();
                field = tag >> 3;
                wire = tag & 7;
                if (field == 0) throw InvalidCode();
                return true;
            }

            public int ReadNumber()
            {
                ulong result = ReadVarint();
                if (result > Int32.MaxValue) throw InvalidCode();
                return (int)result;
            }

            private ulong ReadVarint()
            {
                ulong value = 0;
                for (int shift = 0; shift < 64 && offset < end; shift += 7)
                {
                    int next = buffer[offset++];
                    if (shift == 63 && next > 1) break;
                    value |= (ulong)(next & 127) << shift;
                    if (next < 128) return value;
                }
                throw InvalidCode();
            }

            private int ReadLength()
            {
                int size = ReadNumber();
                if (size > end - offset) throw InvalidCode();
                return size;
            }

            public WireReader ReadMessage()
            {
                int size = ReadLength();
                var message = new WireReader(buffer, offset, offset + size);
                offset += size;
                return message;
            }

            public byte[] ReadBytes(int limit)
            {
                int size = ReadLength();
                if (size > limit) throw InvalidCode();
                var bytes = new byte[size];
                Buffer.BlockCopy(buffer, offset, bytes, 0, size);
                offset += size;
                return bytes;
            }

            public string ReadText()
            {
                int size = ReadLength();
                if (size > 640) throw InvalidCode();
                try { return TextEncoding.GetString(buffer, offset, size).Trim(); }
                catch (DecoderFallbackException) { throw InvalidCode(); }
                finally { offset += size; }
            }

            public void Skip(int wire)
            {
                if (wire == 0) { ReadVarint(); return; }
                int size = wire == 2 ? ReadLength() : wire == 1 ? 8 : wire == 5 ? 4 : -1;
                if (size < 0 || size > end - offset) throw InvalidCode();
                offset += size;
            }
        }
    }
}

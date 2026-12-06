using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Xml;
using ICSharpCode.SharpZipLib.Zip;

namespace SuperTerm
{
    internal sealed class SessionArchive : IDisposable
    {
        private const string CredentialsName = "superterm-credentials-v1.dat";
        // Keep the authenticated v1 credential schema readable across product renames.
        private const string CredentialContract = "http://schemas.datacontract.org/2004/07/" + ProfileStore.LegacyProductName;
        private const int CredentialLimit = 32 * 1024 * 1024;
        private const int MetadataLimit = 2 * 1024 * 1024;
        private readonly Dictionary<Guid, SavedCredential> credentials = new Dictionary<Guid, SavedCredential>();
        private readonly Dictionary<Guid, PackedKey> keys = new Dictionary<Guid, PackedKey>();
        private readonly Dictionary<Guid, string> installed = new Dictionary<Guid, string>();
        private bool committed;
        public SessionCatalog Catalog { get; private set; }
        public int SkippedXshellSessions { get; private set; }

        private SessionArchive() { }

        internal SessionArchive(SessionCatalog catalog, int skippedXshellSessions)
        {
            Catalog = catalog;
            SkippedXshellSessions = skippedXshellSessions;
        }

        public static bool NeedsPassword(Stream stream)
        {
            using (var zip = new ZipFile(stream, true))
                return zip.Cast<ZipEntry>().Any(entry => IsSessionEntry(entry.Name) && entry.IsCrypted);
        }

        public static SessionArchive Read(Stream stream, string password)
        {
            stream.Position = 0;
            var archive = new SessionArchive();
            try
            {
                using (var zip = new ZipFile(stream, true))
                {
                    var entries = zip.Cast<ZipEntry>().Where(entry => IsSessionEntry(entry.Name)).ToArray();
                    if (entries.GroupBy(entry => SessionCatalogStore.IsCatalogEntry(entry.Name) ? SessionCatalogStore.EntryName : entry.Name,
                        StringComparer.Ordinal).Any(group => group.Count() > 1))
                        throw new InvalidDataException("会话包中包含重复条目。");
                    var metadata = entries.FirstOrDefault(entry => SessionCatalogStore.IsCatalogEntry(entry.Name));
                    var secrets = entries.FirstOrDefault(entry => entry.Name == CredentialsName);
                    zip.Password = password;
                    if (metadata != null)
                    {
                        byte[] bytes = ReadEntry(zip, metadata, MetadataLimit);
                        using (var buffer = new MemoryStream(bytes, false)) archive.Catalog = SessionCatalogStore.Read(buffer, bytes.Length);
                        foreach (var profile in archive.Catalog.Sessions)
                        {
                            profile.ProtectedPassword = profile.ProtectedKeyPassphrase = null;
                            profile.ClearMfaBinding();
                        }
                        if (secrets != null)
                        {
                            if (metadata.AESKeySize == 0 || secrets.AESKeySize == 0)
                                throw new InvalidDataException("会话凭据必须来自 AES 加密的会话包。");
                            archive.ReadCredentials(zip, secrets, bytes);
                        }
                    }
                    else if (secrets != null) throw new InvalidDataException("会话包缺少会话目录。");
                    else if (entries.Any(entry => entry.IsCrypted))
                        throw new InvalidDataException("请先将旧版加密会话包转换为 SuperTerm 1.3.7 会话包。");
                }
                if (archive.Catalog == null)
                {
                    stream.Position = 0;
                    archive.Catalog = SessionCatalogStore.Import(stream);
                }
                return archive;
            }
            catch { archive.Dispose(); throw; }
        }

        public static void Export(Stream stream, SessionCatalog catalog, string password, bool includePasswords, bool includeKeys)
        {
            if (String.IsNullOrEmpty(password))
            {
                if (includePasswords || includeKeys) throw new InvalidDataException("导出凭据时必须设置 ZIP 加密口令。");
                SessionCatalogStore.Export(stream, catalog);
                return;
            }
            if (!ValidExportPassword(password))
                throw new InvalidDataException("ZIP 加密口令须为 3–99 个半角字符，且不能全为空格。");
            using (var metadata = new MemoryStream())
            using (var zip = new ZipOutputStream(stream) { IsStreamOwner = false, Password = password })
            {
                SessionCatalogStore.WriteExportMetadata(metadata, catalog);
                byte[] bytes = metadata.ToArray();
                WriteEntry(zip, SessionCatalogStore.EntryName, bytes, bytes.Length);
                if (includePasswords || includeKeys)
                    WriteCredentials(zip, catalog, bytes, includePasswords, includeKeys);
                zip.Finish();
            }
        }

        public static bool ValidExportPassword(string password)
        {
            return !String.IsNullOrWhiteSpace(password) && password.Trim().Length >= 3 && password.Length <= 99 &&
                password.All(character => character >= ' ' && character <= '~');
        }

        public void Apply(Guid id, SessionProfile profile)
        {
            SavedCredential secret;
            if (!credentials.TryGetValue(id, out secret)) return;
            if (secret.Password != null) profile.ProtectedPassword = SessionProfile.ProtectPortableSecret(secret.Password);
            if (secret.Key == Guid.Empty) return;
            string reference;
            if (!installed.TryGetValue(secret.Key, out reference))
            {
                var key = keys[secret.Key];
                reference = PrivateKeyStore.Store(key.Content, key.Name, key.Note).Reference;
                installed.Add(secret.Key, reference);
            }
            profile.KeyPath = reference;
            profile.ProtectedKeyPassphrase = SessionProfile.ProtectPortableSecret(secret.Passphrase);
        }

        public void Commit() { committed = true; }

        public void Dispose()
        {
            foreach (var secret in credentials.Values) secret.Clear();
            foreach (var key in keys.Values) Clear(key.Content);
            if (!committed)
                foreach (string reference in installed.Values)
                    try { PrivateKeyStore.Remove(reference); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
        }

        private static bool IsSessionEntry(string name)
        {
            return SessionCatalogStore.IsCatalogEntry(name) || name == CredentialsName ||
                name == ProfileStore.ExportEntryName || name == ProfileStore.LegacyExportEntryName;
        }

        private static byte[] ReadEntry(ZipFile zip, ZipEntry entry, int limit)
        {
            if (entry.Size < 1 || entry.Size > limit) throw new InvalidDataException("会话包内容大小无效。");
            byte[] bytes = new byte[(int)entry.Size];
            try
            {
                using (var input = zip.GetInputStream(entry))
                {
                    int position = 0;
                    while (position < bytes.Length)
                    {
                        int read = input.Read(bytes, position, bytes.Length - position);
                        if (read == 0) throw new InvalidDataException("会话包内容不完整。");
                        position += read;
                    }
                    if (input.ReadByte() != -1) throw new InvalidDataException("会话包的条目大小不符。");
                }
                return bytes;
            }
            catch { Clear(bytes); throw; }
        }

        private static void WriteEntry(ZipOutputStream zip, string name, byte[] bytes, int length)
        {
            zip.PutNextEntry(new ZipEntry(name) { AESKeySize = 256, Size = length, IsUnicodeText = true });
            zip.Write(bytes, 0, length);
            zip.CloseEntry();
        }

        private static byte[] Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(bytes);
        }

        private void ReadCredentials(ZipFile zip, ZipEntry entry, byte[] metadata)
        {
            var bytes = ReadEntry(zip, entry, CredentialLimit);
            PortableCredentials payload = null;
            try
            {
                using (var reader = XmlDictionaryReader.CreateBinaryReader(bytes, XmlDictionaryReaderQuotas.Max))
                    payload = (PortableCredentials)new DataContractSerializer(typeof(PortableCredentials)).ReadObject(reader);
                if (payload == null || payload.MetadataHash == null || !payload.MetadataHash.SequenceEqual(Hash(metadata)) ||
                    payload.Keys == null || payload.Sessions == null || payload.Keys.Count > 12000 || payload.Sessions.Count > Catalog.Sessions.Count)
                    throw new InvalidDataException("会话与凭据数据不匹配。");
                foreach (var key in payload.Keys)
                {
                    if (key == null || key.Id == Guid.Empty || keys.ContainsKey(key.Id) || key.Content == null ||
                        key.Content.Length < 1 || key.Content.Length > PrivateKeyStore.MaxBytes || key.Name == null || key.Name.Length > 255 ||
                        key.Note == null || key.Note.Length > PrivateKeyStore.MaxNoteLength || key.Note.Any(Char.IsControl))
                        throw new InvalidDataException("会话包的私钥数据无效。");
                    keys.Add(key.Id, key);
                }
                var profiles = Catalog.Sessions.ToDictionary(profile => profile.Id);
                foreach (var secret in payload.Sessions)
                {
                    SessionProfile profile;
                    if (secret == null || !profiles.TryGetValue(secret.Id, out profile) || credentials.ContainsKey(secret.Id) ||
                        (secret.Password != null && (secret.Password.Length > 8192 || !profile.CanSavePassword)) ||
                        (secret.Key != Guid.Empty && (profile.IsSerial || !profile.UsesSsh || String.IsNullOrEmpty(profile.KeyPath) ||
                            !keys.ContainsKey(secret.Key))) || (secret.Passphrase != null &&
                            (secret.Passphrase.Length > 8192 || secret.Key == Guid.Empty || profile.KeyWithoutPassphrase)))
                        throw new InvalidDataException("会话包的凭据数据无效。");
                    credentials.Add(secret.Id, secret);
                }
            }
            catch { if (payload != null) payload.Clear(); throw; }
            finally { Clear(bytes); }
        }

        private static void WriteCredentials(ZipOutputStream zip, SessionCatalog catalog, byte[] metadata,
            bool includePasswords, bool includeKeys)
        {
            var payload = new PortableCredentials { MetadataHash = Hash(metadata), Keys = new List<PackedKey>(), Sessions = new List<SavedCredential>() };
            var seen = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            try
            {
                foreach (var profile in catalog.Sessions)
                {
                    var secret = new SavedCredential { Id = profile.Id };
                    payload.Sessions.Add(secret);
                    if (includePasswords && profile.CanSavePassword)
                        secret.Password = SessionProfile.ReadPortableSecret(profile.ProtectedPassword);
                    if (includeKeys && !profile.IsSerial && profile.UsesSsh && !String.IsNullOrEmpty(profile.KeyPath))
                    {
                        Guid keyId;
                        if (!seen.TryGetValue(profile.KeyPath, out keyId))
                        {
                            var key = new PackedKey { Id = Guid.NewGuid() };
                            payload.Keys.Add(key);
                            try { key.Content = PrivateKeyStore.ReadForExport(profile.KeyPath, out key.Name, out key.Note); }
                            catch (Exception error) { throw new InvalidDataException("无法读取会话「" + profile.Name + "」的私钥。", error); }
                            keyId = key.Id;
                            total += key.Content.Length;
                            seen.Add(profile.KeyPath, keyId);
                        }
                        secret.Key = keyId;
                        secret.Passphrase = SessionProfile.ReadPortableSecret(profile.ProtectedKeyPassphrase);
                    }
                    total += (secret.Password == null ? 0 : secret.Password.Length) + (secret.Passphrase == null ? 0 : secret.Passphrase.Length);
                    if (total > CredentialLimit) throw new InvalidDataException("凭据数据超出大小限制，请分批导出。");
                }
                payload.Sessions.RemoveAll(secret => secret.Password == null && secret.Key == Guid.Empty);
                if (payload.Sessions.Count == 0) return;
                using (var buffer = new MemoryStream())
                {
                    try
                    {
                        using (var writer = XmlDictionaryWriter.CreateBinaryWriter(buffer, null, null, false))
                            new DataContractSerializer(typeof(PortableCredentials)).WriteObject(writer, payload);
                        if (buffer.Length > CredentialLimit) throw new InvalidDataException("凭据数据超出大小限制，请分批导出。");
                        WriteEntry(zip, CredentialsName, buffer.GetBuffer(), (int)buffer.Length);
                    }
                    finally { Clear(buffer.GetBuffer()); }
                }
            }
            finally { payload.Clear(); }
        }

        private static void Clear(byte[] bytes)
        {
            if (bytes != null) Array.Clear(bytes, 0, bytes.Length);
        }

        [DataContract(Namespace = CredentialContract)]
        private sealed class PortableCredentials
        {
            [DataMember] public byte[] MetadataHash;
            [DataMember] public List<PackedKey> Keys;
            [DataMember] public List<SavedCredential> Sessions;
            public void Clear()
            {
                if (Keys != null) foreach (var key in Keys) if (key != null) SessionArchive.Clear(key.Content);
                if (Sessions != null) foreach (var secret in Sessions) if (secret != null) secret.Clear();
            }
        }

        [DataContract(Namespace = CredentialContract)]
        private sealed class PackedKey
        {
            [DataMember] public Guid Id;
            [DataMember] public string Name, Note;
            [DataMember] public byte[] Content;
        }

        [DataContract(Namespace = CredentialContract)]
        private sealed class SavedCredential
        {
            [DataMember] public Guid Id, Key;
            [DataMember(EmitDefaultValue = false)] public byte[] Password, Passphrase;
            public void Clear() { SessionArchive.Clear(Password); SessionArchive.Clear(Passphrase); }
        }
    }
}

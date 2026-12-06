using ProtectedData = SuperTerm.LocalProtection;
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace SuperTerm
{
    internal static class PrivateKeyStore
    {
        private static readonly string DirectoryPath = Path.Combine(ProfileStore.DataDirectory, "private-keys");
        private const string Prefix = "superterm-key:";
        internal const int MaxBytes = 2 * 1024 * 1024;
        public const int MaxNoteLength = 120;

        internal sealed class Entry
        {
            public readonly string Name, Reference, Path, Note;
            public bool ShowShortId;
            public string Label { get { return Note.Length == 0 ? Name : Name + "  ·  " + Note; } }
            public Entry(string name, Guid id, string path, string note = "")
            {
                Name = name;
                Reference = Prefix + id.ToString("N");
                Path = path;
                Note = note;
            }
            public override string ToString() { return ShowShortId ? Label + "  ·  " + Reference.Substring(Prefix.Length, 6) : Label; }
        }

        private static bool TryId(string reference, out Guid id)
        {
            id = Guid.Empty;
            return IsManaged(reference) && Guid.TryParseExact(reference.Substring(Prefix.Length), "N", out id);
        }

        public static bool IsManaged(string reference) { return reference != null && reference.StartsWith(Prefix, StringComparison.Ordinal); }

        public static Entry[] List()
        {
            if (!Directory.Exists(DirectoryPath)) return new Entry[0];
            var entries = Directory.EnumerateFiles(DirectoryPath, "*.stk").Select(path =>
            {
                string name = Path.GetFileNameWithoutExtension(path);
                Guid id;
                return name.Length > 33 && name[32] == '_' && Guid.TryParseExact(name.Substring(0, 32), "N", out id)
                    ? new Entry(name.Substring(33), id, path, ReadNote(path)) : null;
            }).Where(entry => entry != null).OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            foreach (var group in entries.GroupBy(entry => entry.Label, StringComparer.CurrentCultureIgnoreCase))
                if (group.Count() > 1)
                    foreach (var entry in group) entry.ShowShortId = true;
            return entries;
        }

        private static string ReadNote(string keyPath)
        {
            string path = keyPath + ".note";
            try
            {
                using (var file = File.OpenRead(path))
                {
                    if (file.Length > MaxNoteLength * 4) return "";
                    using (var reader = new StreamReader(file, Encoding.UTF8)) return reader.ReadToEnd();
                }
            }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
        }

        public static void SetNote(string reference, string note)
        {
            string path = Resolve(reference);
            if (path == null) throw new FileNotFoundException("该私钥已移除。");
            note = note.Trim();
            if (note.Length > MaxNoteLength || note.Any(Char.IsControl)) throw new InvalidDataException("请输入一行备注，最多 120 字符。");
            path += ".note";
            if (note.Length == 0) { File.Delete(path); return; }
            byte[] bytes = Encoding.UTF8.GetBytes(note);
            ProfileStore.WriteAtomically(path, stream => stream.Write(bytes, 0, bytes.Length));
        }

        private static string Resolve(string reference)
        {
            Guid id;
            if (!TryId(reference, out id) || !Directory.Exists(DirectoryPath)) return null;
            return Directory.EnumerateFiles(DirectoryPath, id.ToString("N") + "_*.stk").FirstOrDefault();
        }

        public static bool Exists(string reference)
        {
            return IsManaged(reference) ? Resolve(reference) != null : File.Exists(reference);
        }

        public static Entry Import(string source)
        {
            byte[] clear = ReadLimited(source, MaxBytes);
            try { return Store(clear, Path.GetFileName(source), ""); }
            finally { Array.Clear(clear, 0, clear.Length); }
        }

        internal static Entry Store(byte[] clear, string name, string note)
        {
            ValidateKey(clear);
            var invalid = Path.GetInvalidFileNameChars();
            name = new string((name ?? "").Where(character => !Char.IsControl(character) && !invalid.Contains(character))
                .Take(72).ToArray()).Trim();
            if (name.Length == 0) name = "SSH 私钥";
            var id = Guid.NewGuid();
            string stored = Path.Combine(DirectoryPath, id.ToString("N") + "_" + name + ".stk");
            byte[] encrypted = ProtectedData.Protect(clear, id.ToByteArray(), DataProtectionScope.CurrentUser);
            var entry = new Entry(name, id, stored, note ?? "");
            try
            {
                ProfileStore.WriteAtomically(stored, stream => stream.Write(encrypted, 0, encrypted.Length));
                if (entry.Note.Length != 0) SetNote(entry.Reference, entry.Note);
                return entry;
            }
            catch { Remove(entry.Reference); throw; }
        }

        private static void ValidateKey(byte[] clear)
        {
            if (clear == null || clear.Length < 1 || clear.Length > MaxBytes)
                throw new InvalidDataException("私钥文件为空或超出大小限制。");
            try
            {
                using (var stream = new MemoryStream(clear, false))
                using (var key = new PrivateKeyFile(stream)) { }
            }
            catch (SshPassPhraseNullOrEmptyException) { }
            catch (Exception error)
            {
                if (!(error is SshException || error is ArgumentException || error is FormatException || error is IOException)) throw;
                throw new InvalidDataException("请选择 SuperTerm 支持的 SSH 私钥文件。", error);
            }
        }

        internal static byte[] ReadForExport(string reference, out string name, out string note)
        {
            name = Path.GetFileName(reference);
            note = "";
            if (!IsManaged(reference))
            {
                byte[] file = ReadLimited(reference, MaxBytes);
                try { ValidateKey(file); return file; }
                catch { Array.Clear(file, 0, file.Length); throw; }
            }
            Guid id;
            string path = Resolve(reference);
            if (!TryId(reference, out id) || path == null) throw new FileNotFoundException("选中的会话引用了已移除的私钥。");
            name = Path.GetFileNameWithoutExtension(path).Substring(33);
            note = ReadNote(path);
            byte[] clear = ProtectedData.Unprotect(ReadLimited(path, MaxBytes + 4096), id.ToByteArray(), DataProtectionScope.CurrentUser);
            if (clear.Length > 0 && clear.Length <= MaxBytes) return clear;
            Array.Clear(clear, 0, clear.Length);
            throw new InvalidDataException("私钥文件为空或超出大小限制。");
        }

        public static void Remove(string reference)
        {
            string path = Resolve(reference);
            if (path != null)
            {
                File.Delete(path + ".note");
                File.Delete(path);
            }
        }

        public static PrivateKeyFile Open(string reference, string secret)
        {
            if (!IsManaged(reference))
                return String.IsNullOrEmpty(secret) ? new PrivateKeyFile(reference) : new PrivateKeyFile(reference, secret);
            Guid id;
            string path = Resolve(reference);
            if (!TryId(reference, out id) || path == null)
                throw new FileNotFoundException("此会话的已导入私钥不可用，请重新选择私钥。");
            byte[] clear = ProtectedData.Unprotect(ReadLimited(path, MaxBytes + 4096), id.ToByteArray(), DataProtectionScope.CurrentUser);
            try
            {
                using (var stream = new MemoryStream(clear, false))
                    return String.IsNullOrEmpty(secret) ? new PrivateKeyFile(stream) : new PrivateKeyFile(stream, secret);
            }
            finally { Array.Clear(clear, 0, clear.Length); }
        }

        private static byte[] ReadLimited(string path, int limit)
        {
            using (var file = File.OpenRead(path))
            {
                if (file.Length < 1 || file.Length > limit) throw new InvalidDataException("私钥文件为空或超出大小限制。");
                using (var reader = new BinaryReader(file)) return reader.ReadBytes((int)file.Length);
            }
        }
    }
}

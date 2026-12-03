using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace SuperTerm
{
    [DataContract]
    internal sealed class CommandShortcut
    {
        public const int NameLimit = 160, CommandLimit = 8192;
        [DataMember] public Guid Id = Guid.NewGuid();
        [DataMember] public string Name = "";
        [DataMember] public string Command = "";
        [DataMember(EmitDefaultValue = false)] public bool AutoExecute;
        [DataMember(EmitDefaultValue = false)] public byte[] ProtectedPassword;

        public bool ForAuthentication { get { return ProtectedPassword != null; } }
        public string Title { get { return String.IsNullOrEmpty(Name) ? (ForAuthentication ? "密码认证" : Command) : Name; } }

        public void SavePassword(string password)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(password);
            try { ProtectedPassword = ProtectedData.Protect(bytes, Id.ToByteArray(), DataProtectionScope.CurrentUser); }
            finally { Array.Clear(bytes, 0, bytes.Length); }
        }

        public string LoadPassword()
        {
            byte[] bytes = ProtectedData.Unprotect(ProtectedPassword, Id.ToByteArray(), DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(bytes); }
            finally { Array.Clear(bytes, 0, bytes.Length); }
        }

        public static bool IsSingleLine(string text)
        {
            return text != null && !text.Any(c => Char.IsControl(c) || c == '\u2028' || c == '\u2029');
        }

        public bool IsValid()
        {
            if (Id == Guid.Empty || !IsSingleLine(Name) || Name.Length > NameLimit) return false;
            if (ForAuthentication)
                return Command == "" && !AutoExecute && ProtectedPassword.Length > 0 && ProtectedPassword.Length <= 32768;
            return IsSingleLine(Command) && Command.Length <= CommandLimit && !String.IsNullOrWhiteSpace(Command);
        }
    }

    internal sealed class CommandShortcutStore
    {
        private readonly string path;

        public CommandShortcutStore(string directory) { path = Path.Combine(directory, "command-shortcuts.json"); }

        public CommandShortcut[] Load()
        {
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                    return Read(file);
            }
            catch (FileNotFoundException) { return new CommandShortcut[0]; }
            catch (DirectoryNotFoundException) { return new CommandShortcut[0]; }
        }

        public void Update(Action<List<CommandShortcut>> edit)
        {
            using (var gate = new Mutex(false, @"Local\SuperTerm.CommandShortcuts"))
            {
                try
                {
                    if (!gate.WaitOne(TimeSpan.FromSeconds(1))) throw new IOException("快捷命令正在写入，请重试。");
                }
                catch (AbandonedMutexException) { }
                try
                {
                    var entries = Load().ToList();
                    edit(entries);
                    ProfileStore.WriteAtomically(path, stream => Write(stream, entries.ToArray()));
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        public static CommandShortcut[] Read(Stream file)
        {
            var serializer = new DataContractJsonSerializer(typeof(CommandShortcut[]));
            var entries = (CommandShortcut[])serializer.ReadObject(file);
            if (entries == null || entries.Any(entry => entry == null || !entry.IsValid()) ||
                entries.Select(entry => entry.Id).Distinct().Count() != entries.Length)
                throw new InvalidDataException("快捷命令配置无效。");
            return entries;
        }

        public static void Write(Stream file, CommandShortcut[] entries)
        {
            new DataContractJsonSerializer(typeof(CommandShortcut[])).WriteObject(file, entries);
        }

        public CommandShortcut[] Exportable()
        {
            return Load().Where(entry => !entry.ForAuthentication).ToArray();
        }

        public void Move(Guid id, Guid? anchor, bool after)
        {
            Update(entries =>
            {
                var entry = entries.Find(item => item.Id == id);
                if (entry == null || anchor == id || (anchor.HasValue && !entries.Exists(item => item.Id == anchor))) return;
                entries.Remove(entry);
                int index = anchor.HasValue ? entries.FindIndex(item => item.Id == anchor) + (after ? 1 : 0) : entries.Count;
                entries.Insert(index, entry);
            });
        }

        public int Import(CommandShortcut[] imported)
        {
            int added = 0;
            Update(entries =>
            {
                var existing = new HashSet<Tuple<string, string>>(entries.Where(entry => !entry.ForAuthentication)
                    .Select(entry => Tuple.Create(entry.Name, entry.Command)));
                foreach (var item in imported)
                {
                    if (item.ForAuthentication) continue;
                    if (!existing.Add(Tuple.Create(item.Name, item.Command))) continue;
                    entries.Add(new CommandShortcut { Name = item.Name, Command = item.Command, AutoExecute = item.AutoExecute });
                    added++;
                }
            });
            return added;
        }
    }
}

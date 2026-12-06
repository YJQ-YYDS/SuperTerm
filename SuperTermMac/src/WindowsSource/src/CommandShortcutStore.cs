using ProtectedData = SuperTerm.LocalProtection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace SuperTerm
{
    [DataContract]
    internal sealed class CommandShortcut
    {
        public const int NameLimit = 160, CommandLimit = 8192;
        private static readonly Regex VariableName = new Regex(@"\A[A-Za-z_][A-Za-z0-9_]*\z");
        private static readonly Regex VariableReference = new Regex(@"(?<!\\)\$(?:\{([A-Za-z_][A-Za-z0-9_]*)\}|([A-Za-z_][A-Za-z0-9_]*))");
        internal static readonly Regex TemplateVariable = new Regex(@"(?<!\\)\$(?:\{([A-Z]+)\}|([A-Z]+)(?![A-Za-z0-9_]))");
        [DataMember] public Guid Id = Guid.NewGuid();
        [DataMember] public string Name = "";
        [DataMember] public string Command = "";
        [DataMember(EmitDefaultValue = false)] public bool IsFolder;
        [DataMember(EmitDefaultValue = false)] public Guid ParentId;
        [DataMember(EmitDefaultValue = false)] public bool AutoExecute;
        [DataMember(EmitDefaultValue = false)] public bool ShellScript; // Retains the mode of older saved entries.
        [DataMember(EmitDefaultValue = false)] public bool TerminalFlow;
        [DataMember(EmitDefaultValue = false)] public byte[] ProtectedPassword;
        [DataMember(EmitDefaultValue = false)] public string Variables;

        public bool ForAuthentication { get { return ProtectedPassword != null; } }
        public bool StartsAutomatically { get { return TerminalFlow || AutoExecute; } }
        public bool IsSequence { get { return !ShellScript && !TerminalFlow && Command.IndexOf('\n') >= 0; } }
        public string Summary { get { return Command.Replace("\n", "  ·  "); } }
        public string Title { get { return String.IsNullOrEmpty(Name) ? (ForAuthentication ? "密码认证" : Summary) : Name; } }

        public static string NormalizeSequence(string text)
        {
            var commands = new List<string>();
            var line = new StringBuilder();
            char quote = '\0';
            for (int index = 0; index < text.Length; index++)
            {
                char value = text[index];
                if (value == '\r' || value == '\n' || (quote == '\0' && (value == ';' || value == '；')))
                {
                    string command = line.ToString().Trim();
                    if (command.Length != 0) commands.Add(command);
                    line.Clear();
                    quote = '\0';
                    continue;
                }
                line.Append(value);
                if ((value == '\\' || value == '^' || value == (char)96) && quote != '\'' && index + 1 < text.Length &&
                    (";；\\^'\"" + (char)96).IndexOf(text[index + 1]) >= 0)
                    line.Append(text[++index]);
                else if (value == quote) quote = '\0';
                else if (quote == '\0' && (value == '\'' || value == '"')) quote = value;
            }
            string last = line.ToString().Trim();
            if (last.Length != 0) commands.Add(last);
            return String.Join("\n", commands);
        }

        public static bool TryReadVariables(string text, out Dictionary<string, string> variables)
        {
            variables = new Dictionary<string, string>(StringComparer.Ordinal);
            if (String.IsNullOrEmpty(text)) return true;
            if (text.Length > CommandLimit) return false;
            foreach (string line in text.Split('\n'))
            {
                if (String.IsNullOrWhiteSpace(line)) continue;
                int equals = line.IndexOf('=');
                if (equals < 1 || !IsSingleLine(line)) return false;
                string name = line.Substring(0, equals).Trim();
                if (name.StartsWith("$", StringComparison.Ordinal)) name = name.Substring(1);
                if (!VariableName.IsMatch(name) || variables.ContainsKey(name)) return false;
                variables.Add(name, line.Substring(equals + 1));
            }
            return true;
        }

        public static string ReferenceName(Match match)
        {
            return match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        }

        public string[] UnfilledVariables(Dictionary<string, string> variables)
        {
            return VariableReference.Matches(Command).Cast<Match>().Select(ReferenceName).Distinct(StringComparer.Ordinal)
                .Where(name => variables.ContainsKey(name) && String.IsNullOrWhiteSpace(variables[name])).ToArray();
        }

        public string[] ExpandCommands(Dictionary<string, string> variables)
        {
            string[] commands = Command.Split('\n');
            if (variables.Count == 0) return commands;
            for (int index = 0; index < commands.Length; index++)
            {
                commands[index] = VariableReference.Replace(commands[index], match =>
                {
                    string value;
                    return variables.TryGetValue(ReferenceName(match), out value)
                        ? value : match.Value;
                });
                if (commands[index].Length > CommandLimit || String.IsNullOrWhiteSpace(commands[index])) return null;
            }
            return commands;
        }

        private static bool IsScriptText(string text)
        {
            return !String.IsNullOrWhiteSpace(text) && text.Length <= CommandLimit &&
                !text.Any(c => c != '\n' && c != '\t' && (Char.IsControl(c) || c == '\u2028' || c == '\u2029'));
        }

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
            if (IsFolder)
                return !String.IsNullOrWhiteSpace(Name) && Command == "" && !AutoExecute && !ShellScript &&
                    !TerminalFlow && !ForAuthentication && String.IsNullOrEmpty(Variables);
            if (ForAuthentication)
                return Command == "" && !AutoExecute && !ShellScript && !TerminalFlow && String.IsNullOrEmpty(Variables) &&
                    ProtectedPassword.Length > 0 && ProtectedPassword.Length <= 32768;
            Dictionary<string, string> variables;
            if (!TryReadVariables(Variables, out variables)) return false;
            if (TerminalFlow)
            {
                if (ShellScript || !IsScriptText(Command)) return false;
                try { ShortcutTerminalFlow.Parse(Command, null); }
                catch (InvalidDataException) { return false; }
                return true;
            }
            if (ShellScript) return IsScriptText(Command);
            return Command != null && Command.Length <= CommandLimit &&
                Command.Split('\n').All(line => IsSingleLine(line) && !String.IsNullOrWhiteSpace(line));
        }
    }

    internal sealed class CommandShortcutStore
    {
        internal const int MaxFolderDepth = 4;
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
                    var snapshot = entries.ToArray();
                    Validate(snapshot);
                    ProfileStore.WriteAtomically(path, stream => Write(stream, snapshot));
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        public static CommandShortcut[] Read(Stream file)
        {
            var serializer = new DataContractJsonSerializer(typeof(CommandShortcut[]));
            var entries = (CommandShortcut[])serializer.ReadObject(file);
            Validate(entries);
            return entries;
        }

        private static void Validate(CommandShortcut[] entries)
        {
            if (entries == null || entries.Any(entry => entry == null || !entry.IsValid()) ||
                entries.Select(entry => entry.Id).Distinct().Count() != entries.Length)
                throw new InvalidDataException("快捷命令配置无效。");
            var items = entries.ToDictionary(entry => entry.Id);
            foreach (var entry in entries)
            {
                int depth = entry.IsFolder ? 1 : 0;
                Guid parentId = entry.ParentId;
                while (parentId != Guid.Empty)
                {
                    CommandShortcut parent;
                    if (++depth > MaxFolderDepth || !items.TryGetValue(parentId, out parent) || !parent.IsFolder)
                        throw new InvalidDataException("目录位置无效。快捷命令最多支持 " + MaxFolderDepth + " 级目录，目录不能移入自身或其子目录。");
                    parentId = parent.ParentId;
                }
            }
        }

        public static void Write(Stream file, CommandShortcut[] entries)
        {
            new DataContractJsonSerializer(typeof(CommandShortcut[])).WriteObject(file, entries);
        }

        public CommandShortcut[] Exportable()
        {
            return Exportable(null);
        }

        public CommandShortcut[] Exportable(HashSet<Guid> selection)
        {
            var entries = Load().Where(entry => !entry.ForAuthentication).ToArray();
            if (selection == null) return entries;
            if (selection.Count == 1)
            {
                var single = entries.FirstOrDefault(entry => selection.Contains(entry.Id));
                if (single == null) return new CommandShortcut[0];
                if (!single.IsFolder)
                {
                    single.ParentId = Guid.Empty;
                    return new[] { single };
                }
            }
            var items = entries.ToDictionary(entry => entry.Id);
            var included = new HashSet<Guid>(selection);
            foreach (var entry in entries)
            {
                Guid parentId = entry.ParentId;
                var parents = new List<Guid>();
                while (parentId != Guid.Empty)
                {
                    parents.Add(parentId);
                    parentId = items[parentId].ParentId;
                }
                if (parents.Any(selection.Contains)) included.Add(entry.Id);
                if (included.Contains(entry.Id)) included.UnionWith(parents);
            }
            return entries.Where(entry => included.Contains(entry.Id)).ToArray();
        }

        public void Move(Guid id, Guid? anchor, bool after)
        {
            Update(entries => MoveItem(entries, id, null, anchor, after));
        }

        public void MoveTo(Guid id, Guid parentId, Guid? anchor, bool after)
        {
            Update(entries => MoveItem(entries, id, parentId, anchor, after));
        }

        private static void MoveItem(List<CommandShortcut> entries, Guid id, Guid? parentId, Guid? anchor, bool after)
        {
            var entry = entries.Find(item => item.Id == id);
            var target = anchor.HasValue ? entries.Find(item => item.Id == anchor.Value) : null;
            if (entry == null || anchor == id || (anchor.HasValue && target == null)) return;
            entry.ParentId = target == null ? parentId ?? entry.ParentId : target.ParentId;
            entries.Remove(entry);
            int index = target == null ? entries.Count : entries.IndexOf(target) + (after ? 1 : 0);
            entries.Insert(index, entry);
        }

        public void RemoveFolder(Guid id)
        {
            Update(entries =>
            {
                int index = entries.FindIndex(item => item.Id == id && item.IsFolder);
                if (index < 0) return;
                var folder = entries[index];
                var children = entries.Where(item => item.ParentId == id).ToArray();
                foreach (var child in children)
                {
                    child.ParentId = folder.ParentId;
                    entries.Remove(child);
                }
                index = entries.IndexOf(folder);
                entries.RemoveAt(index);
                entries.InsertRange(index, children);
            });
        }

        public int Import(CommandShortcut[] imported)
        {
            Validate(imported);
            int added = 0;
            Update(entries =>
            {
                var folders = entries.Where(entry => entry.IsFolder).ToLookup(entry => entry.ParentId);
                var existing = new HashSet<Tuple<Guid, string, string, string, bool, bool, bool>>(
                    entries.Where(entry => !entry.IsFolder && !entry.ForAuthentication).Select(entry => ImportIdentity(entry, entry.ParentId)));
                ImportChildren(imported.ToLookup(item => item.ParentId), Guid.Empty, Guid.Empty, entries, folders, existing, ref added);
            });
            return added;
        }

        private static void ImportChildren(ILookup<Guid, CommandShortcut> incoming, Guid parent, Guid destination,
            List<CommandShortcut> entries, ILookup<Guid, CommandShortcut> folders,
            HashSet<Tuple<Guid, string, string, string, bool, bool, bool>> existing, ref int added)
        {
            var claimedFolders = new HashSet<Guid>();
            foreach (var item in incoming[parent])
            {
                if (item.ForAuthentication) continue;
                if (item.IsFolder)
                {
                    var folder = folders[destination].FirstOrDefault(entry =>
                        String.Equals(entry.Name, item.Name, StringComparison.OrdinalIgnoreCase) && claimedFolders.Add(entry.Id));
                    if (folder == null)
                    {
                        folder = new CommandShortcut { Name = item.Name, ParentId = destination, IsFolder = true };
                        entries.Add(folder);
                    }
                    ImportChildren(incoming, item.Id, folder.Id, entries, folders, existing, ref added);
                }
                else if (existing.Add(ImportIdentity(item, destination)))
                {
                    entries.Add(new CommandShortcut { Name = item.Name, Command = item.Command, ParentId = destination,
                        AutoExecute = item.AutoExecute, Variables = item.Variables, ShellScript = item.ShellScript,
                        TerminalFlow = item.TerminalFlow });
                    added++;
                }
            }
        }

        private static Tuple<Guid, string, string, string, bool, bool, bool> ImportIdentity(CommandShortcut entry, Guid parent)
        {
            return Tuple.Create(parent, entry.Name, entry.Command, entry.Variables ?? "", entry.ShellScript,
                entry.TerminalFlow, entry.StartsAutomatically);
        }
    }
}

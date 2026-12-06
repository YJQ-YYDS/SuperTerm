using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace SuperTerm
{
    internal enum SessionImportMode { Skip, Overwrite, NewFolder }

    internal sealed class SessionImportResult
    {
        public int Added, Overwritten, Skipped, Folders;
        public string Root;
    }

    internal static class SessionCatalogExchange
    {
        private static string SessionName(SessionProfile profile) { return (profile.Folder ?? "") + "\n" + profile.Name; }

        public static int CountConflicts(SessionCatalog local, SessionCatalog incoming)
        {
            var ids = new HashSet<Guid>(local.Sessions.Select(item => item.Id));
            var names = new HashSet<string>(local.Sessions.Select(SessionName), SessionCatalog.FolderComparer);
            return incoming.Sessions.Count(item => ids.Contains(item.Id) || names.Contains(SessionName(item)));
        }

        public static SessionImportResult Import(SessionCatalog local, SessionCatalog incoming, SessionImportMode mode)
        {
            return Import(local, incoming, mode, null);
        }

        public static SessionImportResult Import(SessionCatalog local, SessionCatalog incoming, SessionImportMode mode,
            Action<Guid, SessionProfile> applyCredentials)
        {
            var result = new SessionImportResult();
            if (incoming.ManualFolderOrder) local.EnableManualFolderOrder();
            if (incoming.ManualSessionOrder) local.EnableManualSessionOrder();
            var folders = local.Folders.ToDictionary(path => path, SessionCatalog.FolderComparer);
            if (mode == SessionImportMode.NewFolder)
            {
                string name = "导入会话 " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                string root = name;
                for (int i = 2; folders.ContainsKey(root); i++) root = name + " (" + i + ")";
                folders.Add(root, root);
                result.Root = root;
                local.Folders.Add(root);
                result.Folders++;
            }
            var importedFolders = new List<string>();
            foreach (string folder in incoming.FoldersInTreeOrder())
            {
                string path = Place(result.Root, folder);
                string existing;
                if (!folders.TryGetValue(path, out existing))
                {
                    folders.Add(path, path);
                    local.Folders.Add(path);
                    result.Folders++;
                    existing = path;
                }
                importedFolders.Add(existing);
            }

            var ids = local.Sessions.Select((item, index) => new { item.Id, Index = index }).ToDictionary(value => value.Id, value => value.Index);
            var names = local.Sessions.Select((item, index) => new { Name = SessionName(item), Index = index })
                .ToLookup(value => value.Name, value => value.Index, SessionCatalog.FolderComparer);
            var replaced = new HashSet<int>();
            var importedInOrder = new List<SessionProfile>();
            foreach (var entry in incoming.Sessions)
            {
                var profile = entry.CopyWithoutCredentials();
                if (mode == SessionImportMode.NewFolder)
                {
                    profile.Id = Guid.NewGuid();
                    profile.Folder = Place(result.Root, profile.Folder);
                }
                else
                {
                    int index;
                    var matches = names[SessionName(profile)];
                    if (!ids.TryGetValue(profile.Id, out index))
                    {
                        if (matches.Skip(1).Any() && mode == SessionImportMode.Overwrite)
                            throw new InvalidDataException("目录中有多个同名会话，无法确定要覆盖哪一个。可将整批导入新目录。");
                        index = matches.DefaultIfEmpty(-1).First();
                    }
                    if (index >= 0)
                    {
                        if (mode == SessionImportMode.Skip) { result.Skipped++; continue; }
                        if (!SessionCatalog.FolderComparer.Equals(SessionName(local.Sessions[index]), SessionName(profile)) && matches.Any())
                            throw new InvalidDataException("会话编号与目标目录中的同名会话分别匹配不同记录。可将整批导入新目录。");
                        if (!replaced.Add(index)) throw new InvalidDataException("导入包中有多个会话匹配同一条本地会话。可将整批导入新目录。");
                        var old = local.Sessions[index];
                        profile.Id = old.Id;
                        PreserveCredentials(old, profile);
                        if (applyCredentials != null) applyCredentials(entry.Id, profile);
                        local.Sessions[index] = profile;
                        importedInOrder.Add(profile);
                        result.Overwritten++;
                        continue;
                    }
                }
                if (applyCredentials != null) applyCredentials(entry.Id, profile);
                local.Sessions.Add(profile);
                importedInOrder.Add(profile);
                result.Added++;
            }
            if (mode == SessionImportMode.Overwrite)
            {
                if (incoming.ManualFolderOrder)
                    RestoreOrder(local.Folders, importedFolders, SessionCatalog.Parent, SessionCatalog.FolderComparer);
                if (incoming.ManualSessionOrder)
                    RestoreOrder(local.Sessions, importedInOrder, profile => profile.Folder ?? "", EqualityComparer<SessionProfile>.Default);
            }
            return result;
        }

        private static void RestoreOrder<T>(List<T> local, List<T> incoming, Func<T, string> parent, IEqualityComparer<T> comparer)
        {
            var imported = new HashSet<T>(incoming, comparer);
            var byParent = incoming.GroupBy(parent, SessionCatalog.FolderComparer)
                .ToDictionary(group => group.Key, group => new Queue<T>(group), SessionCatalog.FolderComparer);
            for (int index = 0; index < local.Count; index++)
            {
                T item = local[index];
                if (imported.Contains(item)) local[index] = byParent[parent(item)].Dequeue();
            }
        }

        private static string Place(string root, string path)
        {
            return root == null ? path : String.IsNullOrEmpty(path) ? root : root + "/" + path;
        }

        private static void PreserveCredentials(SessionProfile old, SessionProfile profile)
        {
            if (old.IsSerial || profile.IsSerial || old.Protocol != profile.Protocol || old.Port != profile.Port ||
                !String.Equals(old.Host, profile.Host, StringComparison.OrdinalIgnoreCase) || old.User != profile.User) return;
            if (old.CanSavePassword && profile.CanSavePassword) profile.ProtectedPassword = old.ProtectedPassword;
            if (!profile.KeyWithoutPassphrase && String.Equals(old.KeyPath, profile.KeyPath, StringComparison.OrdinalIgnoreCase))
                profile.ProtectedKeyPassphrase = old.ProtectedKeyPassphrase;
        }

    }
}

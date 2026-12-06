using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;

namespace SuperTerm
{
    [DataContract]
    internal sealed class SessionCatalog
    {
        public static readonly StringComparer FolderComparer = StringComparer.OrdinalIgnoreCase;
        [DataMember] public List<string> Folders = new List<string>();
        [DataMember] public List<SessionProfile> Sessions = new List<SessionProfile>();
        [DataMember(EmitDefaultValue = false)] public bool ManualFolderOrder;
        [DataMember(EmitDefaultValue = false)] public bool ManualSessionOrder;

        public IEnumerable<SessionProfile> SessionsInTreeOrder()
        {
            return ManualSessionOrder ? (IEnumerable<SessionProfile>)Sessions :
                Sessions.OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase);
        }

        public void EnableManualSessionOrder()
        {
            if (ManualSessionOrder) return;
            Sessions = SessionsInTreeOrder().ToList();
            ManualSessionOrder = true;
        }

        public void MoveSession(Guid id, string folder, Guid? reference, bool after)
        {
            var profile = Sessions.Find(item => item.Id == id);
            if (profile == null) throw new InvalidDataException("该会话已被删除。");
            if (folder.Length != 0 && !Folders.Contains(folder, FolderComparer))
                throw new InvalidDataException("目标目录已被删除。");
            if (reference == id || (!reference.HasValue && FolderComparer.Equals(profile.Folder ?? "", folder))) return;
            var anchor = reference.HasValue ? Sessions.Find(item => item.Id == reference.Value) : null;
            if (reference.HasValue)
            {
                if (anchor == null || !FolderComparer.Equals(anchor.Folder ?? "", folder))
                    throw new InvalidDataException("目标会话已移动或删除，请重新拖动。");
                EnableManualSessionOrder();
            }

            profile.Folder = folder;
            if (!ManualSessionOrder) return;
            Sessions.Remove(profile);
            int index = anchor == null ? Sessions.FindLastIndex(item => FolderComparer.Equals(item.Folder ?? "", folder)) :
                Sessions.IndexOf(anchor);
            Sessions.Insert(index < 0 ? Sessions.Count : index + (anchor == null || after ? 1 : 0), profile);
        }

        public IEnumerable<string> FoldersInTreeOrder()
        {
            var ordered = Folders.OrderBy(path => path.Count(c => c == '/'));
            return ManualFolderOrder ? ordered : ordered.ThenBy(path => path, StringComparer.CurrentCultureIgnoreCase);
        }

        public void EnableManualFolderOrder()
        {
            if (ManualFolderOrder) return;
            Folders = FoldersInTreeOrder().ToList();
            ManualFolderOrder = true;
        }

        public static bool InFolder(string path, string folder)
        {
            return path != null && (FolderComparer.Equals(path, folder) ||
                path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase));
        }

        public string MoveFolder(string folder, string parent, string anchor, bool after)
        {
            if (!Folders.Contains(folder, FolderComparer)) throw new InvalidDataException("该目录已被删除。");
            if (InFolder(parent, folder) || InFolder(anchor, folder))
                throw new InvalidDataException("目录不能移动到自身或其子目录。");
            if (parent.Length != 0 && !Folders.Contains(parent, FolderComparer))
                throw new InvalidDataException("目标目录已被删除。");
            string destination = parent.Length == 0 ? Leaf(folder) : parent + "/" + Leaf(folder);
            if (!FolderComparer.Equals(folder, destination) && Folders.Contains(destination, FolderComparer))
                throw new InvalidDataException("目标位置已有同名目录。");
            if (anchor != null && !FolderComparer.Equals(Parent(anchor), parent))
                throw new InvalidDataException("目标目录已移动，请重新拖动。");

            EnableManualFolderOrder();
            var moving = Folders.Where(path => InFolder(path, folder)).ToArray();
            Folders.RemoveAll(path => InFolder(path, folder));
            int index = anchor == null ? Folders.FindLastIndex(path => FolderComparer.Equals(Parent(path), parent)) :
                Folders.FindIndex(path => FolderComparer.Equals(path, anchor));
            if (anchor != null && index < 0) throw new InvalidDataException("目标目录已移动，请重新拖动。");
            int insertion = index < 0 ? Folders.Count : index + (anchor == null || after ? 1 : 0);
            Folders.InsertRange(insertion, moving.Select(path => destination + path.Substring(folder.Length)));
            foreach (var profile in Sessions.Where(item => InFolder(item.Folder, folder)))
                profile.Folder = destination + profile.Folder.Substring(folder.Length);
            return destination;
        }

        public string RenameFolder(string folder, string name)
        {
            string current = Folders.Find(path => FolderComparer.Equals(path, folder));
            if (current == null) throw new InvalidDataException("该目录已被删除或移动。");
            if (name.IndexOf('/') >= 0) throw new InvalidDataException("目录名称不能包含斜杠。");
            string parent = Parent(current);
            string destination = parent.Length == 0 ? name : parent + "/" + name;
            ValidateFolder(destination);
            if (!FolderComparer.Equals(current, destination) && Folders.Contains(destination, FolderComparer))
                throw new InvalidDataException("同一目录下已有此名称。");
            if (current == destination) return current;

            var updatedFolders = Folders.Select(path =>
            {
                if (!InFolder(path, current)) return path;
                string renamed = destination + path.Substring(current.Length);
                ValidateFolder(renamed);
                return renamed;
            }).ToList();
            foreach (var profile in Sessions.Where(item => InFolder(item.Folder, current)))
                profile.Folder = destination + profile.Folder.Substring(current.Length);
            Folders = updatedFolders;
            return destination;
        }

        public void AddFolder(string path)
        {
            ValidateFolder(path);
            if (!Folders.Contains(path, FolderComparer)) Folders.Add(path);
        }

        public static string Parent(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash < 0 ? "" : path.Substring(0, slash);
        }

        public static string Leaf(string path) { return path.Substring(path.LastIndexOf('/') + 1); }

        public static void ValidateFolder(string path)
        {
            if (String.IsNullOrEmpty(path) || path.Length > 480 || path.Any(Char.IsControl) ||
                path.IndexOf('\\') >= 0 || path.Split('/').Any(part => part.Length == 0 || part.Length > 80 ||
                    part != part.Trim() || part == "." || part == ".."))
                throw new InvalidDataException("目录名称无效。");
        }

        public void Validate()
        {
            if (Folders == null || Sessions == null || Folders.Count > 12000 || Sessions.Count > 12000)
                throw new InvalidDataException("会话目录数据无效。");
            foreach (string folder in Folders) ValidateFolder(folder);
            var paths = new HashSet<string>(Folders, FolderComparer);
            if (paths.Count != Folders.Count || Folders.Any(folder => Parent(folder).Length != 0 && !paths.Contains(Parent(folder))))
                throw new InvalidDataException("会话包包含重复目录或缺少父目录。");
            var ids = new HashSet<Guid>();
            foreach (var session in Sessions)
            {
                if (session == null || !ids.Add(session.Id) ||
                    (!String.IsNullOrEmpty(session.Folder) && !paths.Contains(session.Folder)))
                    throw new InvalidDataException("会话包包含无效的目录引用或重复会话。");
                session.Validate();
            }
        }
    }

    internal sealed class SessionCatalogStore
    {
        internal const string EntryName = "superterm-sessions-v2.json";
        internal const string LegacyEntryName = "quickterm-sessions-v2.json";
        internal static bool IsCatalogEntry(string name) { return name == EntryName || name == LegacyEntryName; }
        private const int MaxSize = 2 * 1024 * 1024;
        private readonly string path;
        private readonly ProfileStore legacy;

        public SessionCatalogStore(string directory)
        {
            path = Path.Combine(directory, "sessions-tree.json");
            legacy = new ProfileStore(directory);
        }

        public SessionCatalog Load()
        {
            if (!File.Exists(path)) return FromLegacy(legacy.Load());
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                return Read(input, input.Length);
        }

        public SessionCatalog Update(Action<SessionCatalog> change)
        {
            using (var gate = new Mutex(false, @"Local\SuperTerm.SessionCatalog"))
            {
                try
                {
                    if (!gate.WaitOne(TimeSpan.FromSeconds(3)))
                        throw new IOException("会话目录正在保存，请重试。");
                }
                catch (AbandonedMutexException) { }
                try
                {
                    var catalog = Load();
                    change(catalog);
                    catalog.Validate();
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    string temporary = path + "." + Guid.NewGuid().ToString("N");
                    try
                    {
                        using (var output = File.Create(temporary)) Write(output, catalog);
                        if (File.Exists(path)) File.Replace(temporary, path, null);
                        else File.Move(temporary, path);
                    }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                    return catalog;
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        public static void Export(Stream stream, SessionCatalog catalog)
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            using (var entry = zip.CreateEntry(EntryName).Open())
                WriteExportMetadata(entry, catalog);
        }

        internal static void WriteExportMetadata(Stream stream, SessionCatalog catalog)
        {
            catalog.Validate();
            var bundle = new SessionCatalog { Folders = catalog.Folders, ManualFolderOrder = catalog.ManualFolderOrder,
                ManualSessionOrder = catalog.ManualSessionOrder,
                Sessions = catalog.Sessions.Select(profile => profile.CopyWithoutCredentials()).ToList() };
            Write(stream, bundle);
        }

        public static SessionCatalog Import(Stream stream)
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true))
            {
                var entries = zip.Entries.Where(entry => IsCatalogEntry(entry.FullName)).ToArray();
                if (entries.Length > 1) throw new InvalidDataException("会话包包含重复目录数据。");
                if (entries.Length == 1)
                    using (var entry = entries[0].Open())
                    {
                        var bundle = Read(entry, entries[0].Length);
                        bundle.Sessions = bundle.Sessions.Select(profile => profile.CopyWithoutCredentials()).ToList();
                        return bundle;
                    }
            }
            stream.Position = 0;
            return FromLegacy(ProfileStore.Import(stream));
        }

        private static SessionCatalog FromLegacy(SessionProfile[] profiles)
        {
            var catalog = new SessionCatalog { Sessions = profiles.Select(profile => profile.CopyWithoutCredentials()).ToList() };
            foreach (var profile in catalog.Sessions) profile.Folder = "";
            return catalog;
        }

        internal static SessionCatalog Read(Stream stream, long length)
        {
            if (length < 1 || length > MaxSize) throw new InvalidDataException("会话目录文件大小无效。");
            var data = (SessionCatalog)new DataContractJsonSerializer(typeof(SessionCatalog)).ReadObject(stream);
            if (data == null) throw new InvalidDataException("会话目录文件为空。");
            data.Validate();
            return data;
        }

        private static void Write(Stream stream, SessionCatalog catalog)
        {
            using (var buffer = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(SessionCatalog)).WriteObject(buffer, catalog);
                if (buffer.Length > MaxSize) throw new InvalidDataException("会话目录文件超过大小上限。");
                buffer.WriteTo(stream);
            }
        }
    }
}

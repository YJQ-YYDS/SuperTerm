using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;

namespace SuperTerm
{
    [DataContract]
    internal sealed class RecentConnection
    {
        [DataMember] public SessionProfile Profile;
        [DataMember] public DateTime ConnectedAtUtc;
        [DataMember(EmitDefaultValue = false)] public string Label;
        [DataMember(EmitDefaultValue = false)] public bool RdpLoginVerified;
        public bool IsRdpLaunch { get { return !Profile.IsSerial && Profile.Protocol == NetworkProtocol.Rdp && !RdpLoginVerified; } }
        public string DisplayName { get { return Label ?? Profile.Name; } }
    }

    internal sealed class RecentConnectionStore
    {
        private readonly string path;
        private readonly DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(RecentConnection[]));

        public RecentConnectionStore(string directory)
        {
            path = Path.Combine(directory, "recent-connections.json");
        }

        public RecentConnection[] Load()
        {
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (file.Length > 2 * 1024 * 1024) throw new InvalidDataException("最近连接记录异常。");
                    var entries = (RecentConnection[])serializer.ReadObject(file);
                    if (entries == null || entries.Any(item => item == null || item.Profile == null))
                        throw new InvalidDataException("最近连接记录异常。");
                    foreach (var item in entries)
                    {
                        item.Profile.Validate();
                        if (item.Label != null) ValidateName(item.Label);
                    }
                    return MostRecentSessions(entries);
                }
            }
            catch (FileNotFoundException) { return new RecentConnection[0]; }
            catch (DirectoryNotFoundException) { return new RecentConnection[0]; }
        }

        public void Record(SessionProfile profile)
        {
            Record(profile, false);
        }

        public void Record(SessionProfile profile, bool rdpLoginVerified)
        {
            var snapshot = profile.CopyWithoutCredentials();
            snapshot.Folder = null;
            snapshot.Validate();
            Update(entries =>
            {
                var previous = entries.Find(item => SameSession(item.Profile, snapshot));
                if (previous != null) entries.Remove(previous);
                entries.Add(new RecentConnection { Profile = snapshot, ConnectedAtUtc = DateTime.UtcNow,
                    Label = previous == null ? null : previous.Label, RdpLoginVerified = rdpLoginVerified });
            });
        }

        public void Rename(SessionProfile profile, string name)
        {
            ValidateName(name);
            Update(entries =>
            {
                var entry = entries.Find(item => SameSession(item.Profile, profile));
                if (entry == null) throw new InvalidDataException("这条连接记录已不存在。");
                entry.Label = name == entry.Profile.Name ? null : name;
            });
        }

        public void Remove(SessionProfile[] profiles)
        {
            Update(entries => entries.RemoveAll(item => profiles.Any(profile => SameSession(item.Profile, profile))));
        }

        public void Clear()
        {
            Update(entries => entries.Clear(), false);
        }

        private static void ValidateName(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 120 || name.Any(Char.IsControl))
                throw new InvalidDataException("名称须包含 1 到 120 个有效字符。");
        }

        private void Update(Action<List<RecentConnection>> update, bool loadExisting = true)
        {
            using (var gate = new Mutex(false, @"Local\SuperTerm.RecentConnections"))
            {
                try
                {
                    if (!gate.WaitOne(TimeSpan.FromSeconds(1))) throw new IOException("最近连接记录正在写入。");
                }
                catch (AbandonedMutexException) { }
                try
                {
                    var entries = loadExisting ? Load().ToList() : new List<RecentConnection>();
                    update(entries);
                    ProfileStore.WriteAtomically(path, file => serializer.WriteObject(file, MostRecentSessions(entries)));
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        private static RecentConnection[] MostRecentSessions(IEnumerable<RecentConnection> entries)
        {
            var recent = new List<RecentConnection>(AppPreferences.MaxRecentConnectionCount);
            foreach (var entry in entries.OrderByDescending(item => item.ConnectedAtUtc))
            {
                if (recent.Any(item => SameSession(item.Profile, entry.Profile))) continue;
                recent.Add(entry);
                if (recent.Count == AppPreferences.MaxRecentConnectionCount) break;
            }
            return recent.ToArray();
        }

        internal static bool SameSession(SessionProfile first, SessionProfile second)
        {
            if (first.IsSerial != second.IsSerial) return false;
            if (!first.IsSerial)
                return first.Protocol == second.Protocol && first.Port == second.Port &&
                    first.UsesAnonymousFtp == second.UsesAnonymousFtp && (first.UsesAnonymousFtp || first.User == second.User) &&
                    SameHost(first.Host, second.Host);

            var a = first.Serial;
            var b = second.Serial;
            return first.Name == second.Name && String.Equals(first.LocalSerialPort, second.LocalSerialPort, StringComparison.OrdinalIgnoreCase) &&
                a.Baud == b.Baud && a.DataBits == b.DataBits && a.Parity == b.Parity && a.StopBits == b.StopBits &&
                a.Flow == b.Flow && a.Dtr == b.Dtr && a.Rts == b.Rts && a.Echo == b.Echo && a.EnableIme == b.EnableIme &&
                a.EncodingName == b.EncodingName && a.Enter == b.Enter;
        }

        private static bool SameHost(string first, string second)
        {
            if (String.Equals(first, second, StringComparison.OrdinalIgnoreCase)) return true;
            IPAddress firstAddress, secondAddress;
            return IPAddress.TryParse(first, out firstAddress) && IPAddress.TryParse(second, out secondAddress) &&
                firstAddress.Equals(secondAddress);
        }
    }

}

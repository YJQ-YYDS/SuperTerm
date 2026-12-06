using ProtectedData = SuperTerm.LocalProtection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.IO.Ports;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SuperTerm
{
    internal enum NetworkProtocol { Ssh, Telnet, Sftp, Ftp, Scp, Rdp }
    internal enum RdpClientMode { Windows, SuperTerm }

    [DataContract]
    internal sealed class SessionProfile
    {
        internal const int MaxNameLength = 120;

        [DataMember] public Guid Id = Guid.NewGuid();
        [DataMember] public string Name = "";
        [DataMember(EmitDefaultValue = false)] public string Folder;
        [DataMember] public bool IsSerial;
        [DataMember(EmitDefaultValue = false)] public NetworkProtocol Protocol;
        [DataMember(EmitDefaultValue = false)] public RdpClientMode RdpClient;
        [DataMember(EmitDefaultValue = false)] public bool KeepRdpWindowOpenOnDisconnect;
        [DataMember] public string Host = "";
        [DataMember] public int Port = 22;
        [DataMember] public string User = "";
        [DataMember(EmitDefaultValue = false)] public bool FtpAnonymous;
        [DataMember(EmitDefaultValue = false)] public string TelnetEncodingName;
        [DataMember] public string KeyPath = "";
        [DataMember(EmitDefaultValue = false)] public bool KeyWithoutPassphrase;
        [DataMember(EmitDefaultValue = false)] public bool KeyboardInteractive;
        [DataMember(EmitDefaultValue = false)] public bool SkipHostKeyPrompt;
        [DataMember(EmitDefaultValue = false)] public Guid MfaAccountId;
        [DataMember(EmitDefaultValue = false)] public string MfaHostFingerprint;
        [DataMember(EmitDefaultValue = false)] public byte[] ProtectedKeyPassphrase;
        [DataMember(EmitDefaultValue = false)] public byte[] ProtectedPassword;
        [DataMember] public string ComPort = "";
        [DataMember(EmitDefaultValue = false)] public string MacSerialPort;
        [DataMember] public SerialSettings Serial = new SerialSettings();
        internal string MfaPromptNotice;

        public SessionProfile Copy()
        {
            var copy = (SessionProfile)MemberwiseClone();
            copy.Serial = Serial == null ? new SerialSettings() : Serial.Copy();
            return copy;
        }

        public override string ToString() { return Name; }

        public bool UsesSsh { get { return Protocol == NetworkProtocol.Ssh || Protocol == NetworkProtocol.Sftp || Protocol == NetworkProtocol.Scp; } }
        public bool UsesAnonymousFtp { get { return !IsSerial && Protocol == NetworkProtocol.Ftp && FtpAnonymous; } }
        public Encoding TelnetEncoding { get { return TelnetEncodingName == "GB18030" ? Encoding.GetEncoding(54936) : Encoding.UTF8; } }
        public bool CanSavePassword
        {
            get
            {
                return !IsSerial && !UsesAnonymousFtp && String.IsNullOrEmpty(KeyPath) &&
                    (UsesSsh || Protocol == NetworkProtocol.Ftp || Protocol == NetworkProtocol.Rdp);
            }
        }
        public string ProtocolName { get { return IsSerial ? "Console" : Protocol.ToString().ToUpperInvariant(); } }

        public static int DefaultPort(NetworkProtocol protocol)
        {
            return protocol == NetworkProtocol.Rdp ? 3389 : protocol == NetworkProtocol.Telnet ? 23 : protocol == NetworkProtocol.Ftp ? 21 : 22;
        }

        public string LoadKeyPassphrase() { return Unprotect(ProtectedKeyPassphrase); }
        public void SaveKeyPassphrase(string value) { ProtectedKeyPassphrase = Protect(value); }
        public string LoadPassword() { return Unprotect(ProtectedPassword); }
        public void SavePassword(string value) { ProtectedPassword = Protect(value); }

        public SessionProfile CopyWithoutCredentials()
        {
            var copy = Copy();
            copy.ProtectedKeyPassphrase = null;
            copy.ProtectedPassword = null;
            copy.ClearMfaBinding();
            return copy;
        }

        public string LocalSerialPort => MacSerialPort ?? ComPort;

        public SessionProfile CopyForExchange()
        {
            var copy = CopyWithoutCredentials();
            if (copy.IsSerial && IsMacSerialDevice(copy.ComPort))
            {
                copy.MacSerialPort ??= copy.ComPort;
                copy.ComPort = "COM65535"; // Windows clients can read the archive and choose a local port.
            }
            return copy;
        }

        private static bool IsMacSerialDevice(string path) =>
            Regex.IsMatch(path ?? "", @"^/dev/cu\.[^/\p{Cc}]{1,230}$");

        internal void ClearMfaBinding()
        {
            MfaAccountId = Guid.Empty;
            MfaHostFingerprint = null;
        }

        private static string Unprotect(byte[] encrypted)
        {
            if (encrypted == null || encrypted.Length == 0) return "";
            try
            {
                byte[] clear = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                try { return Encoding.UTF8.GetString(clear); }
                finally { Array.Clear(clear, 0, clear.Length); }
            }
            catch (CryptographicException) { return ""; }
        }

        private static byte[] Protect(string value)
        {
            if (String.IsNullOrEmpty(value)) return null;
            byte[] clear = Encoding.UTF8.GetBytes(value);
            try { return ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser); }
            finally { Array.Clear(clear, 0, clear.Length); }
        }

        internal static byte[] ReadPortableSecret(byte[] encrypted)
        {
            return encrypted == null ? null : ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
        }

        internal static byte[] ProtectPortableSecret(byte[] clear)
        {
            return clear == null ? null : ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
        }

        public void ValidateRdpPassword(string password)
        {
            if (!IsSerial && Protocol == NetworkProtocol.Rdp && String.IsNullOrWhiteSpace(User) && !String.IsNullOrEmpty(password))
                throw new InvalidDataException("保存或使用 RDP 密码前，请先填写用户名。");
        }

        public void Validate()
        {
            if (Id == Guid.Empty || String.IsNullOrWhiteSpace(Name) || Name.Length > MaxNameLength || Name.Any(Char.IsControl))
                throw new InvalidDataException("会话名称无效。");
            if (!Enum.IsDefined(typeof(RdpClientMode), RdpClient))
                throw new InvalidDataException("RDP 连接窗口设置无效。");
            if (ProtectedPassword != null && (!CanSavePassword || ProtectedPassword.Length > 16384))
                throw new InvalidDataException("会话密码设置无效。");
            if (KeyboardInteractive && (IsSerial || !UsesSsh || !String.IsNullOrEmpty(KeyPath)))
                throw new InvalidDataException("交互认证设置无效。");
            if ((MfaAccountId != Guid.Empty && (IsSerial || !UsesSsh || String.IsNullOrWhiteSpace(User))) ||
                (MfaHostFingerprint != null && (MfaAccountId == Guid.Empty ||
                    !Regex.IsMatch(MfaHostFingerprint, @"\ASHA256:[A-Za-z0-9+/]{43}=?\z"))))
                throw new InvalidDataException("MFA 会话绑定无效。");
            if (IsSerial)
            {
                if (!(Regex.IsMatch(ComPort ?? "", @"^COM[0-9]{1,5}$", RegexOptions.IgnoreCase) || IsMacSerialDevice(ComPort)) ||
                    (MacSerialPort != null && !IsMacSerialDevice(MacSerialPort)) || Serial == null ||
                    Serial.Baud < 1 || Serial.Baud > 4000000 || Serial.DataBits < 5 || Serial.DataBits > 8 ||
                    !Enum.IsDefined(typeof(Parity), Serial.Parity) || !Enum.IsDefined(typeof(StopBits), Serial.StopBits) ||
                    Serial.StopBits == StopBits.None || !Enum.IsDefined(typeof(Handshake), Serial.Flow) ||
                    !SerialSettings.ValidEncoding(Serial.EncodingName) ||
                    (Serial.Enter != "CR" && Serial.Enter != "LF" && Serial.Enter != "CRLF"))
                    throw new InvalidDataException("串口会话参数无效。");
            }
            else if (!Enum.IsDefined(typeof(NetworkProtocol), Protocol) ||
                String.IsNullOrWhiteSpace(Host) || Uri.CheckHostName(Host) == UriHostNameType.Unknown ||
                Port < 1 || Port > 65535 ||
                (Protocol == NetworkProtocol.Telnet && !String.IsNullOrEmpty(TelnetEncodingName) &&
                    TelnetEncodingName != "UTF-8" && TelnetEncodingName != "GB18030") ||
                (Protocol != NetworkProtocol.Telnet && !UsesAnonymousFtp && (User == null || User.Length > 128 ||
                    User.Any(c => Char.IsControl(c) || (Protocol != NetworkProtocol.Rdp && (Char.IsWhiteSpace(c) || c == '@'))))) ||
                (KeyPath != null && (KeyPath.Length > 2048 || KeyPath.Any(Char.IsControl))) ||
                (ProtectedKeyPassphrase != null && (ProtectedKeyPassphrase.Length > 16384 || KeyWithoutPassphrase || String.IsNullOrEmpty(KeyPath))))
                throw new InvalidDataException("请检查主机、端口和用户名。");
        }

        public string ConnectionCommand()
        {
            if (IsSerial || (Protocol != NetworkProtocol.Ssh && Protocol != NetworkProtocol.Telnet)) return null;
            return (Protocol == NetworkProtocol.Ssh ? "ssh " : "telnet ") + ConnectionAddress();
        }

        public string ConnectionAddress()
        {
            string host = Host.Contains(":") ? "[" + Host + "]" : Host;
            string destination = Protocol == NetworkProtocol.Ssh && !String.IsNullOrEmpty(User) ? User + "@" + host : host;
            return Port == DefaultPort(Protocol) ? destination : destination + " " + Port.ToString(CultureInfo.InvariantCulture);
        }

        public static SessionProfile ParseSsh(string command)
        {
            return ParseAccountConnection(command, NetworkProtocol.Ssh);
        }

        public static bool TryGetFileTransferProtocol(string word, out NetworkProtocol protocol)
        {
            switch (word.ToLowerInvariant())
            {
                case "sftp": protocol = NetworkProtocol.Sftp; return true;
                case "ftp": protocol = NetworkProtocol.Ftp; return true;
                case "scp": protocol = NetworkProtocol.Scp; return true;
                default: protocol = default(NetworkProtocol); return false;
            }
        }

        public static SessionProfile ParseFileTransfer(string command, NetworkProtocol protocol)
        {
            return ParseAccountConnection(command, protocol);
        }

        public static SessionProfile ParseRdp(string command)
        {
            var profile = ParseAccountConnection(command, NetworkProtocol.Rdp);
            profile.RdpClient = RdpClientMode.SuperTerm;
            return profile;
        }

        private static SessionProfile ParseAccountConnection(string command, NetworkProtocol protocol)
        {
            string[] words = Regex.Split(command.Trim(), @"\s+");
            var result = new SessionProfile { Protocol = protocol, Port = DefaultPort(protocol) };
            string commandName = protocol.ToString().ToLowerInvariant();
            string format = protocol == NetworkProtocol.Ssh
                ? "格式为 ssh 用户@主机 端口，或 ssh -p 端口 用户@主机。"
                : "格式为 " + commandName + " [用户名@]主机 [端口]。";
            string destination = null;
            for (int index = 1; index < words.Length; index++)
            {
                string word = words[index];
                if (protocol == NetworkProtocol.Ssh && word == "-p" && index + 1 < words.Length)
                {
                    if (!Int32.TryParse(words[++index], out result.Port))
                        throw new InvalidDataException("SSH 端口无效。");
                }
                else if (destination == null && !word.StartsWith("-", StringComparison.Ordinal))
                    destination = word;
                else if (index == words.Length - 1 && destination != null && Int32.TryParse(word, out result.Port))
                    break;
                else
                    throw new InvalidDataException(format);
            }
            int at = destination == null ? -1 : destination.LastIndexOf('@');
            if (destination == null || at == 0)
                throw new InvalidDataException("请输入主机，例如 " + commandName + " 192.168.1.1。");
            result.User = at > 0 ? destination.Substring(0, at) : "";
            result.Host = destination.Substring(at + 1).Trim('[', ']');
            result.Name = destination;
            if (String.IsNullOrEmpty(result.Host) || Uri.CheckHostName(result.Host) == UriHostNameType.Unknown ||
                result.Port < 1 || result.Port > 65535 || (protocol != NetworkProtocol.Rdp && result.User.Contains("@")) ||
                (protocol != NetworkProtocol.Ssh && (result.User.Length > 128 || result.User.Any(Char.IsControl))))
                throw new InvalidDataException("请检查" + commandName.ToUpperInvariant() + " 的用户名、主机和端口。");
            result.FtpAnonymous = protocol == NetworkProtocol.Ftp &&
                result.User.Equals("anonymous", StringComparison.OrdinalIgnoreCase);
            return result;
        }

        public static SessionProfile ParseTelnet(string command)
        {
            string[] words = Regex.Split(command.Trim(), @"\s+");
            if (words.Length < 2 || words.Length > 3)
                throw new InvalidDataException("格式为 telnet 主机 [端口]，默认端口为 23。");
            var result = new SessionProfile { Protocol = NetworkProtocol.Telnet, Port = 23,
                Name = words[1], Host = words[1].Trim('[', ']') };
            if (words.Length == 3 && !Int32.TryParse(words[2], out result.Port))
                throw new InvalidDataException("Telnet 端口无效。");
            result.Validate();
            return result;
        }
    }

    internal sealed class ProfileStore
    {
        internal const string LegacyProductName = "QuickTerm";
        internal const string ExportEntryName = "superterm-sessions-v1.json";
        internal const string LegacyExportEntryName = "quickterm-sessions-v1.json";
        private const int Limit = 2 * 1024 * 1024;
        private readonly string path;
        private static readonly string LocalData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        private static readonly string CurrentDataDirectory = OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", Program.DisplayName)
            : Path.Combine(LocalData, "SuperTermMac");
        private static string dataDirectory = CurrentDataDirectory;
        public static string DataDirectory { get { return dataDirectory; } }

        internal static void MigrateDataDirectory(string parent)
        {
            string current = Path.Combine(parent, Program.DisplayName);
            string previous = Path.Combine(parent, LegacyProductName);
            if (Directory.Exists(current) || !Directory.Exists(previous)) return;
            string staging = Path.Combine(parent, Program.DisplayName + "-migration-" + Guid.NewGuid().ToString("N"));
            try
            {
                CopySettingsDirectory(previous, staging);
                try { Directory.Move(staging, current); }
                catch (IOException) { if (!Directory.Exists(current)) throw; }
            }
            finally
            {
                if (Directory.Exists(staging))
                    try { Directory.Delete(staging, true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
            }
        }

        private static void CopySettingsDirectory(string source, string destination)
        {
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("旧数据目录包含重定向路径。");
            Directory.CreateDirectory(destination);
            foreach (string file in Directory.EnumerateFiles(source))
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0)
                    File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
            foreach (string directory in Directory.EnumerateDirectories(source))
                CopySettingsDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }

        internal static string InitializeDataDirectory()
        {
            try { MigrateDataDirectory(LocalData); return null; }
            catch (Exception error)
            {
                dataDirectory = Path.Combine(LocalData, LegacyProductName);
                return "会话数据目录迁移失败 · " + error.Message;
            }
        }

        public ProfileStore(string directory) : this(directory, "sessions.json") { }

        public ProfileStore(string directory, string fileName)
        {
            path = Path.Combine(directory, fileName);
        }

        public SessionProfile[] Load()
        {
            if (!File.Exists(path))
                return new SessionProfile[0];
            using (var file = File.OpenRead(path))
                return Read(file, file.Length);
        }

        public void Save(IEnumerable<SessionProfile> profiles)
        {
            WriteAtomically(path, stream => Write(stream, profiles));
        }

        internal static void WriteAtomically(string path, Action<Stream> write)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                using (var stream = File.Create(temporary)) write(stream);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        public static void Export(Stream stream, IEnumerable<SessionProfile> profiles)
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
                using (var entry = zip.CreateEntry(ExportEntryName).Open())
                Write(entry, profiles.Select(profile => profile.CopyForExchange()));
        }

        public static SessionProfile[] Import(Stream stream)
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true))
            {
                var entries = zip.Entries.Where(item => item.FullName == ExportEntryName || item.FullName == LegacyExportEntryName).ToArray();
                if (entries.Length != 1)
                    throw new InvalidDataException("无法识别这个会话包。");
                using (var entry = entries[0].Open())
                    return Read(entry, entries[0].Length);
            }
        }

        private static void Write(Stream stream, IEnumerable<SessionProfile> profiles)
        {
            new DataContractJsonSerializer(typeof(SessionProfile[])).WriteObject(stream, profiles.ToArray());
        }

        private static SessionProfile[] Read(Stream stream, long length)
        {
            if (length < 1 || length > Limit)
                throw new InvalidDataException("会话文件大小无效。");
            var result = (SessionProfile[])new DataContractJsonSerializer(typeof(SessionProfile[])).ReadObject(stream);
            if (result == null || result.Any(item => item == null) || result.Select(item => item.Id).Distinct().Count() != result.Length)
                throw new InvalidDataException("会话文件包含无效或重复的条目。");
            foreach (var profile in result) profile.Validate();
            return result;
        }
    }
}

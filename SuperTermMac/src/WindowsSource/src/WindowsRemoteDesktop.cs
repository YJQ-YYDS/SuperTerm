using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace SuperTerm
{
    internal static class WindowsRemoteDesktop
    {
        public static void Open(SessionProfile profile)
        {
            profile.Validate();
            string password = profile.LoadPassword();
            profile.ValidateRdpPassword(password);
            string client = Path.Combine(Environment.SystemDirectory, "mstsc.exe");
            if (!File.Exists(client)) throw new IOException("当前 Windows 未安装远程桌面连接（mstsc.exe）。");
            string directory = Path.Combine(ProfileStore.DataDirectory, "rdp");
            Directory.CreateDirectory(directory);
            foreach (string old in Directory.EnumerateFiles(directory, "connection-*.rdp"))
                if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-1)) TryDelete(old);

            string path = Path.Combine(directory, "connection-" + Guid.NewGuid().ToString("N") + ".rdp");
            Process process = null;
            try
            {
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    Write(stream, profile, password);
                process = new Process { StartInfo = new ProcessStartInfo(client, "\"" + path + "\"") { UseShellExecute = false },
                    EnableRaisingEvents = true };
                process.Exited += delegate { TryDelete(path); process.Dispose(); };
                if (!process.Start()) throw new IOException("无法启动 Windows 远程桌面。");
            }
            catch
            {
                if (process != null) process.Dispose();
                TryDelete(path);
                throw;
            }
        }

        public static void Write(Stream stream, SessionProfile profile, string password)
        {
            profile.Validate();
            using (var writer = new StreamWriter(stream, Encoding.Unicode, 1024, true))
            {
                string host = profile.Host.IndexOf(':') < 0 ? profile.Host : "[" + profile.Host + "]";
                writer.WriteLine("full address:s:" + host + ":" + profile.Port.ToString(CultureInfo.InvariantCulture));
                if (profile.User.Length != 0) writer.WriteLine("username:s:" + profile.User);
                if (!String.IsNullOrEmpty(password) && profile.User.Length != 0)
                {
                    byte[] clear = Encoding.Unicode.GetBytes(password);
                    try
                    {
                        byte[] encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
                        writer.WriteLine("password 51:b:" + BitConverter.ToString(encrypted).Replace("-", ""));
                        writer.WriteLine("prompt for credentials:i:0");
                    }
                    finally { Array.Clear(clear, 0, clear.Length); }
                }
                else writer.WriteLine("prompt for credentials:i:1");
            }
        }

        public static SessionArchive Read(Stream stream, string name)
        {
            if (stream.Length == 0 || stream.Length > 256 * 1024) throw new InvalidDataException("RDP 文件大小无效。");
            string address = null, user = "", domain = "";
            using (var reader = new StreamReader(stream, Encoding.UTF8, true, 1024, true))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.StartsWith("full address:s:", StringComparison.OrdinalIgnoreCase)) address = line.Substring(15).Trim();
                    else if (line.StartsWith("username:s:", StringComparison.OrdinalIgnoreCase)) user = line.Substring(11).Trim();
                    else if (line.StartsWith("domain:s:", StringComparison.OrdinalIgnoreCase)) domain = line.Substring(9).Trim();
                }
            }
            if (String.IsNullOrEmpty(address)) throw new InvalidDataException("RDP 文件缺少服务器地址。");
            int port = SessionProfile.DefaultPort(NetworkProtocol.Rdp);
            string host = address;
            IPAddress literal;
            int delimiter = address[0] == '[' ? (address.EndsWith("]", StringComparison.Ordinal) ? -1 : address.IndexOf(']') + 1) :
                IPAddress.TryParse(address, out literal) ? -1 : address.LastIndexOf(':');
            if (delimiter >= 0)
            {
                if (address[delimiter] != ':' ||
                    !Int32.TryParse(address.Substring(delimiter + 1), NumberStyles.None, CultureInfo.InvariantCulture, out port))
                    throw new InvalidDataException("RDP 文件的端口无效。");
                host = address.Substring(0, delimiter);
            }
            if (domain.Length != 0 && user.Length != 0 && user.IndexOfAny(new[] { '\\', '@' }) < 0)
                user = domain + "\\" + user;
            var profile = new SessionProfile { Name = ImportName(name), Host = host.Trim('[', ']'), Port = port, User = user,
                Protocol = NetworkProtocol.Rdp, RdpClient = RdpClientMode.SuperTerm };
            profile.Validate();
            var catalog = new SessionCatalog();
            catalog.Sessions.Add(profile);
            return new SessionArchive(catalog, 0);
        }

        private static string ImportName(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length > SessionProfile.MaxNameLength)
            {
                int suffix = name.Length - Program.ExportTimestampFormat.Length - 1;
                DateTime timestamp;
                if (name[suffix] == '_' && DateTime.TryParseExact(name.Substring(suffix + 1), Program.ExportTimestampFormat,
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out timestamp))
                    name = name.Substring(0, suffix).TrimEnd();
            }
            if (name.Length > SessionProfile.MaxNameLength)
            {
                int limit = SessionProfile.MaxNameLength;
                if (Char.IsSurrogatePair(name[limit - 1], name[limit])) limit--;
                name = name.Substring(0, limit).TrimEnd();
            }
            return name.Length == 0 ? "Remote Desktop" : name;
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

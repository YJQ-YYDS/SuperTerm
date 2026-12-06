using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Text;
using ICSharpCode.SharpZipLib.Zip;

namespace SuperTerm
{
    internal static class XshellSessionImport
    {
        private const int SessionLimit = 256 * 1024;
        private const int ArchiveLimit = 32 * 1024 * 1024;

        public static bool NeedsPassword(Stream stream)
        {
            using (var zip = new ZipFile(stream, true))
                return zip.Cast<ZipEntry>().Any(entry => IsSession(entry) && entry.IsCrypted);
        }

        public static SessionArchive Read(Stream stream, string path, string password)
        {
            stream.Position = 0;
            var catalog = new SessionCatalog();
            int skipped = 0;
            if (Path.GetExtension(path).Equals(".xsh", StringComparison.OrdinalIgnoreCase))
                AddSession(catalog, Path.GetFileName(path), ReadText(stream, stream.Length), ref skipped);
            else
            {
                using (var zip = new ZipFile(stream, true))
                {
                    zip.Password = password;
                    var entries = zip.Cast<ZipEntry>().Where(IsSession).ToArray();
                    if (entries.Length > 12000 || entries.Any(entry => entry.Size < 0 || entry.Size > SessionLimit) ||
                        entries.Sum(entry => entry.Size) > ArchiveLimit)
                        throw new InvalidDataException("Xshell 会话包超出大小限制。");
                    foreach (var entry in entries)
                    {
                        try
                        {
                            using (var input = zip.GetInputStream(entry))
                                AddSession(catalog, entry.Name, ReadText(input, entry.Size), ref skipped);
                        }
                        catch (InvalidDataException) { skipped++; }
                        catch (ZipException)
                        {
                            if (entry.IsCrypted) throw;
                            skipped++;
                        }
                    }
                }
            }
            if (catalog.Sessions.Count == 0) throw new InvalidDataException("此文件没有可导入的 Xshell 会话。");
            catalog.Validate();
            return new SessionArchive(catalog, skipped);
        }

        private static bool IsSession(ZipEntry entry) { return entry.IsFile && entry.Name.EndsWith(".xsh", StringComparison.OrdinalIgnoreCase); }

        private static string ReadText(Stream input, long length)
        {
            if (length < 1 || length > SessionLimit) throw new InvalidDataException("Xshell 会话文件大小无效。");
            byte[] bytes;
            using (var reader = new BinaryReader(input, Encoding.UTF8, true)) bytes = reader.ReadBytes((int)length);
            if (bytes.Length != length || input.ReadByte() != -1) throw new InvalidDataException("Xshell 会话文件不完整。");
            using (var reader = new StreamReader(new MemoryStream(bytes, false), new UTF8Encoding(false, true), true))
            {
                try { return reader.ReadToEnd(); }
                catch (DecoderFallbackException) { return Encoding.GetEncoding(54936).GetString(bytes); }
            }
        }

        private static void AddSession(SessionCatalog catalog, string path, string content, ref int skipped)
        {
            string[] parts = path.Split(new[] { '/', '\\' });
            int start = parts.Length > 1 && parts[0].Equals("Xshell", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            if (parts.Length > start + 1 && parts[start].Equals("Sessions", StringComparison.OrdinalIgnoreCase)) start++;
            string folder = String.Join("/", parts.Skip(start).Take(parts.Length - start - 1));
            try
            {
                if (parts.Any(part => part.Length == 0 || part == "." || part == ".."))
                    throw new InvalidDataException("Xshell 会话路径无效。");
                if (folder.Length != 0) SessionCatalog.ValidateFolder(folder);
                var values = ReadSettings(content);
                var profile = new SessionProfile { Name = parts.Last().Substring(0, parts.Last().Length - 4).Trim(), Folder = folder };
                string protocol = Value(values, "CONNECTION", "Protocol");
                if (protocol.Equals("SERIAL", StringComparison.OrdinalIgnoreCase)) ReadSerial(profile, values);
                else
                {
                    if (protocol.Length == 0 || !Char.IsLetter(protocol[0]) || !Enum.TryParse(protocol, true, out profile.Protocol))
                        throw new InvalidDataException("暂不支持此 Xshell 协议。");
                    profile.Host = Value(values, "CONNECTION", "Host").Trim('[', ']');
                    profile.User = Value(values, "CONNECTION:AUTHENTICATION", "UserName");
                    profile.Port = Number(values, "CONNECTION", "Port", SessionProfile.DefaultPort(profile.Protocol));
                    if (profile.Port == 0) profile.Port = SessionProfile.DefaultPort(profile.Protocol);
                    if (profile.Protocol == NetworkProtocol.Ftp)
                        profile.FtpAnonymous = profile.User.Equals("anonymous", StringComparison.OrdinalIgnoreCase);
                    if (profile.Protocol == NetworkProtocol.Telnet && IsChineseEncoding(values)) profile.TelnetEncodingName = "GB18030";
                }
                profile.Validate();
                for (string parent = folder; parent.Length != 0; parent = SessionCatalog.Parent(parent)) catalog.AddFolder(parent);
                catalog.Sessions.Add(profile);
            }
            catch (InvalidDataException) { skipped++; }
        }

        private static void ReadSerial(SessionProfile profile, Dictionary<string, string> values)
        {
            const string section = "CONNECTION:SERIAL";
            int port = Number(values, section, "ComPort", -1);
            int baud = Number(values, section, "BaudRate", -1);
            if (port < 0 || port >= 99999 || (baud != 6 && baud != 12 && baud < 50))
                throw new InvalidDataException("无法识别此 Xshell 串口参数。");
            profile.IsSerial = true;
            profile.ComPort = "COM" + (port + 1).ToString(CultureInfo.InvariantCulture);
            profile.Serial.Baud = baud == 6 ? 9600 : baud == 12 ? 115200 : baud;
            int bits = Number(values, section, "DataBits", 3);
            profile.Serial.DataBits = bits < 5 ? bits + 5 : bits;
            int parity = Number(values, section, "Parity", 0);
            int stop = Number(values, section, "StopBits", 0);
            int flow = Number(values, section, "FlowCtrl", 0);
            if (parity < 0 || parity > 4 || stop < 0 || stop > 2 || flow < 0 || flow > 2)
                throw new InvalidDataException("无法识别此 Xshell 串口参数。");
            profile.Serial.Parity = (Parity)parity;
            profile.Serial.StopBits = stop == 1 ? StopBits.OnePointFive : stop == 2 ? StopBits.Two : StopBits.One;
            profile.Serial.Flow = flow == 1 ? Handshake.RequestToSend : flow == 2 ? Handshake.XOnXOff : Handshake.None;
            if (IsChineseEncoding(values)) profile.Serial.EncodingName = "GB18030";
        }

        private static bool IsChineseEncoding(Dictionary<string, string> values)
        {
            int page = Number(values, "TERMINAL", "CodePage", 65001);
            return page == 936 || page == 54936;
        }

        private static Dictionary<string, string> ReadSettings(string content)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string section = "";
            using (var reader = new StringReader(content))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal))
                        section = line.Substring(1, line.Length - 2);
                    else
                    {
                        int equals = line.IndexOf('=');
                        if (equals > 0) values[section + "/" + line.Substring(0, equals).Trim()] = line.Substring(equals + 1).Trim();
                    }
                }
            }
            return values;
        }

        private static int Number(Dictionary<string, string> values, string section, string key, int fallback)
        {
            int number;
            return Int32.TryParse(Value(values, section, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out number) ? number : fallback;
        }

        private static string Value(Dictionary<string, string> values, string section, string key)
        {
            string value;
            return values.TryGetValue(section + "/" + key, out value) ? value : "";
        }
    }
}

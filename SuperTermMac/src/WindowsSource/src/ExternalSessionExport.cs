using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using ICSharpCode.SharpZipLib.Zip;

namespace SuperTerm
{
    internal enum SessionExportFormat { SuperTerm, Xshell, MobaXterm, SecureCrt }

    internal static class ExternalSessionExport
    {
        private static readonly Regex DeviceName = new Regex(@"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly char[] InvalidPart = Path.GetInvalidFileNameChars().Concat(new[] { '=', '#', '[', ']' }).ToArray();

        public static bool Supports(SessionExportFormat format, SessionProfile profile)
        {
            if (format == SessionExportFormat.SuperTerm) return true;
            if (profile.IsSerial)
                return format == SessionExportFormat.Xshell && (profile.Serial.Baud == 9600 || profile.Serial.Baud == 115200) &&
                    profile.Serial.Flow != Handshake.RequestToSendXOnXOff &&
                    profile.ComPort.StartsWith("COM", StringComparison.OrdinalIgnoreCase) &&
                    Int32.TryParse(profile.ComPort.Substring(3), out int number) && number > 0;
            return (profile.Protocol == NetworkProtocol.Ssh || profile.Protocol == NetworkProtocol.Telnet) &&
                (format != SessionExportFormat.MobaXterm || (profile.Host.IndexOf('%') < 0 &&
                    (profile.Protocol == NetworkProtocol.Telnet || (profile.User ?? "").IndexOfAny(new[] { '%', '#', '[', ']' }) < 0)));
        }

        public static string Extension(SessionExportFormat format)
        {
            switch (format)
            {
                case SessionExportFormat.Xshell: return "xts";
                case SessionExportFormat.MobaXterm: return "mxtsessions";
                case SessionExportFormat.SecureCrt: return "xml";
                default: return "zip";
            }
        }

        public static void Write(Stream stream, SessionCatalog source, SessionExportFormat format)
        {
            var catalog = MigrationCatalog(source, format);
            if (catalog.Sessions.Count == 0) throw new InvalidDataException("所选格式无法导出当前勾选的会话。");
            switch (format)
            {
                case SessionExportFormat.Xshell: WriteXshell(stream, catalog); break;
                case SessionExportFormat.MobaXterm: WriteMoba(stream, catalog); break;
                case SessionExportFormat.SecureCrt: WriteSecureCrt(stream, catalog); break;
                default: throw new ArgumentOutOfRangeException("format");
            }
        }

        private static SessionCatalog MigrationCatalog(SessionCatalog source, SessionExportFormat format)
        {
            var allowed = source.SessionsInTreeOrder().Where(profile => Supports(format, profile)).ToArray();
            var mapped = new Dictionary<string, string>(SessionCatalog.FolderComparer) { { "", "" } };
            var names = new Dictionary<string, HashSet<string>>(SessionCatalog.FolderComparer);
            var result = new SessionCatalog { ManualFolderOrder = true, ManualSessionOrder = true };
            var needed = new HashSet<string>(SessionCatalog.FolderComparer);
            foreach (var profile in allowed)
                for (string path = profile.Folder ?? ""; path.Length != 0 && needed.Add(path); path = SessionCatalog.Parent(path)) { }
            foreach (string folder in source.FoldersInTreeOrder().Where(needed.Contains))
            {
                string parent = mapped[SessionCatalog.Parent(folder)];
                string unique = UniqueName(SessionCatalog.Leaf(folder), parent, names, 80);
                string path = parent.Length == 0 ? unique : parent + "/" + unique;
                mapped.Add(folder, path);
                result.Folders.Add(path);
            }
            foreach (var original in allowed)
            {
                var profile = original.CopyWithoutCredentials();
                profile.KeyPath = "";
                profile.Folder = mapped[original.Folder ?? ""];
                profile.Name = UniqueName(profile.Name, profile.Folder, names, 120);
                result.Sessions.Add(profile);
            }
            return result;
        }

        private static string UniqueName(string name, string folder, Dictionary<string, HashSet<string>> names, int limit)
        {
            HashSet<string> used;
            if (!names.TryGetValue(folder, out used)) names.Add(folder, used = new HashSet<string>(SessionCatalog.FolderComparer));
            string stem = new string(name.Select(c => InvalidPart.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
            if (stem.Length == 0) stem = "Session";
            if (DeviceName.IsMatch(stem)) stem = "_" + stem;
            string value = stem.Substring(0, Math.Min(stem.Length, limit));
            for (int number = 2; !used.Add(value); number++)
            {
                string suffix = " (" + Number(number) + ")";
                value = stem.Substring(0, Math.Min(stem.Length, limit - suffix.Length)) + suffix;
            }
            return value;
        }

        private static void WriteXshell(Stream stream, SessionCatalog catalog)
        {
            using (var zip = new ZipOutputStream(stream) { IsStreamOwner = false })
            {
                WriteZipText(zip, "xts.zcf", "[SessionInfo]\r\nVersion=6.0\r\nClear=1\r\nMaster=\r\n", new UTF8Encoding(false));
                foreach (var profile in catalog.Sessions)
                {
                    string protocol = profile.IsSerial ? "SERIAL" : profile.ProtocolName;
                    var content = new StringBuilder("[SessionInfo]\r\nVersion=8.1\r\n[CONNECTION]\r\n");
                    content.Append("Protocol=").Append(protocol).Append("\r\n");
                    if (profile.IsSerial)
                    {
                        var serial = profile.Serial;
                        content.Append("[CONNECTION:SERIAL]\r\nComPort=").Append(Number(Int32.Parse(profile.ComPort.Substring(3), CultureInfo.InvariantCulture) - 1));
                        content.Append("\r\nBaudRate=").Append(serial.Baud == 9600 ? "6" : "12");
                        content.Append("\r\nDataBits=").Append(Number(serial.DataBits - 5)).Append("\r\nParity=").Append(Number((int)serial.Parity));
                        content.Append("\r\nStopBits=").Append(serial.StopBits == StopBits.One ? "0" : serial.StopBits == StopBits.OnePointFive ? "1" : "2");
                        content.Append("\r\nFlowCtrl=").Append(serial.Flow == Handshake.RequestToSend ? "1" : serial.Flow == Handshake.XOnXOff ? "2" : "0").Append("\r\n");
                    }
                    else
                    {
                        content.Append("Host=").Append(profile.Host).Append("\r\nPort=").Append(Number(profile.Port));
                        content.Append("\r\n[CONNECTION:AUTHENTICATION]\r\nUserName=").Append(SafeUser(profile)).Append("\r\n");
                    }
                    string encoding = profile.IsSerial ? profile.Serial.EncodingName : profile.TelnetEncodingName;
                    content.Append("[TERMINAL]\r\nCodePage=").Append(encoding == "GB18030" ? "54936" : "65001").Append("\r\n");
                    string directory = profile.Folder.Length == 0 ? "Xshell/" : "Xshell/" + profile.Folder + "/";
                    WriteZipText(zip, directory + profile.Name + ".xsh", content.ToString(), Encoding.Unicode);
                }
                zip.Finish();
            }
        }

        private static void WriteZipText(ZipOutputStream zip, string path, string text, Encoding encoding)
        {
            byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
            zip.PutNextEntry(new ZipEntry(path) { IsUnicodeText = true, Size = bytes.Length });
            zip.Write(bytes, 0, bytes.Length);
            zip.CloseEntry();
        }

        private static void WriteMoba(Stream stream, SessionCatalog catalog)
        {
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, true))
            {
                writer.NewLine = "\r\n";
                int index = 0;
                var groups = catalog.Sessions.ToLookup(profile => profile.Folder, SessionCatalog.FolderComparer);
                foreach (string folder in new[] { "" }.Concat(catalog.Folders).Where(folder => folder.Length == 0 || groups.Contains(folder)))
                {
                    writer.WriteLine(index == 0 ? "[Bookmarks]" : "[Bookmarks_" + Number(index) + "]");
                    index++;
                    writer.WriteLine("SubRep=" + folder.Replace('/', '\\'));
                    writer.WriteLine("ImgNum=42");
                    foreach (var profile in groups[folder])
                    {
                        bool ssh = profile.Protocol == NetworkProtocol.Ssh;
                        writer.WriteLine(profile.Name + (ssh ? "=#109#0%" : "=#98#1%") + profile.Host + "%" + Number(profile.Port) +
                            (ssh ? "%" + SafeUser(profile) + "%-1%-1%%%%%0%0%0%%%-1%0%0%0%%0%%-1%0" : "%%%%") + "#0");
                    }
                    writer.WriteLine();
                }
            }
        }

        private static void WriteSecureCrt(Stream stream, SessionCatalog catalog)
        {
            using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) }))
            {
                writer.WriteStartElement("VanDyke");
                writer.WriteAttributeString("version", "3.0");
                WriteKey(writer, "Sessions");
                var children = catalog.Folders.ToLookup(SessionCatalog.Parent, SessionCatalog.FolderComparer);
                var sessions = catalog.Sessions.ToLookup(profile => profile.Folder, SessionCatalog.FolderComparer);
                WriteCrtFolder(writer, "", children, sessions);
                writer.WriteEndElement();
                writer.WriteEndElement();
            }
        }

        private static void WriteCrtFolder(XmlWriter writer, string folder, ILookup<string, string> children, ILookup<string, SessionProfile> sessions)
        {
            foreach (string child in children[folder])
            {
                WriteKey(writer, SessionCatalog.Leaf(child));
                WriteCrtFolder(writer, child, children, sessions);
                writer.WriteEndElement();
            }
            foreach (var profile in sessions[folder])
            {
                bool ssh = profile.Protocol == NetworkProtocol.Ssh;
                WriteKey(writer, profile.Name);
                WriteValue(writer, "dword", "Is Session", "1");
                WriteValue(writer, "string", "Protocol Name", ssh ? "SSH2" : "Telnet");
                WriteValue(writer, "string", "Hostname", profile.Host);
                WriteValue(writer, "dword", ssh ? "[SSH2] Port" : "Port", Number(profile.Port));
                WriteValue(writer, "string", "Username", SafeUser(profile));
                if (ssh) WriteValue(writer, "string", "SSH2 Authentications V2", profile.KeyboardInteractive
                    ? "keyboard-interactive,password,publickey" : "password,publickey,keyboard-interactive");
                writer.WriteEndElement();
            }
        }

        private static void WriteKey(XmlWriter writer, string name)
        {
            writer.WriteStartElement("key");
            writer.WriteAttributeString("name", name);
        }

        private static void WriteValue(XmlWriter writer, string type, string name, string value)
        {
            writer.WriteStartElement(type);
            writer.WriteAttributeString("name", name);
            writer.WriteString(value);
            writer.WriteEndElement();
        }

        private static string SafeUser(SessionProfile profile)
        {
            return new string((profile.User ?? "").Where(c => !Char.IsControl(c)).ToArray());
        }

        private static string Number(int value) { return value.ToString(CultureInfo.InvariantCulture); }
    }
}

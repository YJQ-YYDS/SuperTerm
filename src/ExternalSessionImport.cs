using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;

namespace SuperTerm
{
    internal static class ExternalSessionImport
    {
        private const int MaxInput = 8 * 1024 * 1024;

        public static SessionArchive Read(Stream stream, string extension)
        {
            stream.Position = 0;
            if (stream.Length < 1 || stream.Length > MaxInput) throw new InvalidDataException("会话文件大小无效。");
            var catalog = new SessionCatalog();
            int skipped = 0;
            if (extension.Equals(".xml", StringComparison.OrdinalIgnoreCase)) ReadSecureCrt(stream, catalog, ref skipped);
            else ReadMoba(stream, catalog, ref skipped);
            catalog.Validate();
            return new SessionArchive(catalog, skipped);
        }

        private static void ReadSecureCrt(Stream stream, SessionCatalog catalog, ref int skipped)
        {
            var document = new XmlDocument { XmlResolver = null };
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxInput }))
                document.Load(reader);
            if (document.DocumentElement == null || document.DocumentElement.Name != "VanDyke")
                throw new InvalidDataException("无法识别 SecureCRT XML 导出文件。");
            var sessions = document.DocumentElement.SelectSingleNode("./key[@name='Sessions']") ??
                document.DocumentElement.SelectSingleNode("./key/key[@name='Sessions']");
            if (sessions == null) throw new InvalidDataException("SecureCRT XML 中没有 Sessions 目录。");
            ReadCrtFolder(sessions, "", catalog, ref skipped, 0);
        }

        private static void ReadCrtFolder(XmlNode node, string folder, SessionCatalog catalog, ref int skipped, int depth)
        {
            if (depth > 32) throw new InvalidDataException("SecureCRT 会话目录层级过深。");
            foreach (XmlElement child in node.SelectNodes("./key"))
            {
                string name = child.GetAttribute("name").Trim();
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (XmlElement item in child.ChildNodes.OfType<XmlElement>().Where(item => item.Name == "string" || item.Name == "dword"))
                    values[item.GetAttribute("name")] = item.InnerText.Trim();
                string protocol = Value(values, "Protocol Name");
                if (protocol.Length != 0 || Value(values, "Is Session") == "1")
                {
                    NetworkProtocol kind;
                    if (protocol.Equals("Serial", StringComparison.OrdinalIgnoreCase))
                    {
                        var profile = new SessionProfile { Name = name, Folder = folder, IsSerial = true,
                            ComPort = Value(values, "[Serial] Port Name", "Port Name", "Port") };
                        string baud = Value(values, "[Serial] Baud Rate", "Baud Rate", "Baud");
                        if (baud.Length != 0) profile.Serial.Baud = Number(baud);
                        Add(catalog, profile, ref skipped);
                    }
                    else if (TryProtocol(protocol, out kind))
                    {
                        string qualifier = "[" + protocol + "] ";
                        AddNetwork(catalog, name, folder, kind, Value(values, qualifier + "Hostname", "Hostname"),
                            Value(values, qualifier + "Port", "Port"), Value(values, "Username", qualifier + "Username"), ref skipped);
                    }
                    else skipped++;
                    continue;
                }
                if (name.Length == 0 || name.Contains("/") || name.Contains("\\")) { skipped++; continue; }
                string path = folder.Length == 0 ? name : folder + "/" + name;
                try { catalog.AddFolder(path); }
                catch (InvalidDataException) { skipped++; continue; }
                ReadCrtFolder(child, path, catalog, ref skipped, depth + 1);
            }
        }

        private static void ReadMoba(Stream stream, SessionCatalog catalog, ref int skipped)
        {
            byte[] bytes;
            using (var reader = new BinaryReader(stream, Encoding.UTF8, true)) bytes = reader.ReadBytes((int)stream.Length);
            string text;
            using (var reader = new StreamReader(new MemoryStream(bytes, false), new UTF8Encoding(false, true), true))
            {
                try { text = reader.ReadToEnd(); }
                catch (DecoderFallbackException) { text = Encoding.GetEncoding(54936).GetString(bytes); }
            }
            bool section = false, found = false;
            string folder = "";
            using (var reader = new StringReader(text))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (line.StartsWith("[", StringComparison.Ordinal))
                    {
                        string header = line.EndsWith("]", StringComparison.Ordinal) ? line.Substring(1, line.Length - 2) : "";
                        string suffix = header.StartsWith("Bookmarks", StringComparison.OrdinalIgnoreCase) ? header.Substring(9) : null;
                        section = suffix != null && (suffix.Length == 0 ||
                            (suffix[0] == '_' ? suffix.Length > 1 && suffix.Skip(1).All(Char.IsDigit) : suffix.All(Char.IsDigit)));
                        found |= section;
                        folder = "";
                        continue;
                    }
                    if (!section) continue;
                    if (line.StartsWith("SubRep=", StringComparison.OrdinalIgnoreCase))
                    {
                        folder = String.Join("/", line.Substring(7).Split(new[] { '\\', '/' },
                            StringSplitOptions.RemoveEmptyEntries).Select(segment => segment.Trim()));
                        if (folder.Length != 0)
                        {
                            try { AddFolders(catalog, folder); }
                            catch (InvalidDataException) { }
                        }
                        continue;
                    }
                    int equals = line.IndexOf("=#", StringComparison.Ordinal);
                    if (equals < 1) continue;
                    string name = line.Substring(0, equals).Trim();
                    int begin = line.IndexOf('#', equals + 2);
                    if (begin < 0) { skipped++; continue; }
                    string[] fields = line.Substring(begin + 1).Split('#')[0].Split('%');
                    if (fields.Length < 3 || (fields[0] != "0" && fields[0] != "1")) { skipped++; continue; }
                    string user = fields.Length > 3 ? fields[3].Trim('[', ']') : "";
                    AddNetwork(catalog, name, folder, fields[0] == "0" ? NetworkProtocol.Ssh : NetworkProtocol.Telnet,
                        fields[1], fields[2], user, ref skipped);
                }
            }
            if (!found) throw new InvalidDataException("MobaXterm 文件中没有 Bookmarks 会话段。");
        }

        private static bool TryProtocol(string value, out NetworkProtocol protocol)
        {
            switch (value.ToUpperInvariant())
            {
                case "SSH":
                case "SSH2": protocol = NetworkProtocol.Ssh; return true;
                case "TELNET": protocol = NetworkProtocol.Telnet; return true;
                case "SFTP": protocol = NetworkProtocol.Sftp; return true;
                case "SCP": protocol = NetworkProtocol.Scp; return true;
                case "FTP": protocol = NetworkProtocol.Ftp; return true;
                default: protocol = NetworkProtocol.Ssh; return false;
            }
        }

        private static void AddNetwork(SessionCatalog catalog, string name, string folder, NetworkProtocol protocol,
            string host, string port, string user, ref int skipped)
        {
            int number = port.Length == 0 ? 0 : Number(port);
            Add(catalog, new SessionProfile { Name = name, Folder = folder, Protocol = protocol,
                Host = host.Trim().Trim('[', ']'), User = user.Trim(),
                Port = number == 0 ? SessionProfile.DefaultPort(protocol) : number,
                FtpAnonymous = protocol == NetworkProtocol.Ftp && user.Equals("anonymous", StringComparison.OrdinalIgnoreCase) }, ref skipped);
        }

        private static int Number(string text)
        {
            int value;
            bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            return Int32.TryParse(hex ? text.Substring(2) : text, hex ? NumberStyles.HexNumber : NumberStyles.None,
                CultureInfo.InvariantCulture, out value) ? value : -1;
        }

        private static string Value(Dictionary<string, string> values, params string[] names)
        {
            foreach (string name in names)
            {
                string value;
                if (values.TryGetValue(name, out value) && value.Length != 0) return value;
            }
            return "";
        }

        private static void AddFolders(SessionCatalog catalog, string path)
        {
            if (path.Length == 0) return;
            SessionCatalog.ValidateFolder(path);
            for (; path.Length != 0; path = SessionCatalog.Parent(path)) catalog.AddFolder(path);
        }

        private static void Add(SessionCatalog catalog, SessionProfile profile, ref int skipped)
        {
            try
            {
                profile.Validate();
                AddFolders(catalog, profile.Folder);
                catalog.Sessions.Add(profile);
            }
            catch (InvalidDataException) { skipped++; }
        }
    }
}

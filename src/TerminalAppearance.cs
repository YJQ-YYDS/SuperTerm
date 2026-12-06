using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace SuperTerm
{
    internal sealed class TerminalAppearance
    {
        public Color Background = Ui.Surface;
        public Color Foreground = Ui.TerminalInk;
        public bool Bold;
        public bool SyncTransparentTheme = true;
        public bool HighlightIp = true;
        public bool HighlightWords = true;
        public int Size = 13;
        public string Keywords = "";

        private static string PathName
        {
            get { return Path.Combine(Path.GetDirectoryName(SerialSettings.ProfilePath), "appearance.txt"); }
        }

        public TerminalAppearance Copy() { return (TerminalAppearance)MemberwiseClone(); }

        public bool ApplyEdits(TerminalAppearance original, TerminalAppearance edited)
        {
            bool changed = false;
            if (edited.Background.ToArgb() != original.Background.ToArgb()) { Background = edited.Background; changed = true; }
            if (edited.Foreground.ToArgb() != original.Foreground.ToArgb()) { Foreground = edited.Foreground; changed = true; }
            if (edited.Bold != original.Bold) { Bold = edited.Bold; changed = true; }
            if (edited.SyncTransparentTheme != original.SyncTransparentTheme) { SyncTransparentTheme = edited.SyncTransparentTheme; changed = true; }
            if (edited.HighlightIp != original.HighlightIp) { HighlightIp = edited.HighlightIp; changed = true; }
            if (edited.HighlightWords != original.HighlightWords) { HighlightWords = edited.HighlightWords; changed = true; }
            if (edited.Size != original.Size) { Size = edited.Size; changed = true; }
            if (edited.Keywords != original.Keywords) { Keywords = edited.Keywords; changed = true; }
            return changed;
        }

        public static string Hex(Color color)
        {
            return "#" + (color.ToArgb() & 0xffffff).ToString("X6", CultureInfo.InvariantCulture);
        }

        public static bool TryColor(string text, out Color color)
        {
            string value = text.Trim().TrimStart('#');
            int rgb;
            if (value.Length == 6 && Int32.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out rgb))
            {
                color = Color.FromArgb(unchecked((int)0xff000000) | rgb);
                return true;
            }
            color = Color.Empty;
            return false;
        }

        public static TerminalAppearance Load()
        {
            var appearance = new TerminalAppearance();
            try
            {
                string[] lines = File.ReadAllLines(PathName);
                if (lines.Length < 7)
                    return appearance;
                if (lines.Length >= 8) appearance.SyncTransparentTheme = lines[7] != "0";
                Color color;
                int size;
                if (TryColor(lines[0], out color)) appearance.Background = color;
                if (TryColor(lines[1], out color)) appearance.Foreground = color;
                appearance.Bold = lines[2] == "1";
                appearance.HighlightIp = lines[3] != "0";
                appearance.HighlightWords = lines[4] != "0";
                if (Int32.TryParse(lines[5], out size)) appearance.Size = Math.Max(9, Math.Min(30, size));
                appearance.Keywords = Encoding.UTF8.GetString(Convert.FromBase64String(lines[6]));
                if (appearance.Keywords.Length > 600) appearance.Keywords = appearance.Keywords.Substring(0, 600);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            catch (FormatException) { }
            return appearance;
        }

        public void Save(bool saveTransparency = false)
        {
            try
            {
                if (!saveTransparency) SyncTransparentTheme = Load().SyncTransparentTheme;
                Directory.CreateDirectory(Path.GetDirectoryName(PathName));
                File.WriteAllLines(PathName, new[] { Hex(Background), Hex(Foreground), Bold ? "1" : "0",
                    HighlightIp ? "1" : "0", HighlightWords ? "1" : "0", Size.ToString(CultureInfo.InvariantCulture),
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(Keywords)), SyncTransparentTheme ? "1" : "0" });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
        }
    }

    internal enum Highlight : byte { None, Ip, Error, Warning, Success, Custom, Directory, Link, Permission }

    internal sealed class TerminalHighlighter
    {
        private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly Regex Address = new Regex(
            @"(?<![A-Za-z0-9_.-])(?:[A-Fa-f0-9:.]*:[A-Fa-f0-9:.]+|(?:[0-9]{1,3}\.){3}[0-9]{1,3})(?![A-Za-z0-9_.-])");
        private static readonly Regex Messages = new Regex(
            @"(?<![A-Za-z0-9_])(?:(?<error>errors?|fail(?:ed|ures?)?|fatal|critical|panic|denied|unreachable|invalid|refused|exception|segfault(?:ation)?|link[ -]down|down|err|oom(?:[-_ ]killer)?|killed process|no space left|not found|read-only file system)|(?<warning>warn(?:ing)?s?|timeouts?|timed out|degraded|discarded|inactive|defunct|zombie)|(?<success>success(?:ful)?|enabled|established|up|ok|reachable|active \(running\)|active \(exited\)))(?![A-Za-z0-9_])|(?<error>错误|失败|拒绝|异常|不可达)|(?<warning>警告|超时)|(?<success>成功)", IgnoreCase);
        private static readonly Regex Listing = new Regex(
            @"^\s*(?<mode>[-dlcbps](?:[r-][w-][xstST-]){3})[+@.]?\s+\d+\s+\S+\s+\S+\s+(?:\d+,\s+)?\S+\s+(?:\d{4}-\d\d-\d\d\s+\d\d:\d\d(?:\S*)?(?:\s+[+-]\d{4})?|\S+\s+\S+\s+\S+)\s+(?<name>.+)$");
        private static readonly Regex MonitorHeader = new Regex(
            @"^(?:top\s+-\s+\d|Tasks:|%Cpu(?:\(s\)|\d+):|(?:[KMG]iB|kB)\s+(?:Mem|Swap)\s*:)|^\s*(?:PID|USER)\s+.*(?:%CPU|CPU%)");
        private static readonly Regex ProcessState = new Regex(
            @"^\s*\d+\s+\S+\s+\S+\s+\S+\s+\S+\s+\S+\s+\S+\s+(?<state>[RDZ])\s+[\d.,]+\s+[\d.,]+\s+[\d:.]+\s");
        private readonly Regex custom;
        private readonly bool addresses, words;

        public TerminalHighlighter(TerminalAppearance appearance)
        {
            addresses = appearance.HighlightIp;
            words = appearance.HighlightWords;
            string[] keywords = appearance.Keywords.Split(new[] { ',', '，', ';', '；', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(keyword => keyword.Trim()).Where(keyword => keyword.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(keyword => keyword.Length).ToArray();
            if (keywords.Length > 0)
            {
                string pattern = String.Join("|", keywords.Select(keyword =>
                    (IsWord(keyword[0]) ? @"(?<![A-Za-z0-9_])" : "") + Regex.Escape(keyword) +
                    (IsWord(keyword[keyword.Length - 1]) ? @"(?![A-Za-z0-9_])" : "")));
                custom = new Regex(pattern, IgnoreCase);
            }
        }

        private static bool IsWord(char value)
        {
            return value == '_' || value < 128 && Char.IsLetterOrDigit(value);
        }

        public Highlight[] Find(Cell[] row, int columns)
        {
            if (!addresses && !words)
                return null;
            int textColumns = columns;
            while (textColumns > 0 && (row[textColumns - 1].Text == null || row[textColumns - 1].Text == " "))
                textColumns--;
            if (textColumns == 0)
                return null;
            var text = new StringBuilder();
            var indexes = new int[textColumns];
            for (int column = 0; column < textColumns; column++)
            {
                indexes[column] = text.Length;
                if (!row[column].Trailing)
                    text.Append(row[column].Text ?? " ");
            }
            string line = text.ToString();
            var occurrences = new Highlight[line.Length];
            if (words)
            {
                if (custom != null)
                    foreach (Match match in custom.Matches(line))
                        Mark(occurrences, match.Index, match.Length, Highlight.Custom);
                foreach (Match match in Messages.Matches(line))
                    Mark(occurrences, match.Index, match.Length, match.Groups["error"].Success ? Highlight.Error :
                        match.Groups["warning"].Success ? Highlight.Warning : Highlight.Success);
                MarkLinux(line, occurrences);
            }
            if (addresses)
            {
                foreach (Match match in Address.Matches(line))
                {
                    string candidate = match.Value.TrimEnd('.');
                    int start = match.Index;
                    int length = AddressLength(candidate);
                    if (length == 0 && candidate.StartsWith(":", StringComparison.Ordinal) && !candidate.StartsWith("::", StringComparison.Ordinal))
                    {
                        start++;
                        length = AddressLength(candidate.Substring(1));
                    }
                    if (length != 0)
                        Mark(occurrences, start, length, Highlight.Ip);
                }
            }
            var result = new Highlight[columns];
            int markedColumns = Math.Min(columns, textColumns + 1);
            for (int column = 0; column < markedColumns; column++)
            {
                if (row[column].Trailing)
                    result[column] = column == 0 ? Highlight.None : result[column - 1];
                else if (column < textColumns && indexes[column] < occurrences.Length)
                    result[column] = occurrences[indexes[column]];
            }
            return result;
        }

        private static void MarkLinux(string line, Highlight[] occurrences)
        {
            Match listing = Listing.Match(line);
            if (listing.Success)
            {
                Group mode = listing.Groups["mode"];
                Group name = listing.Groups["name"];
                Mark(occurrences, mode.Index, mode.Length, Highlight.Permission);
                Highlight kind = mode.Value[0] == 'd' ? Highlight.Directory : mode.Value[0] == 'l' ? Highlight.Link :
                    mode.Value.IndexOfAny(new[] { 'x', 's', 't' }) >= 0 ? Highlight.Success : Highlight.None;
                if (kind != Highlight.None)
                {
                    int arrow = kind == Highlight.Link ? name.Value.IndexOf(" -> ", StringComparison.Ordinal) : -1;
                    Mark(occurrences, name.Index, arrow < 0 ? name.Length : arrow, kind);
                }
                return;
            }
            Match header = MonitorHeader.Match(line);
            if (header.Success)
                Mark(occurrences, header.Index, header.Length, Highlight.Directory);
            Match process = ProcessState.Match(line);
            if (process.Success)
            {
                Group state = process.Groups["state"];
                Mark(occurrences, state.Index, state.Length, state.Value == "R" ? Highlight.Success :
                    state.Value == "D" ? Highlight.Warning : Highlight.Error);
            }
        }

        private static int AddressLength(string text)
        {
            IPAddress address;
            if (text.IndexOf(':') >= 0 && IPAddress.TryParse(text, out address) && address.AddressFamily == AddressFamily.InterNetworkV6)
                return text.Length;

            int colon = text.IndexOf(':');
            string ip = colon >= 0 ? text.Substring(0, colon) : text;
            string[] octets = ip.Split('.');
            if (octets.Length != 4)
                return 0;
            foreach (string octet in octets)
            {
                int number;
                if (octet.Length < 1 || octet.Length > 3 ||
                    !Int32.TryParse(octet, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number > 255)
                    return 0;
            }
            return ip.Length;
        }

        private static void Mark(Highlight[] line, int start, int length, Highlight kind)
        {
            for (int index = start; index < start + length; index++)
                if (line[index] == Highlight.None)
                    line[index] = kind;
        }

        public static Color Tone(Highlight kind, Color background)
        {
            bool light = (background.R * 299 + background.G * 587 + background.B * 114) / 1000 >= 148;
            switch (kind)
            {
                case Highlight.Ip: return light ? Color.FromArgb(0, 88, 122) : Color.FromArgb(117, 215, 248);
                case Highlight.Error: return light ? Color.FromArgb(160, 28, 54) : Color.FromArgb(255, 138, 153);
                case Highlight.Warning: return light ? Color.FromArgb(125, 76, 0) : Color.FromArgb(244, 203, 119);
                case Highlight.Success: return light ? Color.FromArgb(13, 102, 61) : Color.FromArgb(126, 226, 172);
                case Highlight.Custom: return light ? Color.FromArgb(98, 44, 153) : Color.FromArgb(204, 166, 251);
                case Highlight.Directory: return light ? Color.FromArgb(24, 73, 149) : Color.FromArgb(143, 184, 255);
                case Highlight.Link: return light ? Color.FromArgb(31, 104, 104) : Color.FromArgb(137, 224, 220);
                case Highlight.Permission: return light ? Color.FromArgb(120, 77, 0) : Color.FromArgb(235, 194, 122);
                default: return Color.Empty;
            }
        }
    }
}

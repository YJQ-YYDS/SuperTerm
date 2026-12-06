using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace SuperTerm
{
    internal struct Cell
    {
        public string Text;
        public string Link;
        public int Foreground, Background;
        public bool Bold, Underline, Trailing;
    }

    internal sealed class TerminalBuffer
    {
        public const int DefaultForeground = -2, DefaultBackground = -1;
        public const int DefaultHistoryLimit = 5000, MaxHistoryLimit = 20000;
        private Cell[][] history = new Cell[DefaultHistoryLimit][];
        private int historyHead, historyCount;
        private readonly ConditionalWeakTable<Cell[], object> softWraps = new ConditionalWeakTable<Cell[], object>();
        private readonly ConditionalWeakTable<Cell[], Cell[]> resizeSources = new ConditionalWeakTable<Cell[], Cell[]>();
        private static readonly object Wrapped = new object();
        private readonly StringBuilder sequence = new StringBuilder();
        private readonly StringBuilder osc = new StringBuilder();
        private bool readingOsc;
        private string activeLink;
        private Cell[][] screen, main;
        private Cell style;
        private bool inverse, pendingWrap, wrap, origin, insert;
        private bool sizeProbePending;
        private int top, bottom, savedX, savedY, mainX, mainY;
        private char highSurrogate;
        private char charsetSlot;
        private bool graphicsG0, graphicsG1, useG1;
        private ParseState state;
        private enum ParseState { Normal, Escape, Csi, String, StringEscape, Charset }

        public int Columns { get; private set; }
        public int Rows { get; private set; }
        public int X { get; private set; }
        public int Y { get; private set; }
        public bool AtWrapBoundary { get { return pendingWrap; } }
        public bool AtInputBoundary { get { return state == ParseState.Normal && highSurrogate == '\0'; } }
        public int FirstDirtyRow { get; private set; }
        public int LastDirtyRow { get; private set; }
        public bool ScreenCleared { get; private set; }
        public bool Alternate { get { return main != null; } }
        public int HistoryCount { get { return Alternate ? 0 : historyCount; } }
        public int MainHistoryCount { get { return historyCount; } }
        public long Shift { get; private set; }
        public bool CursorVisible { get; private set; }
        public bool ApplicationCursor { get; private set; }
        public bool BracketedPaste { get; private set; }
        public void ResetBracketedPaste() { BracketedPaste = false; }
        public int MouseMode { get; private set; }
        public bool SgrMouse { get; private set; }
        public string ReportedWorkingDirectory;
        public Action<string> Reply;
        public Action<int, int> SizeReported;
        public Action TextSizeRequested;
        public Action<string> SerialSizeAcknowledged;
        public Action<Cell[], bool> HistoryDiscarded;

        public TerminalBuffer(int columns, int rows)
        {
            Columns = columns;
            Rows = rows;
            Reset();
        }

        public void Reset()
        {
            main = null;
            ClearHistory();
            ResetStyle();
            screen = NewScreen();
            X = Y = top = savedX = savedY = 0;
            bottom = Rows - 1;
            state = ParseState.Normal;
            highSurrogate = '\0';
            CursorVisible = wrap = true;
            graphicsG0 = graphicsG1 = useG1 = false;
            pendingWrap = ApplicationCursor = BracketedPaste = origin = insert = false;
            sizeProbePending = false;
            ResetPointerModes();
            Damage(0, Rows - 1);
        }

        public Cell[] GetRow(int row)
        {
            int count = HistoryCount;
            return row < count ? history[(historyHead + row) % history.Length] : screen[row - count];
        }

        public int SetHistoryLimit(int limit)
        {
            if (limit < 0 || limit > MaxHistoryLimit) throw new ArgumentOutOfRangeException("limit");
            if (history.Length == limit) return 0;
            var replacement = new Cell[limit][];
            int keep = Math.Min(historyCount, limit);
            int dropped = historyCount - keep;
            ArchiveHistory(dropped);
            for (int row = 0; row < keep; row++)
                replacement[row] = history[(historyHead + dropped + row) % history.Length];
            history = replacement;
            historyHead = 0;
            historyCount = keep;
            Shift += dropped;
            return dropped;
        }

        public Cell[] GetDisplayRow(int row)
        {
            return OriginalWidth(GetRow(row));
        }

        public Cell[] GetMainTextRow(int row)
        {
            return OriginalWidth(row < historyCount ? history[(historyHead + row) % history.Length] : (main ?? screen)[row - historyCount]);
        }

        private Cell[] OriginalWidth(Cell[] row)
        {
            Cell[] original;
            return resizeSources.TryGetValue(row, out original) ? original : row;
        }

        public void ResetModesForReconnect()
        {
            SetMode(1049, true, false);
            ResetStyle();
            top = savedX = savedY = 0;
            bottom = Rows - 1;
            state = ParseState.Normal;
            highSurrogate = '\0';
            CursorVisible = wrap = true;
            graphicsG0 = graphicsG1 = useG1 = false;
            pendingWrap = ApplicationCursor = BracketedPaste = origin = insert = false;
            sizeProbePending = false;
            ResetPointerModes();
        }

        private void ResetPointerModes()
        {
            MouseMode = 0;
            SgrMouse = readingOsc = false;
            activeLink = ReportedWorkingDirectory = null;
            osc.Clear();
        }

        public void PreserveScreen()
        {
            int last = Y;
            for (int index = Rows - 1; index > last; index--)
                if (Array.Exists(screen[index], cell => !String.IsNullOrWhiteSpace(cell.Text))) { last = index; break; }
            for (int index = 0; index <= last; index++) AddHistory(screen[index]);
            screen = NewScreen();
            X = Y = 0;
            Damage(0, Rows - 1);
        }

        public bool ContinuesOnNextRow(Cell[] row)
        {
            object marker;
            return softWraps.TryGetValue(row, out marker);
        }

        public void Resize(int columns, int rows)
        {
            if (columns == Columns && rows == Rows)
                return;
            int cursorY = Y;
            screen = ResizeScreen(screen, ref cursorY, columns, rows, !Alternate);
            Y = cursorY;
            if (Alternate)
                main = ResizeScreen(main, ref mainY, columns, rows, true);
            Columns = columns;
            Rows = rows;
            X = Math.Min(X, Columns - 1);
            mainX = Math.Min(mainX, Columns - 1);
            top = 0;
            bottom = Rows - 1;
            pendingWrap = false;
        }

        private Cell[][] ResizeScreen(Cell[][] old, ref int cursorY, int columns, int rows, bool keepHistory)
        {
            int offset = Math.Max(0, cursorY - rows + 1);
            var resized = new Cell[rows][];
            if (keepHistory)
                for (int index = 0; index < offset; index++)
                    AddHistory(old[index]);
            for (int index = 0; index < rows; index++)
            {
                var row = new Cell[columns];
                if (index + offset < old.Length)
                {
                    var oldRow = OriginalWidth(old[index + offset]);
                    Array.Copy(oldRow, row, Math.Min(columns, oldRow.Length));
                    if (columns < oldRow.Length && oldRow[columns].Trailing)
                        row[columns - 1] = default(Cell);
                    if (ContinuesOnNextRow(oldRow))
                        softWraps.Add(row, Wrapped);
                    if (columns < oldRow.Length && HasTextOutside(oldRow, columns))
                        resizeSources.Add(row, oldRow);
                }
                resized[index] = row;
            }
            cursorY -= offset;
            return resized;
        }

        private static bool HasTextOutside(Cell[] row, int column)
        {
            for (int index = column; index < row.Length; index++)
                if (row[index].Trailing || !String.IsNullOrWhiteSpace(row[index].Text)) return true;
            return false;
        }

        public void Feed(string input)
        {
            FirstDirtyRow = Rows;
            LastDirtyRow = -1;
            ScreenCleared = false;
            foreach (char c in input)
            {
                if (highSurrogate != '\0')
                {
                    char previous = highSurrogate;
                    highSurrogate = '\0';
                    if (Char.IsLowSurrogate(c))
                    {
                        Put(new string(new[] { previous, c }));
                        continue;
                    }
                    Put("\uFFFD");
                }

                if (state == ParseState.String || state == ParseState.StringEscape)
                {
                    if (c == '\a' || c == '\x9c' || (c == '\\' && state == ParseState.StringEscape) || c == '\x18' || c == '\x1a')
                    {
                        if (readingOsc && c != '\x18' && c != '\x1a') FinishOsc();
                        readingOsc = false;
                        state = ParseState.Normal;
                    }
                    else
                    {
                        if (readingOsc && c != '\x1b' && osc.Length < 4097) osc.Append(c);
                        state = c == '\x1b' ? ParseState.StringEscape : ParseState.String;
                    }
                    continue;
                }
                if (c == '\x1b')
                {
                    state = ParseState.Escape;
                    continue;
                }
                if (c < ' ' || c == '\x7f')
                {
                    Control(c);
                    continue;
                }
                switch (state)
                {
                    case ParseState.Escape:
                        Escape(c);
                        break;
                    case ParseState.Csi:
                        if (c >= '@' && c <= '~')
                        {
                            state = ParseState.Normal;
                            Command(c, sequence.ToString());
                        }
                        else if (sequence.Length < 256)
                            sequence.Append(c);
                        else
                            state = ParseState.Normal;
                        break;
                    case ParseState.Charset:
                        if (c >= '0')
                        {
                            if (charsetSlot == '(') graphicsG0 = c == '0';
                            if (charsetSlot == ')') graphicsG1 = c == '0';
                            state = ParseState.Normal;
                        }
                        break;
                    default:
                        if (c == '\x9b')
                            BeginCsi();
                        else if (c == '\x9d') BeginOsc();
                        else if (c == '\x90' || c == '\x98' || c == '\x9e' || c == '\x9f')
                            state = ParseState.String;
                        else if (c < '\x80' || c >= '\xa0')
                        {
                            if (Char.IsHighSurrogate(c))
                                highSurrogate = c;
                            else
                                Put(Char.IsLowSurrogate(c) ? "\uFFFD" : DisplayCharacter(c));
                        }
                        break;
                }
            }
        }

        private void BeginOsc()
        {
            osc.Clear();
            readingOsc = true;
            state = ParseState.String;
        }

        private void FinishOsc()
        {
            if (osc.Length > 4096) return;
            string value = osc.ToString();
            const string serialSizePrefix = "1337;STSize=";
            if (SerialSizeAcknowledged != null && value.StartsWith(serialSizePrefix, StringComparison.Ordinal))
            {
                SerialSizeAcknowledged(value.Substring(serialSizePrefix.Length));
                return;
            }
            if (value.StartsWith("7;", StringComparison.Ordinal))
            {
                Uri directory;
                string location = value.Substring(2);
                ReportedWorkingDirectory = location.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
                    Uri.TryCreate(location, UriKind.Absolute, out directory) && directory.IsFile &&
                    directory.Query.Length == 0 && directory.Fragment.Length == 0
                    ? Uri.UnescapeDataString(directory.AbsolutePath) : null;
                if (ReportedWorkingDirectory != null && (!ReportedWorkingDirectory.StartsWith("/", StringComparison.Ordinal) ||
                    Array.Exists(ReportedWorkingDirectory.ToCharArray(), Char.IsControl)))
                    ReportedWorkingDirectory = null;
                return;
            }
            if (!value.StartsWith("8;", StringComparison.Ordinal)) return;
            int separator = value.IndexOf(';', 2);
            if (separator >= 0) activeLink = WebLink(value.Substring(separator + 1));
        }

        internal static string WebLink(string value)
        {
            Uri uri;
            return Uri.TryCreate(value, UriKind.Absolute, out uri) && (uri.Scheme == Uri.UriSchemeHttp ||
                uri.Scheme == Uri.UriSchemeHttps) && !String.IsNullOrEmpty(uri.Host) &&
                !Array.Exists(value.ToCharArray(), Char.IsControl) ? uri.AbsoluteUri : null;
        }

        private string DisplayCharacter(char c)
        {
            const string codes = "abcdefghijklmnopqrstuvwxyz{|}~";
            const string symbols = "▒␉␌␍␊°±␤␋┘┐┌└┼⎺⎻─⎼⎽├┤┴┬│≤≥π≠£·";
            int index = (useG1 ? graphicsG1 : graphicsG0) ? codes.IndexOf(c) : -1;
            return index >= 0 ? symbols[index].ToString() : c.ToString();
        }

        private void Damage(int first, int last)
        {
            FirstDirtyRow = Math.Min(FirstDirtyRow, first);
            LastDirtyRow = Math.Max(LastDirtyRow, last);
        }

        private void Control(char c)
        {
            switch (c)
            {
                case '\r': Move(0, Y); break;
                case '\n':
                case '\v':
                case '\f': LineFeed(); break;
                case '\b': Move(X - 1, Y); break;
                case '\t': Move((X / 8 + 1) * 8, Y); break;
                case '\x0e': useG1 = true; break;
                case '\x0f': useG1 = false; break;
                case '\x18':
                case '\x1a': state = ParseState.Normal; break;
            }
        }

        private void BeginCsi()
        {
            sequence.Clear();
            state = ParseState.Csi;
        }

        private void Escape(char c)
        {
            state = ParseState.Normal;
            switch (c)
            {
                case '[': BeginCsi(); break;
                case ']': BeginOsc(); break;
                case 'P':
                case '_':
                case '^':
                case 'X': state = ParseState.String; break;
                case '(':
                case ')':
                case '*':
                case '+':
                case '#':
                case '%': charsetSlot = c; state = ParseState.Charset; break;
                case '7': savedX = X; savedY = Y; break;
                case '8': Move(savedX, savedY); break;
                case 'D': LineFeed(); break;
                case 'E': X = 0; LineFeed(); break;
                case 'M':
                    if (Y == top)
                        ScrollDown(top, bottom, 1);
                    else
                        Move(X, Y - 1);
                    break;
                case 'c': Reset(); break;
            }
        }

        private void Command(char final, string parameters)
        {
            bool dec = parameters.StartsWith("?", StringComparison.Ordinal);
            if (dec)
                parameters = parameters.Substring(1);
            if (dec && final != 'h' && final != 'l' && final != 'n')
                return;
            foreach (char parameter in parameters)
                if ((parameter < '0' || parameter > '9') && parameter != ';')
                    return;

            string[] fields = parameters.Split(';');
            var args = new int[fields.Length];
            for (int i = 0; i < args.Length; i++)
            {
                Int32.TryParse(fields[i], out args[i]);
                args[i] = Math.Min(args[i], 10000);
            }
            int count = Arg(args, 0, 1);
            switch (final)
            {
                case 'A': Move(X, Math.Max(Y >= top ? top : 0, Y - count)); break;
                case 'B':
                case 'e': Move(X, Math.Min(Y <= bottom ? bottom : Rows - 1, Y + count)); break;
                case 'C':
                case 'a': Move(X + count, Y); break;
                case 'D': Move(X - count, Y); break;
                case 'E': Move(0, Math.Min(Y <= bottom ? bottom : Rows - 1, Y + count)); break;
                case 'F': Move(0, Math.Max(Y >= top ? top : 0, Y - count)); break;
                case 'G':
                case '\x60': Move(count - 1, Y); break;
                case 'd': Move(X, AddressRow(count)); break;
                case 'f':
                case 'H':
                    int column = Arg(args, 1, 1);
                    Move(column - 1, AddressRow(count));
                    sizeProbePending = !origin && count >= 200 && column >= 500;
                    break;
                case 'J': EraseDisplay(args[0]); break;
                case 'K':
                    if (args[0] <= 2)
                        Erase(Y, args[0] == 0 ? X : 0, args[0] == 1 ? X + 1 : Columns);
                    break;
                case 'L': if (Y >= top && Y <= bottom) ScrollDown(Y, bottom, count); break;
                case 'M': if (Y >= top && Y <= bottom) ScrollUp(Y, bottom, count, false); break;
                case 'P': ShiftCells(-count); break;
                case '@': ShiftCells(count); break;
                case 'X': Erase(Y, X, Math.Min(Columns, X + count)); break;
                case 'S': ScrollUp(top, bottom, count, true); break;
                case 'T': ScrollDown(top, bottom, count); break;
                case 'm': Graphics(args); break;
                case 's': savedX = X; savedY = Y; break;
                case 'u': Move(savedX, savedY); break;
                case 'r':
                    int end = Math.Min(Rows, Arg(args, 1, Rows));
                    if (count < end)
                    {
                        top = count - 1;
                        bottom = end - 1;
                        Move(0, origin ? top : 0);
                    }
                    break;
                case 'h':
                case 'l':
                    foreach (int mode in args)
                        SetMode(mode, dec, final == 'h');
                    break;
                case 'n':
                    if (!dec && Reply != null && args[0] == 5) Reply("\x1b[0n");
                    if (Reply != null && args[0] == 6)
                    {
                        if (!dec && sizeProbePending && X == Columns - 1 && Y == Rows - 1 && SizeReported != null)
                            SizeReported(Columns, Rows);
                        Reply(String.Format(CultureInfo.InvariantCulture, "\x1b[{0}{1};{2}R", dec ? "?" : "", Y - (origin ? top : 0) + 1, X + 1));
                        sizeProbePending = false;
                    }
                    break;
                case 't':
                    if (args[0] == 18 && Reply != null)
                    {
                        if (TextSizeRequested != null) TextSizeRequested();
                        if (SizeReported != null) SizeReported(Columns, Rows);
                        Reply(String.Format(CultureInfo.InvariantCulture, "\x1b[8;{0};{1}t", Rows, Columns));
                    }
                    break;
                case 'c': if (Reply != null && args[0] == 0) Reply("\x1b[?1;2c"); break;
            }
        }

        private static int Arg(int[] values, int index, int fallback)
        {
            return index < values.Length && values[index] > 0 ? values[index] : fallback;
        }

        private int AddressRow(int row)
        {
            return origin ? Math.Min(bottom, top + row - 1) : row - 1;
        }

        private void SetMode(int mode, bool dec, bool enabled)
        {
            if (!dec)
            {
                if (mode == 4)
                    insert = enabled;
                return;
            }
            switch (mode)
            {
                case 1: ApplicationCursor = enabled; break;
                case 6: origin = enabled; Move(0, enabled ? top : 0); break;
                case 7: wrap = enabled; pendingWrap = false; break;
                case 25: CursorVisible = enabled; break;
                case 47:
                case 1047:
                case 1049:
                    if (enabled && !Alternate)
                    {
                        main = screen;
                        mainX = X;
                        mainY = Y;
                        screen = NewScreen();
                        top = 0;
                        bottom = Rows - 1;
                        Damage(top, bottom);
                        Move(0, 0);
                    }
                    else if (!enabled && Alternate)
                    {
                        screen = main;
                        main = null;
                        top = 0;
                        bottom = Rows - 1;
                        Damage(top, bottom);
                        Move(mainX, mainY);
                    }
                    break;
                case 2004: BracketedPaste = enabled; break;
                case 9:
                case 1000:
                case 1002:
                case 1003:
                    if (enabled || MouseMode == mode) MouseMode = enabled ? mode : 0;
                    break;
                case 1006: SgrMouse = enabled; break;
            }
        }

        private void Put(string text)
        {
            sizeProbePending = false;
            var category = CharUnicodeInfo.GetUnicodeCategory(text, 0);
            if (category == UnicodeCategory.NonSpacingMark || category == UnicodeCategory.EnclosingMark ||
                category == UnicodeCategory.SpacingCombiningMark)
            {
                int previous = pendingWrap ? X : X - 1;
                if (previous >= 0 && screen[Y][previous].Trailing)
                    previous--;
                if (previous >= 0 && screen[Y][previous].Text != null && screen[Y][previous].Text.Length < 32)
                {
                    resizeSources.Remove(screen[Y]);
                    screen[Y][previous].Text += text;
                    Damage(Y, Y);
                }
                return;
            }
            int width = Columns > 1 && IsWide(Char.ConvertToUtf32(text, 0)) ? 2 : 1;
            if (pendingWrap || (width == 2 && X == Columns - 1))
            {
                if (wrap)
                {
                    if (!ContinuesOnNextRow(screen[Y]))
                        softWraps.Add(screen[Y], Wrapped);
                    X = 0;
                    LineFeed();
                }
                else
                {
                    width = 1;
                }
            }
            if (insert)
                ShiftCells(width);
            Erase(Y, X, X + width);
            Cell displayed = ActiveStyle();
            displayed.Text = text;
            displayed.Link = activeLink;
            screen[Y][X] = displayed;
            if (width == 2)
            {
                displayed.Text = null;
                displayed.Trailing = true;
                screen[Y][X + 1] = displayed;
            }
            pendingWrap = wrap && X + width >= Columns;
            X = Math.Min(Columns - 1, X + width);
        }

        internal static bool IsWide(int code)
        {
            return (code >= 0x1100 && code <= 0x115f) || (code >= 0x2e80 && code <= 0xa4cf) ||
                (code >= 0xac00 && code <= 0xd7a3) || (code >= 0xf900 && code <= 0xfaff) ||
                (code >= 0xfe10 && code <= 0xfe6f) || (code >= 0xff01 && code <= 0xff60) ||
                (code >= 0xffe0 && code <= 0xffe6) || (code >= 0x1f300 && code <= 0x1faff) ||
                (code >= 0x20000 && code <= 0x3fffd);
        }

        private void Move(int x, int y)
        {
            X = Math.Max(0, Math.Min(x, Columns - 1));
            Y = Math.Max(0, Math.Min(y, Rows - 1));
            pendingWrap = false;
            sizeProbePending = false;
        }

        private void LineFeed()
        {
            pendingWrap = false;
            if (Y == bottom)
                ScrollUp(top, bottom, 1, true);
            else
                Y = Math.Min(Rows - 1, Y + 1);
        }

        private Cell[][] NewScreen()
        {
            var result = new Cell[Rows][];
            for (int row = 0; row < Rows; row++)
                result[row] = NewLine();
            return result;
        }

        private Cell[] NewLine()
        {
            var row = new Cell[Columns];
            Cell blank = Blank();
            if (blank.Background != 0)
                for (int column = 0; column < Columns; column++)
                    row[column] = blank;
            return row;
        }

        private void AddHistory(Cell[] row)
        {
            row = OriginalWidth(row);
            if (history.Length == 0) { ArchiveRow(row); Shift++; return; }
            if (historyCount == history.Length) ArchiveRow(history[historyHead]);
            history[(historyHead + historyCount) % history.Length] = row;
            if (historyCount == history.Length)
            {
                historyHead = (historyHead + 1) % history.Length;
                Shift++;
            }
            else historyCount++;
        }

        private void ClearHistory()
        {
            ArchiveHistory(historyCount);
            Shift += historyCount;
            Array.Clear(history, 0, history.Length);
            historyHead = historyCount = 0;
        }

        private void ArchiveHistory(int count)
        {
            if (HistoryDiscarded == null) return;
            for (int row = 0; row < count; row++) ArchiveRow(history[(historyHead + row) % history.Length]);
        }

        private void ArchiveRow(Cell[] row)
        {
            if (HistoryDiscarded != null) HistoryDiscarded(row, ContinuesOnNextRow(row));
        }

        private void ScrollUp(int start, int end, int count, bool keepHistory)
        {
            Damage(start, end);
            count = Math.Min(count, end - start + 1);
            if (keepHistory && !Alternate && start == 0 && end == Rows - 1)
                for (int row = 0; row < count; row++)
                    AddHistory(screen[row]);
            Array.Copy(screen, start + count, screen, start, end - start + 1 - count);
            for (int row = end - count + 1; row <= end; row++)
                screen[row] = NewLine();
        }

        private void ScrollDown(int start, int end, int count)
        {
            Damage(start, end);
            count = Math.Min(count, end - start + 1);
            Array.Copy(screen, start, screen, start + count, end - start + 1 - count);
            for (int row = start; row < start + count; row++)
                screen[row] = NewLine();
        }

        private void ShiftCells(int count)
        {
            Damage(Y, Y);
            var line = screen[Y];
            resizeSources.Remove(line);
            Cell blank = Blank();
            if (line[X].Trailing)
            {
                line[X - 1] = blank;
                line[X] = blank;
            }
            int amount = Math.Min(Math.Abs(count), Columns - X);
            if (count > 0)
            {
                int cut = Columns - amount;
                if (cut > X && line[cut].Trailing)
                    line[cut - 1] = blank;
                Array.Copy(line, X, line, X + amount, Columns - X - amount);
                for (int column = X; column < X + amount; column++)
                    line[column] = blank;
            }
            else
            {
                if (X + amount < Columns && line[X + amount].Trailing)
                    line[X + amount] = blank;
                Array.Copy(line, X + amount, line, X, Columns - X - amount);
                for (int column = Columns - amount; column < Columns; column++)
                    line[column] = blank;
            }
        }

        private void Erase(int row, int start, int end)
        {
            Damage(row, row);
            var line = screen[row];
            resizeSources.Remove(line);
            if (start > 0 && line[start].Trailing)
                start--;
            if (end < Columns && line[end].Trailing)
                end++;
            Cell blank = Blank();
            for (int column = start; column < end; column++)
                line[column] = blank;
            if (start == 0 && end == Columns)
                softWraps.Remove(line);
        }

        private void EraseDisplay(int mode)
        {
            if (mode == 2 || (mode == 0 && X == 0 && Y == 0))
                ScreenCleared = true;
            if (mode == 3 && !Alternate)
            {
                ClearHistory();
            }
            if (mode == 0 || mode == 2)
            {
                Damage(Y, Rows - 1);
                Erase(Y, mode == 0 ? X : 0, Columns);
                for (int row = Y + 1; row < Rows; row++)
                    screen[row] = NewLine();
            }
            if (mode == 1 || mode == 2)
            {
                Damage(0, Y);
                Erase(Y, 0, mode == 1 ? X + 1 : Columns);
                for (int row = 0; row < Y; row++)
                    screen[row] = NewLine();
            }
        }

        private void ResetStyle()
        {
            style = new Cell { Foreground = DefaultForeground, Background = DefaultBackground };
            inverse = false;
        }

        private Cell ActiveStyle()
        {
            Cell result = style;
            if (inverse)
            {
                result.Foreground = style.Background;
                result.Background = style.Foreground;
            }
            return result;
        }

        private Cell Blank()
        {
            int background = ActiveStyle().Background;
            return background == DefaultBackground ? default(Cell) : new Cell { Background = background };
        }

        private void Graphics(int[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                int code = args[i];
                if (code >= 30 && code <= 37)
                    style.Foreground = code - 29;
                else if (code >= 40 && code <= 47)
                    style.Background = code - 39;
                else if (code >= 90 && code <= 97)
                    style.Foreground = code - 81;
                else if (code >= 100 && code <= 107)
                    style.Background = code - 91;
                else if (code == 38 || code == 48)
                {
                    if (i + 2 >= args.Length)
                        break;
                    int color;
                    if (args[i + 1] == 5)
                    {
                        color = Math.Min(255, args[i + 2]) + 1;
                        i += 2;
                    }
                    else if (args[i + 1] == 2 && i + 4 < args.Length)
                    {
                        color = 0x1000000 + (Math.Min(255, args[i + 2]) << 16) +
                            (Math.Min(255, args[i + 3]) << 8) + Math.Min(255, args[i + 4]);
                        i += 4;
                    }
                    else
                    {
                        break;
                    }
                    if (code == 38)
                        style.Foreground = color;
                    else
                        style.Background = color;
                }
                else
                {
                    switch (code)
                    {
                        case 0: ResetStyle(); break;
                        case 1: style.Bold = true; break;
                        case 4: style.Underline = true; break;
                        case 7: inverse = true; break;
                        case 22: style.Bold = false; break;
                        case 24: style.Underline = false; break;
                        case 27: inverse = false; break;
                        case 39: style.Foreground = DefaultForeground; break;
                        case 49: style.Background = DefaultBackground; break;
                    }
                }
            }
        }
    }
}

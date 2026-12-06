using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SuperTerm
{
    internal enum TerminalCommandHintMode { Off, Windows, Linux, SuperTerm }
    internal enum ShortcutPromptState { Shell, Uncertain, Protected, Unavailable }

    internal static class TerminalPrompt
    {
        private static readonly Regex Windows = new Regex(@"\A(?:[A-Za-z]:\\[^<>]*>|SuperTerm> ?)");
        private static readonly Regex SuperTerm = new Regex(@"\ASuperTerm> ");
        private static readonly Regex Linux = new Regex(@"\A(?:\[[^\]]+\]|[\w.-]+(?:@[^\s:]+)?(?::[^#$%\r\n]*)?|[~/][^#$%\r\n]*)?[$#%] ?");
        private static readonly Regex Network = new Regex(@"\A(?:[\w./:@-]+(?:\([\w./-]+\))?[>#]|[<\[][\w./:-]+[>\]]) ?\z");
        private static readonly Regex PowerShell = new Regex(@"\APS (?:[A-Za-z]:\\|\\\\)[^<>]*> ?\z");
        private static readonly Regex PosixDirectory = new Regex(
            @"\A[^@\s:]+@[^\s:]+:(?<path>/[^\r\n]*|~(?:/[^\r\n]*)?)[#$%] ?\z");
        private static readonly Regex Sensitive = new Regex(
            @"(?:password|passphrase|密码|口令|verification\s+code|验证码|one.time\s+code|\b(?:otp|pin)\b)[^:\r\n：]{0,96}[:：?？]\s*\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static ShortcutPromptState ShortcutState(TerminalBuffer buffer)
        {
            if (buffer.Alternate || !buffer.CursorVisible) return ShortcutPromptState.Unavailable;
            string text = PromptText(buffer);
            if (Sensitive.IsMatch(text)) return ShortcutPromptState.Protected;
            if (!CanInspect(buffer)) return ShortcutPromptState.Uncertain;
            string command;
            if (TryReadCommand(buffer, TerminalCommandHintMode.Windows, out command) ||
                TryReadCommand(buffer, TerminalCommandHintMode.Linux, out command) || Network.IsMatch(text))
                return ShortcutPromptState.Shell;
            return ShortcutPromptState.Uncertain;
        }

        private static string PromptText(TerminalBuffer buffer)
        {
            int row = buffer.HistoryCount + buffer.Y;
            var line = buffer.GetRow(row);
            string text = ReadBeforeCursor(line, buffer.X).TrimStart();
            if (text.Length == 0 && buffer.Y > 0)
                text = ReadBeforeCursor(buffer.GetRow(row - 1), buffer.Columns).Trim();
            return text;
        }

        public static bool CanInspect(TerminalBuffer buffer)
        {
            return !buffer.Alternate && !buffer.ApplicationCursor && buffer.CursorVisible && !buffer.AtWrapBoundary && buffer.X > 0;
        }

        public static bool TryReadCommand(TerminalBuffer buffer, TerminalCommandHintMode mode, out string command)
        {
            command = "";
            if (!CanInspect(buffer)) return false;
            Cell[] line = buffer.GetRow(buffer.HistoryCount + buffer.Y);
            for (int column = buffer.X; column < line.Length; column++)
                if (line[column].Trailing || !String.IsNullOrWhiteSpace(line[column].Text)) return false;
            string text = ReadBeforeCursor(line, buffer.X);
            var match = (mode == TerminalCommandHintMode.Linux ? Linux :
                mode == TerminalCommandHintMode.SuperTerm ? SuperTerm : Windows).Match(text);
            if (!match.Success) return false;
            command = text.Substring(match.Length);
            return true;
        }

        public static bool IsPrompt(string text)
        {
            if (PowerShell.IsMatch(text)) return true;
            var match = Windows.Match(text);
            if (!match.Success) match = Linux.Match(text);
            return match.Success && match.Length == text.Length;
        }

        public static bool IsCleanShellPrompt(TerminalBuffer buffer)
        {
            if (!CanInspect(buffer)) return false;
            var line = buffer.GetRow(buffer.HistoryCount + buffer.Y);
            for (int column = buffer.X; column < line.Length; column++)
                if (line[column].Trailing || !String.IsNullOrWhiteSpace(line[column].Text)) return false;
            string text = ReadBeforeCursor(line, buffer.X).TrimStart();
            return !Sensitive.IsMatch(text) && (IsPrompt(text) || Network.IsMatch(text));
        }

        public static string WorkingDirectory(TerminalBuffer buffer)
        {
            if (!IsCleanShellPrompt(buffer)) return null;
            var match = PosixDirectory.Match(PromptText(buffer));
            return match.Success ? match.Groups["path"].Value : buffer.ReportedWorkingDirectory;
        }

        public static bool IsCleanPosixPrompt(TerminalBuffer buffer)
        {
            string command;
            return TryReadCommand(buffer, TerminalCommandHintMode.Linux, out command) && command.Length == 0;
        }

        public static string ReadBeforeCursor(Cell[] cells, int cursor)
        {
            var text = new StringBuilder(cursor);
            for (int column = 0; column < cursor; column++)
                if (!cells[column].Trailing) text.Append(cells[column].Text ?? " ");
            return text.ToString();
        }
    }

    internal sealed class TerminalInputUndo
    {
        private readonly TerminalBuffer buffer;
        private readonly List<string> edits = new List<string>();
        private Cell[] row;
        private string expected, beforeUndo;
        private int undoRequestedAt;
        private bool undoRequested;

        public TerminalInputUndo(TerminalBuffer buffer) { this.buffer = buffer; }

        public bool CanUndo
        {
            get
            {
                if (edits.Count == 0 || undoRequested || beforeUndo != null || !CanReadPrompt()) return false;
                return ReadLine(buffer.GetRow(buffer.HistoryCount + buffer.Y)) == expected;
            }
        }

        public void Clear()
        {
            row = null;
            edits.Clear();
            undoRequested = false;
            beforeUndo = null;
        }

        public void Record(string input)
        {
            undoRequested = false;
            if (buffer.Alternate) { Clear(); return; }
            if (input.StartsWith("\x1b[200~", StringComparison.Ordinal) && input.EndsWith("\x1b[201~", StringComparison.Ordinal))
                input = input.Substring(6, input.Length - 12);
            if (input.Length == 0 || input.Length >= buffer.Columns) { Clear(); return; }
            if (!CommandShortcut.IsSingleLine(input)) { Clear(); return; }

            Cell[] current = buffer.GetRow(buffer.HistoryCount + buffer.Y);
            if (beforeUndo != null || !MatchRow(current))
            {
                Clear();
                if (!CanReadPrompt()) return;
                string actual = ReadLine(current);
                if (!TerminalPrompt.IsPrompt(actual)) return;
                row = current;
                expected = actual;
            }
            if (expected.Length + input.Length >= buffer.Columns) { Clear(); return; }
            expected += input;
            edits.Add(input);
        }

        public bool Request(out string deletion)
        {
            deletion = null;
            if (edits.Count == 0 || buffer.Alternate || !MatchRow(buffer.GetRow(buffer.HistoryCount + buffer.Y))) return false;
            undoRequested = true;
            undoRequestedAt = Environment.TickCount;
            deletion = Observe();
            return undoRequested || deletion != null;
        }

        public string Observe()
        {
            if (row == null) return null;
            // ConPTY can report a partial redraw before it restores the prompt and cursor.
            if (!CanReadPrompt() || !MatchRow(buffer.GetRow(buffer.HistoryCount + buffer.Y))) return null;
            string actual = ReadLine(row);
            if (beforeUndo != null && actual != expected)
            {
                return null;
            }
            beforeUndo = null;
            if (!undoRequested) return null;
            if (unchecked(Environment.TickCount - undoRequestedAt) > 1200) { undoRequested = false; return null; }
            if (actual != expected || edits.Count == 0) return null;

            undoRequested = false;
            string last = edits[edits.Count - 1];
            edits.RemoveAt(edits.Count - 1);
            beforeUndo = expected;
            expected = expected.Substring(0, expected.Length - last.Length);
            return new string('\x7f', new StringInfo(last).LengthInTextElements);
        }

        private bool CanReadPrompt() { return TerminalPrompt.CanInspect(buffer); }

        private bool MatchRow(Cell[] current)
        {
            if (row == current) return true;
            // A console redraw can replace the row while retaining the command and cursor position.
            if (row == null || !CanReadPrompt() || ReadLine(current) != expected) return false;
            row = current;
            return true;
        }

        private string ReadLine(Cell[] cells) { return TerminalPrompt.ReadBeforeCursor(cells, buffer.X); }
    }
}

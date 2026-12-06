using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed partial class TerminalView
    {
        private static readonly Regex UrlPattern = new Regex(
            @"(?<![A-Za-z0-9_.@-])(?:https?://|www\.)[^\s<>""'，。；、！？“”‘’]+",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private MouseButtons terminalMouseButton;
        private bool suppressMouseMenu;
        private Point? lastMousePosition;

        private bool ApplicationInput { get { return connected && (buffer.Alternate || buffer.ApplicationCursor); } }

        private bool TerminalMouseEnabled
        {
            get { return connected && !serialTransport && buffer.MouseMode != 0 && (ModifierKeys & Keys.Shift) == 0; }
        }

        private bool ReportMouse(int button, MouseEventArgs e, bool release, bool motion)
        {
            var grid = new Rectangle(inset, inset, VisibleColumns * cellWidth, VisibleRows * lineHeight);
            if (!grid.Contains(e.Location)) return false;
            var position = HitCell(e.Location);
            int row = position.Y - buffer.HistoryCount + 1, column = position.X + 1;
            if (row < 1 || row > buffer.Rows || column > buffer.Columns) return false;
            if (motion && lastMousePosition == position) return true;
            lastMousePosition = position;
            if ((ModifierKeys & Keys.Alt) != 0) button |= 8;
            if ((ModifierKeys & Keys.Control) != 0) button |= 16;
            if (motion) button |= 32;
            if (buffer.SgrMouse)
                Transmit(String.Format(CultureInfo.InvariantCulture, "\x1b[<{0};{1};{2}{3}", button, column, row, release ? 'm' : 'M'));
            else if (row <= 223 && column <= 223)
                Transmit("\x1b[M" + (char)(32 + (release ? ((button & 28) | 3) : button)) + (char)(32 + column) + (char)(32 + row));
            return true;
        }

        private static int MouseCode(MouseButtons button)
        {
            return button == MouseButtons.Left ? 0 : button == MouseButtons.Middle ? 1 : button == MouseButtons.Right ? 2 : 3;
        }

        private string LinkAt(Point location)
        {
            var grid = new Rectangle(inset, inset, VisibleColumns * cellWidth, VisibleRows * lineHeight);
            if (!grid.Contains(location)) return null;
            Point position = HitCell(location);
            if (position.Y >= buffer.HistoryCount + buffer.Rows) return null;
            var row = buffer.GetDisplayRow(position.Y);
            if (position.X >= row.Length) return null;
            if (row[position.X].Link != null) return row[position.X].Link;
            var text = new StringBuilder(row.Length);
            int offset = -1;
            for (int column = 0; column < row.Length; column++)
            {
                if (column == position.X) offset = text.Length;
                if (!row[column].Trailing) text.Append(row[column].Text ?? " ");
            }
            foreach (Match match in UrlPattern.Matches(text.ToString()))
            {
                string address = match.Value.TrimEnd('.', ',', ')', ']', '}', ';', '!', '，', '。');
                if (offset >= match.Index && offset < match.Index + address.Length)
                {
                    if (address.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
                        address = "https://" + address;
                    return TerminalBuffer.WebLink(address);
                }
            }
            return null;
        }

        private bool OpenLink(Point position)
        {
            string link = LinkAt(position);
            if (link == null) return false;
            try { using (Process.Start(new ProcessStartInfo(link) { UseShellExecute = true })) { } }
            catch (Win32Exception)
            {
                if (ClipboardStatus != null) ClipboardStatus("无法打开链接，请检查默认浏览器。");
            }
            return true;
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0109)
            {
                long codePoint = message.WParam.ToInt64();
                if (codePoint == 0xffff) { message.Result = new IntPtr(1); return; }
                if (codePoint < 0 || codePoint > 0x10ffff || (codePoint >= 0xd800 && codePoint <= 0xdfff)) return;
                foreach (char character in Char.ConvertFromUtf32((int)codePoint)) OnKeyPress(new KeyPressEventArgs(character));
                message.Result = IntPtr.Zero;
                return;
            }
            const int contextMenu = 0x007b;
            const int leftButtonDown = 0x0201, control = 0x0008;
            if (message.Msg == leftButtonDown && (message.WParam.ToInt64() & control) != 0)
            {
                long coordinates = message.LParam.ToInt64();
                var position = new Point(unchecked((short)coordinates), unchecked((short)(coordinates >> 16)));
                if (OpenLink(position)) { Focus(); return; }
            }
            if (message.Msg == contextMenu && message.LParam.ToInt64() != -1 && suppressMouseMenu)
            {
                suppressMouseMenu = false;
                return;
            }
            base.WndProc(ref message);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed class ShortcutTemplateBox : RichTextBox
    {
        private const int SetRedraw = 0x000b, GetScrollPosition = 0x04dd, SetScrollPosition = 0x04de;
        private const int GetOleInterface = 0x043c, SuspendUndo = -9999995, ResumeUndo = -9999994;
        private const int TextDocumentUndoSlot = 22;
        private static readonly Guid TextDocumentId = new Guid("8CC497C0-A1DF-11CE-8098-00AA0047BE5D");
        private readonly Color variableColor = Color.FromArgb(94, 54, 165);
        private event Action ViewPainted;

        public ShortcutTemplateBox(string text)
        {
            AccessibleName = "命令内容";
            DetectUrls = false;
            AcceptsTab = false;
            ScrollBars = RichTextBoxScrollBars.Vertical;
            MaxLength = CommandShortcut.CommandLimit;
            AutoWordSelection = false;
            Text = text;
        }

        public Control CreateLineMargin() { return new LineMargin(this); }

        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            const int paint = 0x000f;
            if (message.Msg == paint && ViewPainted != null) ViewPainted();
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            if (keyData != Keys.Enter) return base.ProcessCmdKey(ref message, keyData);
            const int replaceSelection = 0x00c2;
            if (TextLength - SelectionLength < MaxLength)
                SendMessage(Handle, replaceSelection, new IntPtr(1), "\r\n");
            return true;
        }

        public void HighlightVariables(bool enabled)
        {
            if (!IsHandleCreated) return;
            int start = SelectionStart, length = SelectionLength;
            Point scroll = Point.Empty;
            SendMessage(Handle, GetScrollPosition, IntPtr.Zero, ref scroll);
            SendMessage(Handle, SetRedraw, IntPtr.Zero, IntPtr.Zero);
            IntPtr ole = IntPtr.Zero;
            IntPtr document = IntPtr.Zero;
            UndoText undo = null;
            try
            {
                SendMessage(Handle, GetOleInterface, IntPtr.Zero, ref ole);
                if (ole != IntPtr.Zero)
                {
                    var id = TextDocumentId;
                    if (Marshal.QueryInterface(ole, ref id, out document) == 0)
                    {
                        // The Rich Edit ITextDocument interface can suspend undo during color-only changes.
                        IntPtr address = Marshal.ReadIntPtr(Marshal.ReadIntPtr(document), TextDocumentUndoSlot * IntPtr.Size);
                        undo = (UndoText)Marshal.GetDelegateForFunctionPointer(address, typeof(UndoText));
                        undo(document, SuspendUndo, IntPtr.Zero);
                    }
                }
                SelectAll();
                SelectionColor = ForeColor;
                if (enabled)
                {
                    foreach (Match match in CommandShortcut.TemplateVariable.Matches(Text))
                    {
                        Select(match.Index, match.Length);
                        SelectionColor = variableColor;
                    }
                }
            }
            finally
            {
                Select(start, length);
                if (length == 0) SelectionColor = ForeColor;
                if (undo != null) undo(document, ResumeUndo, IntPtr.Zero);
                if (document != IntPtr.Zero) Marshal.Release(document);
                if (ole != IntPtr.Zero) Marshal.Release(ole);
                SendMessage(Handle, SetScrollPosition, IntPtr.Zero, ref scroll);
                SendMessage(Handle, SetRedraw, new IntPtr(1), IntPtr.Zero);
                Invalidate();
            }
        }

        private sealed class LineMargin : Control
        {
            private const int GetFirstVisibleLine = 0x00ce, PositionFromCharacter = 0x00d6;
            private const TextFormatFlags MarkFlags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
                TextFormatFlags.SingleLine | TextFormatFlags.Right | TextFormatFlags.PreserveGraphicsClipping;
            private readonly ShortcutTemplateBox editor;

            public LineMargin(ShortcutTemplateBox editor)
            {
                this.editor = editor;
                AccessibleName = "行号和自动折行标记";
                AccessibleRole = AccessibleRole.StaticText;
                BackColor = Ui.Field;
                Cursor = Cursors.Default;
                TabStop = false;
                SetStyle(ControlStyles.Selectable, false);
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                editor.ViewPainted += Invalidate;
            }

            public override Size GetPreferredSize(Size proposedSize)
            {
                int digits = TextRenderer.MeasureText("0000", Font, new Size(Int32.MaxValue, Int32.MaxValue), MarkFlags).Width;
                return new Size(digits + Math.Max(10, Font.Height * 2 / 3), 0);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (!editor.IsHandleCreated || Width <= 1) return;
                using (var separator = new Pen(Ui.Line))
                    e.Graphics.DrawLine(separator, Width - 1, 0, Width - 1, Height);
                int rightPadding = Math.Max(5, Font.Height / 3);
                int right = Math.Max(1, Width - rightPadding);
                int arrowSize = Math.Max(8, Font.Height / 2);
                using (var arrow = new Pen(Ui.Accent, Math.Max(1F, e.Graphics.DpiX / 96F)))
                foreach (var mark in VisibleMarks())
                {
                    if (mark.LineNumber != 0)
                    {
                        TextRenderer.DrawText(e.Graphics, mark.LineNumber.ToString(CultureInfo.InvariantCulture), Font,
                            new Rectangle(0, mark.Top, right, Font.Height + 2), Ui.Muted, MarkFlags);
                        continue;
                    }
                    int bend = right - arrowSize;
                    int center = mark.Top + (Font.Height + arrowSize) / 2;
                    int tip = right - 1, head = Math.Max(2, arrowSize / 3);
                    e.Graphics.DrawLine(arrow, bend, center - arrowSize, bend, center);
                    e.Graphics.DrawLine(arrow, bend, center, tip, center);
                    e.Graphics.DrawLine(arrow, tip - head, center - head, tip, center);
                    e.Graphics.DrawLine(arrow, tip - head, center + head, tip, center);
                }
            }

            private IEnumerable<LineMark> VisibleMarks()
            {
                string text = editor.Text;
                int visualLine = SendMessage(editor.Handle, GetFirstVisibleLine, IntPtr.Zero, IntPtr.Zero).ToInt32();
                int lineNumber = 1, scanned = 0;
                for (int index = editor.GetFirstCharIndexFromLine(visualLine); index >= 0 && index <= text.Length;
                    index = editor.GetFirstCharIndexFromLine(++visualLine))
                {
                    while (scanned < index)
                    {
                        if (text[scanned] == '\n') lineNumber++;
                        scanned++;
                    }
                    Point position = Point.Empty;
                    SendMessage(editor.Handle, PositionFromCharacter, ref position, new IntPtr(index));
                    if (position.Y >= Height) yield break;
                    bool newLine = index == 0 || text[index - 1] == '\n';
                    yield return new LineMark { LineNumber = newLine ? lineNumber : 0, Top = position.Y };
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) editor.ViewPainted -= Invalidate;
                base.Dispose(disposing);
            }

            private struct LineMark
            {
                public int LineNumber;
                public int Top;
            }
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int UndoText(IntPtr document, int count, IntPtr result);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr argument, IntPtr value);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr argument, ref Point value);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr argument, ref IntPtr value);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, int message, ref Point argument, IntPtr value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr argument, string value);
    }
}

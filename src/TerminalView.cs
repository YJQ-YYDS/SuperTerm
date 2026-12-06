using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace SuperTerm
{
    internal sealed partial class TerminalView : Control
    {
        private static readonly Color MenuBackground = ColorTranslator.FromHtml("#20252D");
        private static readonly Color MenuBorder = ColorTranslator.FromHtml("#333B46");
        private static readonly Color MenuHover = ColorTranslator.FromHtml("#313A46");
        private static readonly Color[] Palette = Array.ConvertAll(new[] {
            "#192330", "#F27787", "#78D8A5", "#EDC57D", "#79AFFF", "#C7A1F3", "#6BD6DD", "#D6E2EE",
            "#66798C", "#FFA3AA", "#A1F5BD", "#FFE3A2", "#ACCFFF", "#E3C5FF", "#9EF2F4", "#F7FAFF"
        }, ColorTranslator.FromHtml);
        private static readonly Color[] LightForegroundPalette = Array.ConvertAll(new[] {
            "#19252F", "#A01C36", "#0D663D", "#784D00", "#184995", "#622C99", "#1F6868", "#526378",
            "#607086", "#B82238", "#157047", "#825100", "#235AA9", "#7138A0", "#08696F", "#354355"
        }, ColorTranslator.FromHtml);
        private const TextFormatFlags TextFlags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.PreserveGraphicsClipping;
        private readonly TerminalBuffer buffer = new TerminalBuffer(80, 24);
        private readonly TerminalInputUndo inputUndo;
        private int retainedLineCount = -1;
        private readonly Timer cursorTimer = new Timer { Interval = 500 };
        private Font regular, bold, cjk, cjkBold;
        private int fontSize = 13;
        private int cellWidth = 10, lineHeight = 22, inset = 14;
        private float dpiX, dpiY;
        private readonly Dictionary<int, Size> metrics = new Dictionary<int, Size>();
        private readonly Dictionary<Cell[], Bitmap> historyImages = new Dictionary<Cell[], Bitmap>();
        private readonly Queue<Cell[]> imageOrder = new Queue<Cell[]>();
        private const int HistoryImageBudget = 12 * 1024 * 1024;
        private int historyImageBytes;
        private const int SerialColumns = 80, SerialRows = 24;
        private int reportedColumns, reportedRows;
        private int firstRow, firstColumn;
        private bool followCursor = true;
        private Point anchor, selection;
        private bool selecting, selected, draggingScroll, caretOn, connected;
        private bool allSelected;
        private bool serialTransport = true;
        private bool horizontalDrag;
        private int thumbOffset, zoomWheel, scrollWheel, horizontalWheel;
        private TerminalAppearance appearance = new TerminalAppearance();
        private TerminalHighlighter highlighter;
        private string enter = "\r";
        private bool enableIme;
        private char inputSurrogate;
        private bool hintRequested;
        private bool revealPreservedOutput;
        private string inlineHint = "";
        private TerminalCommandHintMode commandHintMode;
        private string connectionDraft, recalledConnectionCommand;
        public event Action<string> Input;
        internal event Action<string> SerialPaste;
        public event Action<string> ShellCommandSubmitted;
        public event Action<string> Response;
        public event Action<int> ZoomChanged;
        public event Action<string> ClipboardStatus;
        public event Action<Size> GridChanged;
        internal event Action<Size> SerialNativeSizeReported;
        internal Action<string> SerialSizeAcknowledged { set { buffer.SerialSizeAcknowledged = value; } }
        public Func<bool> CancelReconnect { get; set; }
        public Func<string> GetPreviousConnectionCommand { get; set; }
        public Size GridSize { get { return new Size(buffer.Columns, buffer.Rows); } }
        public bool LocalInputUndo { get; set; }
        public bool RemoteKeyPriority { get; set; }
        private bool TerminalKeyPriority { get { return ApplicationInput || (connected && RemoteKeyPriority); } }
        public bool TrackPromptInput { get; set; }
        public bool IsConnected { get { return connected; } }
        public int ConnectionRevision { get; private set; }
        public TerminalCommandHintMode CommandHintMode
        {
            get { return commandHintMode; }
            set
            {
                if (commandHintMode == value) return;
                commandHintMode = value;
                ClearCommandHint();
            }
        }
        public Color ContentColor { get { return appearance.Foreground; } }

        public TerminalView()
        {
            LocalInputUndo = true;
            inputUndo = new TerminalInputUndo(buffer);
            SetStyle(ControlStyles.Selectable | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.StandardDoubleClick, true);
            BackColor = Ui.Surface;
            TabStop = true;
            ImeMode = ImeMode.Disable;
            AccessibleName = "串口终端";
            cursorTimer.Tick += delegate { caretOn = !caretOn; Invalidate(CursorRectangle()); };
            shortcutTimer.Tick += delegate { AdvanceShortcutSequence(); };
            buffer.Reply = delegate(string reply) { if (Response != null) Response(reply); };
            buffer.HistoryDiscarded = ArchiveOutputRow;
            buffer.SizeReported = delegate(int columns, int rows)
            {
                if (connected)
                {
                    reportedColumns = columns;
                    reportedRows = rows;
                    if (serialTransport && SerialNativeSizeReported != null)
                        SerialNativeSizeReported(new Size(columns, rows));
                }
            };
            buffer.TextSizeRequested = delegate
            {
                if (connected && serialTransport && SerialNativeSizeReported != null && !buffer.Alternate &&
                    Visible && IsUsableSerialSize(SerialViewportSize))
                    PinSerialSize(SerialViewportSize);
            };
            highlighter = new TerminalHighlighter(appearance);
            Measure();

            var menu = new ContextMenuStrip { BackColor = MenuBackground, ForeColor = Ui.TerminalInk, ShowImageMargin = false,
                Renderer = new ToolStripProfessionalRenderer(new TerminalMenuColors()), Font = Ui.Font };
            var copy = new ToolStripMenuItem("复制") { ShortcutKeyDisplayString = "Ctrl+C" };
            copy.Click += delegate { Copy(); };
            var paste = new ToolStripMenuItem("粘贴");
            paste.Click += delegate { Paste(); };
            var undo = new ToolStripMenuItem("撤销输入");
            undo.Click += delegate
            {
                if (CanUndoFromMenu && TryUndoInput()) Focus();
            };
            var all = new ToolStripMenuItem("全选") { ShortcutKeyDisplayString = "Ctrl+A" };
            all.Click += delegate { SelectAll(); };
            var copyAll = new ToolStripMenuItem("复制全部");
            copyAll.Click += delegate { CopyAll(); };
            var clear = new ToolStripMenuItem("清屏") { ShortcutKeyDisplayString = "Ctrl+L" };
            clear.Click += delegate { Clear(); };
            var find = new ToolStripMenuItem("查找输出") { ShortcutKeyDisplayString = "Ctrl+Shift+F" };
            find.Click += delegate { ShowOutputSearch(); };
            menu.Items.AddRange(new ToolStripItem[] { copy, paste, undo, all, copyAll, find, new ToolStripSeparator(), clear });
            menu.Opening += delegate
            {
                copy.Enabled = selected;
                paste.Enabled = connected;
                undo.Enabled = CanUndoFromMenu;
                bool localKeys = !TerminalKeyPriority;
                copy.ShortcutKeyDisplayString = ApplicationInput ? "" : "Ctrl+C";
                paste.ShortcutKeyDisplayString = ApplicationInput ? "" : "Ctrl+V";
                undo.ShortcutKeyDisplayString = localKeys && LocalInputUndo ? "Ctrl+Z" : "";
                all.ShortcutKeyDisplayString = localKeys ? "Ctrl+A" : "";
                clear.ShortcutKeyDisplayString = localKeys ? "Ctrl+L" : "";
                find.ShortcutKeyDisplayString = localKeys ? "Ctrl+Shift+F" : "";
                all.Enabled = copyAll.Enabled = LastContentRow() >= 0;
            };
            ContextMenuStrip = menu;
        }

        public void SetConnection(bool active, string newline, bool enableIme, bool serial = true)
        {
            ConnectionRevision++;
            CancelShortcutSequence("终端连接已变化，已停止剩余快捷命令。");
            connectionDraft = recalledConnectionCommand = null;
            buffer.ReportedWorkingDirectory = null;
            inputUndo.Clear();
            ClearCommandHint();
            bool changed = connected != active;
            connected = active;
            serialTransport = serial;
            enter = newline;
            this.enableIme = enableIme;
            ImeMode = active && enableIme ? ImeMode.NoControl : ImeMode.Disable;
            inputSurrogate = '\0';
            if (changed)
            {
                reportedColumns = reportedRows = 0;
                if (active)
                    UpdateGrid();
            }
            UpdateCaret();
            Invalidate();
        }

        public void Reset()
        {
            CancelShortcutSequence(null);
            retainedLineCount = -1;
            inputUndo.Clear();
            ClearCommandHint();
            if (!buffer.Alternate) buffer.PreserveScreen();
            buffer.Reset();
            firstRow = firstColumn = 0;
            followCursor = true;
            selected = false;
            Invalidate();
        }

        public void Clear()
        {
            CancelShortcutSequence("已停止剩余快捷命令。");
            connectionDraft = recalledConnectionCommand = null;
            inputUndo.Clear();
            ClearCommandHint();
            bool hadSelection = selected;
            if (!buffer.Alternate) buffer.PreserveScreen();
            Feed("\x1b[3J\x1b[2J\x1b[H");
            selected = false;
            ScrollTo(buffer.HistoryCount, 0);
            followCursor = true;
            if (hadSelection)
                Invalidate();
        }

        public void Feed(string value)
        {
            if (value.Length != 0) retainedLineCount = -1;
            int oldFirst = firstRow, oldColumn = firstColumn, oldHistory = buffer.HistoryCount;
            bool wasAlternate = buffer.Alternate;
            bool wasCursorVisible = buffer.CursorVisible;
            bool wasSelected = selected;
            Rectangle oldThumb = ScrollThumb(false);
            Rectangle oldCursor = CursorRectangle();
            long shift = buffer.Shift;
            buffer.Feed(value);
            if (value.Length != 0) ObserveShortcutOutput();
            if (TrackPromptInput)
            {
                string deletion = inputUndo.Observe();
                if (deletion != null) Transmit(deletion);
            }
            int dropped = (int)Math.Min(Int32.MaxValue, buffer.Shift - shift);
            if (oldHistory > 0 && !buffer.Alternate && buffer.HistoryCount == 0) ClearHistoryImages();
            if (wasAlternate != buffer.Alternate)
                selected = false;
            if (selected && dropped > 0)
            {
                if (anchor.Y < dropped || selection.Y < dropped)
                    selected = false;
                else
                {
                    anchor.Y -= dropped;
                    selection.Y -= dropped;
                }
            }
            if (wasAlternate != buffer.Alternate || buffer.ScreenCleared)
            {
                firstRow = Math.Min(buffer.HistoryCount, LastScrollRow);
                firstColumn = 0;
                followCursor = wasAlternate && !buffer.Alternate;
            }
            else
            {
                firstRow = Math.Max(0, Math.Min(LastScrollRow, firstRow - dropped));
                if (firstColumn > 0) firstColumn = Math.Min(firstColumn, LastScrollColumn);
                if (followCursor)
                    RevealCursor();
            }
            string promptText;
            if (revealPreservedOutput && TerminalPrompt.TryReadCommand(buffer, TerminalCommandHintMode.SuperTerm, out promptText))
            {
                revealPreservedOutput = false;
                firstRow = Math.Max(0, buffer.HistoryCount + buffer.Y - VisibleRows + 1);
                firstColumn = 0;
                followCursor = true;
            }
            UpdateCommandHint(oldCursor);
            if (!wasAlternate && !buffer.Alternate && !buffer.ScreenCleared && oldFirst + VisibleRows <= oldHistory &&
                firstRow == oldFirst - dropped && firstColumn == oldColumn && selected == wasSelected)
            {
                var thumb = ScrollThumb(false);
                if (thumb != oldThumb) Invalidate(Rectangle.Union(oldThumb, thumb));
                return;
            }
            if (firstRow != oldFirst || firstColumn != oldColumn || buffer.HistoryCount != oldHistory ||
                wasAlternate != buffer.Alternate || dropped != 0)
            {
                Invalidate();
                return;
            }
            int offset = buffer.HistoryCount - firstRow;
            int dirtyStart = buffer.FirstDirtyRow + offset;
            int dirtyEnd = Math.Min(VisibleRows - 1, buffer.LastDirtyRow + offset);
            dirtyStart = Math.Max(0, dirtyStart);
            if (buffer.LastDirtyRow >= buffer.FirstDirtyRow && dirtyStart <= dirtyEnd)
                Invalidate(new Rectangle(0, inset + dirtyStart * lineHeight, Width, (dirtyEnd - dirtyStart + 1) * lineHeight));
            Rectangle newCursor = CursorRectangle();
            if (caretOn && (oldCursor != newCursor || wasCursorVisible != buffer.CursorVisible))
            {
                if (wasCursorVisible) Invalidate(oldCursor);
                if (buffer.CursorVisible) Invalidate(newCursor);
            }
        }

        public void ApplyAppearance(TerminalAppearance value)
        {
            ClearHistoryImages();
            appearance = value.Copy();
            highlighter = new TerminalHighlighter(appearance);
            BackColor = appearance.Background;
            ForeColor = appearance.Foreground;
            if (fontSize != appearance.Size)
            {
                fontSize = appearance.Size;
                UpdateGrid();
            }
            Invalidate();
        }

        public void PrepareReconnect()
        {
            ResetSessionInputModes();
            Feed("\r\n[重新连接]\r\n");
            Invalidate();
        }

        public void ResetSessionInputModes()
        {
            retainedLineCount = -1;
            inputUndo.Clear();
            ClearCommandHint();
            revealPreservedOutput = false;
            selected = false;
            followCursor = true;
            buffer.ResetModesForReconnect();
            Invalidate();
        }

        public void PreserveOutput()
        {
            retainedLineCount = -1;
            buffer.PreserveScreen();
            revealPreservedOutput = true;
            RevealCursor();
            Invalidate();
        }

        public int ChangeZoom(int delta)
        {
            int size = delta == 0 ? 13 : Math.Max(9, Math.Min(30, fontSize + delta));
            if (size != fontSize)
            {
                fontSize = appearance.Size = size;
                UpdateGrid();
                if (ZoomChanged != null)
                    ZoomChanged(fontSize);
            }
            Focus();
            return fontSize;
        }

        private void SetFonts(int size)
        {
            if (regular != null && regular.SizeInPoints == size)
                return;
            if (regular != null)
            {
                regular.Dispose();
                bold.Dispose();
                cjk.Dispose();
                cjkBold.Dispose();
            }
            regular = new Font("Consolas", size, FontStyle.Regular, GraphicsUnit.Point);
            bold = new Font("Consolas", size, FontStyle.Bold, GraphicsUnit.Point);
            cjk = new Font("Microsoft YaHei UI", Math.Max(2, size - 1), FontStyle.Regular, GraphicsUnit.Point);
            cjkBold = new Font("Microsoft YaHei UI", Math.Max(2, size - 1), FontStyle.Bold, GraphicsUnit.Point);
        }

        private void Measure()
        {
            using (Graphics graphics = CreateGraphics())
            {
                if (dpiX != graphics.DpiX || dpiY != graphics.DpiY)
                {
                    ClearHistoryImages();
                    dpiX = graphics.DpiX;
                    dpiY = graphics.DpiY;
                    inset = Math.Max(8, (int)Math.Round(dpiX * 14 / 96));
                    metrics.Clear();
                }
            }
            UpdateGrid();
        }

        private Size MeasureCell(int size)
        {
            Size cell;
            if (!metrics.TryGetValue(size, out cell))
            {
                using (Graphics graphics = CreateGraphics())
                using (var font = new Font("Consolas", size, FontStyle.Regular, GraphicsUnit.Point))
                {
                    var textArea = new Size(Int32.MaxValue, Int32.MaxValue);
                    Size text = TextRenderer.MeasureText(graphics, "MMMMMMMMMM", font, textArea, TextFlags);
                    int gap = Math.Max(1, (int)Math.Round(dpiY * Math.Min(size, 13) / (24 * 13)));
                    cell = new Size(Math.Max(1, (int)Math.Ceiling(text.Width / 10.0)), text.Height + gap);
                }
                metrics.Add(size, cell);
            }
            return cell;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Measure();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            UpdateGrid();
        }

        internal bool CanSynchronizeSerialSize
        {
            get
            {
                return connected && serialTransport && !HasPendingShortcut && buffer.AtInputBoundary &&
                    buffer.MouseMode == 0 && TerminalPrompt.IsCleanPosixPrompt(buffer);
            }
        }

        internal SerialSizeMode IdentifySerialPrompt(out string host)
        {
            host = null;
            return connected && serialTransport && !HasPendingShortcut && buffer.MouseMode == 0
                ? SerialSizeSync.IdentifyPrompt(buffer, out host) : SerialSizeMode.Auto;
        }
        internal void ResetSerialPasteMode() { buffer.ResetBracketedPaste(); }
        internal string ReadSerialPrompt()
        {
            return SerialSizeSync.ReadPrompt(buffer);
        }

        internal Size SerialViewportSize
        {
            get { return MeasureViewport(new Size(cellWidth, lineHeight)); }
        }

        internal static bool IsUsableSerialSize(Size size) { return size.Width >= 20 && size.Height >= 5; }

        internal void PinSerialSize(Size size)
        {
            reportedColumns = size.Width;
            reportedRows = size.Height;
            UpdateGrid();
        }

        private Size MeasureViewport(Size cell)
        {
            int width = Math.Max(1, Width - inset * 2 - ScrollGutter);
            int height = Math.Max(1, Height - inset * 2);
            return new Size(Math.Max(2, Math.Min(500, width / cell.Width)),
                Math.Max(2, Math.Min(200, height / cell.Height)));
        }

        private void UpdateGrid()
        {
            if (dpiX == 0)
                return;
            Size preferred = MeasureCell(fontSize);
            Size viewport = MeasureViewport(preferred);
            int columns = viewport.Width, rows = viewport.Height;
            if (connected && serialTransport)
            {
                columns = Math.Max(columns, SerialColumns);
                rows = Math.Max(rows, SerialRows);
                if (reportedColumns != 0)
                {
                    columns = reportedColumns;
                    rows = reportedRows;
                }
                else if (buffer.Alternate)
                {
                    columns = buffer.Columns;
                    rows = buffer.Rows;
                }
            }

            if (cellWidth != preferred.Width || lineHeight != preferred.Height || columns != buffer.Columns ||
                regular == null || regular.SizeInPoints != fontSize) ClearHistoryImages();
            cellWidth = preferred.Width;
            lineHeight = preferred.Height;
            SetFonts(fontSize);

            bool gridChanged = columns != buffer.Columns || rows != buffer.Rows;
            if (gridChanged)
            {
                retainedLineCount = -1;
                selected = false;
                inputUndo.Clear();
            }
            long shift = buffer.Shift;
            buffer.Resize(columns, rows);
            if (gridChanged && GridChanged != null)
                GridChanged(GridSize);
            firstRow = Math.Max(0, Math.Min(LastScrollRow, firstRow - (int)(buffer.Shift - shift)));
            firstColumn = Math.Min(LastScrollColumn, firstColumn);
            if (followCursor)
                RevealCursor();
            Invalidate();
        }

        private int ScrollGutter { get { return Math.Max(11, inset - 2); } }
        private int VisibleRows { get { return Math.Max(1, Math.Min(buffer.Rows, (Height - inset * 2) / lineHeight)); } }
        private int VisibleColumns { get { return Math.Max(1, Math.Min(buffer.Columns, (Width - inset * 2 - ScrollGutter) / cellWidth)); } }
        private int LastScrollRow { get { return buffer.HistoryCount + buffer.Rows - VisibleRows; } }
        private int LastScrollColumn { get { return LastColumnAt(firstRow); } }

        private int LastColumnAt(int row)
        {
            int columns = buffer.Columns;
            for (int index = row; index < row + VisibleRows; index++)
                columns = Math.Max(columns, buffer.GetDisplayRow(index).Length);
            return columns - VisibleColumns;
        }

        private Rectangle ScrollThumb(bool horizontal)
        {
            int limit = horizontal ? LastScrollColumn : LastScrollRow;
            int track = (horizontal ? Width - ScrollGutter : Height) - 12;
            if (limit == 0 || track < 23)
                return Rectangle.Empty;
            int visible = horizontal ? VisibleColumns : VisibleRows;
            int thumb = Math.Max(22, track * visible / (limit + visible));
            int position = horizontal ? firstColumn : firstRow;
            int start = 6 + (track - thumb) * position / limit;
            int thickness = Math.Max(4, ScrollGutter / 2);
            return horizontal ? new Rectangle(start, Height - ScrollGutter + 1, thumb, thickness)
                : new Rectangle(Width - ScrollGutter + 1, start, thickness, thumb);
        }

        private void ScrollTo(int row, int column)
        {
            row = Math.Max(0, Math.Min(LastScrollRow, row));
            column = Math.Max(0, Math.Min(LastColumnAt(row), column));
            if (firstRow == row && firstColumn == column)
                return;
            firstRow = row;
            firstColumn = column;
            Invalidate();
        }

        private void PanTo(int row, int column)
        {
            ScrollTo(row, column);
            followCursor = !buffer.Alternate && firstRow == LastScrollRow && firstColumn == 0;
        }

        private void RevealCursor()
        {
            int row = buffer.HistoryCount + buffer.Y;
            int top = Math.Min(row, Math.Max(firstRow, row - VisibleRows + 1));
            int left = Math.Min(buffer.X, Math.Max(firstColumn, buffer.X - VisibleColumns + 1));
            ScrollTo(top, left);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (TerminalMouseEnabled && (ModifierKeys & Keys.Control) == 0 && buffer.MouseMode != 9)
            {
                int steps = Math.Max(1, Math.Abs(e.Delta / 120));
                if (e.Delta != 0 && ReportMouse(e.Delta > 0 ? 64 : 65, e, false, false))
                {
                    for (int i = 1; i < steps; i++) ReportMouse(e.Delta > 0 ? 64 : 65, e, false, false);
                    return;
                }
            }
            ApplyWheel(e.Delta, (ModifierKeys & Keys.Control) != 0, (ModifierKeys & Keys.Shift) != 0);
            base.OnMouseWheel(e);
        }

        private void ApplyWheel(int delta, bool zoom, bool horizontal)
        {
            if (zoom)
            {
                zoomWheel += delta;
                int steps = zoomWheel / 120;
                zoomWheel %= 120;
                if (steps != 0)
                    ChangeZoom(steps);
                return;
            }
            int lines = SystemInformation.MouseWheelScrollLines;
            if (lines == 0) return;
            int amount = delta * (lines < 0 ? (horizontal ? VisibleColumns : VisibleRows) : lines);
            if (horizontal)
            {
                horizontalWheel += amount;
                if (horizontalWheel / 120 != 0) PanTo(firstRow, firstColumn - horizontalWheel / 120);
                horizontalWheel %= 120;
            }
            else
            {
                scrollWheel += amount;
                if (scrollWheel / 120 != 0) PanTo(firstRow - scrollWheel / 120, firstColumn);
                scrollWheel %= 120;
            }
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            UpdateCaret();
            Invalidate(CursorRectangle());
            Invalidate(HintRow(CursorRectangle()));
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            UpdateCaret();
            Invalidate(CursorRectangle());
            Invalidate(HintRow(CursorRectangle()));
        }

        private void UpdateCaret()
        {
            caretOn = connected && Focused;
            cursorTimer.Enabled = caretOn;
        }

        private Rectangle CursorRectangle()
        {
            int row = buffer.HistoryCount + buffer.Y - firstRow;
            return new Rectangle(inset + (buffer.X - firstColumn) * cellWidth, inset + row * lineHeight, cellWidth, lineHeight);
        }

        private Rectangle HintRow(Rectangle cursor) { return new Rectangle(0, cursor.Y, Width, cursor.Height); }

        private void ClearCommandHint()
        {
            hintRequested = false;
            if (inlineHint.Length == 0) return;
            inlineHint = "";
            Invalidate(HintRow(CursorRectangle()));
        }

        private void UpdateCommandHint(Rectangle oldCursor)
        {
            if (!hintRequested) return;
            string command;
            string next = "";
            if (TerminalPrompt.TryReadCommand(buffer, commandHintMode, out command))
                next = commandHintMode == TerminalCommandHintMode.Linux ? SshCommandHints.ForTerminalInput(command)
                    : QuickCommandHint.ForWindows(command, commandHintMode == TerminalCommandHintMode.SuperTerm);
            var cursor = CursorRectangle();
            if (inlineHint == next && (next.Length == 0 || cursor == oldCursor)) return;
            if (inlineHint.Length != 0) Invalidate(HintRow(oldCursor));
            if (next.Length != 0) Invalidate(HintRow(cursor));
            inlineHint = next;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PaintTerminal(e);
            if (recordingFrames) CacheRecordingPixels(e);
        }

        private void PaintTerminal(PaintEventArgs e)
        {
            if (regular == null)
                return;
            if (SerialNativeSizeReported != null)
                using (var background = new SolidBrush(appearance.Background))
                    e.Graphics.FillRectangle(background, e.ClipRectangle);
            Rectangle viewport = new Rectangle(inset, inset, VisibleColumns * cellWidth, VisibleRows * lineHeight);
            Rectangle clip = Rectangle.Intersect(viewport, e.ClipRectangle);
            int start = (clip.Top - inset) / lineHeight;
            int end = (clip.Bottom - inset + lineHeight - 1) / lineHeight;
            int paintStart = Math.Max(0, firstColumn + (clip.Left - inset) / cellWidth - 1);
            int lastColumn = firstColumn + (clip.Right - inset + cellWidth - 1) / cellWidth;
            Point from = Compare(anchor, selection) <= 0 ? anchor : selection;
            Point to = Compare(anchor, selection) <= 0 ? selection : anchor;
            Color selectedFill = BackgroundIsLight ? Color.FromArgb(190, 215, 245) : Color.FromArgb(44, 76, 101);
            using (var fill = new SolidBrush(selectedFill))
            {
                var state = e.Graphics.Save();
                e.Graphics.IntersectClip(viewport);
                for (int visible = start; !clip.IsEmpty && visible < end; visible++)
                {
                    int row = firstRow + visible;
                    var line = buffer.GetDisplayRow(row);
                    int columns = line.Length;
                    int paintEnd = Math.Min(columns, lastColumn);
                    if (paintStart >= paintEnd)
                        continue;
                    int y = inset + visible * lineHeight;
                    int x = inset - firstColumn * cellWidth;
                    bool selectedRow = selected && row >= from.Y && row <= to.Y;
                    if (row < buffer.HistoryCount && !selectedRow)
                    {
                        e.Graphics.DrawImageUnscaled(HistoryImage(line, columns, fill), x, y);
                        continue;
                    }
                    int selectionStart = !selectedRow ? columns : row == from.Y ? from.X : 0;
                    int selectionEnd = !selectedRow ? -1 : row == to.Y ? to.X : columns - 1;
                    DrawLine(e.Graphics, fill, line, columns, paintStart, paintEnd, x, y, selectionStart, selectionEnd, selectedFill);
                }
                if (inlineHint.Length != 0 && Focused && !selected)
                {
                    var cursor = CursorRectangle();
                    int left = cursor.Right + cellWidth;
                    if (viewport.Contains(cursor.Location) && viewport.Right - left >= 5 * cellWidth)
                    {
                        Color tone = BackgroundIsLight ? Color.FromArgb(86, 103, 121) : Color.FromArgb(139, 160, 181);
                        TextRenderer.DrawText(e.Graphics, inlineHint, regular,
                            new Rectangle(left, cursor.Top, viewport.Right - left, lineHeight), tone, TextFlags | TextFormatFlags.EndEllipsis);
                    }
                }
                if (caretOn && buffer.CursorVisible)
                {
                    Rectangle cursor = CursorRectangle();
                    fill.Color = appearance.Foreground;
                    e.Graphics.FillRectangle(fill, cursor.X, cursor.Bottom - 3, cursor.Width, 2);
                }
                e.Graphics.Restore(state);
                fill.Color = BackgroundIsLight ? Color.FromArgb(130, 145, 160) : Color.FromArgb(83, 101, 119);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                foreach (bool horizontal in new[] { false, true })
                {
                    Rectangle thumb = ScrollThumb(horizontal);
                    if (!thumb.IsEmpty)
                        using (var shape = Ui.Rounded(thumb, 4))
                            e.Graphics.FillPath(fill, shape);
                }
            }
        }

        private Bitmap HistoryImage(Cell[] line, int columns, SolidBrush fill)
        {
            Bitmap image;
            if (historyImages.TryGetValue(line, out image)) return image;
            int bytes = columns * cellWidth * lineHeight * 4;
            while (imageOrder.Count != 0 && historyImageBytes + bytes > HistoryImageBudget)
            {
                var expired = imageOrder.Dequeue();
                var old = historyImages[expired];
                historyImages.Remove(expired);
                historyImageBytes -= old.Width * old.Height * 4;
                old.Dispose();
            }
            image = new Bitmap(columns * cellWidth, lineHeight, PixelFormat.Format32bppRgb);
            try
            {
                image.SetResolution(dpiX, dpiY);
                using (var graphics = Graphics.FromImage(image))
                {
                    graphics.Clear(appearance.Background);
                    DrawLine(graphics, fill, line, columns, 0, columns, 0, 0, columns, -1, Color.Empty);
                }
            }
            catch { image.Dispose(); throw; }
            imageOrder.Enqueue(line);
            historyImages.Add(line, image);
            historyImageBytes += bytes;
            return image;
        }

        private void ClearHistoryImages()
        {
            foreach (var image in historyImages.Values) image.Dispose();
            historyImages.Clear();
            imageOrder.Clear();
            historyImageBytes = 0;
        }

        private void DrawLine(Graphics graphics, SolidBrush fill, Cell[] line, int columns, int start, int end, int x, int y,
            int selectionStart, int selectionEnd, Color selectedFill)
        {
            int promptLength = SuperTermPromptLength(line);
            Highlight[] highlights = highlighter.Find(line, columns);
            for (int col = start; col < end; col++)
            {
                Cell cell = line[col];
                bool highlighted = col >= selectionStart && col <= selectionEnd;
                if (highlighted || cell.Background != 0 && cell.Background != TerminalBuffer.DefaultBackground)
                {
                    fill.Color = highlighted ? selectedFill : ResolveColor(cell.Background);
                    graphics.FillRectangle(fill, x + col * cellWidth, y, cellWidth, lineHeight);
                }
            }
            for (int col = start; col < end; col++)
            {
                Cell cell = line[col];
                if (cell.Text == null || cell.Text == " ") continue;
                bool wide = col + 1 < columns && line[col + 1].Trailing;
                var rectangle = new Rectangle(x + col * cellWidth, y, cellWidth * (wide ? 2 : 1), lineHeight);
                Highlight kind = highlights == null ? Highlight.None : highlights[col];
                if (buffer.Alternate && (cell.Foreground != 0 && cell.Foreground != TerminalBuffer.DefaultForeground ||
                    cell.Background != 0 && cell.Background != TerminalBuffer.DefaultBackground)) kind = Highlight.None;
                if (!buffer.Alternate && col < promptLength) kind = Highlight.Success;
                Color color = kind == Highlight.None ? ResolveForeground(cell)
                    : TerminalHighlighter.Tone(kind, ResolveColor(cell.Background));
                bool heavy = appearance.Bold || cell.Bold;
                Font face = wide && cell.Text.Length == 1 ? (heavy ? cjkBold : cjk) : heavy ? bold : regular;
                TextRenderer.DrawText(graphics, cell.Text, face, rectangle, color, TextFlags);
                if (!cell.Underline) continue;
                fill.Color = color;
                graphics.FillRectangle(fill, rectangle.X, rectangle.Bottom - 3, rectangle.Width, 1);
            }
        }

        private static int SuperTermPromptLength(Cell[] line)
        {
            const string prompt = "SuperTerm>";
            if (line.Length < prompt.Length || (line.Length > prompt.Length &&
                !String.IsNullOrWhiteSpace(line[prompt.Length].Text))) return 0;
            for (int index = 0; index < prompt.Length; index++)
            {
                string text = line[index].Text;
                if (text == null || text.Length != 1 || text[0] != prompt[index]) return 0;
            }
            return prompt.Length;
        }

        private bool BackgroundIsLight
        {
            get { return appearance.Background.GetBrightness() > 0.62F; }
        }

        private Color ResolveForeground(Cell cell)
        {
            if (cell.Foreground == 0) return appearance.Foreground;
            if (!buffer.Alternate && BackgroundIsLight && cell.Background <= 0 &&
                cell.Foreground > 0 && cell.Foreground <= LightForegroundPalette.Length)
                return LightForegroundPalette[cell.Foreground - 1];
            return ResolveColor(cell.Foreground);
        }

        private Color ResolveColor(int value)
        {
            if (value == TerminalBuffer.DefaultForeground)
                return appearance.Foreground;
            if (value <= 0)
                return appearance.Background;
            if (value >= 0x1000000)
                return Color.FromArgb(unchecked((int)0xff000000) | (value - 0x1000000));
            int index = value - 1;
            if (index < Palette.Length)
                return Palette[index];
            if (index >= 232)
            {
                int gray = 8 + (index - 232) * 10;
                return Color.FromArgb(gray, gray, gray);
            }
            index -= 16;
            return Color.FromArgb(CubeLevel(index / 36), CubeLevel(index / 6 % 6), CubeLevel(index % 6));
        }

        private static int CubeLevel(int value)
        {
            return value == 0 ? 0 : 55 + value * 40;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            suppressMouseMenu = false;
            bool localSelection = (ApplicationInput && e.Button == MouseButtons.Left) ||
                (TerminalKeyPriority && e.Button == MouseButtons.Right);
            if (!localSelection && TerminalMouseEnabled && MouseCode(e.Button) != 3 && ReportMouse(MouseCode(e.Button), e, false, false))
            {
                terminalMouseButton = e.Button;
                suppressMouseMenu = e.Button == MouseButtons.Right;
                Capture = true;
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                bool horizontal = e.Y >= Height - ScrollGutter && e.X < Width - ScrollGutter;
                Rectangle thumb = ScrollThumb(horizontal);
                if (!thumb.IsEmpty && (horizontal || e.X >= Width - ScrollGutter))
                {
                    int pointer = horizontal ? e.X : e.Y;
                    int start = horizontal ? thumb.Left : thumb.Top;
                    int end = horizontal ? thumb.Right : thumb.Bottom;
                    if (pointer >= start && pointer < end)
                    {
                        thumbOffset = pointer - start;
                        horizontalDrag = horizontal;
                        draggingScroll = true;
                        Capture = true;
                    }
                    else if (horizontal)
                        PanTo(firstRow, firstColumn + (pointer < start ? -VisibleColumns : VisibleColumns));
                    else
                        PanTo(firstRow + (pointer < start ? -VisibleRows : VisibleRows), firstColumn);
                    return;
                }
                selected = false;
                allSelected = false;
                selecting = e.Clicks == 1;
                if (selecting)
                {
                    Capture = true;
                    anchor = selection = HitCell(e.Location);
                }
                else
                {
                    var grid = new Rectangle(inset, inset, VisibleColumns * cellWidth, VisibleRows * lineHeight);
                    if (grid.Contains(e.Location))
                        SelectField(HitCell(e.Location));
                }
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (draggingScroll)
            {
                Rectangle thumb = ScrollThumb(horizontalDrag);
                int track = horizontalDrag ? Width - ScrollGutter : Height;
                int travel = track - 12 - (horizontalDrag ? thumb.Width : thumb.Height);
                if (travel > 0)
                {
                    double fraction = ((horizontalDrag ? e.X : e.Y) - thumbOffset - 6) / (double)travel;
                    if (horizontalDrag)
                        PanTo(firstRow, (int)Math.Round(fraction * LastScrollColumn));
                    else
                        PanTo((int)Math.Round(fraction * LastScrollRow), firstColumn);
                }
                return;
            }
            if (selecting)
            {
                if (e.Y < 0)
                    PanTo(firstRow - 1, firstColumn);
                else if (e.Y >= Height)
                    PanTo(firstRow + 1, firstColumn);
                if (e.X < 0)
                    PanTo(firstRow, firstColumn - 1);
                else if (e.X >= Width)
                    PanTo(firstRow, firstColumn + 1);
                selection = HitCell(e.Location);
                selected = selection != anchor;
                Invalidate();
            }
            else
            {
                bool link = (ModifierKeys & Keys.Control) != 0 && LinkAt(e.Location) != null;
                Cursor = link ? Cursors.Hand : Cursors.Default;
                if (!link && TerminalMouseEnabled &&
                    (buffer.MouseMode == 1003 || (buffer.MouseMode == 1002 && terminalMouseButton != MouseButtons.None)))
                    ReportMouse(MouseCode(terminalMouseButton), e, false, true);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (terminalMouseButton != MouseButtons.None && terminalMouseButton == e.Button)
            {
                if (connected && buffer.MouseMode > 9) ReportMouse(MouseCode(e.Button), e, true, false);
                terminalMouseButton = MouseButtons.None;
                Capture = false;
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                selecting = false;
                draggingScroll = false;
                Capture = false;
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture)
            {
                selecting = draggingScroll = false;
                terminalMouseButton = MouseButtons.None;
            }
            base.OnMouseCaptureChanged(e);
        }

        private Point HitCell(Point position)
        {
            int col = Math.Max(0, Math.Min(VisibleColumns - 1, (position.X - inset) / cellWidth));
            int row = Math.Max(0, Math.Min(VisibleRows - 1, (position.Y - inset) / lineHeight));
            return new Point(firstColumn + col, firstRow + row);
        }

        private static int Compare(Point left, Point right)
        {
            return left.Y != right.Y ? left.Y.CompareTo(right.Y) : left.X.CompareTo(right.X);
        }

        private void SelectField(Point position)
        {
            var line = buffer.GetDisplayRow(position.Y);
            int columns = line.Length;
            int start = position.X;
            if (start >= columns)
                return;
            if (line[start].Trailing)
                start--;
            if (String.IsNullOrWhiteSpace(line[start].Text))
                return;

            int end = start;
            if (IsFieldCell(line, start))
            {
                while (start > 0 && IsFieldCell(line, start - 1))
                    start--;
                while (end + 1 < columns && IsFieldCell(line, end + 1))
                    end++;
            }
            if (end + 1 < columns && line[end + 1].Trailing)
                end++;
            anchor = new Point(start, position.Y);
            selection = new Point(end, position.Y);
            selected = true;
        }

        private static bool IsFieldCell(Cell[] line, int column)
        {
            if (line[column].Trailing)
                column--;
            string text = line[column].Text;
            return text != null && (Char.IsLetterOrDigit(text, 0) || "._-/:\\%+@~".IndexOf(text[0]) >= 0);
        }

        private int LastContentRow()
        {
            return FindLastContentRow(0);
        }

        public int RetainedLineCount
        {
            get
            {
                if (retainedLineCount < 0)
                    retainedLineCount = Math.Max(buffer.HistoryCount, FindLastContentRow(buffer.HistoryCount) + 1);
                return retainedLineCount;
            }
        }

        private int FindLastContentRow(int first, bool mainScreen = false)
        {
            for (int row = (mainScreen ? buffer.MainHistoryCount : buffer.HistoryCount) + buffer.Rows - 1; row >= first; row--)
            {
                var line = mainScreen ? buffer.GetMainTextRow(row) : buffer.GetDisplayRow(row);
                for (int col = line.Length - 1; col >= 0; col--)
                    if (!String.IsNullOrWhiteSpace(line[col].Text))
                        return row;
            }
            return -1;
        }

        private void SelectAll()
        {
            int end = LastContentRow();
            if (end < 0)
                return;
            anchor = Point.Empty;
            selection = new Point(buffer.GetDisplayRow(end).Length - 1, end);
            allSelected = selected = true;
            Invalidate();
        }

        private void Copy()
        {
            if (!selected)
                return;
            Point from = Compare(anchor, selection) <= 0 ? anchor : selection;
            Point to = Compare(anchor, selection) <= 0 ? selection : anchor;
            PutClipboard(BuildCopyText(from, to, allSelected), false);
        }

        public void CopyAll()
        {
            PutClipboard(RetainedText(), true);
        }

        private string BuildCopyText(Point from, Point to, bool entireRows)
        {
            return BuildCopyText(from, to, entireRows, false);
        }

        private string BuildCopyText(Point from, Point to, bool entireRows, bool mainScreen)
        {
            var text = new StringBuilder();
            bool previousWrapped = false;
            for (int row = from.Y; row <= to.Y; row++)
            {
                var line = mainScreen ? buffer.GetMainTextRow(row) : buffer.GetDisplayRow(row);
                bool wrapped = entireRows && buffer.ContinuesOnNextRow(line);
                int start = row == from.Y ? from.X : 0;
                int end = entireRows || row != to.Y ? line.Length - 1 : Math.Min(to.X, line.Length - 1);
                if (start < line.Length && line[start].Trailing && start > 0)
                    start--;
                while (end >= start && (line[end].Trailing || line[end].Text == null || (!wrapped && line[end].Text == " ")))
                    end--;
                if (row != from.Y && !previousWrapped)
                    text.AppendLine();
                for (int col = start; col <= end; col++)
                    if (!line[col].Trailing)
                        text.Append(line[col].Text ?? " ");
                previousWrapped = wrapped;
            }
            return text.ToString();
        }

        private void PutClipboard(string text, bool all)
        {
            if (text.Length == 0)
            {
                if (all && ClipboardStatus != null) ClipboardStatus("暂无终端内容");
                return;
            }
            try
            {
                var data = new DataObject(DataFormats.UnicodeText, text);
                Clipboard.SetDataObject(data, true, 2, 15);
                if (all && ClipboardStatus != null) ClipboardStatus("已复制全部终端内容");
            }
            catch (ExternalException)
            {
                if (ClipboardStatus != null) ClipboardStatus("剪贴板暂时不可用，请重试");
            }
        }

        private void Paste()
        {
            if (!connected)
                return;
            string text;
            try { text = Clipboard.GetText(); }
            catch (ExternalException) { SystemSounds.Beep.Play(); return; }
            if (text.Length == 0)
                return;
            text = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", enter);
            if (buffer.BracketedPaste)
                text = "\x1b[200~" + text + "\x1b[201~";
            SendInput(text, SerialPaste != null);
        }

        private void Transmit(string value)
        {
            if (Input != null)
                Input(value);
        }

        public bool InsertCommand(string text)
        {
            return InsertCommand(text, false);
        }

        public string RemoteWorkingDirectory { get { return connected ? TerminalPrompt.WorkingDirectory(buffer) : null; } }

        public ShortcutPromptState ShortcutState
        {
            get { return connected ? TerminalPrompt.ShortcutState(buffer) : ShortcutPromptState.Unavailable; }
        }

        public bool InsertCommand(string text, bool confirmed)
        {
            return InsertCommand(text, confirmed, false);
        }

        public bool HasShortcutDraft
        {
            get
            {
                string command;
                return (TerminalPrompt.TryReadCommand(buffer, TerminalCommandHintMode.Windows, out command) ||
                    TerminalPrompt.TryReadCommand(buffer, TerminalCommandHintMode.Linux, out command)) &&
                    !String.IsNullOrWhiteSpace(command);
            }
        }

        public bool InsertCommand(string text, bool confirmed, bool execute, bool focus = true)
        {
            var state = ShortcutState;
            if ((state != ShortcutPromptState.Shell && !(confirmed && state == ShortcutPromptState.Uncertain)) ||
                String.IsNullOrWhiteSpace(text) ||
                text.Length > CommandShortcut.CommandLimit || !CommandShortcut.IsSingleLine(text) ||
                (execute && HasShortcutDraft)) return false;
            if (focus) Focus();
            SendInput(FormatCommandInput(text, execute));
            return true;
        }

        internal bool CanExecuteBatchCommand
        {
            get { return connected && !HasPendingShortcut && TerminalPrompt.IsCleanShellPrompt(buffer); }
        }

        internal bool ExecuteBatchCommand(string command)
        {
            if (!CanExecuteBatchCommand || String.IsNullOrWhiteSpace(command) ||
                command.Length > CommandShortcut.CommandLimit || !CommandShortcut.IsSingleLine(command)) return false;
            SendInput(FormatCommandInput(command, true));
            return true;
        }

        public bool InsertAuthenticationInput(string text)
        {
            return ShortcutState == ShortcutPromptState.Protected && SendAuthenticationInput(text, false);
        }

        public bool SubmitPassword(string text, bool focus = true)
        {
            return connected && SendAuthenticationInput(text, true, focus);
        }

        private bool SendAuthenticationInput(string text, bool submit, bool focus = true)
        {
            if (String.IsNullOrEmpty(text) || text.Length > CommandShortcut.CommandLimit || !CommandShortcut.IsSingleLine(text)) return false;
            if (terminalFlow != null && flowInteracting) flowOutputAt = Environment.TickCount;
            else CancelShortcutSequence(null);
            if (focus) Focus();
            PrepareCommandInput();
            followCursor = true;
            RevealCursor();
            Transmit(submit ? text + enter : text);
            return true;
        }

        private void SendInput(string value, bool pacedPaste = false)
        {
            if (!connected)
                return;
            ObserveShortcutInput(value);
            SendTerminalInput(value, pacedPaste);
        }

        private void SendTerminalInput(string value, bool pacedPaste = false)
        {
            if (value.IndexOfAny(new[] { '\r', '\n' }) >= 0) buffer.ReportedWorkingDirectory = null;
            if (ShellCommandSubmitted != null && value.EndsWith(enter, StringComparison.Ordinal))
            {
                string command;
                TerminalPrompt.TryReadCommand(buffer, TerminalCommandHintMode.Linux, out command);
                string appended = value.Substring(0, value.Length - enter.Length)
                    .Replace("\x1b[200~", "").Replace("\x1b[201~", "");
                if (CommandShortcut.IsSingleLine(appended))
                    ShellCommandSubmitted(command + appended);
            }
            connectionDraft = recalledConnectionCommand = null;
            if (selected)
            {
                selected = false;
                Invalidate();
            }
            followCursor = true;
            RevealCursor();
            if (!caretOn && Focused)
            {
                caretOn = true;
                Invalidate(CursorRectangle());
            }
            if (TrackPromptInput) inputUndo.Record(value);
            if (commandHintMode != TerminalCommandHintMode.Off)
            {
                bool isEdit = value == "\x7f" || value == "\x1b[3~" ||
                    (value.Length > 0 && value[0] >= ' ' && value.IndexOfAny(new[] { '\r', '\n', '\t', '\x1b' }) < 0);
                if (!isEdit) ClearCommandHint();
                else if (!hintRequested)
                {
                    string command;
                    hintRequested = TerminalPrompt.TryReadCommand(buffer, commandHintMode, out command);
                }
            }
            if (pacedPaste && SerialPaste != null) SerialPaste(value);
            else Transmit(value);
        }

        public void PrepareCommandInput()
        {
            connectionDraft = recalledConnectionCommand = null;
            inputUndo.Clear();
            ClearCommandHint();
            if (!selected) return;
            selected = false;
            Invalidate();
        }

        private bool RecallConnectionCommand(Keys key)
        {
            string previous = GetPreviousConnectionCommand == null ? null : GetPreviousConnectionCommand();
            string current;
            if (previous == null || !TerminalPrompt.TryReadCommand(buffer, TerminalCommandHintMode.SuperTerm, out current)) return false;
            if (key == Keys.Up && recalledConnectionCommand != null) return true;
            if (key == Keys.Down && recalledConnectionCommand == null) return false;

            // ConPTY may still be echoing the recalled text when the next key arrives.
            string draft = connectionDraft ?? current;
            string replacement = key == Keys.Up ? previous : draft;
            int erase = new System.Globalization.StringInfo(recalledConnectionCommand ?? current).LengthInTextElements;
            SendInput(new string('\x7f', erase) + replacement);
            if (key == Keys.Up)
            {
                connectionDraft = draft;
                recalledConnectionCommand = replacement;
            }
            return true;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.C))
            {
                if (CancelReconnect != null && CancelReconnect()) return true;
                if (!ApplicationInput && selected) { Copy(); return true; }
            }
            if (keyData == (Keys.Control | Keys.V) && !ApplicationInput) { Paste(); return true; }
            if (HasPendingShortcut && (keyData == Keys.Escape || keyData == (Keys.Control | Keys.C) ||
                keyData == (Keys.Control | Keys.Z)))
            {
                CancelShortcutSequence("已停止剩余快捷命令。");
                if (keyData == Keys.Escape && !TerminalKeyPriority) return true;
            }
            Keys key = keyData & Keys.KeyCode;
            Keys modifiers = keyData & Keys.Modifiers;
            if (TerminalKeyPriority && modifiers != Keys.None && SendApplicationShortcut(key, modifiers)) return true;
            switch (keyData)
            {
                case Keys.Control | Keys.Shift | Keys.F: ShowOutputSearch(); return true;
                case Keys.Control | Keys.Left: if (connected) { SendInput("\x1b[1;5D"); return true; } break;
                case Keys.Control | Keys.Right: if (connected) { SendInput("\x1b[1;5C"); return true; } break;
                case Keys.Control | Keys.A: SelectAll(); return true;
                case Keys.Control | Keys.L: Clear(); return true;
                case Keys.Control | Keys.Shift | Keys.V:
                case Keys.Shift | Keys.Insert: Paste(); return true;
                case Keys.Shift | Keys.PageUp: PanTo(firstRow - VisibleRows, firstColumn); return true;
                case Keys.Shift | Keys.PageDown: PanTo(firstRow + VisibleRows, firstColumn); return true;
                case Keys.Control | Keys.Add:
                case Keys.Control | Keys.Oemplus:
                case Keys.Control | Keys.Shift | Keys.Oemplus: ChangeZoom(1); return true;
                case Keys.Control | Keys.Subtract:
                case Keys.Control | Keys.OemMinus: ChangeZoom(-1); return true;
                case Keys.Control | Keys.D0: ChangeZoom(0); return true;
            }
            if (modifiers == Keys.Control && key >= Keys.A && key <= Keys.Z)
            {
                if (key == Keys.Z)
                {
                    if (!LocalInputUndo || !TryUndoInput()) SendInput("\x1a");
                }
                else
                    SendInput(((char)(key - Keys.A + 1)).ToString());
                return true;
            }
            if (modifiers == Keys.None && connected)
            {
                if ((key == Keys.Up || key == Keys.Down) && RecallConnectionCommand(key)) return true;
                string prefix = buffer.ApplicationCursor ? "\x1bO" : "\x1b[";
                string code = null;
                switch (key)
                {
                    case Keys.Return: code = enter; break;
                    case Keys.Tab: code = "\t"; break;
                    case Keys.Escape: code = "\x1b"; break;
                    case Keys.Back: code = "\x7f"; break;
                    case Keys.Up: code = prefix + "A"; break;
                    case Keys.Down: code = prefix + "B"; break;
                    case Keys.Right: code = prefix + "C"; break;
                    case Keys.Left: code = prefix + "D"; break;
                    case Keys.Home: code = prefix + "H"; break;
                    case Keys.End: code = prefix + "F"; break;
                    case Keys.Insert: code = "\x1b[2~"; break;
                    case Keys.Delete: code = "\x1b[3~"; break;
                    case Keys.PageUp: code = "\x1b[5~"; break;
                    case Keys.PageDown: code = "\x1b[6~"; break;
                    case Keys.F1: code = "\x1bOP"; break;
                    case Keys.F2: code = "\x1bOQ"; break;
                    case Keys.F3: code = "\x1bOR"; break;
                    case Keys.F4: code = "\x1bOS"; break;
                    case Keys.F5: code = "\x1b[15~"; break;
                    case Keys.F6: code = "\x1b[17~"; break;
                    case Keys.F7: code = "\x1b[18~"; break;
                    case Keys.F8: code = "\x1b[19~"; break;
                    case Keys.F9: code = "\x1b[20~"; break;
                    case Keys.F10: code = "\x1b[21~"; break;
                    case Keys.F11: code = "\x1b[23~"; break;
                    case Keys.F12: code = "\x1b[24~"; break;
                }
                if (code != null)
                {
                    SendInput(code);
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private bool CanUndoFromMenu
        {
            get { return connected && TrackPromptInput && !ApplicationInput && !HasPendingShortcut && inputUndo.CanUndo; }
        }

        private bool TryUndoInput()
        {
            string deletion;
            if (!connected || !TrackPromptInput || !inputUndo.Request(out deletion)) return false;
            if (deletion != null) Transmit(deletion);
            return true;
        }

        private bool SendApplicationShortcut(Keys key, Keys modifiers)
        {
            bool control = (modifiers & Keys.Control) != 0;
            bool shift = (modifiers & Keys.Shift) != 0;
            bool alt = (modifiers & Keys.Alt) != 0;
            if (control && key >= Keys.A && key <= Keys.Z)
            {
                SendInput((alt ? "\x1b" : "") + (char)(key - Keys.A + 1));
                return true;
            }
            if (alt && key >= Keys.A && key <= Keys.Z)
            {
                SendInput("\x1b" + (char)((shift ? 'A' : 'a') + key - Keys.A));
                return true;
            }
            if (control && (key == Keys.Enter || key == Keys.Back))
            {
                SendInput((alt ? "\x1b" : "") + (key == Keys.Enter ? "\n" : "\b"));
                return true;
            }

            int modifier = 1 + (shift ? 1 : 0) + (alt ? 2 : 0) + (control ? 4 : 0);
            string suffix = key == Keys.Left ? "D" : key == Keys.Right ? "C" : key == Keys.Up ? "A" : key == Keys.Down ? "B" :
                key == Keys.Home ? "H" : key == Keys.End ? "F" : null;
            if (suffix != null) { SendInput("\x1b[1;" + modifier + suffix); return true; }

            int tilde = key == Keys.Insert ? 2 : key == Keys.Delete ? 3 : key == Keys.PageUp ? 5 : key == Keys.PageDown ? 6 : 0;
            if (tilde != 0) { SendInput("\x1b[" + tilde + ";" + modifier + "~"); return true; }
            if (key == Keys.Tab) { SendInput(shift ? (control || alt ? "\x1b[1;" + modifier + "Z" : "\x1b[Z") : "\t"); return true; }

            int symbol = key == Keys.Add ? '+' : key == Keys.Oemplus ? (shift ? '+' : '=') :
                key == Keys.Subtract || key == Keys.OemMinus ? '-' : key == Keys.D0 ? '0' : 0;
            if (!control || symbol == 0) return false;
            SendInput("\x1b[27;" + modifier + ";" + symbol + "~");
            return true;
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (!connected || e.Handled)
                return;
            switch (e.KeyChar)
            {
                case '\r':
                case '\n': e.Handled = true; SendInput(enter); return;
                case '\b': e.Handled = true; SendInput("\x7f"); return;
                case '\t':
                case '\x1b': e.Handled = true; SendInput(e.KeyChar.ToString()); return;
            }
            if (Char.IsControl(e.KeyChar))
                return;
            e.Handled = true;
            char character = e.KeyChar;
            if (!enableIme)
            {
                if (character == '\u3000')
                    character = ' ';
                else if (character >= '\uff01' && character <= '\uff5e')
                    character = (char)(character - '\uff01' + '!');
            }
            if (Char.IsHighSurrogate(character))
            {
                inputSurrogate = character;
                return;
            }
            if (inputSurrogate != '\0' && Char.IsLowSurrogate(character))
                SendInput(new string(new[] { inputSurrogate, character }));
            else if (!Char.IsLowSurrogate(character))
                SendInput(character.ToString());
            inputSurrogate = '\0';
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            return (key >= Keys.PageUp && key <= Keys.Down) || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            // Windows can classify navigation keys as input before consulting command shortcuts.
            Message message = new Message();
            if (e.KeyCode >= Keys.PageUp && e.KeyCode <= Keys.Down && ProcessCmdKey(ref message, e.KeyData))
                e.SuppressKeyPress = true;
            base.OnKeyDown(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                cursorTimer.Dispose();
                StopRecordingFrames();
                if (outputArchive != null)
                {
                    try { outputArchive.Dispose(); }
                    catch (System.IO.IOException) { }
                }
                shortcutTimer.Dispose();
                ClearHistoryImages();
                if (ContextMenuStrip != null)
                    ContextMenuStrip.Dispose();
                regular.Dispose();
                bold.Dispose();
                cjk.Dispose();
                cjkBold.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class TerminalMenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return MenuBackground; } }
            public override Color MenuBorder { get { return TerminalView.MenuBorder; } }
            public override Color MenuItemBorder { get { return MenuHover; } }
            public override Color MenuItemSelected { get { return MenuHover; } }
        }
    }
}

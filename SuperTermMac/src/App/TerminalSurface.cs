using System.Text;
using System.Text.RegularExpressions;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Input.Platform;

namespace SuperTerm;

internal sealed partial class TerminalSurface : Control
{
    private IBrush Background = new SolidColorBrush(Color.Parse("#10151D"));
    private IBrush screenBackground;
    private bool transparentBackground;
    private IBrush Foreground = new SolidColorBrush(Color.Parse("#DCE7F5"));
    private static readonly IBrush Selection = new SolidColorBrush(Color.Parse("#355B87"));
    private static readonly Regex ZshPrompt = new(@"\A[\w.-]+@[\w.-]+ [^\r\n]*[%#] ?\z", RegexOptions.CultureInvariant);
    private static readonly Regex UrlPattern = new(@"(?<![A-Za-z0-9_.@-])(?:https?://|www\.)[^\s<>""'，。；、！？“”‘’]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Color[] Palette = { Color.Parse("#192330"), Color.Parse("#F27787"), Color.Parse("#78D8A5"),
        Color.Parse("#EDC57D"), Color.Parse("#79AFFF"), Color.Parse("#C7A1F3"), Color.Parse("#6BD6DD"), Color.Parse("#D6E2EE"),
        Color.Parse("#66798C"), Color.Parse("#FFA3AA"), Color.Parse("#A1F5BD"), Color.Parse("#FFE3A2"), Color.Parse("#ACCFFF"),
        Color.Parse("#E3C5FF"), Color.Parse("#9EF2F4"), Color.Parse("#F7FAFF") };
    private readonly Dictionary<int, IBrush> brushes = new();
    private readonly Typeface regular = new(OperatingSystem.IsMacOS() ? "Menlo" : "Consolas");
    private readonly Typeface bold = new(OperatingSystem.IsMacOS() ? "Menlo" : "Consolas", weight: FontWeight.Bold);
    private readonly TerminalBuffer buffer = new(80, 24);
    private readonly TerminalOutputArchive output = new();
    private double cellWidth;
    private double LineHeight => FontSize + 6;
    private double FontSize = 13;
    private bool boldText;
    private const double Padding = 10;
    private int scrollback;
    private PixelSize? serialGrid;
    private int serialColumnOffset, serialRowOffset;
    private int firstSelected = -1, lastSelected = -1;
    private bool selecting;
    private bool mouseMenuSuppressed;
    private int reportedMouseButton = -1;
    private int reportedMouseCell = -1;
    public bool SerialInput { get; set; }
    public Action<string> SerialPaste { get; set; }
    public Action<string> SerialReply { get; set; }
    internal bool IsConnected => Send != null;
    internal event Action<Size> SerialNativeSizeReported;
    internal Action<string> SerialSizeAcknowledged { set => buffer.SerialSizeAcknowledged = value; }
    internal Size SerialViewportSize => Viewport(Bounds.Size);
    internal static bool IsUsableSerialSize(Size size) => size.Width >= 20 && size.Height >= 5;
    internal bool CanSynchronizeSerialSize => IsConnected && !HasPendingShortcut && buffer.MouseMode == 0 &&
        buffer.AtInputBoundary && TerminalPrompt.IsCleanPosixPrompt(buffer);
    internal SerialSizeMode IdentifySerialPrompt(out string host)
    {
        host = null;
        return IsConnected && !HasPendingShortcut && buffer.MouseMode == 0
            ? SerialSizeSync.IdentifyPrompt(buffer, out host) : SerialSizeMode.Auto;
    }
    internal string ReadSerialPrompt() => SerialSizeSync.ReadPrompt(buffer);
    internal void ResetSerialPasteMode() => buffer.ResetBracketedPaste();
    internal void PinSerialSize(Size grid)
    {
        serialGrid = new PixelSize((int)grid.Width, (int)grid.Height);
        ApplyGrid(serialGrid.Value.Width, serialGrid.Value.Height);
        RevealSerialCursor();
    }
    private readonly TerminalInputUndo undo;
    private TerminalHighlighter highlighter = new(true, true, "");
    private readonly Dictionary<Highlight, IBrush> highlightBrushes = new();
    public bool EnableInputUndo { get; set; } = true;
    private Action<string> send;
    public Action<string> Send
    {
        get => send;
        set { send = value; if (value == null) CancelShortcutSequence(null); ConnectionChanged?.Invoke(); }
    }
    public event Action ConnectionChanged;
    public Action<int, int> ResizeTerminal { get; set; }
    public int Columns => buffer.Columns;
    public int Rows => buffer.Rows;
    public string RemoteWorkingDirectory => TerminalPrompt.WorkingDirectory(buffer);
    public int TotalLines => buffer.HistoryCount + buffer.Rows;
    public event Action LinesChanged;
    public void AddBatchMenu(Action execute)
    {
        var item = new MenuItem { Header = "批量执行命令…" };
        item.Click += (_, _) => execute();
        ContextMenu.Items.Add(item);
    }

    public void UpdateHistoryLimit(int limit)
    {
        if (buffer.SetHistoryLimit(Math.Clamp(limit, 0, TerminalBuffer.MaxHistoryLimit)) != 0) firstSelected = lastSelected = -1;
        scrollback = Math.Min(scrollback, buffer.HistoryCount);
        InvalidateVisual();
    }

    public void ApplyAppearance(Color background, Color foreground, int size, bool bold, bool addresses, bool words, string keywords)
    {
        Background = new SolidColorBrush(background);
        UpdateScreenBackground();
        Foreground = new SolidColorBrush(foreground);
        FontSize = Math.Clamp(size, 9, 30);
        boldText = bold;
        highlighter = new TerminalHighlighter(addresses, words, keywords);
        highlightBrushes.Clear();
        foreach (var kind in Enum.GetValues<Highlight>())
        {
            if (kind == Highlight.None) continue;
            System.Drawing.Color tint = TerminalHighlighter.Tone(kind, System.Drawing.Color.FromArgb(background.R, background.G, background.B));
            highlightBrushes[kind] = new SolidColorBrush(Color.FromRgb(tint.R, tint.G, tint.B));
        }
        cellWidth = Text("M", Foreground, bold).WidthIncludingTrailingWhitespace;
        InvalidateArrange();
        InvalidateVisual();
    }

    public void UseTransparentBackground(bool enabled)
    {
        if (transparentBackground == enabled) return;
        transparentBackground = enabled;
        UpdateScreenBackground();
        InvalidateVisual();
    }

    private void UpdateScreenBackground()
    {
        var color = ((ISolidColorBrush)Background).Color;
        screenBackground = transparentBackground
            ? new SolidColorBrush(Color.FromArgb(WorkspaceStyle.TransparentAlpha, color.R, color.G, color.B)) : null;
    }

    public TerminalSurface()
    {
        Focusable = true;
        ClipToBounds = true;
        cellWidth = Text("M", Foreground, false).WidthIncludingTrailingWhitespace;
        undo = new TerminalInputUndo(buffer);
        buffer.Reply = text => (SerialReply ?? Send)?.Invoke(text);
        buffer.SizeReported = (columns, rows) =>
        {
            if (!SerialInput) return;
            serialGrid = new PixelSize(columns, rows);
            SerialNativeSizeReported?.Invoke(new Size(columns, rows));
        };
        buffer.TextSizeRequested = () =>
        {
            if (SerialInput && !buffer.Alternate && IsEffectivelyVisible && IsUsableSerialSize(SerialViewportSize))
                PinSerialSize(SerialViewportSize);
        };
        buffer.HistoryDiscarded = output.Add;
        shortcutTimer.Tick += (_, _) => AdvanceShortcutSequence();
        DetachedFromVisualTree += (_, _) => { if (Send == null) CancelShortcutSequence(null); };
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        var copy = new MenuItem { Header = "复制" };
        copy.Click += async (_, _) => await Copy();
        var paste = new MenuItem { Header = "粘贴" };
        paste.Click += async (_, _) => await Paste();
        menu.Items.Add(copy);
        var copyAll = new MenuItem { Header = "复制全部" };
        copyAll.Click += async (_, _) => await CopyAll();
        menu.Items.Add(copyAll);
        menu.Items.Add(paste);
        var undoItem = new MenuItem { Header = "撤销输入" };
        undoItem.Click += (_, _) => UndoInput();
        menu.Items.Add(undoItem);
        var selectAll = new MenuItem { Header = "全选" };
        selectAll.Click += (_, _) => SelectAllOutput();
        menu.Items.Add(selectAll);
        var find = new MenuItem { Header = "查找输出…" };
        find.Click += (_, _) => FindOutputRequested?.Invoke();
        menu.Items.Add(find);
        var clear = new MenuItem { Header = "清屏" };
        clear.Click += (_, _) => ClearScreen();
        menu.Items.Add(clear);
        menu.Opening += (_, _) =>
        {
            copy.IsEnabled = firstSelected >= 0 && lastSelected >= 0;
            paste.IsEnabled = Send != null;
            undoItem.IsEnabled = EnableInputUndo && undo.CanUndo;
            selectAll.IsEnabled = copyAll.IsEnabled = TotalLines > 0;
        };
        ContextMenu = menu;
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Right) return;
            if (mouseMenuSuppressed) return;
            if (!menu.IsOpen) menu.Open(this);
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    public event Action FindOutputRequested;
    public event Action<int> ZoomRequested;

    private void SelectAllOutput()
    {
        firstSelected = 0;
        lastSelected = (buffer.HistoryCount + buffer.Rows) * buffer.Columns - 1;
        InvalidateVisual();
    }

    public bool AtShellPrompt => TerminalPrompt.IsCleanShellPrompt(buffer) || IsZshPrompt();
    public bool AtAuthenticationPrompt => TerminalPrompt.ShortcutState(buffer) == ShortcutPromptState.Protected;
    public string ShellInput => TerminalPrompt.TryReadCommand(buffer, TerminalCommandHintMode.Linux, out string input) ? input : "";
    public bool CanShowShortcutPreview => !buffer.ApplicationCursor &&
        TerminalPrompt.ShortcutState(buffer) == ShortcutPromptState.Uncertain;

    public bool SubmitAuthentication(string value, bool enter, bool focus = true)
    {
        if (Send == null || string.IsNullOrEmpty(value) || !CommandShortcut.IsSingleLine(value)) return false;
        CancelShortcutSequence(null);
        undo.Clear();
        if (focus) Focus();
        SendAutomationInput(value + (enter ? "\r" : ""));
        return true;
    }

    private bool IsZshPrompt()
    {
        if (!TerminalPrompt.CanInspect(buffer)) return false;
        var row = buffer.GetRow(buffer.HistoryCount + buffer.Y);
        return ZshPrompt.IsMatch(TerminalPrompt.ReadBeforeCursor(row, buffer.X)) &&
            row.Skip(buffer.X).All(cell => !cell.Trailing && string.IsNullOrWhiteSpace(cell.Text));
    }

    public void Feed(string text)
    {
        if (text.Length == 0) return;
        long shift = buffer.Shift;
        bool alternate = buffer.Alternate;
        buffer.Feed(text);
        if (EnableInputUndo && undo.Observe() is { } deletion) SendAutomationInput(deletion);
        ObserveShortcutOutput();
        LinesChanged?.Invoke();
        if (alternate != buffer.Alternate || shift != buffer.Shift) firstSelected = lastSelected = -1;
        scrollback = Math.Min(scrollback, buffer.HistoryCount);
        RevealSerialCursor();
        InvalidateVisual();
    }

    private Size Viewport(Size size) => new(
        Math.Clamp((int)((size.Width - 2 * Padding) / cellWidth), 2, 400),
        Math.Clamp((int)((size.Height - 2 * Padding) / LineHeight), 2, 200));

    protected override Size ArrangeOverride(Size size)
    {
        var viewport = Viewport(size);
        ApplyGrid(serialGrid?.Width ?? (int)viewport.Width, serialGrid?.Height ?? (int)viewport.Height);
        RevealSerialCursor(viewport);
        return size;
    }

    private void ApplyGrid(int columns, int rows)
    {
        if (columns != buffer.Columns || rows != buffer.Rows)
        {
            firstSelected = lastSelected = -1;
            buffer.Resize(columns, rows);
            scrollback = Math.Min(scrollback, buffer.HistoryCount);
            ResizeTerminal?.Invoke(columns, rows);
            LinesChanged?.Invoke();
            InvalidateVisual();
        }
    }

    private void RevealSerialCursor(Size? viewport = null)
    {
        if (!SerialInput || scrollback != 0) return;
        var size = viewport ?? SerialViewportSize;
        int columns = (int)size.Width, rows = (int)size.Height;
        serialColumnOffset = Math.Clamp(Math.Min(buffer.X, Math.Max(serialColumnOffset, buffer.X - columns + 1)),
            0, Math.Max(0, buffer.Columns - columns));
        serialRowOffset = Math.Clamp(Math.Min(buffer.Y, Math.Max(serialRowOffset, buffer.Y - rows + 1)),
            0, Math.Max(0, buffer.Rows - rows));
    }

    public override void Render(DrawingContext context)
    {
        DrawFrame(context, Bounds.Size, screenBackground);
    }

    internal void DrawFrame(DrawingContext context, Size size, IBrush screenFill = null)
    {
        using var clip = context.PushClip(new Rect(size));
        context.FillRectangle(screenFill ?? Background, new Rect(size));
        int first = buffer.HistoryCount - scrollback;
        int rowOffset = SerialInput && scrollback == 0 ? serialRowOffset : 0;
        int columnOffset = SerialInput ? serialColumnOffset : 0;
        var viewport = Viewport(size);
        for (int y = rowOffset; y < Math.Min(buffer.Rows, rowOffset + (int)viewport.Height); y++)
        {
            var row = buffer.GetRow(first + y);
            var emphasis = buffer.Alternate ? null : highlighter.Find(row, row.Length);
            double top = Padding + (y - rowOffset) * LineHeight;
            for (int x = columnOffset; x < Math.Min(row.Length, columnOffset + (int)viewport.Width); x++)
            {
                var cell = row[x];
                var point = new Point(Padding + (x - columnOffset) * cellWidth, top);
                int index = (first + y) * buffer.Columns + x;
                bool highlighted = firstSelected >= 0 && index >= Math.Min(firstSelected, lastSelected) &&
                    index <= Math.Max(firstSelected, lastSelected);
                if (highlighted || cell.Background != TerminalBuffer.DefaultBackground &&
                    (cell.Text != null || cell.Background != 0 || cell.Trailing))
                    context.FillRectangle(highlighted ? Selection : BrushFor(cell.Background, Background), new Rect(point, new Size(cellWidth, LineHeight)));
                if (!cell.Trailing && !string.IsNullOrEmpty(cell.Text))
                {
                    var ink = cell.Foreground == TerminalBuffer.DefaultForeground && emphasis != null &&
                        highlightBrushes.TryGetValue(emphasis[x], out var accent) ? accent : BrushFor(cell.Foreground, Foreground);
                    context.DrawText(Text(cell.Text, ink, cell.Bold || boldText), point);
                    if (cell.Underline) context.DrawLine(new Pen(ink), point + new Point(0, LineHeight - 2), point + new Point(cellWidth, LineHeight - 2));
                }
            }
        }
        if (IsFocused && scrollback == 0 && buffer.CursorVisible)
            context.DrawRectangle(new Pen(Foreground), new Rect(Padding + (buffer.X - columnOffset) * cellWidth,
                Padding + (buffer.Y - rowOffset) * LineHeight, cellWidth, LineHeight - 1));
    }

    private FormattedText Text(string text, IBrush ink, bool isBold) =>
        new(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, isBold ? bold : regular, FontSize, ink);

    private IBrush BrushFor(int value, IBrush fallback)
    {
        if (value < 0) return fallback;
        if (brushes.TryGetValue(value, out var brush)) return brush;
        Color color;
        if (value < Palette.Length) color = Palette[value];
        else if (value < 232)
        {
            int index = value - 16;
            static byte Level(int level) => (byte)(level == 0 ? 0 : 55 + level * 40);
            color = Color.FromRgb(Level(index / 36), Level(index / 6 % 6), Level(index % 6));
        }
        else if (value < 256)
        {
            byte gray = (byte)(8 + (value - 232) * 10);
            color = Color.FromRgb(gray, gray, gray);
        }
        else color = Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
        if (brushes.Count >= 1024) brushes.Clear();
        brush = new SolidColorBrush(color);
        brushes.Add(value, brush);
        return brush;
    }

    protected override void OnGotFocus(GotFocusEventArgs e) { base.OnGotFocus(e); InvalidateVisual(); }
    protected override void OnLostFocus(RoutedEventArgs e) { base.OnLostFocus(e); InvalidateVisual(); }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (e.Delta.Y != 0 && e.KeyModifiers == KeyModifiers.Meta)
        {
            ZoomRequested?.Invoke(Math.Sign(e.Delta.Y));
            e.Handled = true;
            return;
        }
        if (SerialInput && (e.Delta.X != 0 || e.KeyModifiers == KeyModifiers.Shift) && buffer.Columns > SerialViewportSize.Width)
        {
            double delta = e.Delta.X != 0 ? e.Delta.X : e.Delta.Y;
            serialColumnOffset = Math.Clamp(serialColumnOffset + (int)Math.Round(delta * 3), 0,
                buffer.Columns - (int)SerialViewportSize.Width);
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        if (e.Delta.Y != 0 && MouseReporting(e) && ReportMouse(e, e.Delta.Y > 0 ? 64 : 65))
        {
            e.Handled = true;
            return;
        }
        scrollback = Math.Clamp(scrollback + (int)Math.Round(e.Delta.Y * 3), 0, buffer.HistoryCount);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();
        mouseMenuSuppressed = false;
        var properties = e.GetCurrentPoint(this).Properties;
        bool left = properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed;
        if (left && (e.KeyModifiers is KeyModifiers.Meta or KeyModifiers.Control) && OpenLink(e.GetPosition(this)))
        {
            e.Handled = true;
            return;
        }
        if (left && OperatingSystem.IsMacOS() && e.KeyModifiers == KeyModifiers.Control)
        {
            if (!ContextMenu.IsOpen) ContextMenu.Open(this);
            e.Handled = true;
            return;
        }
        int button = properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed => 0, PointerUpdateKind.MiddleButtonPressed => 1,
            PointerUpdateKind.RightButtonPressed => 2, _ => -1
        };
        if (button >= 0 && MouseReporting(e) && ReportMouse(e, button))
        {
            reportedMouseButton = button;
            mouseMenuSuppressed = button == 2;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        if (!left) return;
        firstSelected = lastSelected = CellIndex(e.GetPosition(this));
        if (e.ClickCount == 2)
        {
            var row = buffer.GetRow(firstSelected / buffer.Columns);
            int start = firstSelected % buffer.Columns;
            int end = start;
            bool Word(int index) => row[index].Trailing || !string.IsNullOrWhiteSpace(row[index].Text);
            if (Word(start))
            {
                while (start > 0 && Word(start - 1)) start--;
                while (end + 1 < row.Length && Word(end + 1)) end++;
                lastSelected = firstSelected - firstSelected % buffer.Columns + end;
                firstSelected = firstSelected - firstSelected % buffer.Columns + start;
            }
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        selecting = true;
        e.Pointer.Capture(this);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (MouseReporting(e) && (buffer.MouseMode == 1003 || (buffer.MouseMode == 1002 && reportedMouseButton >= 0)) &&
            ReportMouse(e, reportedMouseButton < 0 ? 3 : reportedMouseButton, motion: true))
        {
            e.Handled = true;
            return;
        }
        if (!selecting) return;
        lastSelected = CellIndex(e.GetPosition(this));
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (reportedMouseButton >= 0)
        {
            ReportMouse(e, reportedMouseButton, release: true);
            reportedMouseButton = -1;
            e.Handled = true;
        }
        selecting = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        selecting = false;
        reportedMouseButton = -1;
    }

    private bool MouseReporting(PointerEventArgs e) => Send != null && !SerialInput && buffer.MouseMode != 0 &&
        scrollback == 0 && (e.KeyModifiers & KeyModifiers.Shift) == 0;

    private bool ReportMouse(PointerEventArgs e, int button, bool release = false, bool motion = false)
    {
        if (Send == null || !InsideGrid(e.GetPosition(this))) return false;
        int cell = CellIndex(e.GetPosition(this));
        int row = cell / buffer.Columns - buffer.HistoryCount + 1, column = cell % buffer.Columns + 1;
        if (row < 1 || row > buffer.Rows) return false;
        if (motion && reportedMouseCell == cell) return true;
        reportedMouseCell = cell;
        if ((e.KeyModifiers & KeyModifiers.Alt) != 0) button |= 8;
        if ((e.KeyModifiers & KeyModifiers.Control) != 0) button |= 16;
        if (motion) button |= 32;
        if (buffer.SgrMouse)
            Send($"\x1b[<{button};{column};{row}{(release ? 'm' : 'M')}");
        else if (row <= 223 && column <= 223)
            Send("\x1b[M" + (char)(32 + (release ? ((button & 28) | 3) : button)) + (char)(32 + column) + (char)(32 + row));
        return true;
    }

    private bool InsideGrid(Point position) =>
        new Rect(Padding, Padding, cellWidth * buffer.Columns, LineHeight * buffer.Rows).Contains(position);

    private string LinkAt(Point position)
    {
        if (!InsideGrid(position)) return null;
        int index = CellIndex(position);
        var row = buffer.GetRow(index / buffer.Columns);
        int clicked = index % buffer.Columns;
        if (row[clicked].Link != null) return row[clicked].Link;
        int offset = 0;
        var text = new StringBuilder();
        for (int column = 0; column < row.Length; column++)
        {
            if (column == clicked) offset = text.Length;
            if (!row[column].Trailing) text.Append(row[column].Text ?? " ");
        }
        foreach (Match match in UrlPattern.Matches(text.ToString()))
        {
            string address = match.Value.TrimEnd('.', ',', ')', ']', '}', ';', '!', '，', '。');
            if (offset < match.Index || offset >= match.Index + address.Length) continue;
            if (address.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) address = "https://" + address;
            return TerminalBuffer.WebLink(address);
        }
        return null;
    }

    private bool OpenLink(Point position)
    {
        if (LinkAt(position) is not { } link) return false;
        try { using var browser = Process.Start(new ProcessStartInfo(link) { UseShellExecute = true }); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        { ShortcutStatus?.Invoke("无法打开链接，请检查默认浏览器。"); }
        return true;
    }

    private int CellIndex(Point point) =>
        (buffer.HistoryCount - scrollback + Math.Clamp((int)((point.Y - Padding) / LineHeight) +
            (SerialInput && scrollback == 0 ? serialRowOffset : 0), 0, buffer.Rows - 1)) *
        buffer.Columns + Math.Clamp((int)((point.X - Padding) / cellWidth) +
            (SerialInput ? serialColumnOffset : 0), 0, buffer.Columns - 1);

    public string Transcript() => ReadSelection(0, (buffer.HistoryCount + buffer.Rows) * buffer.Columns - 1).TrimEnd('\r', '\n');
    public TerminalOutputSnapshot ExportSnapshot() => output.Snapshot(Transcript());
    public void CloseOutput()
    {
        buffer.HistoryDiscarded = null;
        output.Dispose();
    }

    public bool FindOutput(string query, bool older = true)
    {
        if (string.IsNullOrWhiteSpace(query)) return false;
        int rowCount = buffer.HistoryCount + buffer.Rows;
        int start = firstSelected < 0 ? (older ? rowCount - 1 : 0) : firstSelected / buffer.Columns + (older ? -1 : 1);
        for (int offset = 0; offset < rowCount; offset++)
        {
            int row = (start + (older ? -offset : offset) + rowCount) % rowCount;
            var cells = buffer.GetRow(row);
            string line = TerminalPrompt.ReadBeforeCursor(cells, cells.Length);
            int match = line.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
            if (match < 0) continue;
            int column = 0, length = 0;
            for (; column < cells.Length && length < match; column++)
                if (!cells[column].Trailing) length += (cells[column].Text ?? " ").Length;
            firstSelected = row * buffer.Columns + column;
            for (; column < cells.Length && length < match + query.Length; column++)
                if (!cells[column].Trailing) length += (cells[column].Text ?? " ").Length;
            lastSelected = row * buffer.Columns + Math.Max(column - 1, firstSelected % buffer.Columns);
            scrollback = Math.Clamp(buffer.HistoryCount - row + buffer.Rows / 2, 0, buffer.HistoryCount);
            InvalidateVisual();
            return true;
        }
        return false;
    }

    private string ReadSelection(int start, int end)
    {
        var text = new StringBuilder();
        for (int row = start / buffer.Columns; row <= end / buffer.Columns; row++)
        {
            int from = row == start / buffer.Columns ? start % buffer.Columns : 0;
            int to = row == end / buffer.Columns ? end % buffer.Columns : buffer.Columns - 1;
            var line = buffer.GetRow(row);
            var segment = new StringBuilder();
            for (int x = from; x <= to; x++)
                if (!line[x].Trailing) segment.Append(line[x].Text ?? " ");
            text.Append(segment.ToString().TrimEnd());
            if (row != end / buffer.Columns && !buffer.ContinuesOnNextRow(line)) text.AppendLine();
        }
        return text.ToString();
    }

    private async Task Copy()
    {
        if (firstSelected < 0) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard != null)
            await clipboard.SetTextAsync(ReadSelection(Math.Min(firstSelected, lastSelected), Math.Max(firstSelected, lastSelected)));
    }

    public async Task<bool> CopyAll()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        string text = Transcript();
        if (clipboard == null || text.Length == 0) return false;
        await clipboard.SetTextAsync(text);
        return true;
    }

    public void ClearScreen()
    {
        CancelShortcutSequence(null);
        undo.Clear();
        if (!buffer.Alternate) buffer.PreserveScreen();
        Feed("\x1b[3J\x1b[2J\x1b[H");
        firstSelected = lastSelected = -1;
        scrollback = 0;
    }

    public void ReturnToLocalMode()
    {
        CancelShortcutSequence(null);
        undo.Clear();
        buffer.ResetModesForReconnect();
        if (!buffer.Alternate) buffer.PreserveScreen();
        scrollback = 0;
    }

    private async Task Paste()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null) return;
        string text = await clipboard.TryGetTextAsync();
        if (string.IsNullOrEmpty(text)) return;
        if (SerialInput || !buffer.BracketedPaste) text = text.Replace("\r\n", "\n").Replace('\n', '\r');
        SendInput(buffer.BracketedPaste ? "\x1b[200~" + text + "\x1b[201~" : text, SerialInput);
    }

    public void SendInput(string text, bool paste = false)
    {
        ObserveShortcutInput(text);
        if (EnableInputUndo) undo.Record(text);
        SendAutomationInput(text, paste);
    }

    private bool UndoInput()
    {
        if (!EnableInputUndo || !undo.Request(out var deletion)) return false;
        if (deletion != null) SendAutomationInput(deletion);
        return true;
    }

    private void SendAutomationInput(string text, bool paste = false)
    {
        firstSelected = lastSelected = -1;
        scrollback = 0;
        (paste ? SerialPaste ?? Send : Send)?.Invoke(text);
        InvalidateVisual();
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.Text)) SendInput(e.Text);
        e.Handled = true;
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        KeyModifiers command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.KeyModifiers == KeyModifiers.Shift && e.Key is Key.PageUp or Key.PageDown)
        {
            scrollback = Math.Clamp(scrollback + (e.Key == Key.PageUp ? Rows : -Rows), 0, buffer.HistoryCount);
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        if (OperatingSystem.IsMacOS() && e.KeyModifiers == command && e.Key == Key.A)
        {
            SelectAllOutput();
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers == command && e.Key == Key.Z && UndoInput())
        {
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers == command && e.Key is Key.C or Key.V)
        {
            e.Handled = true;
            if (e.Key == Key.C) await Copy();
            else await Paste();
            return;
        }
        if (e.KeyModifiers == KeyModifiers.Control && e.Key >= Key.A && e.Key <= Key.Z)
        {
            SendInput(((char)(e.Key - Key.A + 1)).ToString());
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None) return;
        string cursor = buffer.ApplicationCursor ? "\x1bO" : "\x1b[";
        string input = e.Key switch
        {
            Key.Enter => "\r", Key.Tab => "\t", Key.Escape => "\x1b", Key.Back => "\x7f",
            Key.Up => cursor + "A", Key.Down => cursor + "B", Key.Right => cursor + "C", Key.Left => cursor + "D",
            Key.Home => cursor + "H", Key.End => cursor + "F", Key.Delete => "\x1b[3~", Key.Insert => "\x1b[2~",
            Key.PageUp => "\x1b[5~", Key.PageDown => "\x1b[6~", Key.F1 => "\x1bOP", Key.F2 => "\x1bOQ",
            Key.F3 => "\x1bOR", Key.F4 => "\x1bOS", Key.F5 => "\x1b[15~", Key.F6 => "\x1b[17~",
            Key.F7 => "\x1b[18~", Key.F8 => "\x1b[19~", Key.F9 => "\x1b[20~", Key.F10 => "\x1b[21~",
            Key.F11 => "\x1b[23~", Key.F12 => "\x1b[24~", _ => null
        };
        if (input == null) return;
        SendInput(input);
        e.Handled = true;
    }
}

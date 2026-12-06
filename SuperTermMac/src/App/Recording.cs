using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

namespace SuperTerm;

internal sealed partial class MainWindow
{
    private Recording recording;
    private TerminalVideo pendingRecording;
    private Button recordButton;
    private bool recordingDialog;
    private bool allowRecordingClose, confirmRecordingClose;

    private Button RecordingButton()
    {
        recordButton = Button("●", ToggleRecording);
        recordButton.Foreground = Brushes.IndianRed;
        ToolTip.SetTip(recordButton, "录制终端操作");
        Avalonia.Automation.AutomationProperties.SetName(recordButton, "录制终端操作");
        return recordButton;
    }

    private void ToggleRecording() => SafeAsync(async () =>
    {
        if (recordingDialog) return;
        recordingDialog = true;
        try
        {
            if (recording != null || pendingRecording != null)
            {
                await SaveRecording();
                return;
            }
            var (mode, selected) = await ChooseRecordingOptions();
            if (mode < 0) return;
            Control visual = this;
            Rect region = new(ClientSize);
            if (mode == 0)
            {
                var panels = selected.Select(tab => surfaces.GetValueOrDefault(tab)).OfType<TerminalSurface>().ToArray();
                if (panels.Length == 0) return;
                var scene = new RecordingScene(panels);
                scene.Measure(region.Size);
                scene.Arrange(region);
                visual = scene;
            }
            else if (mode == 2)
            {
                var area = await PickRecordingRegion(workspaceLayout);
                if (area == null) return;
                var origin = workspaceLayout.TranslatePoint(area.Value.Position, this);
                if (origin == null) return;
                region = new Rect(origin.Value, area.Value.Size).Intersect(new Rect(ClientSize));
                if (region.Width < 1 || region.Height < 1) return;
            }
            recording = new Recording(visual, region);
            recordButton.Content = "■";
            ToolTip.SetTip(recordButton, "停止录制");
            status.Text = "正在录制";
        }
        finally { recordingDialog = false; }
    });

    private TabItem[] VisibleRecordingTabs() => TerminalTabs().Where(tab =>
        surfaces[tab].GetVisualRoot() == this && surfaces[tab].IsEffectivelyVisible).ToArray();

    private async Task<(int Mode, TabItem[] Tabs)> ChooseRecordingOptions()
    {
        var available = VisibleRecordingTabs();
        var select = Choices(new[] { "录制所选终端", "整个 SuperTerm 界面", "框选 SuperTerm 区域" },
            available.Length == 0 ? 1 : 0);
        var list = new StackPanel { Spacing = 4 };
        var choices = available.Select(tab => new CheckBox
        {
            Content = new TextBlock { Text = $"{tabs.Items.IndexOf(tab) + 1} · {TabTitle(tab)}", TextWrapping = TextWrapping.Wrap },
            IsChecked = true
        }).ToArray();
        foreach (var choice in choices) list.Children.Add(choice);
        var selection = new ScrollViewer { MaxHeight = 210, Content = list, IsVisible = available.Length > 0 };
        var guidance = new TextBlock { Text = "录制终端时默认选中当前显示的终端。", TextWrapping = TextWrapping.Wrap };
        var dialog = Dialog("录制终端操作", guidance, ProfileRow("录制范围", select), selection);
        (int Mode, TabItem[] Tabs) result = (-1, []);
        AddDialogActions(dialog, "确定", () =>
        {
            result = (select.SelectedIndex, available.Where((_, index) => choices[index].IsChecked == true).ToArray());
            dialog.Close();
        });
        var confirm = ((StackPanel)((StackPanel)dialog.Content).Children[^1]).Children.OfType<Button>().Last();
        void Update()
        {
            selection.IsEnabled = select.SelectedIndex == 0;
            confirm.IsEnabled = select.SelectedIndex != 0 || choices.Any(choice => choice.IsChecked == true);
        }
        select.SelectionChanged += (_, _) => Update();
        foreach (var choice in choices) choice.IsCheckedChanged += (_, _) => Update();
        Update();
        await dialog.ShowDialog(this);
        return result;
    }

    private async Task<bool> SaveRecording()
    {
        if (recording is { } active)
        {
            recording = null;
            recordButton.Content = "●";
            ToolTip.SetTip(recordButton, "录制终端操作");
            pendingRecording = await active.Stop();
        }
        if (pendingRecording == null) return true;
        recordButton.Content = WorkspaceStyle.Icon(WorkspaceStyle.Download);
        ToolTip.SetTip(recordButton, "保存尚未导出的录制");
        var directory = preferences.RecordingDirectory;
        if (!Directory.Exists(directory))
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "选择录制存放目录" });
            directory = folders.FirstOrDefault()?.TryGetLocalPath();
            if (directory == null) { status.Text = "录制已保留，点击保存图标可重新选择目录。"; return false; }
        }
        string name = "SuperTerm录制_" + TimeStamp();
        string path = Path.Combine(directory, name + ".avi");
        for (int suffix = 1; File.Exists(path); suffix++) path = Path.Combine(directory, name + $"（{suffix}）.avi");
        var video = pendingRecording;
        await Task.Run(() => video.Save(path));
        video.Dispose();
        pendingRecording = null;
        recordButton.Content = "●";
        ToolTip.SetTip(recordButton, "录制终端操作");
        status.Text = "已保存 " + Path.GetFileName(path);
        if (IsMac && preferences.OpenCaptureFolderAfterSave) OpenWithMac(directory);
        return true;
    }

    private void ConfirmCloseDuringRecording(object sender, WindowClosingEventArgs args)
    {
        if (allowRecordingClose) return;
        if (recordingDialog || confirmRecordingClose) { args.Cancel = true; return; }
        if (recording == null && pendingRecording == null) return;
        args.Cancel = true;
        confirmRecordingClose = true;
        SafeAsync(async () =>
        {
            try
            {
                var dialog = Dialog("录制尚未保存", new TextBlock { Text = "请选择保存录制、放弃录制或返回终端。" });
                int result = 0;
                var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
                buttons.Children.Add(Button("返回终端", dialog.Close));
                buttons.Children.Add(Button("放弃录制", () => { result = 1; dialog.Close(); }));
                buttons.Children.Add(Button("保存后关闭", () => { result = 2; dialog.Close(); }));
                ((StackPanel)dialog.Content).Children.Add(buttons);
                await dialog.ShowDialog(this);
                if (result == 0) return;
                if (result == 2)
                {
                    if (!await SaveRecording()) return;
                }
                else
                {
                    pendingRecording?.Dispose();
                    pendingRecording = null;
                    var active = recording;
                    recording = null;
                    if (active != null)
                    {
                        try { using var discarded = await active.Stop(); }
                        catch (Exception error) { AppDiagnostics.Write("结束已放弃的录制", error); }
                    }
                }
                allowRecordingClose = true;
                Close();
            }
            finally { confirmRecordingClose = false; }
        });
    }

    private async Task<Rect?> PickRecordingRegion(Grid root)
    {
        var overlay = new Canvas { Background = new SolidColorBrush(Color.FromArgb(70, 15, 22, 31)), Cursor = new Cursor(StandardCursorType.Cross) };
        var frame = new Border { BorderBrush = Brushes.DeepSkyBlue, BorderThickness = new Thickness(2),
            Background = new SolidColorBrush(Color.FromArgb(30, 70, 150, 245)), IsHitTestVisible = false };
        overlay.Children.Add(frame);
        var answer = new TaskCompletionSource<Rect?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Point? start = null;
        Rect region = default;
        void Update(Point current)
        {
            if (start is not { } first) return;
            double x = Math.Clamp(current.X, 0, overlay.Bounds.Width), y = Math.Clamp(current.Y, 0, overlay.Bounds.Height);
            region = new Rect(Math.Min(x, first.X), Math.Min(y, first.Y), Math.Abs(x - first.X), Math.Abs(y - first.Y));
            Canvas.SetLeft(frame, region.X);
            Canvas.SetTop(frame, region.Y);
            frame.Width = region.Width;
            frame.Height = region.Height;
        }
        overlay.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(overlay).Properties.IsLeftButtonPressed) return;
            start = e.GetPosition(overlay);
            e.Pointer.Capture(overlay);
            e.Handled = true;
        };
        overlay.PointerMoved += (_, e) => Update(e.GetPosition(overlay));
        overlay.PointerReleased += (_, e) =>
        {
            if (start == null) return;
            Update(e.GetPosition(overlay));
            answer.TrySetResult(region.Width >= 32 && region.Height >= 32 ? region : null);
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        void Cancel(object _, KeyEventArgs e) { if (e.Key == Key.Escape) { answer.TrySetResult(null); e.Handled = true; } }
        void Closing(object _, EventArgs e) => answer.TrySetResult(null);
        AddHandler(KeyDownEvent, Cancel, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Closed += Closing;
        Grid.SetRowSpan(overlay, root.RowDefinitions.Count);
        root.Children.Add(overlay);
        try { return await answer.Task; }
        finally { root.Children.Remove(overlay); RemoveHandler(KeyDownEvent, Cancel); Closed -= Closing; }
    }

    private sealed class RecordingScene(TerminalSurface[] terminals) : Control
    {
        public override void Render(DrawingContext context)
        {
            int columns = Math.Min(2, terminals.Length);
            int rows = (terminals.Length + columns - 1) / columns;
            var cell = new Size(Bounds.Width / columns, Bounds.Height / rows);
            for (int index = 0; index < terminals.Length; index++)
            {
                using var move = context.PushTransform(Matrix.CreateTranslation(index % columns * cell.Width, index / columns * cell.Height));
                terminals[index].DrawFrame(context, cell);
            }
        }
    }

    private sealed class Recording
    {
        private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
        private readonly Channel<(byte[] Pixels, int Index)> frames = Channel.CreateBounded<(byte[], int)>(1);
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Task<TerminalVideo> encode;
        private readonly PixelSize output;
        private readonly PixelRect crop;
        private readonly double scale;
        private readonly Control visual;
        private Exception failed;

        public Recording(Control visual, Rect region)
        {
            this.visual = visual;
            scale = Math.Min(1, Math.Min(1280 / Math.Max(1, visual.Bounds.Width), 800 / Math.Max(1, visual.Bounds.Height)));
            output = new PixelSize(Math.Max(1, (int)(region.Width * scale)), Math.Max(1, (int)(region.Height * scale)));
            crop = new PixelRect((int)(region.X * scale), (int)(region.Y * scale), output.Width, output.Height);
            encode = Task.Run(Encode);
            timer.Tick += (_, _) => Capture();
            Capture();
            if (failed == null) timer.Start();
        }

        private int FrameIndex => (int)(clock.Elapsed.TotalSeconds * TerminalVideo.FramesPerSecond);

        private void Capture()
        {
            if (frames.Reader.Count != 0) return;
            try
            {
                var size = new PixelSize(Math.Max(crop.Right, (int)Math.Ceiling(visual.Bounds.Width * scale)),
                    Math.Max(crop.Bottom, (int)Math.Ceiling(visual.Bounds.Height * scale)));
                using var image = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
                image.Render(visual);
                byte[] pixels = new byte[output.Width * output.Height * 4];
                var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try { image.CopyPixels(crop, pinned.AddrOfPinnedObject(), pixels.Length, output.Width * 4); }
                finally { pinned.Free(); }
                frames.Writer.TryWrite((pixels, FrameIndex));
            }
            catch (Exception error) { failed = error; timer.Stop(); }
        }

        private async Task<TerminalVideo> Encode()
        {
            var video = new TerminalVideo(new System.Drawing.Size(output.Width, output.Height));
            try
            {
                var format = new SKImageInfo(output.Width, output.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                await foreach (var frame in frames.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    var pinned = GCHandle.Alloc(frame.Pixels, GCHandleType.Pinned);
                    try
                    {
                        using var image = SKImage.FromPixelCopy(format, pinned.AddrOfPinnedObject());
                        using var compressed = image.Encode(SKEncodedImageFormat.Jpeg, 78);
                        if (!video.AddFrame(compressed.ToArray(), frame.Index)) break;
                    }
                    finally { pinned.Free(); }
                }
                video.Complete(FrameIndex + 1);
                return video;
            }
            catch { video.Dispose(); throw; }
        }

        public async Task<TerminalVideo> Stop()
        {
            timer.Stop();
            clock.Stop();
            frames.Writer.TryComplete();
            var saved = await encode.ConfigureAwait(false);
            if (failed == null) return saved;
            saved.Dispose();
            throw failed;
        }
    }
}

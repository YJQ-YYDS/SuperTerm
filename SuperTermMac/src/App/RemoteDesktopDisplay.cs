using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace SuperTerm;

internal sealed partial class RemoteDesktopWindow
{
    private static readonly PixelSize[] DesktopSizes =
    [
        default, new(1280, 720), new(1600, 900), new(1920, 1080), new(2560, 1440), new(3840, 2160)
    ];
    private static readonly int[] ZoomLevels = [0, 50, 75, 100, 125, 150, 200, 250, 300];
    private static readonly int[] FrameRates = [0, 15, 30, 60];
    private readonly ScrollViewer viewport = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch
    };
    private PixelSize fixedResolution;
    private int zoomPercent, qualityMode, frameRate, slowSamples, fastSamples;
    private bool limitedBandwidth;
    private Window displaySettings;

    private PixelSize RequestedSize()
    {
        if (fixedResolution.Width != 0) return fixedResolution;
        double width = Math.Max(screen.Bounds.Width, 640);
        double height = Math.Max(screen.Bounds.Height, 360);
        bool limited = qualityMode == 1 || (qualityMode == 0 && limitedBandwidth);
        double scale = Math.Min(1, Math.Min((limited ? 1920 : 4096) / width, (limited ? 1080 : 2160) / height));
        return new PixelSize(Math.Max(320, (int)(width * scale) & ~1), Math.Max(240, (int)(height * scale) & ~1));
    }

    private void ResizeSoon()
    {
        resize.Stop();
        if (connected) resize.Start();
    }

    private void UpdateNetworkQuality(uint latency, uint? bandwidth)
    {
        if (latency >= 160 || bandwidth is > 0 and < 3_000)
        {
            slowSamples = Math.Min(2, slowSamples + 1);
            fastSamples = 0;
            if (slowSamples < 2 || limitedBandwidth) return;
            limitedBandwidth = true;
        }
        else if (latency <= 100 && (bandwidth is null or 0 or >= 5_000))
        {
            fastSamples = Math.Min(3, fastSamples + 1);
            slowSamples = 0;
            if (fastSamples < 3 || !limitedBandwidth) return;
            limitedBandwidth = false;
        }
        else
        {
            slowSamples = fastSamples = 0;
            return;
        }
        if (qualityMode == 0) ApplyDisplay();
    }

    private void ApplyDisplay()
    {
        UpdateZoom();
        int frames = frameRate;
        if (frames == 0) frames = qualityMode == 1 || (qualityMode == 0 && limitedBandwidth) ? 15 : 30;
        render.Interval = TimeSpan.FromSeconds(1d / frames);
        ResizeSoon();
    }

    private void ResetNetworkQuality()
    {
        slowSamples = fastSamples = 0;
        limitedBandwidth = false;
        ApplyDisplay();
    }

    private void UpdateZoom()
    {
        bool fixedZoom = zoomPercent > 0 && bitmap != null;
        double scale = zoomPercent / 100d;
        desktop.Width = fixedZoom ? bitmap.PixelSize.Width * scale : double.NaN;
        desktop.Height = fixedZoom ? bitmap.PixelSize.Height * scale : double.NaN;
        desktop.HorizontalAlignment = fixedZoom ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        desktop.VerticalAlignment = fixedZoom ? VerticalAlignment.Center : VerticalAlignment.Stretch;
        viewport.HorizontalScrollBarVisibility = viewport.VerticalScrollBarVisibility =
            fixedZoom ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
    }

    private void ShowDisplaySettings()
    {
        if (displaySettings != null) { displaySettings.Activate(); return; }
        var window = new Window
        {
            Title = "远程桌面显示设置", Width = 485, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var windowSize = Choice(["保持当前大小", "1024 × 720", "1280 × 900", "1600 × 1000", "最大化"], 0);
        int preset = Array.IndexOf(DesktopSizes, fixedResolution);
        var resolution = Choice(["跟随窗口", "1280 × 720", "1600 × 900", "1920 × 1080", "2560 × 1440", "3840 × 2160", "自定义"],
            preset < 0 ? DesktopSizes.Length : preset);
        var width = new NumericUpDown { Minimum = 320, Maximum = 4096, Increment = 2,
            Value = fixedResolution.Width == 0 ? 1920 : fixedResolution.Width };
        var height = new NumericUpDown { Minimum = 240, Maximum = 2160, Increment = 2,
            Value = fixedResolution.Height == 0 ? 1080 : fixedResolution.Height };
        var custom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 8 };
        custom.Children.Add(width);
        Grid.SetColumn(height, 1);
        custom.Children.Add(height);
        custom.IsEnabled = preset < 0;
        resolution.SelectionChanged += (_, _) => custom.IsEnabled = resolution.SelectedIndex == DesktopSizes.Length;
        var zoom = Choice(ZoomLevels.Select(value => value == 0 ? "自动等比缩放" : $"{value}%").ToArray(),
            Array.IndexOf(ZoomLevels, zoomPercent));
        var quality = Choice(["网络自适应", "流畅优先", "画质优先"], qualityMode);
        var rate = Choice(FrameRates.Select(value => value == 0 ? "自动" : $"{value} fps").ToArray(),
            Array.IndexOf(FrameRates, frameRate));
        var note = new TextBlock
        {
            Text = "帧率上限用于本机显示。远程编码帧率与码率由服务器决定。",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.75, FontSize = 12
        };
        var apply = new Button { Content = "应用", IsDefault = true };
        var cancel = new Button { Content = "取消", IsCancel = true };
        cancel.Click += (_, _) => window.Close();
        apply.Click += (_, _) =>
        {
            fixedResolution = custom.IsEnabled
                ? new PixelSize((int)(width.Value ?? 1920) & ~1, (int)(height.Value ?? 1080))
                : DesktopSizes[resolution.SelectedIndex];
            zoomPercent = ZoomLevels[zoom.SelectedIndex];
            qualityMode = quality.SelectedIndex;
            frameRate = FrameRates[rate.SelectedIndex];
            if (windowSize.SelectedIndex == 4) WindowState = WindowState.Maximized;
            else if (windowSize.SelectedIndex > 0)
            {
                WindowState = WindowState.Normal;
                int index = windowSize.SelectedIndex - 1;
                var workArea = Screens.ScreenFromWindow(this)?.WorkingArea;
                Width = Math.Min(new[] { 1024, 1280, 1600 }[index], (workArea?.Width ?? 1600) / RenderScaling);
                Height = Math.Min(new[] { 720, 900, 1000 }[index], (workArea?.Height ?? 1000) / RenderScaling);
            }
            ApplyDisplay();
            window.Close();
            desktop.Focus();
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(apply);
        var panel = new StackPanel { Margin = new Thickness(18), Spacing = 9 };
        foreach (var row in new[]
        {
            Row("窗口大小", windowSize), Row("远程分辨率", resolution), Row("自定义宽 × 高", custom),
            Row("显示比例", zoom), Row("画质", quality), Row("显示帧率上限", rate)
        }) panel.Children.Add(row);
        panel.Children.Add(note);
        panel.Children.Add(buttons);
        window.Content = panel;
        displaySettings = window;
        window.Closed += (_, _) => displaySettings = null;
        window.Show(this);

        static ComboBox Choice(string[] choices, int index) => new()
        {
            ItemsSource = choices, SelectedIndex = index, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        static Grid Row(string title, Control field)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("124,*") };
            row.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(field, 1);
            row.Children.Add(field);
            return row;
        }
    }
}

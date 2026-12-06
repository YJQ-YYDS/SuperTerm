using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;

namespace SuperTerm;

internal enum WindowPreset { System, Light, Dark, MistBlue, JadeGlass, Monochrome, FrostedMonochrome, TransparentMonochrome }

internal static class WorkspaceStyle
{
    private sealed record Palette(string Window, string Sidebar, string Button, string Border, string Text,
        string Muted, string Accent, string Selection, string Glow = null);

    private static readonly Palette Light = new("#F6F7F9", "#EBEDF1", "#FFFFFF", "#D7DAE0", "#38414D", "#535D6B", "#0968CD", "#E6F0FD");
    private static readonly Palette Dark = new("#202124", "#292A2E", "#303136", "#45464B", "#E6E8EE", "#BEC2CB", "#1668B9", "#293950");
    private static readonly Palette MistBlue = new("#ECF7FC", "#DDEFF8", "#F5FBFE", "#B7D4E5", "#17354B", "#456279", "#22618F", "#CBE7F6", "#CAEAF9");
    private static readonly Palette JadeGlass = new("#EDF9F4", "#DEF1EA", "#F5FCF9", "#B5D9CD", "#183D37", "#41665E", "#236D60", "#C5E9DF", "#C5EDE3");
    private static readonly Palette Monochrome = new("#FCFCFC", "#F2F2F2", "#FEFEFE", "#D8D8D8", "#171717", "#565656", "#111111", "#E3E3E3");
    private static readonly Palette Frosted = new("#F0F1F2", "#E5E7E9", "#F7F8F9", "#C7C9CC", "#202123", "#505255", "#262729", "#D9DBDD", "#D3D6D9");
    private static readonly Palette Transparent = new("#FAFAFA", "#EFEFEF", "#FDFDFD", "#CCCCCC", "#151515", "#4D4D4D", "#101010", "#DEDEDE");
    private static WindowPreset preset;
    internal const byte TransparentAlpha = 213;
    internal static bool IsTransparent => preset == WindowPreset.TransparentMonochrome;
    private static readonly IReadOnlyList<WindowTransparencyLevel> TransparentHint = new[] { WindowTransparencyLevel.Transparent };
    private static readonly IReadOnlyList<WindowTransparencyLevel> OpaqueHint = new[] { WindowTransparencyLevel.None };

    internal static readonly string[] PresetNames =
        { "跟随系统", "浅色", "深色", "雾蓝 · Mist Blue", "青玉 · Jade Glass", "极简黑白", "黑白磨砂", "黑白透明" };

    internal static void SelectPreset(WindowPreset choice)
    {
        preset = choice;
        if (Application.Current is not { } app) return;
        app.RequestedThemeVariant = choice switch
        {
            WindowPreset.System => OperatingSystem.IsMacOS() ? ThemeVariant.Default : ThemeVariant.Dark,
            WindowPreset.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Light
        };
        if (app.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            foreach (var window in desktop.Windows.ToArray())
            {
                if (window is MainWindow main) main.ApplyAppearance();
                else if (window.Classes.Contains("workspace-themed"))
                    Update(window, window.ActualThemeVariant == ThemeVariant.Dark);
            }
    }

    private static Palette Colors(bool dark) => preset switch
    {
        WindowPreset.MistBlue => MistBlue,
        WindowPreset.JadeGlass => JadeGlass,
        WindowPreset.Monochrome => Monochrome,
        WindowPreset.FrostedMonochrome => Frosted,
        WindowPreset.TransparentMonochrome => Transparent,
        _ => dark ? Dark : Light
    };

    public const string Plus = "M 8,3 L 8,13 M 3,8 L 13,8";
    public const string Terminal = "M 2,3 L 14,3 L 14,13 L 2,13 Z M 4,6 L 6,8 L 4,10 M 8,10 L 12,10";
    public const string Folder = "M 2,5 L 6,5 L 7.5,7 L 14,7 L 14,13 L 2,13 Z";
    public const string More = "M 3,8 L 3.2,8 M 8,8 L 8.2,8 M 13,8 L 13.2,8";
    public const string Search = "M 11,7 A 4,4 0 1 1 3,7 A 4,4 0 1 1 11,7 M 10,10 L 14,14";
    public const string Download = "M 8,2 L 8,9 M 5,6 L 8,9 L 11,6 M 3,10 L 3,13 L 13,13 L 13,10";
    public const string Close = "M 4,4 L 12,12 M 12,4 L 4,12";
    public const string Bolt = "M 9,2 L 4,9 L 8,9 L 7,14 L 12,7 L 8,7 Z";
    public const string ChevronDown = "M 4,6 L 8,10 L 12,6";
    public const string ChevronUp = "M 4,10 L 8,6 L 12,10";
    public const string Refresh = "M 13,4 L 13,8 L 9,8 M 13,8 A 5,5 0 1 0 12,12";
    public const string Screen = "M 2,3 L 14,3 L 14,11 L 2,11 Z M 8,11 L 8,13 M 5,13 L 11,13";
    public const string Network = "M 8,2 L 8,7 M 3,7 L 13,7 M 3,7 L 3,12 M 13,7 L 13,12 M 1,12 L 5,12 M 11,12 L 15,12";
    public const string Console = "M 3,4 L 13,4 L 13,11 L 3,11 Z M 5,7 L 5,8 M 8,7 L 8,8 M 11,7 L 11,8 M 8,11 L 8,14";

    public static Control Icon(string path)
    {
        var icon = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(path),
            StrokeThickness = 1.4,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Width = 16,
            Height = 16,
            VerticalAlignment = VerticalAlignment.Center
        };
        icon.Classes.Add("workspace-icon");
        return icon;
    }

    public static Control ProtocolIcon(SessionProfile profile)
    {
        var (geometry, color) = profile == null ? (Terminal, "#64748B") :
            profile.IsSerial ? (Console, "#C48928") : profile.Protocol switch
            {
                NetworkProtocol.Ssh => (Terminal, "#159277"),
                NetworkProtocol.Telnet => (Network, "#936BC4"),
                NetworkProtocol.Sftp => (Folder, "#3A88C9"),
                NetworkProtocol.Ftp => (Folder, "#C48928"),
                NetworkProtocol.Scp => (Folder, "#6470C8"),
                NetworkProtocol.Rdp => (Screen, "#3479C4"),
                _ => (Terminal, "#64748B")
            };
        var icon = (Avalonia.Controls.Shapes.Path)Icon(geometry);
        icon.Stroke = Brush(color);
        return icon;
    }

    public static void Install(Window window)
    {
        window.Classes.Add("workspace-themed");
        var styles = window.Styles;
        styles.Add(new Style(x => x.OfType<Button>().Class("workspace"))
        {
            Setters =
            {
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(7)),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(1)),
                new Setter(TemplatedControl.BorderBrushProperty, new DynamicResourceExtension("WorkspaceBorder")),
                new Setter(TemplatedControl.BackgroundProperty, new DynamicResourceExtension("WorkspaceButton")),
                new Setter(TemplatedControl.ForegroundProperty, new DynamicResourceExtension("WorkspaceIcon")),
                new Setter(TemplatedControl.FontSizeProperty, 13d),
                new Setter(Layoutable.MinHeightProperty, 30d),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(10, 4)),
                new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Center),
                new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center)
            }
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("workspace").Class("icon"))
        {
            Setters =
            {
                new Setter(Layoutable.WidthProperty, 30d),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(5))
            }
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("workspace").Class("compact-toolbar"))
        {
            Setters =
            {
                new Setter(Layoutable.MinHeightProperty, 26d),
                new Setter(TemplatedControl.FontSizeProperty, 12d),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(8, 2))
            }
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("compact-toolbar").Class("icon"))
        {
            Setters =
            {
                new Setter(Layoutable.WidthProperty, 26d),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(4, 2))
            }
        });
        styles.Add(new Style(x => x.OfType<Avalonia.Controls.Shapes.Path>().Class("workspace-icon"))
        {
            Setters = { new Setter(Avalonia.Controls.Shapes.Shape.StrokeProperty, new DynamicResourceExtension("WorkspaceIcon")) }
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("workspace").Class("primary"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, new DynamicResourceExtension("WorkspaceAccent")),
                new Setter(TemplatedControl.BorderBrushProperty, new DynamicResourceExtension("WorkspaceAccent")),
                new Setter(TemplatedControl.ForegroundProperty, Brushes.White),
                new Setter(TemplatedControl.FontWeightProperty, FontWeight.SemiBold)
            }
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("workspace").Class("shortcut-folder"))
        {
            Setters = { new Setter(TemplatedControl.BackgroundProperty, new DynamicResourceExtension("WorkspaceFolder")) }
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("workspace").Class(":pointerover")
            .Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
        {
            Setters = { new Setter(Visual.OpacityProperty, 0.85d) }
        });
        styles.Add(new Style(x => x.OfType<Button>().Class("tab-close"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(4)),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(2)),
                new Setter(Layoutable.MinHeightProperty, 20d),
                new Setter(Layoutable.MinWidthProperty, 20d)
            }
        });
        styles.Add(new Style(x => x.OfType<TextBox>().Class("workspace-input"))
        {
            Setters =
            {
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(7)),
                new Setter(TemplatedControl.BorderBrushProperty, new DynamicResourceExtension("WorkspaceBorder")),
                new Setter(TemplatedControl.BackgroundProperty, new DynamicResourceExtension("WorkspaceButton")),
                new Setter(TemplatedControl.FontSizeProperty, 13d),
                new Setter(Layoutable.MinHeightProperty, 30d),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(9, 4))
            }
        });
    }

    public static void Update(Window window, bool dark)
    {
        var colors = Colors(dark);
        bool transparent = IsTransparent;
        window.Resources["WorkspaceButton"] = SurfaceBrush(colors.Button, 135);
        window.Resources["WorkspaceBorder"] = Brush(colors.Border);
        window.Resources["WorkspaceIcon"] = Brush(colors.Text);
        window.Resources["WorkspaceAccent"] = Brush(colors.Accent);
        window.Resources["WorkspaceFolder"] = SurfaceBrush(colors.Selection, 145);
        // Avalonia's macOS backend can reset to opaque if it receives the same transparency request twice.
        var hint = transparent ? TransparentHint : OpaqueHint;
        if (!ReferenceEquals(window.TransparencyLevelHint, hint)) window.TransparencyLevelHint = hint;
        if (transparent)
        {
            Color surface = Color.Parse(colors.Window);
            var fill = new SolidColorBrush(Color.FromArgb(TransparentAlpha, surface.R, surface.G, surface.B));
            if (window is MainWindow main)
            {
                window.Background = Brushes.Transparent;
                main.SetTransparentBackdrop(fill);
            }
            else window.Background = fill;
        }
        else if (colors.Glow != null)
        {
            window.Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Color.Parse(colors.Glow), 0), new(Color.Parse(colors.Window), .57),
                    new(Color.Parse(colors.Window), 1)
                }
            };
        }
        else if (window is MainWindow || preset >= WindowPreset.MistBlue)
            window.Background = Brush(colors.Window);
        else
            window.ClearValue(TemplatedControl.BackgroundProperty);
        if (!transparent && window is MainWindow opaqueMain) opaqueMain.SetTransparentBackdrop(null);
    }

    internal static IBrush Sidebar(bool dark) => SurfaceBrush(Colors(dark).Sidebar, 115);
    internal static IBrush Border(bool dark) => Brush(Colors(dark).Border);
    internal static IBrush Muted(bool dark) => Brush(Colors(dark).Muted);
    internal static IBrush SelectedTab(bool dark) => SurfaceBrush(preset >= WindowPreset.MistBlue ? Colors(dark).Selection : Colors(dark).Button, 145);
    internal static IBrush TabBorder(bool dark) => Brush(preset >= WindowPreset.MistBlue ? Colors(dark).Accent : dark ? "#64ACFF" : "#086BCD");

    public static IBrush Brush(string color) => new SolidColorBrush(Color.Parse(color));

    private static IBrush SurfaceBrush(string color, byte alpha)
    {
        var tint = Color.Parse(color);
        return new SolidColorBrush(IsTransparent ? Color.FromArgb(alpha, tint.R, tint.G, tint.B) : tint);
    }
}

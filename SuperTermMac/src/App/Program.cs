using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace SuperTerm;

internal static class Program
{
    internal const string DisplayName = "SuperTerm";
    internal const string ExportTimestampFormat = "yyyy-MM-dd_HH-mm-ss";

    [STAThread]
    public static void Main(string[] args)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            AppDiagnostics.Write("未处理的应用程序异常", e.ExceptionObject as Exception);
        var shutdown = OperatingSystem.IsMacOS() ? ShutdownMode.OnExplicitShutdown : ShutdownMode.OnLastWindowClose;
        AppBuilder.Configure<DesktopApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args, shutdown);
    }
}

internal static class QuickCommandHint
{
    public static string CommandWord(string input)
    {
        input = input.TrimStart();
        int end = 0;
        while (end < input.Length && !char.IsWhiteSpace(input[end])) end++;
        return input[..end];
    }
}

internal sealed class DesktopApp : Application
{
    public override void Initialize()
    {
        Name = Program.DisplayName;
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude((Uri)null)
        {
            Source = new Uri("avares://Avalonia.Controls.ColorPicker/Themes/Fluent/Fluent.xaml")
        });
        WorkspaceStyle.SelectPreset(AppPreferences.Load().WindowTheme);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
            AppDiagnostics.Write("未处理的主线程异常", e.Exception);
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            MainWindow CreateWindow()
            {
                var window = new MainWindow();
                window.NewWindow = () => CreateWindow().Show();
                desktop.MainWindow = window;
                window.Closed += (_, _) =>
                {
                    if (ReferenceEquals(desktop.MainWindow, window))
                        desktop.MainWindow = desktop.Windows.OfType<MainWindow>().FirstOrDefault(item => item != window);
                };
                return window;
            }

            CreateWindow();
            if (OperatingSystem.IsMacOS())
            {
                var menu = new NativeMenu();
                var newWindow = new NativeMenuItem("新建窗口") { Gesture = new KeyGesture(Key.N, KeyModifiers.Meta) };
                newWindow.Click += (_, _) => CreateWindow().Show();
                menu.Add(newWindow);
                NativeMenu.SetMenu(this, menu);
                if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activation)
                    activation.Activated += (_, e) =>
                    {
                        if (e.Kind == ActivationKind.Reopen && !desktop.Windows.OfType<MainWindow>().Any(window => window.IsVisible))
                            CreateWindow().Show();
                    };
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}

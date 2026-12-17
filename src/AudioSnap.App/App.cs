using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace AudioSnap.App;
public sealed class App : Application
{
    internal static readonly FontFamily Interface = new("avares://Avalonia.Fonts.Inter/Assets#Inter, Segoe UI, sans-serif");
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // The hosted smoke probe exits before Avalonia or any platform service is initialized.
        if(args.Contains("--smoke-test",StringComparer.Ordinal))
            return PackagedSmoke.Run(args);
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().StartWithClassicDesktopLifetime(args);
        return 0;
    }
}

using System;
using System.Linq;
using Avalonia;
using Winstall.Services;

namespace Atlas;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Headless scheduled update check / unattended update-all: run and exit WITHOUT starting
        // Avalonia, so the Windows Scheduled Task never flashes a window. Any other launch (incl. a
        // toast click, which carries activation args) falls through to the normal GUI.
        if (args.Any(a => string.Equals(a, "--update-all", StringComparison.OrdinalIgnoreCase)))
            return HeadlessUpdateCheck.Run(forceUpdateAll: true);

        if (args.Any(a => string.Equals(a, AtlasConstants.CheckUpdatesArg, StringComparison.OrdinalIgnoreCase)))
            return HeadlessUpdateCheck.Run();

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();
}

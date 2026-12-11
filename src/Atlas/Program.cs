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
        // Headless scheduled update check / unattended update-all / single elevated op: run and exit
        // WITHOUT starting Avalonia, so a Windows Scheduled Task never flashes a window. Any other
        // launch (incl. a toast click, which carries activation args, and --startup) falls through to
        // the normal GUI.
        if (args.Any(a => string.Equals(a, HeadlessPackageOp.Arg, StringComparison.OrdinalIgnoreCase)))
            return HeadlessPackageOp.Run(args);

        if (args.Any(a => string.Equals(a, TaskBatch.Arg, StringComparison.OrdinalIgnoreCase)))
            return TaskBatch.Run(args);

        var scope = UpdateScopeRouter.Parse(args);

        if (args.Any(a => string.Equals(a, AtlasConstants.UpdateAllArg, StringComparison.OrdinalIgnoreCase)))
            return HeadlessUpdateCheck.Run(forceUpdateAll: true, scope);

        if (args.Any(a => string.Equals(a, AtlasConstants.CheckUpdatesArg, StringComparison.OrdinalIgnoreCase)))
            return HeadlessUpdateCheck.Run(scope: scope);

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();
}

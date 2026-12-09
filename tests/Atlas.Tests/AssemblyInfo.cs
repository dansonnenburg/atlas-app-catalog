using Avalonia;
using Avalonia.Headless;

// Boots a headless Avalonia app once per test assembly, so [AvaloniaFact] tests can build real
// controls. Without this the attribute has no application to run against.
[assembly: AvaloniaTestApplication(typeof(Atlas.Tests.TestAppBuilder))]

namespace Atlas.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Atlas.App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace Atlas.Tests;

/// <summary>Redirects Atlas's per-user data directory into a throwaway folder for the whole test
/// run, before any test code executes.
///
/// This is not tidiness. <see cref="AppCatalogViewModel"/> builds its own
/// <see cref="AppCatalogSettingsStore"/> in a field initializer, so every test that constructs a
/// view model used the developer's real %APPDATA%\Atlas. That was invisible while the view model
/// only read settings; once the pin migration started WRITING, a plain `dotnet test` silently
/// edited the real settings.json - caught when a freshly installed build turned out to be already
/// migrated, by the test run rather than by the app.</summary>
internal static class TestAppData
{
    [ModuleInitializer]
    internal static void Redirect()
    {
        var dir = Path.Combine(Path.GetTempPath(), "atlas-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable(AtlasConstants.AppDataOverrideVar, dir);
    }
}

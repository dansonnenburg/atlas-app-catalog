using System.Text.Json;
using System.Text.Json.Serialization;
using Winstall.Models;

namespace Atlas;

/// <summary>Loads/saves the App Catalog's scheduled-update settings as plain JSON at
/// %APPDATA%\Atlas\settings.json (non-secret, so no DPAPI). Ctor-injectable root so tests
/// never touch the real profile; WriteIndented and corrupt-file-tolerant. Enums are written by
/// name so the file stays readable and stable.</summary>
public sealed class AppCatalogSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;

    public AppCatalogSettingsStore(string? appDataRoot = null)
    {
        var root = appDataRoot ?? DefaultRoot();
        Directory.CreateDirectory(root);
        _path = Path.Combine(root, "settings.json");
    }

    /// <summary>%APPDATA%\Atlas, unless ATLAS_APPDATA points somewhere else.
    ///
    /// The env var exists because ctor injection only protects callers that remember to inject, and
    /// one does not: <see cref="AppCatalogViewModel"/> builds its own store in a field initializer.
    /// That was harmless while the view model only READ settings, but the pin migration writes, so
    /// any test that constructs a view model silently edited the developer's real settings file
    /// (caught exactly that way). The test project sets this var, so the whole process is redirected
    /// however a store gets built.</summary>
    public static string DefaultRoot()
    {
        var overridden = Environment.GetEnvironmentVariable(AtlasConstants.AppDataOverrideVar);
        return string.IsNullOrWhiteSpace(overridden)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Atlas")
            : overridden;
    }

    /// <summary>The settings directory (also where the scheduled-update log is written).</summary>
    public string DirectoryPath => Path.GetDirectoryName(_path)!;

    public AppCatalogSettings Load()
    {
        if (!File.Exists(_path)) return new AppCatalogSettings();
        try
        {
            var settings = JsonSerializer.Deserialize<AppCatalogSettings>(File.ReadAllText(_path), JsonOptions)
                ?? new AppCatalogSettings();
            // Fold the old close-to-tray switch into CloseButton in memory; the next save drops it.
            settings.MigrateLegacyCloseToTray();
            return settings;
        }
        catch
        {
            return new AppCatalogSettings(); // corrupt/partial file - start fresh rather than crash.
        }
    }

    public void Save(AppCatalogSettings settings) =>
        File.WriteAllText(_path, JsonSerializer.Serialize(settings, JsonOptions));
}

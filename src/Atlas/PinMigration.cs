namespace Atlas;

/// <summary>Gets catalog-level default pins into a settings file that already exists.
///
/// Why this is needed at all: <see cref="AppCatalogSettingsStore"/> does NOT seed settings.json on
/// first run - it returns a fresh object when the file is missing - so a brand-new field with a
/// non-empty default would reach every install for free. <see cref="AppCatalogSettings.Pins"/>
/// defaults to EMPTY, though, so nothing would ever pin LightBurn on a machine that already has a
/// settings file. Hence a one-time, versioned union.
///
/// Three properties this has to have, and each is a test:
/// - it never removes a pin the user set, only adds;
/// - it never re-adds a default the user deliberately unpinned (that is what the version stamp is
///   for - the migration runs once, not on every start);
/// - it is idempotent, because it runs from both the GUI and every headless/CLI invocation.</summary>
public static class PinMigration
{
    /// <summary>Bump when a new wave of built-in pins should reach machines that already migrated.
    /// Raising this re-runs the union once, which is the only way to ship a new default pin to an
    /// existing install - so raise it deliberately, knowing it re-pins anything the user unpinned
    /// that is still a built-in default.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Union the catalog's default-pinned app ids into <paramref name="settings"/>.
    /// Returns true when something changed and the caller should save.</summary>
    public static bool Apply(AppCatalogSettings settings, IEnumerable<string> defaultPinnedIds)
    {
        if (settings.SettingsVersion >= CurrentVersion) return false;

        var added = 0;
        foreach (var id in defaultPinnedIds)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            if (settings.IsPinned(id)) continue;      // already held; leave the user's entry alone
            settings.Pins.Add(id.Trim());
            added++;
        }

        settings.SettingsVersion = CurrentVersion;
        if (added > 0)
            AtlasLog.Info($"Settings migration: held {added} app(s) that ship pinned by default.");
        return true;   // the version stamp alone is a change worth saving, or we migrate forever
    }

    /// <summary>First-detection handling for apps found on this machine rather than listed in the
    /// catalog: hold the drivers and toolchains, and record every id as considered.
    ///
    /// Separate from <see cref="Apply"/> and NOT version-gated, because it is per-id rather than
    /// one-shot: a new app detected next month must still get its default hold, while an app
    /// already seen must never be reconsidered however often it is detected. That per-id record is
    /// what makes unholding stick.
    ///
    /// Returns true when something changed and the caller should save.</summary>
    public static bool ApplyFirstDetection(AppCatalogSettings settings, IEnumerable<string> detectedIds)
    {
        var held = 0;
        var seen = 0;
        foreach (var id in detectedIds)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            var trimmed = id.Trim();
            if (settings.HasSeenDetected(trimmed)) continue;

            settings.DetectedSeen.Add(trimmed);
            seen++;

            if (!DetectedAppClassifier.ShouldDefaultHold(trimmed)) continue;
            if (settings.IsPinned(trimmed)) continue;
            settings.Pins.Add(trimmed);
            held++;
        }

        if (held > 0)
            AtlasLog.Info($"First detection: held {held} newly found driver/toolchain app(s) by default.");
        return seen > 0;
    }

    /// <summary>The ids that ship pinned by default.
    ///
    /// Reads <see cref="CuratedAppCatalog.Builtin"/> as well as the loaded catalog, because the two
    /// carry different policy and either can be stale. Builtin is the shipped default. All is the
    /// merged catalog, which is where a HOLD normally lives now that the starter set pins nothing:
    /// `"pinned": true` in catalog.custom.json. A machine with an old catalog.json predates any pin
    /// added to a later build - relying on the loaded catalog alone means a new default pin reaches
    /// brand-new installs and nobody else, the exact trap that made a 47-app catalog change
    /// invisible on this machine.</summary>
    public static IEnumerable<string> DefaultPinnedIds(IReadOnlyList<CuratedApp>? shipped = null) =>
        (shipped ?? CuratedAppCatalog.Builtin).Concat(CuratedAppCatalog.All)
            .Where(a => a.Pinned)
            .Select(a => a.WingetId)
            .Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Load, migrate, save if needed - the one call both the GUI and the headless paths
    /// make, so a machine that only ever runs unattended still gets its default pins.
    ///
    /// Also the one place settings migrations run, so <see cref="TrayDefaults"/> hangs off it
    /// rather than growing a second load-and-save path. Each migration decides for itself whether
    /// it has anything to do; the save happens once, if any of them did.</summary>
    public static AppCatalogSettings LoadMigrated(AppCatalogSettingsStore store)
    {
        var settings = store.Load();

        var changed = Apply(settings, DefaultPinnedIds());
        changed |= TrayDefaults.Apply(settings);   // |= not ||=: every one must run, whatever the first returns
        changed |= StartupDefaults.Apply(settings);

        if (changed)
        {
            try { store.Save(settings); }
            catch (Exception ex) { AtlasLog.Warn($"Could not save the settings migration: {ex.Message}"); }
        }
        return settings;
    }
}

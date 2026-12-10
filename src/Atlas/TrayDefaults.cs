namespace Atlas;

/// <summary>Carries the 1.7.3 tray defaults - a visible notification-area icon, and minimise
/// hiding the window to it - onto a machine whose settings.json was written before they existed.
///
/// Why a migration is needed at all is the same reason <see cref="PinMigration"/> exists:
/// <see cref="AppCatalogSettingsStore"/> does NOT seed settings.json on first run, so a changed
/// property default reaches every new install for free but never an existing one, whose file
/// already carries an explicit <c>false</c>.
///
/// Two properties this has to have, and each is a test:
/// - it runs exactly once, so a user who then turns minimise-to-tray back off keeps that choice
///   across every later start;
/// - it touches nothing but the two tray flags and its own stamp - in particular not
///   <see cref="AppCatalogSettings.Pins"/> or <see cref="AppCatalogSettings.SettingsVersion"/>,
///   which is the collateral that made a <see cref="PinMigration"/> version bump the wrong vehicle
///   for this.</summary>
public static class TrayDefaults
{
    /// <summary>Switch the tray defaults on, once. Returns true when something changed and the
    /// caller should save.</summary>
    public static bool Apply(AppCatalogSettings settings)
    {
        if (settings.TrayDefaultsApplied) return false;

        settings.ShowTrayIcon = true;
        settings.MinimizeToTray = true;
        settings.TrayDefaultsApplied = true;

        AtlasLog.Info("Settings migration: Atlas now keeps a notification-area icon, and minimising hides the window to it.");
        return true;   // the stamp alone is a change worth saving, or we migrate forever
    }
}

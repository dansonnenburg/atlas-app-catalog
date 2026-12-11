using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Atlas.Tests;

/// <summary>The notification-area icon and the hide-to-tray behaviours around it.
///
/// These assert the decisions rather than the icon: a real <see cref="TrayIcon"/> needs a platform
/// tray implementation that the headless backend does not provide, so <see cref="TrayManager"/>
/// swallows a creation failure and the tests exercise <c>Enabled</c>, the migration and the
/// settings round-trip, all of which are pure.</summary>
public class TrayDefaultsTests
{
    /// <summary>A profile written before 1.7.3 carries an explicit false, so a changed property
    /// default never reaches it - settings.json is not seeded on first run. This migration is the
    /// only thing that gets the behaviour onto an existing install.</summary>
    [Fact]
    public void An_older_profile_gains_the_tray_defaults()
    {
        var s = new AppCatalogSettings { ShowTrayIcon = false, MinimizeToTray = false };

        Assert.True(TrayDefaults.Apply(s));

        Assert.True(s.ShowTrayIcon);
        Assert.True(s.MinimizeToTray);
        Assert.True(s.TrayDefaultsApplied);
    }

    /// <summary>It runs from the GUI and from every headless invocation, so a second pass must be
    /// free and must not report a change worth saving.</summary>
    [Fact]
    public void Applying_it_twice_changes_nothing_the_second_time()
    {
        var s = new AppCatalogSettings();
        TrayDefaults.Apply(s);

        Assert.False(TrayDefaults.Apply(s));
    }

    /// <summary>The whole point of the one-shot stamp: turn minimise-to-tray off and it stays off,
    /// however many times Atlas starts. Without the stamp the default would be re-imposed on every
    /// launch and the checkbox would appear broken.</summary>
    [Fact]
    public void A_choice_to_turn_it_off_survives_later_starts()
    {
        var s = new AppCatalogSettings();
        TrayDefaults.Apply(s);

        s.MinimizeToTray = false;     // the user unticks it
        s.ShowTrayIcon = false;
        TrayDefaults.Apply(s);        // a later start

        Assert.False(s.MinimizeToTray);
        Assert.False(s.ShowTrayIcon);
    }

    /// <summary>Why this is not a PinMigration version bump. Raising that stamp re-runs the pin
    /// union and re-pins every built-in default the user deliberately unpinned - far too much
    /// collateral for a tray default, so this migration must leave both alone.</summary>
    [Fact]
    public void It_does_not_disturb_pins_or_the_pin_migration_stamp()
    {
        var s = new AppCatalogSettings { SettingsVersion = PinMigration.CurrentVersion };
        s.Pins.Add("LizardByte.Sunshine");

        TrayDefaults.Apply(s);

        Assert.Equal(PinMigration.CurrentVersion, s.SettingsVersion);
        Assert.Equal(new[] { "LizardByte.Sunshine" }, s.Pins);
    }

    /// <summary>A brand-new install gets the behaviour from the property defaults, with no
    /// migration involved - the store returns a fresh object when there is no file.</summary>
    [Fact]
    public void A_new_install_has_it_on_without_a_migration()
    {
        var s = new AppCatalogSettings();

        Assert.True(s.ShowTrayIcon);
        Assert.True(s.MinimizeToTray);
        Assert.False(s.TrayDefaultsApplied);
    }
}

public class TrayManagerTests
{
    private static TrayManager For(AppCatalogSettings settings) => new(new Window(), settings);

    /// <summary>The ask: an icon whenever Atlas runs, not only when a hide-to-tray behaviour needs
    /// one. Before this the icon was gated on the three behaviours and all three are off by
    /// default, so a default install had no tray icon at all.</summary>
    [AvaloniaFact]
    public void The_icon_is_on_for_its_own_sake()
    {
        var settings = new AppCatalogSettings
        {
            ShowTrayIcon = true,
            MinimizeToTray = false,
            CloseButton = CloseButtonAction.Exit,
            StartMinimized = false,
        };

        Assert.True(For(settings).Enabled);
    }

    /// <summary>Close-to-tray overrides the user's own switch, because the alternative is a lost
    /// app: the window hides on close with no icon to bring it back and no way to quit but Task
    /// Manager.</summary>
    [AvaloniaTheory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void A_hide_behaviour_forces_an_icon_even_when_the_user_turned_it_off(
        bool minimize, bool close, bool startHidden)
    {
        var settings = new AppCatalogSettings
        {
            ShowTrayIcon = false,
            MinimizeToTray = minimize,
            CloseButton = close ? CloseButtonAction.Tray : CloseButtonAction.Exit,
            StartMinimized = startHidden,
        };

        Assert.True(For(settings).Enabled);
    }

    /// <summary>With everything off there is no icon. Someone who wants no tray icon gets none.</summary>
    [AvaloniaFact]
    public void Everything_off_means_no_icon()
    {
        var settings = new AppCatalogSettings
        {
            ShowTrayIcon = false,
            MinimizeToTray = false,
            CloseButton = CloseButtonAction.Exit,
            StartMinimized = false,
        };

        Assert.False(For(settings).Enabled);
    }

    /// <summary>Update is what removed the "restart to see this change" notice: the manager used to
    /// keep the settings object from startup while Save wrote a different one, so a tray change did
    /// nothing until the next launch.</summary>
    [AvaloniaFact]
    public void Update_takes_the_saved_settings_so_a_change_applies_now()
    {
        var settings = new AppCatalogSettings { ShowTrayIcon = true, MinimizeToTray = false };
        var tray = For(settings);
        tray.Attach();
        Assert.True(tray.Enabled);

        tray.Update(new AppCatalogSettings
        {
            ShowTrayIcon = false,
            MinimizeToTray = false,
            CloseButton = CloseButtonAction.Exit,
            StartMinimized = false,
        });

        Assert.False(tray.Enabled);
        tray.Dispose();
    }

    /// <summary>Attach no longer returns early when there is no icon to make, because Update can
    /// turn one on later - so the window hooks have to be in place either way. Disposing without
    /// an icon must still be safe.</summary>
    [AvaloniaFact]
    public void Attaching_with_no_icon_wanted_is_still_safe_to_dispose()
    {
        var tray = For(new AppCatalogSettings
        {
            ShowTrayIcon = false,
            MinimizeToTray = false,
            CloseButton = CloseButtonAction.Exit,
            StartMinimized = false,
        });

        tray.Attach();
        tray.Dispose();
        tray.Dispose();   // idempotent: Exit disposes, and so does the lifetime handler
    }
}

public class TraySettingsRoundTripTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "atlas-tray-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    /// <summary>The new checkbox has to survive the file, or turning the icon off would come back
    /// on at the next start.</summary>
    [Fact]
    public void The_icon_switch_survives_a_save_and_load()
    {
        var store = new AppCatalogSettingsStore(_root);
        var saved = store.Load();
        saved.ShowTrayIcon = false;
        saved.MinimizeToTray = false;
        saved.TrayDefaultsApplied = true;
        store.Save(saved);

        var loaded = store.Load();

        Assert.False(loaded.ShowTrayIcon);
        Assert.False(loaded.MinimizeToTray);
        Assert.True(loaded.TrayDefaultsApplied);
    }

    /// <summary>LoadMigrated is the one path the GUI and the headless runs share, so the tray
    /// defaults must reach a file that has already been through the pin migration - the case that
    /// describes every existing install.</summary>
    [Fact]
    public void LoadMigrated_applies_the_tray_defaults_to_an_already_pinned_profile()
    {
        var store = new AppCatalogSettingsStore(_root);
        var old = store.Load();
        old.SettingsVersion = PinMigration.CurrentVersion;   // pin migration already done
        old.ShowTrayIcon = false;
        old.MinimizeToTray = false;
        store.Save(old);

        var migrated = PinMigration.LoadMigrated(store);

        Assert.True(migrated.MinimizeToTray);
        Assert.True(migrated.TrayDefaultsApplied);
        Assert.True(store.Load().TrayDefaultsApplied);   // and it was persisted, so it runs once
    }
}

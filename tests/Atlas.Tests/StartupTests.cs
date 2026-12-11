using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Atlas;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Atlas.Tests;

/// <summary>Start with Windows, hidden in the tray. The Run key is a fake: no test writes the real one.</summary>
public class StartupRegistrationTests
{
    private const string Installed = @"C:\Program Files\Atlas App Catalog\Atlas.exe";

    private sealed class FakeRunKey : IRunKey
    {
        public readonly Dictionary<string, string> Values = new();
        public int Writes;
        public string? Get(string name) => Values.TryGetValue(name, out var v) ? v : null;
        public void Set(string name, string command) { Values[name] = command; Writes++; }
        public void Delete(string name) => Values.Remove(name);
    }

    private static StartupRegistration Registration(FakeRunKey key, string exe, bool installed) =>
        new(key, () => exe, _ => installed);

    [Fact]
    public void An_installed_Atlas_registers_itself_to_start_hidden()
    {
        var key = new FakeRunKey();

        Registration(key, Installed, installed: true).Apply(enabled: true);

        Assert.Equal($"\"{Installed}\" --startup", key.Get(AtlasConstants.RunValueName));
    }

    /// <summary>A dev build must never leave a logon entry pointing at a build folder.</summary>
    [Fact]
    public void A_dev_build_never_registers()
    {
        var key = new FakeRunKey();

        Registration(key, @"C:\src\atlas\bin\Debug\Atlas.exe", installed: false).Apply(enabled: true);

        Assert.Empty(key.Values);
    }

    /// <summary>Turning it off must work from wherever Atlas runs.</summary>
    [Fact]
    public void Turning_it_off_removes_the_entry_even_from_a_dev_build()
    {
        var key = new FakeRunKey();
        key.Values[AtlasConstants.RunValueName] = "old";

        Registration(key, @"C:\src\Atlas.exe", installed: false).Apply(enabled: false);

        Assert.Empty(key.Values);
    }

    [Fact]
    public void An_unchanged_entry_is_not_rewritten_on_every_start()
    {
        var key = new FakeRunKey();
        var reg = Registration(key, Installed, installed: true);

        reg.Apply(true);
        reg.Apply(true);

        Assert.Equal(1, key.Writes);
    }

    [Fact]
    public void A_moved_install_refreshes_the_entry()
    {
        var key = new FakeRunKey();
        key.Values[AtlasConstants.RunValueName] = "\"C:\\Old\\Atlas.exe\" --startup";

        Registration(key, Installed, installed: true).Apply(true);

        Assert.Contains("Program Files", key.Get(AtlasConstants.RunValueName));
    }

    [Theory]
    [InlineData(@"C:\Program Files\Atlas\Atlas.exe", @"C:\Program Files", true)]
    [InlineData(@"C:\Program Files (x86)\Atlas\Atlas.exe", @"C:\Program Files", false)]
    [InlineData(@"C:\Program FilesX\Atlas.exe", @"C:\Program Files\", false)]
    [InlineData(@"c:\program files\atlas\atlas.exe", @"C:\Program Files", true)]
    public void Program_Files_containment_is_by_folder_not_by_prefix(string path, string folder, bool expected) =>
        Assert.Equal(expected, StartupRegistration.IsUnder(path, folder));
}

public class StartupDefaultsTests
{
    [Fact]
    public void A_new_install_starts_with_Windows() => Assert.True(new AppCatalogSettings().StartWithWindows);

    [Fact]
    public void An_older_profile_gains_the_default_once()
    {
        var s = new AppCatalogSettings { StartWithWindows = false };

        Assert.True(StartupDefaults.Apply(s));
        Assert.True(s.StartWithWindows);
        Assert.False(StartupDefaults.Apply(s));
    }

    /// <summary>The stamp exists so an opt-out survives later starts.</summary>
    [Fact]
    public void Turning_it_off_afterwards_sticks()
    {
        var s = new AppCatalogSettings();
        StartupDefaults.Apply(s);
        s.StartWithWindows = false;

        StartupDefaults.Apply(s);

        Assert.False(s.StartWithWindows);
    }

    [Fact]
    public void LoadMigrated_applies_and_persists_it()
    {
        var dir = Path.Combine(Path.GetTempPath(), "atlas-startup-" + Guid.NewGuid().ToString("N"));
        var store = new AppCatalogSettingsStore(dir);
        store.Save(new AppCatalogSettings { StartWithWindows = false });

        PinMigration.LoadMigrated(store);
        var reloaded = store.Load();

        Assert.True(reloaded.StartWithWindows);
        Assert.True(reloaded.StartupDefaultsApplied);
    }

    [Theory]
    [InlineData(new[] { "--startup" }, false, true)]
    [InlineData(new[] { "--STARTUP" }, false, true)]
    [InlineData(new string[0], true, true)]
    [InlineData(new string[0], false, false)]
    public void Atlas_starts_hidden_at_logon_or_when_asked(string[] args, bool startMinimized, bool expected) =>
        Assert.Equal(expected, App.StartsHidden(args, new AppCatalogSettings { StartMinimized = startMinimized }));
}

/// <summary>A second launch brings the running window forward instead of doing nothing.</summary>
public class ShowSignalTests
{
    [Fact]
    public void With_nobody_listening_a_request_reports_false() =>
        Assert.False(ShowSignal.Request(@"Local\Atlas.Tests.Show." + Guid.NewGuid().ToString("N")));

    [Fact]
    public void A_request_reaches_the_running_instance()
    {
        var name = @"Local\Atlas.Tests.Show." + Guid.NewGuid().ToString("N");
        using var shown = new ManualResetEventSlim();
        using var signal = new ShowSignal(() => shown.Set(), name);

        Assert.True(ShowSignal.Request(name));
        Assert.True(shown.Wait(TimeSpan.FromSeconds(5)));
    }
}

/// <summary>Unattended runs stand down only while the window's queue works - not because it exists.</summary>
public class UiBusySignalTests
{
    private static string Name() => @"Local\Atlas.Tests.Busy." + Guid.NewGuid().ToString("N");

    [Fact]
    public void No_window_is_not_busy() => Assert.False(UiBusySignal.IsBusy(Name()));

    [Fact]
    public void An_open_but_idle_window_is_not_busy()
    {
        var name = Name();
        using var signal = new UiBusySignal(name);

        Assert.False(UiBusySignal.IsBusy(name));
    }

    [Fact]
    public void The_flag_follows_the_queue()
    {
        var name = Name();
        using var signal = new UiBusySignal(name);

        signal.Set(true);
        Assert.True(UiBusySignal.IsBusy(name));

        signal.Set(false);
        Assert.False(UiBusySignal.IsBusy(name));
    }

    /// <summary>A crashed window must never leave every scheduled update standing down.</summary>
    [Fact]
    public void A_closed_window_cannot_leave_it_stuck_busy()
    {
        var name = Name();
        var signal = new UiBusySignal(name);
        signal.Set(true);

        signal.Dispose();

        Assert.False(UiBusySignal.IsBusy(name));
    }

    [Fact]
    public void A_test_run_never_shares_the_real_machine_wide_name() =>
        Assert.NotEqual(@"Global\Atlas.AppCatalog.QueueBusy", UiBusySignal.DefaultName);
}

public class HiddenStartTrayTests
{
    /// <summary>A logon start hides the window, so it must have an icon whatever the settings say -
    /// otherwise Atlas would be running with nothing to click.</summary>
    [AvaloniaFact]
    public void A_hidden_start_forces_the_icon_even_with_every_tray_setting_off()
    {
        var settings = new AppCatalogSettings
        {
            ShowTrayIcon = false, MinimizeToTray = false, CloseButton = CloseButtonAction.Exit, StartMinimized = false,
        };
        var window = new Window();
        using var tray = new TrayManager(window, settings);

        tray.Attach(startHidden: true);

        Assert.True(tray.Enabled);
        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public void A_normal_start_with_every_tray_setting_off_has_no_icon()
    {
        var settings = new AppCatalogSettings
        {
            ShowTrayIcon = false, MinimizeToTray = false, CloseButton = CloseButtonAction.Exit, StartMinimized = false,
        };
        using var tray = new TrayManager(new Window(), settings);

        tray.Attach();

        Assert.False(tray.Enabled);
    }
}

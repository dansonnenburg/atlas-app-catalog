using System;
using System.Collections.Generic;
using System.IO;
using Atlas;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Winstall.Models;
using Xunit;
using static Atlas.TrayManager;

namespace Atlas.Tests;

/// <summary>The close button asks (default), hides to the tray, or exits - and only the user's own
/// close is ever intercepted.</summary>
public class CloseButtonTests
{
    [Theory]
    [InlineData(CloseButtonAction.Ask, CloseOutcome.Ask)]
    [InlineData(CloseButtonAction.Tray, CloseOutcome.Hide)]
    [InlineData(CloseButtonAction.Exit, CloseOutcome.Close)]
    public void The_user_s_close_follows_the_setting(CloseButtonAction action, CloseOutcome expected) =>
        Assert.Equal(expected, DecideClose(action, exiting: false, WindowCloseReason.WindowClosing, programmatic: false));

    /// <summary>A question during sign-out or shutdown would hold Windows up, and the tray's Exit
    /// is already the answer: none of these may be intercepted, whatever the setting.</summary>
    [Theory]
    [InlineData(WindowCloseReason.OSShutdown, false, false)]
    [InlineData(WindowCloseReason.ApplicationShutdown, false, false)]
    [InlineData(WindowCloseReason.OwnerWindowClosing, false, false)]
    [InlineData(WindowCloseReason.Undefined, false, false)]
    [InlineData(WindowCloseReason.WindowClosing, true, false)]
    [InlineData(WindowCloseReason.WindowClosing, false, true)]
    public void Anything_but_the_user_s_own_close_goes_through(WindowCloseReason reason, bool exiting, bool programmatic)
    {
        foreach (var action in new[] { CloseButtonAction.Ask, CloseButtonAction.Tray })
            Assert.Equal(CloseOutcome.Close, DecideClose(action, exiting, reason, programmatic));
    }

    [AvaloniaFact]
    public void Ask_keeps_the_tray_icon_even_when_the_user_turned_it_off()
    {
        var settings = new AppCatalogSettings
        {
            ShowTrayIcon = false, MinimizeToTray = false, StartMinimized = false,
            CloseButton = CloseButtonAction.Ask,
        };
        Assert.True(new TrayManager(new Window(), settings).Enabled);
    }

    [AvaloniaFact]
    public void Choosing_the_tray_hides_the_window_and_remembers_when_asked_to()
    {
        var window = new Window();
        window.Show();
        var remembered = new List<CloseButtonAction>();
        using var tray = new TrayManager(window, new AppCatalogSettings(), rememberCloseChoice: remembered.Add);

        tray.ApplyCloseChoice(new CloseChoice(CloseButtonAction.Tray, Remember: true));

        Assert.False(window.IsVisible);
        Assert.Equal(new[] { CloseButtonAction.Tray }, remembered);
    }

    [AvaloniaFact]
    public void Cancel_leaves_the_window_open_and_saves_nothing()
    {
        var window = new Window();
        window.Show();
        var remembered = new List<CloseButtonAction>();
        using var tray = new TrayManager(window, new AppCatalogSettings(), rememberCloseChoice: remembered.Add);

        tray.ApplyCloseChoice(null);

        Assert.True(window.IsVisible);
        Assert.Empty(remembered);
    }

    [AvaloniaFact]
    public void Exit_without_remember_closes_and_saves_nothing()
    {
        var window = new Window();
        window.Show();
        var remembered = new List<CloseButtonAction>();
        using var tray = new TrayManager(window, new AppCatalogSettings(), rememberCloseChoice: remembered.Add);
        tray.Attach();

        tray.ApplyCloseChoice(new CloseChoice(CloseButtonAction.Exit, Remember: false));

        Assert.False(window.IsVisible);
        Assert.Empty(remembered);
    }

    [AvaloniaFact]
    public void The_dialog_reports_the_button_and_the_checkbox()
    {
        var dialog = new CloseChoiceDialog();
        Assert.Equal(new CloseChoice(CloseButtonAction.Exit, false), dialog.Choose(CloseButtonAction.Exit));

        dialog.FindControl<CheckBox>("RememberBox")!.IsChecked = true;
        Assert.Equal(new CloseChoice(CloseButtonAction.Tray, true), dialog.Choose(CloseButtonAction.Tray));
    }
}

public class CloseButtonSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "atlas-close-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private AppCatalogSettings LoadFrom(string json)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "settings.json"), json);
        return new AppCatalogSettingsStore(_root).Load();
    }

    [Fact]
    public void The_old_close_to_tray_switch_on_becomes_tray() =>
        Assert.Equal(CloseButtonAction.Tray, LoadFrom("{\"CloseToTray\": true}").CloseButton);

    /// <summary>Off was the old default, so it says nothing about what the user wants: it takes
    /// the new default, Ask.</summary>
    [Fact]
    public void The_old_close_to_tray_switch_off_becomes_ask() =>
        Assert.Equal(CloseButtonAction.Ask, LoadFrom("{\"CloseToTray\": false}").CloseButton);

    [Fact]
    public void A_saved_choice_wins_and_the_old_switch_is_never_written_back()
    {
        var store = new AppCatalogSettingsStore(_root);
        var s = LoadFrom("{\"CloseToTray\": true}");
        s.CloseButton = CloseButtonAction.Exit;
        store.Save(s);

        var json = File.ReadAllText(Path.Combine(_root, "settings.json"));
        Assert.DoesNotContain("CloseToTray", json);
        Assert.Contains("\"CloseButton\": \"Exit\"", json);
        Assert.Equal(CloseButtonAction.Exit, store.Load().CloseButton);
    }

    [Fact]
    public void A_new_install_asks() => Assert.Equal(CloseButtonAction.Ask, new AppCatalogSettings().CloseButton);
}

public class RefreshTests
{
    [Theory]
    [InlineData(0, null)]
    [InlineData(-5, null)]
    [InlineData(1, 5)]
    [InlineData(30, 30)]
    [InlineData(60, 60)]
    [InlineData(100000, 1440)]
    public void The_polling_interval_is_off_at_zero_and_clamped_otherwise(int minutes, int? expected) =>
        Assert.Equal(expected is { } m ? TimeSpan.FromMinutes(m) : null, AppCatalogSettings.AutoRefreshInterval(minutes));

    [Fact]
    public void Polling_is_on_hourly_by_default() =>
        Assert.Equal(TimeSpan.FromHours(1), AppCatalogSettings.AutoRefreshInterval(new AppCatalogSettings().AutoRefreshMinutes));

    private static HashSet<string> Set(params string[] ids) => new(ids, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void An_unchanged_set_of_detected_apps_keeps_the_tiles() =>
        Assert.False(AppCatalogViewModel.ShouldRebuildDetected(Set("winget:A", "winget:B"), Set("winget:b", "winget:a"), 0, false));

    [Fact]
    public void A_newly_installed_app_rebuilds_the_tiles() =>
        Assert.True(AppCatalogViewModel.ShouldRebuildDetected(Set("winget:A"), Set("winget:A", "winget:B"), 0, false));

    [Fact]
    public void The_first_scan_always_builds() =>
        Assert.True(AppCatalogViewModel.ShouldRebuildDetected(null, Set(), 0, false));

    /// <summary>A rebuild drops ticked apps and pulls tiles from under queued jobs, so it waits.</summary>
    [Theory]
    [InlineData(2, false)]
    [InlineData(0, true)]
    public void A_change_waits_while_apps_are_ticked_or_jobs_run(int selected, bool ops) =>
        Assert.False(AppCatalogViewModel.ShouldRebuildDetected(Set("winget:A"), Set("winget:B"), selected, ops));

    [Fact]
    public void Detected_ids_include_the_source_so_the_same_id_in_two_managers_is_two_apps()
    {
        var ids = AppCatalogViewModel.DetectedIdSet(new[]
        {
            new PackageSearchResult("Foo", "Foo", "1", "winget"),
            new PackageSearchResult("foo", "Foo", "1", "chocolatey"),
        });
        Assert.Equal(2, ids.Count);
    }
}

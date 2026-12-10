using Xunit;

namespace Atlas.Tests;

public class UninstallStringParserTests
{
    [Theory]
    [InlineData(@"MsiExec.exe /I{3F2B1C4D-0000-4444-8888-AABBCCDDEEFF}", true)]
    [InlineData(@"""C:\Windows\System32\msiexec.exe"" /X{3F2B1C4D-0000-4444-8888-AABBCCDDEEFF}", true)]
    [InlineData(@"C:\Program Files\Thing\unins000.exe", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Recognises_msiexec_lines(string? value, bool expected) =>
        Assert.Equal(expected, UninstallStringParser.IsMsiExec(value));

    /// <summary>The registered command is usually an *install* command (/I); flipping it to /X is the
    /// whole trick, and getting it wrong would re-run the installer instead of removing the app.</summary>
    [Fact]
    public void Rewrites_an_msi_install_command_to_an_uninstall()
    {
        var command = UninstallStringParser.Parse(
            @"MsiExec.exe /I{3F2B1C4D-0000-4444-8888-AABBCCDDEEFF}", quiet: false);

        Assert.NotNull(command);
        Assert.True(command!.IsMsi);
        Assert.Equal("msiexec.exe", command.FileName);
        Assert.Equal(new[] { "/x", "{3F2B1C4D-0000-4444-8888-AABBCCDDEEFF}" }, command.Arguments);
    }

    [Fact]
    public void Adds_silent_switches_for_a_quiet_msi_uninstall()
    {
        var command = UninstallStringParser.Parse(
            @"MsiExec.exe /X{3F2B1C4D-0000-4444-8888-AABBCCDDEEFF}", quiet: true);

        Assert.NotNull(command);
        Assert.Contains("/qn", command!.Arguments);
        Assert.Contains("/norestart", command.Arguments);
        Assert.Equal("/x", command.Arguments[0]);
    }

    [Fact]
    public void Rejects_an_msiexec_line_with_no_product_code()
    {
        // Without a product code there is nothing to uninstall, and running msiexec bare would just
        // pop its usage dialog - better to show no button at all.
        Assert.Null(UninstallStringParser.Parse("MsiExec.exe /quiet", quiet: true));
    }

    [Fact]
    public void Splits_a_quoted_exe_uninstaller_into_file_and_args()
    {
        var command = UninstallStringParser.Parse(
            @"""C:\Program Files\Thing\unins000.exe"" /SILENT /NORESTART");

        Assert.NotNull(command);
        Assert.False(command!.IsMsi);
        Assert.Equal(@"C:\Program Files\Thing\unins000.exe", command.FileName);
        Assert.Equal(new[] { "/SILENT", "/NORESTART" }, command.Arguments);
    }

    /// <summary>This used to assert the registered quiet string was used verbatim, on the reasoning
    /// that the vendor had already said how to be silent. darktable disproved it: Inno registers
    /// <c>/SILENT</c>, which leaves a progress window and any further message box in place, and an
    /// unattended uninstall stopped on "are you sure you want to completely remove". So a recognisably
    /// Inno uninstaller gets its switches topped up. Still additive - nothing is ever removed except
    /// /SILENT, and only because /VERYSILENT supersedes it.</summary>
    [Fact]
    public void Tops_up_an_inno_quiet_command_so_it_cannot_stop_on_a_prompt()
    {
        var app = new InstalledApp(
            "Thing", "1.0", "Vendor",
            UninstallString: @"C:\Thing\unins000.exe",
            QuietUninstallString: @"C:\Thing\unins000.exe /SILENT");

        var command = UninstallStringParser.For(app, quiet: true);

        Assert.NotNull(command);
        Assert.Equal(@"C:\Thing\unins000.exe", command!.FileName);
        Assert.Equal(new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" }, command.Arguments);
    }

    /// <summary>Topping up must be idempotent: a vendor who already asked for everything gets their
    /// string back unchanged, with no duplicated switches.</summary>
    [Fact]
    public void Leaves_an_already_complete_inno_command_alone()
    {
        var app = new InstalledApp(
            "Thing", "1.0", "Vendor",
            UninstallString: @"C:\Thing\unins000.exe",
            QuietUninstallString: @"C:\Thing\unins000.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART");

        var command = UninstallStringParser.For(app, quiet: true);

        Assert.Equal(new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" }, command!.Arguments);
    }

    /// <summary>The top-up is Inno-specific. Another vendor's uninstaller gets its own string
    /// untouched, because Inno's switches mean nothing to it and could be parsed as anything.</summary>
    [Fact]
    public void Does_not_touch_a_non_inno_quiet_command()
    {
        var app = new InstalledApp(
            "Thing", "1.0", "Vendor",
            UninstallString: @"C:\Thing\setup.exe",
            QuietUninstallString: @"C:\Thing\setup.exe --uninstall --quiet");

        var command = UninstallStringParser.For(app, quiet: true);

        Assert.Equal(new[] { "--uninstall", "--quiet" }, command!.Arguments);
    }

    [Fact]
    public void Falls_back_to_the_plain_command_when_no_quiet_one_exists()
    {
        var app = new InstalledApp("Thing", "1.0", "Vendor", UninstallString: @"C:\Thing\unins.exe");
        Assert.Equal(@"C:\Thing\unins.exe", UninstallStringParser.For(app, quiet: true)!.FileName);
    }

    [Fact]
    public void Returns_null_when_nothing_is_registered() =>
        Assert.Null(UninstallStringParser.For(new InstalledApp("Thing", "1.0", "Vendor", "")));

    [Theory]
    [InlineData("20240115", 2024, 1, 15)]
    [InlineData("20010203", 2001, 2, 3)]
    public void Parses_registry_install_dates(string raw, int year, int month, int day) =>
        Assert.Equal(new DateTime(year, month, day), UninstallStringParser.ParseInstallDate(raw));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("not a date")]
    [InlineData("2024115")]
    [InlineData("29991231")] // installers do write nonsense; a future date is never real
    public void Rejects_unusable_install_dates(string? raw) =>
        Assert.Null(UninstallStringParser.ParseInstallDate(raw));
}

public class InstalledAppTests
{
    [Theory]
    [InlineData(0, "")]
    [InlineData(512, "512 KB")]
    [InlineData(2560, "2.5 MB")]
    [InlineData(2048, "2 MB")]
    [InlineData(3 * 1024 * 1024, "3 GB")]
    public void Formats_its_size(long kb, string expected) =>
        Assert.Equal(expected, new InstalledApp("Thing", "1", "V", "", EstimatedSizeKb: kb).SizeLabel);

    [Fact]
    public void Cannot_uninstall_without_a_registered_command()
    {
        Assert.False(new InstalledApp("Thing", "1", "V", "").CanUninstall);
        Assert.True(new InstalledApp("Thing", "1", "V", "unins.exe").CanUninstall);
        Assert.True(new InstalledApp("Thing", "1", "V", "", QuietUninstallString: "unins.exe /S").CanUninstall);
    }

    /// <summary>The same product shows up in several hives and registry views. The row that knows how
    /// to uninstall itself is the useful one.</summary>
    [Fact]
    public void Deduplicates_by_name_and_version_preferring_an_uninstallable_row()
    {
        var apps = new[]
        {
            new InstalledApp("Thing", "1.0", "V", ""),
            new InstalledApp("Thing", "1.0", "V", "unins.exe"),
            new InstalledApp("thing", "2.0", "V", "unins.exe"),
            new InstalledApp("Other", "1.0", "V", "unins.exe"),
        };

        var result = InstalledAppsInventory.Deduplicate(apps);

        Assert.Equal(3, result.Count);
        Assert.Equal(new[] { "Other", "Thing", "thing" }, result.Select(a => a.DisplayName));
        Assert.Equal("unins.exe", result.Single(a => a is { DisplayName: "Thing", Version: "1.0" }).UninstallString);
    }
}

[Collection(CatalogCollection.Name)]
public class InstalledAppsFilterTests : IDisposable
{
    public InstalledAppsFilterTests() => CuratedAppCatalog.ResetToBuiltin();
    public void Dispose() => CuratedAppCatalog.ResetToBuiltin();

    private static readonly InstalledApp[] Sample =
    {
        new("Zebra Tool", "1.0", "Acme", "unins.exe", EstimatedSizeKb: 100, InstallDate: new DateTime(2024, 1, 1)),
        new("Apple Thing", "2.0", "Beta Corp", "unins.exe", EstimatedSizeKb: 9000, InstallDate: new DateTime(2025, 6, 1)),
        new("Middle App", "3.0", "", "unins.exe"),
    };

    [Fact]
    public void Sorts_by_name_by_default() =>
        Assert.Equal(new[] { "Apple Thing", "Middle App", "Zebra Tool" },
            InstalledAppsViewModel.Filter(Sample, "", false, InstalledSort.Name).Select(a => a.DisplayName));

    [Fact]
    public void Sorts_largest_first_by_size() =>
        Assert.Equal("Apple Thing",
            InstalledAppsViewModel.Filter(Sample, "", false, InstalledSort.Size)[0].DisplayName);

    [Fact]
    public void Sorts_newest_first_by_install_date() =>
        Assert.Equal("Apple Thing",
            InstalledAppsViewModel.Filter(Sample, "", false, InstalledSort.InstallDate)[0].DisplayName);

    /// <summary>A blank publisher sorts last, not first - an empty column at the top is useless.</summary>
    [Fact]
    public void Sorts_blank_publishers_last() =>
        Assert.Equal("Middle App",
            InstalledAppsViewModel.Filter(Sample, "", false, InstalledSort.Publisher)[^1].DisplayName);

    [Fact]
    public void Filters_on_name_or_publisher()
    {
        Assert.Equal("Zebra Tool",
            InstalledAppsViewModel.Filter(Sample, "zeb", false, InstalledSort.Name).Single().DisplayName);
        Assert.Equal("Apple Thing",
            InstalledAppsViewModel.Filter(Sample, "beta corp", false, InstalledSort.Name).Single().DisplayName);
        Assert.Empty(InstalledAppsViewModel.Filter(Sample, "nothing here", false, InstalledSort.Name));
    }

    /// <summary>Correlation back to the catalog: a hive row whose display name matches a catalog app
    /// is flagged, which is what routes its uninstall through the package manager.</summary>
    [Fact]
    public void Correlates_rows_to_catalog_apps_by_display_name()
    {
        CuratedAppCatalog.Apply(new[]
        {
            new CuratedApp("Acme.Zebra", "Zebra Tool", "Utilities", "Z"),
        });

        var managed = InstalledAppsViewModel.Filter(Sample, "", managedOnly: true, InstalledSort.Name);

        Assert.Equal("Zebra Tool", Assert.Single(managed).DisplayName);
        Assert.NotNull(managed[0].Curated);
        Assert.Equal("Acme.Zebra", managed[0].Curated!.WingetId);
        Assert.False(Sample[1].IsManagedByAtlas);
    }
}

public class InstalledAppsViewModelTests
{
    private sealed class RecordingHost : IInstalledAppsHost
    {
        public List<string> Uninstalled { get; } = new();
        public InstalledAppsViewModel? List { get; set; }

        public Task UninstallAsync(InstalledAppRow row)
        {
            Uninstalled.Add(row.Name);
            List?.Remove(row);   // what the real host does on success
            return Task.CompletedTask;
        }
    }

    private static (InstalledAppsViewModel List, RecordingHost Host) Build(params InstalledApp[] apps)
    {
        var host = new RecordingHost();
        var list = new InstalledAppsViewModel(host, _ => Task.FromResult<IReadOnlyList<InstalledApp>>(apps));
        host.List = list;
        return (list, host);
    }

    [Fact]
    public async Task Refresh_populates_the_rows()
    {
        var (list, _) = Build(
            new InstalledApp("Alpha", "1", "V", "unins.exe"),
            new InstalledApp("Beta", "1", "V", "unins.exe"));

        await list.RefreshAsync();

        Assert.True(list.Loaded);
        Assert.Equal(2, list.RowCount);
        Assert.False(list.IsEmpty);
        Assert.Equal("2 installed apps.", list.StatusMessage);
    }

    [Fact]
    public async Task Ensure_loaded_scans_only_once()
    {
        var calls = 0;
        var list = new InstalledAppsViewModel(new RecordingHost(), _ =>
        {
            calls++;
            return Task.FromResult<IReadOnlyList<InstalledApp>>(Array.Empty<InstalledApp>());
        });

        await list.EnsureLoadedAsync();
        await list.EnsureLoadedAsync();

        Assert.Equal(1, calls);
    }

    /// <summary>A failed registry read must leave a usable, empty list rather than take the app down.</summary>
    [Fact]
    public async Task Survives_an_inventory_failure()
    {
        var list = new InstalledAppsViewModel(new RecordingHost(),
            _ => Task.FromException<IReadOnlyList<InstalledApp>>(new InvalidOperationException("hive exploded")));

        await list.RefreshAsync();

        Assert.Equal(0, list.RowCount);
        Assert.True(list.IsEmpty);
        Assert.Contains("hive exploded", list.StatusMessage);
    }

    [Fact]
    public async Task Tracks_the_selected_count()
    {
        var (list, _) = Build(
            new InstalledApp("Alpha", "1", "V", "unins.exe"),
            new InstalledApp("Beta", "1", "V", "unins.exe"));
        await list.RefreshAsync();

        list.Rows[0].IsSelected = true;
        Assert.Equal(1, list.SelectedCount);
        Assert.True(list.HasSelection);
        Assert.Equal("Uninstall selected (1)", list.UninstallSelectedLabel);

        list.ClearSelectionCommand.Execute(null);
        Assert.Equal(0, list.SelectedCount);
        Assert.False(list.HasSelection);
    }

    [Fact]
    public async Task Uninstalls_every_selected_row_and_drops_them_from_the_list()
    {
        var (list, host) = Build(
            new InstalledApp("Alpha", "1", "V", "unins.exe"),
            new InstalledApp("Beta", "1", "V", "unins.exe"),
            new InstalledApp("Gamma", "1", "V", "unins.exe"));
        await list.RefreshAsync();

        list.Rows[0].IsSelected = true;
        list.Rows[2].IsSelected = true;
        await list.UninstallSelectedCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "Alpha", "Gamma" }, host.Uninstalled);
        Assert.Equal(new[] { "Beta" }, list.Rows.Select(r => r.Name));
        Assert.Equal(0, list.SelectedCount);
    }

    /// <summary>Rows with no usable uninstall command are skipped, not attempted.</summary>
    [Fact]
    public async Task Skips_rows_that_cannot_be_uninstalled()
    {
        var (list, host) = Build(new InstalledApp("Stub", "1", "V", ""));
        await list.RefreshAsync();

        list.Rows[0].IsSelected = true;
        await list.UninstallSelectedCommand.ExecuteAsync(null);

        Assert.Empty(host.Uninstalled);
        Assert.Single(list.Rows);
    }

    [Fact]
    public async Task Filtering_rebuilds_the_rows()
    {
        var (list, _) = Build(
            new InstalledApp("Alpha", "1", "V", "unins.exe"),
            new InstalledApp("Beta", "1", "V", "unins.exe"));
        await list.RefreshAsync();

        list.Query = "bet";

        Assert.Equal(new[] { "Beta" }, list.Rows.Select(r => r.Name));
        Assert.Equal(1, list.RowCount);
    }

    [Fact]
    public async Task Removing_the_last_match_reports_empty()
    {
        var (list, host) = Build(new InstalledApp("Alpha", "1", "V", "unins.exe"));
        await list.RefreshAsync();

        await host.UninstallAsync(list.Rows[0]);

        Assert.True(list.IsEmpty);
        Assert.Equal(0, list.RowCount);
    }
}

using System.Threading.Tasks;

namespace Atlas;

/// <summary>What an <see cref="AppTileViewModel"/> needs from whatever is hosting it: somewhere to
/// send its Install / Update / Uninstall commands, and a nudge when its checkbox changes so the
/// host can recount the selection.
///
/// Exists so a tile can be built in a test without standing up the whole catalog view model (which
/// would create a package-source registry and start a real install queue).</summary>
public interface IAppTileHost
{
    /// <summary>A tile's selection checkbox changed; recompute the selected count.</summary>
    void OnTileSelectionChanged();

    Task InstallAsync(AppTileViewModel tile);

    Task UpdateAsync(AppTileViewModel tile);

    Task UninstallAsync(AppTileViewModel tile);

    /// <summary>Hold this app at its installed version, or release it. Lives on the host because
    /// the pin is persisted in settings, which the tile has no access to.</summary>
    void TogglePin(AppTileViewModel tile);
}

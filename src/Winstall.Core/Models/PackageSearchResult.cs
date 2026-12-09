namespace Winstall.Models;

/// <summary>One row from a live package-manager search (winget / MS Store). The standalone
/// App Catalog mini-store renders these and installs the chosen one locally; a future in-console
/// browse page can reuse the same type. <see cref="Source"/> is the winget source the id belongs
/// to ("winget" or "msstore") and is required to install it unambiguously.</summary>
public sealed record PackageSearchResult(
    string Id,
    string Name,
    string Version,
    string Source,
    string? Publisher = null,
    string Glyph = "\U0001F4E6"); // package emoji fallback for live-search hits

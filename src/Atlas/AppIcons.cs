using System;
using System.Collections.Generic;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Atlas;

/// <summary>Resolves a winget id to its bundled official icon (the full-colour PNG pack embedded
/// under <c>Assets/icons</c>). Bitmaps are decoded once and cached, so the tiles/explorer can be
/// rebuilt on every search without re-reading the resources. An id with no bundled art returns
/// <c>null</c>, and the caller falls back to the emoji glyph.</summary>
public static class AppIcons
{
    private const string Prefix = "avares://Atlas/Assets/icons/";
    private static readonly Dictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The bundled icon for this winget id, or <c>null</c> if the app ships no art
    /// (or the resource failed to decode). Thread-affinity: call on the UI thread.</summary>
    public static Bitmap? ForId(string wingetId)
    {
        if (string.IsNullOrEmpty(wingetId) ||
            !CuratedAppCatalog.IconKeysById.TryGetValue(wingetId, out var key))
            return null;
        return ForKey(key);
    }

    private static Bitmap? ForKey(string key)
    {
        if (Cache.TryGetValue(key, out var cached))
            return cached;

        Bitmap? bmp = null;
        try
        {
            var uri = new Uri(Prefix + key + ".png");
            if (AssetLoader.Exists(uri))
                using (var s = AssetLoader.Open(uri))
                    bmp = new Bitmap(s);
        }
        catch
        {
            bmp = null; // a missing/corrupt asset must never crash the grid; glyph takes over
        }

        Cache[key] = bmp;
        return bmp;
    }
}

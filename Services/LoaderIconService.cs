using System;
using System.Collections.Concurrent;
using System.IO;
using Avalonia.Media.Imaging;

namespace ZenithLauncher.Services;

/// <summary>
/// Serves mod-loader logos and neutral identifiers shipped as PNGs in Assets/Loaders.
/// Loaded once per process and cached.
/// </summary>
public static class LoaderIconService
{
    private static readonly ConcurrentDictionary<string, Bitmap?> Cache = new();

    // The same project-owned anvil identifies Forge and the CurseForge source.
    public static Bitmap? ForgeMarker => GetIcon("Forge");
    // Catalog-only tint preserves the exact Forge silhouette; the loader and import marker stay silver.
    public static Bitmap? CurseForgeCatalogMarker => Cache.GetOrAdd("curseforge-marker", LoadFromDisk);

    public static Bitmap? GetIcon(string? loaderName)
    {
        if (string.IsNullOrWhiteSpace(loaderName)) return null;
        var key = Normalize(loaderName);
        if (key.Length == 0) return null;
        if (Cache.TryGetValue(key, out var bmp)) return bmp;

        bmp = LoadFromDisk(key);
        Cache[key] = bmp;
        return bmp;
    }

    public static bool HasIcon(string? loaderName)
    {
        var key = string.IsNullOrWhiteSpace(loaderName) ? "" : Normalize(loaderName);
        return key.Length > 0 && GetIcon(loaderName) != null;
    }

    /// <summary>Maps any display-name variant ("NeoForge 1.21", "forge", ...) to its asset file.</summary>
    private static string Normalize(string loaderName)
    {
        var n = loaderName.ToLowerInvariant();
        if (n.Contains("neoforge")) return "neoforge";
        if (n.Contains("forge")) return "forge";
        if (n.Contains("fabric")) return "fabric";
        if (n.Contains("quilt")) return "quilt";
        if (n.Contains("optifine")) return "optifine";
        if (n.Contains("vanilla") || n.Contains("release") || n.Contains("minecraft")) return "vanilla";
        return "";
    }

    private static Bitmap? LoadFromDisk(string key)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Loaders", key + ".png");
            if (!File.Exists(path)) return null;
            using var fs = File.OpenRead(path);
            return key is "neoforge" or "quilt" or "vanilla" ? Bitmap.DecodeToWidth(fs, 64) : new Bitmap(fs);
        }
        catch
        {
            return null;
        }
    }
}

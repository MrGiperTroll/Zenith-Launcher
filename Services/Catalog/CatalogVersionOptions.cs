using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using CmlLib.Core;

namespace ZenithLauncher.Services.Catalog;

internal static class CatalogVersionOptions
{
    // Cached providers may complete synchronously. Keep their parsing and
    // first-use initialization off the navigation command's UI thread.
    internal static Task<(List<string> Versions, bool FromCatalog)> RunOnWorkerAsync(
        Func<Task<(List<string> Versions, bool FromCatalog)>> load) =>
        Task.Run(load);

    internal static async Task<(List<string> Versions, bool FromCatalog)> LoadAsync()
    {
        try
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var offset in new[] { 0, 100, 200 })
            {
                var page = await ModrinthApiService.SearchAsync("", "", Array.Empty<string>(), "modpack", "downloads", offset, 100);
                if (page == null || page.Hits.Count == 0) break;
                foreach (var hit in page.Hits)
                    foreach (var v in hit.GameVersions)
                        if (IsStableRelease(v))
                            found.Add(v);
                if (page.Offset + page.Hits.Count >= page.TotalHits) break;
            }

            if (found.Count == 0) throw new Exception("empty");

            var sorted = found.OrderByDescending(ParseVersion).ToList();
            return (sorted, true);
        }
        catch
        {
            var path = new MinecraftPath(ZenithPaths.AppDataDir);
            var launcher = new MinecraftLauncher(path);
            var versions = await LaunchService.WithManifestRetryAsync(() => launcher.GetAllVersionsAsync().AsTask());
            var releases = versions
                .Where(v => v.Type == "release")
                .Select(v => v.Name)
                .Where(IsStableRelease)
                .Distinct()
                .OrderByDescending(ParseVersion)
                .ToList();
            return (releases, false);
        }
    }

    private static bool IsStableRelease(string version)
    {
        if (string.IsNullOrWhiteSpace(version)) return false;
        return Regex.IsMatch(version, @"^\d+\.\d+(\.\d+)?$");
    }

    private static long ParseVersion(string version)
    {
        var parts = version.Split('.');
        long key = 0;
        for (int i = 0; i < 3; i++)
        {
            key *= 1000;
            if (i < parts.Length && long.TryParse(parts[i], out var n))
                key += Math.Min(n, 999);
        }
        return key;
    }

    internal static List<(string Id, string DisplayName)> Loaders(string version)
    {
        long key = string.IsNullOrWhiteSpace(version) ? long.MaxValue : ParseVersion(version);
        var defs = new List<(string Id, string DisplayName)>();
        if (key >= ParseVersion("1.14")) defs.Add(("fabric", "Fabric"));
        if (key >= ParseVersion("1.1")) defs.Add(("forge", "Forge"));
        if (key >= ParseVersion("1.20")) defs.Add(("neoforge", "NeoForge"));
        if (key >= ParseVersion("1.14")) defs.Add(("quilt", "Quilt"));
        return defs;
    }
}

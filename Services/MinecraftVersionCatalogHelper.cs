using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CmlLib.Core;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services;

/// <summary>
/// Shared helper for loading, caching, and filtering Minecraft game versions
/// from CmlLib / Mojang manifest and <c>versions_cache.json</c>.
/// </summary>
public static class MinecraftVersionCatalogHelper
{
    private static readonly Regex SnapshotPattern = new(
        @"^\d{2}w\d{2}[a-z]$|-pre\d*|-rc\d*|snapshot|combat|experimental",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string VersionCachePath => Path.Combine(ZenithPaths.AppDataDir, "versions_cache.json");

    public static async Task<List<CachedVersionEntry>> LoadVersionsAsync(CancellationToken cancellationToken = default)
    {
        var entries = new List<CachedVersionEntry>();
        try
        {
            var path = new MinecraftPath(ZenithPaths.AppDataDir);
            var launcher = new MinecraftLauncher(path);
            var versions = await LaunchService.WithManifestRetryAsync(
                () => launcher.GetAllVersionsAsync(cancellationToken).AsTask(),
                cancellationToken).ConfigureAwait(false);

            foreach (var v in versions)
            {
                if (string.IsNullOrWhiteSpace(v.Name) || ModLoaderService.IsLoaderProfileId(v.Name))
                    continue;

                entries.Add(new CachedVersionEntry
                {
                    Name = v.Name,
                    Type = v.Type ?? string.Empty,
                    ReleaseTime = string.Empty
                });
            }

            if (entries.Count > 0)
            {
                SaveVersionCache(entries);
                return entries;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[VersionCatalog] Live version load failed, falling back to cache: {ex.Message}");
        }

        entries = LoadVersionCache();
        if (entries.Count == 0)
        {
            entries.Add(new CachedVersionEntry { Name = "1.21.4", Type = "release", ReleaseTime = string.Empty });
            entries.Add(new CachedVersionEntry { Name = "1.21.1", Type = "release", ReleaseTime = string.Empty });
            entries.Add(new CachedVersionEntry { Name = "1.20.4", Type = "release", ReleaseTime = string.Empty });
            entries.Add(new CachedVersionEntry { Name = "1.20.1", Type = "release", ReleaseTime = string.Empty });
            entries.Add(new CachedVersionEntry { Name = "1.19.2", Type = "release", ReleaseTime = string.Empty });
            entries.Add(new CachedVersionEntry { Name = "1.16.5", Type = "release", ReleaseTime = string.Empty });
        }

        return entries;
    }

    public static List<CachedVersionEntry> LoadVersionCache()
    {
        var entries = new List<CachedVersionEntry>();
        if (!File.Exists(VersionCachePath))
            return entries;

        try
        {
            var cached = JsonSerializer.Deserialize(
                File.ReadAllText(VersionCachePath),
                LauncherJsonContext.Default.ListCachedVersionEntry);
            if (cached != null)
            {
                foreach (var item in cached)
                {
                    if (!string.IsNullOrWhiteSpace(item.Name) && !ModLoaderService.IsLoaderProfileId(item.Name))
                        entries.Add(item);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LauncherLog.Warn($"[VersionCatalog] Failed to read versions cache: {ex.Message}");
        }

        return entries;
    }

    public static void SaveVersionCache(List<CachedVersionEntry> entries)
    {
        try
        {
            var dir = Path.GetDirectoryName(VersionCachePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(entries, LauncherJsonContext.Compact.ListCachedVersionEntry);
            AtomicFileWriter.WriteAllText(VersionCachePath, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LauncherLog.Warn($"[VersionCatalog] Failed to save versions cache: {ex.Message}");
        }
    }

    public static List<string> FilterVersions(
        IEnumerable<CachedVersionEntry> allVersions,
        bool includeSnapshots,
        string? searchText,
        string? alwaysIncludeVersion = null)
    {
        var query = searchText?.Trim() ?? string.Empty;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var filtered = new List<string>();

        foreach (var entry in allVersions)
        {
            if (string.IsNullOrWhiteSpace(entry.Name) || ModLoaderService.IsLoaderProfileId(entry.Name))
                continue;

            var isAlwaysIncluded = !string.IsNullOrWhiteSpace(alwaysIncludeVersion)
                && string.Equals(entry.Name, alwaysIncludeVersion, StringComparison.OrdinalIgnoreCase);

            if (!includeSnapshots && !isAlwaysIncluded && !IsReleaseEntry(entry))
                continue;

            if (!string.IsNullOrEmpty(query) &&
                !entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (seen.Add(entry.Name))
                filtered.Add(entry.Name);
        }

        if (!string.IsNullOrWhiteSpace(alwaysIncludeVersion)
            && (string.IsNullOrEmpty(query) || alwaysIncludeVersion.Contains(query, StringComparison.OrdinalIgnoreCase))
            && seen.Add(alwaysIncludeVersion))
        {
            filtered.Insert(0, alwaysIncludeVersion);
        }

        return filtered;
    }

    public static bool IsReleaseEntry(CachedVersionEntry entry)
    {
        if (entry.Type.Equals("release", StringComparison.OrdinalIgnoreCase))
            return true;

        if (entry.Type.Equals("snapshot", StringComparison.OrdinalIgnoreCase)
            || entry.Type.Equals("old_beta", StringComparison.OrdinalIgnoreCase)
            || entry.Type.Equals("old_alpha", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !SnapshotPattern.IsMatch(entry.Name);
    }
}

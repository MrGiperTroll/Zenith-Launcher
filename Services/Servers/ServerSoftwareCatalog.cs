using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services.Servers;

/// <summary>
/// Compatibility matrix and online version catalog for supported Minecraft server cores
/// (Vanilla, Paper, Purpur, Spigot, Fabric, Forge, NeoForge).
/// </summary>
public static class ServerSoftwareCatalog
{
    internal const string MojangManifestUrl = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
    internal static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    private static readonly ConcurrentDictionary<string, List<string>> SoftwareVersionsCache =
        new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<ServerSoftwareOption> AvailableSoftware { get; } = new List<ServerSoftwareOption>
    {
        new("vanilla", "Vanilla"),
        new("paper", "Paper"),
        new("purpur", "Purpur"),
        new("spigot", "Spigot"),
        new("fabric", "Fabric"),
        new("forge", "Forge"),
        new("neoforge", "NeoForge")
    };

    public static IReadOnlyList<ServerSoftwareOption> GetCompatibleSoftware(string mcVersion)
    {
        var list = new List<ServerSoftwareOption>
        {
            new("vanilla", "Vanilla")
        };

        if (string.IsNullOrWhiteSpace(mcVersion)) return AvailableSoftware;

        var v = ParseVersionParts(mcVersion);
        bool isSnapshotOrTest = mcVersion.Contains("w") || mcVersion.Contains("pre") || mcVersion.Contains("rc") || mcVersion.Contains("Snapshot");

        // Spigot: >= 1.8 (or 1.4.7+)
        if (v.Minor >= 8 || v.Major > 1)
        {
            list.Add(new("spigot", "Spigot"));
        }

        // Paper: >= 1.8.8
        if (v.Minor > 8 || (v.Minor == 8 && v.Patch >= 8) || v.Major > 1)
        {
            list.Add(new("paper", "Paper"));
        }

        // Purpur: >= 1.14.1
        if (v.Minor >= 14 || v.Major > 1)
        {
            list.Add(new("purpur", "Purpur"));
        }

        // Fabric: >= 1.14 or modern snapshots
        if (v.Minor >= 14 || v.Major > 1 || (isSnapshotOrTest && (mcVersion.StartsWith("19w") || mcVersion.StartsWith("2"))))
        {
            list.Add(new("fabric", "Fabric"));
        }

        // Forge: >= 1.1 up to 1.20.6 (Forge does not support vanilla snapshots without port)
        if (v.Minor >= 1 && !isSnapshotOrTest)
        {
            list.Add(new("forge", "Forge"));
        }

        // NeoForge: >= 1.20.2
        if (!isSnapshotOrTest && ((v.Minor == 20 && v.Patch >= 2) || v.Minor > 20 || v.Major > 1))
        {
            list.Add(new("neoforge", "NeoForge"));
        }

        return list;
    }

    public static bool IsSoftwareCompatibleWithVersion(string softwareId, string mcVersion)
    {
        if (string.IsNullOrWhiteSpace(softwareId) || softwareId.Equals("vanilla", StringComparison.OrdinalIgnoreCase))
            return true;

        if (string.IsNullOrWhiteSpace(mcVersion)) return true;

        var v = ParseVersionParts(mcVersion);
        bool isSnapshotOrTest = mcVersion.Contains("w") || mcVersion.Contains("pre") || mcVersion.Contains("rc") || mcVersion.Contains("Snapshot");

        switch (softwareId.ToLowerInvariant())
        {
            case "spigot":
                return v.Minor >= 8 || v.Major > 1;
            case "paper":
                return (v.Minor > 8 || (v.Minor == 8 && v.Patch >= 8) || v.Major > 1) && !isSnapshotOrTest;
            case "purpur":
                return (v.Minor >= 14 || v.Major > 1) && !isSnapshotOrTest;
            case "fabric":
                return (v.Minor >= 14 || v.Major > 1 || (isSnapshotOrTest && (mcVersion.StartsWith("19w") || mcVersion.StartsWith("2"))));
            case "forge":
                return v.Minor >= 1 && !isSnapshotOrTest;
            case "neoforge":
                return !isSnapshotOrTest && ((v.Minor == 20 && v.Patch >= 2) || v.Minor > 20 || v.Major > 1);
            default:
                return true;
        }
    }

    private static (int Major, int Minor, int Patch) ParseVersionParts(string version)
    {
        var parts = version.Split('.');
        int maj = 1, min = 0, patch = 0;
        if (parts.Length > 0 && int.TryParse(parts[0], out var p0)) maj = p0;
        if (parts.Length > 1 && int.TryParse(parts[1], out var p1)) min = p1;
        if (parts.Length > 2 && int.TryParse(parts[2], out var p2)) patch = p2;
        return (maj, min, patch);
    }

    public static async Task<List<string>> GetPopularReleaseVersionsAsync(CancellationToken ct = default)
    {
        return await GetServerVersionsAsync(true, false, false, false, ct);
    }

    public static async Task<List<string>> GetServerVersionsAsync(bool showReleases, bool showSnapshots, bool showBetas, bool showAlphas, CancellationToken ct = default)
    {
        try
        {
            var json = await Http.GetStringAsync(MojangManifestUrl, ct);
            using var doc = JsonDocument.Parse(json);
            var versions = new List<string>();
            if (doc.RootElement.TryGetProperty("versions", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    var type = item.TryGetProperty("type", out var t) ? t.GetString() : "";
                    var id = item.TryGetProperty("id", out var i) ? i.GetString() : "";
                    if (string.IsNullOrWhiteSpace(id)) continue;

                    bool include = false;
                    if (type == "release" && showReleases) include = true;
                    else if (type == "snapshot" && showSnapshots) include = true;
                    else if (type == "old_beta" && showBetas) include = true;
                    else if (type == "old_alpha" && showAlphas) include = true;

                    if (include) versions.Add(id);
                }
            }
            if (versions.Count > 0) return versions;
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to fetch Mojang manifest for server versions", ex);
        }

        // Fallback default popular versions if offline
        return new List<string> { "1.21.4", "1.21.1", "1.20.4", "1.20.1", "1.19.4", "1.18.2", "1.16.5", "1.12.2" };
    }

    public static async Task<List<string>> GetVersionsForSoftwareAsync(
        string softwareId,
        bool showReleases,
        bool showSnapshots,
        bool showBetas,
        bool showAlphas,
        CancellationToken ct = default)
    {
        var cacheKey = $"{softwareId}_{showReleases}_{showSnapshots}_{showBetas}_{showAlphas}";
        if (SoftwareVersionsCache.TryGetValue(cacheKey, out var cached) && cached.Count > 0)
        {
            return cached;
        }

        var mojangVersions = await GetServerVersionsAsync(true, true, true, true, ct);
        var mojangOrder = mojangVersions.Select((v, idx) => (v, idx)).ToDictionary(x => x.v, x => x.idx, StringComparer.OrdinalIgnoreCase);

        List<string> result = new();

        switch (softwareId.ToLowerInvariant())
        {
            case "vanilla":
                result = await GetServerVersionsAsync(showReleases, showSnapshots, showBetas, showAlphas, ct);
                break;

            case "paper":
                result = await FetchPaperVersionsAsync(mojangOrder, showReleases, showSnapshots, ct);
                break;

            case "purpur":
                result = await FetchPurpurVersionsAsync(mojangOrder, showReleases, showSnapshots, ct);
                break;

            case "fabric":
                result = await FetchFabricVersionsAsync(mojangOrder, showReleases, showSnapshots, ct);
                break;

            case "forge":
                result = await FetchForgeVersionsAsync(mojangOrder, showReleases, showSnapshots, ct);
                break;

            case "neoforge":
                result = await FetchNeoForgeVersionsAsync(mojangOrder, showReleases, showSnapshots, ct);
                break;

            case "spigot":
                result = await FetchSpigotVersionsAsync(mojangOrder, showReleases, showSnapshots, ct);
                break;

            default:
                result = mojangVersions.Where(v => IsSoftwareCompatibleWithVersion(softwareId, v)).ToList();
                break;
        }

        if (result.Count == 0)
        {
            result = mojangVersions.Where(v => IsSoftwareCompatibleWithVersion(softwareId, v)).ToList();
        }

        SoftwareVersionsCache[cacheKey] = result;
        return result;
    }

    private static async Task<List<string>> FetchPaperVersionsAsync(Dictionary<string, int> mojangOrder, bool showReleases, bool showSnapshots, CancellationToken ct)
    {
        try
        {
            var json = await Http.GetStringAsync("https://fill.papermc.io/v3/projects/paper", ct);
            using var doc = JsonDocument.Parse(json);
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (doc.RootElement.TryGetProperty("versions", out var versObj) && versObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in versObj.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in prop.Value.EnumerateArray())
                        {
                            var s = el.GetString();
                            if (!string.IsNullOrWhiteSpace(s))
                            {
                                bool isSnap = s.Contains("-rc") || s.Contains("-pre") || s.Contains("w");
                                if (isSnap && !showSnapshots) continue;
                                if (!isSnap && !showReleases) continue;
                                set.Add(s);
                            }
                        }
                    }
                }
            }

            if (set.Count > 0)
            {
                return set.OrderBy(v => mojangOrder.TryGetValue(v, out var idx) ? idx : int.MaxValue).ToList();
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Failed to fetch Paper versions from v3 API: {ex.Message}");
        }

        return new();
    }

    private static async Task<List<string>> FetchPurpurVersionsAsync(Dictionary<string, int> mojangOrder, bool showReleases, bool showSnapshots, CancellationToken ct)
    {
        try
        {
            var json = await Http.GetStringAsync("https://api.purpurmc.org/v2/purpur", ct);
            using var doc = JsonDocument.Parse(json);
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (doc.RootElement.TryGetProperty("versions", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                {
                    var s = el.GetString();
                    if (!string.IsNullOrWhiteSpace(s))
                    {
                        bool isSnap = s.Contains("-rc") || s.Contains("-pre") || s.Contains("w");
                        if (isSnap && !showSnapshots) continue;
                        if (!isSnap && !showReleases) continue;
                        set.Add(s);
                    }
                }
            }

            if (set.Count > 0)
            {
                return set.OrderBy(v => mojangOrder.TryGetValue(v, out var idx) ? idx : int.MaxValue).ToList();
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Failed to fetch Purpur versions: {ex.Message}");
        }

        return new();
    }

    private static async Task<List<string>> FetchFabricVersionsAsync(Dictionary<string, int> mojangOrder, bool showReleases, bool showSnapshots, CancellationToken ct)
    {
        try
        {
            var json = await Http.GetStringAsync("https://meta.fabricmc.net/v2/versions/game", ct);
            using var doc = JsonDocument.Parse(json);
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    var v = el.TryGetProperty("version", out var vProp) ? vProp.GetString() : null;
                    bool stable = el.TryGetProperty("stable", out var sProp) && sProp.GetBoolean();
                    if (!string.IsNullOrWhiteSpace(v))
                    {
                        if (!stable && !showSnapshots) continue;
                        if (stable && !showReleases) continue;
                        set.Add(v);
                    }
                }
            }

            if (set.Count > 0)
            {
                return set.OrderBy(v => mojangOrder.TryGetValue(v, out var idx) ? idx : int.MaxValue).ToList();
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Failed to fetch Fabric versions: {ex.Message}");
        }

        return new();
    }

    private static async Task<List<string>> FetchNeoForgeVersionsAsync(Dictionary<string, int> mojangOrder, bool showReleases, bool showSnapshots, CancellationToken ct)
    {
        try
        {
            var modLoaderService = new ModLoaderService();
            await modLoaderService.InitializeDatabaseAsync();
            var set = modLoaderService.GetCachedSupportedVersions("NeoForge");
            if (set != null && set.Count > 0)
            {
                return set
                    .Where(v => showSnapshots || (!v.Contains("w") && !v.Contains("pre") && !v.Contains("rc")))
                    .OrderBy(v => mojangOrder.TryGetValue(v, out var idx) ? idx : int.MaxValue)
                    .ToList();
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Failed to fetch NeoForge versions: {ex.Message}");
        }

        return new();
    }

    private static async Task<List<string>> FetchForgeVersionsAsync(Dictionary<string, int> mojangOrder, bool showReleases, bool showSnapshots, CancellationToken ct)
    {
        try
        {
            var modLoaderService = new ModLoaderService();
            await modLoaderService.InitializeDatabaseAsync();
            var set = modLoaderService.GetCachedSupportedVersions("Forge");
            if (set != null && set.Count > 0)
            {
                return set
                    .Where(v => showSnapshots || (!v.Contains("w") && !v.Contains("pre") && !v.Contains("rc")))
                    .OrderBy(v => mojangOrder.TryGetValue(v, out var idx) ? idx : int.MaxValue)
                    .ToList();
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Failed to fetch Forge versions: {ex.Message}");
        }

        return new();
    }

    private static async Task<List<string>> FetchSpigotVersionsAsync(Dictionary<string, int> mojangOrder, bool showReleases, bool showSnapshots, CancellationToken ct)
    {
        var list = mojangOrder.Keys
            .Where(v =>
            {
                var p = ParseVersionParts(v);
                bool isSnap = v.Contains("w") || v.Contains("pre") || v.Contains("rc");
                if (isSnap && !showSnapshots) return false;
                if (!isSnap && !showReleases) return false;
                return p.Minor >= 8 || p.Major > 1;
            })
            .OrderBy(v => mojangOrder.TryGetValue(v, out var idx) ? idx : int.MaxValue)
            .ToList();
        return await Task.FromResult(list);
    }
}

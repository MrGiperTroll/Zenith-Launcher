using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.Services;

public sealed class ModrinthSearchPage
{
    public List<CatalogHit> Hits { get; }
    public int Offset { get; }
    public int Limit { get; }
    public int Consumed { get; init; }
    public int TotalHits { get; }

    public ModrinthSearchPage(List<CatalogHit> hits, int offset, int limit, int totalHits)
    {
        Hits = hits;
        Offset = offset;
        Limit = limit;
        TotalHits = totalHits;
    }
}

public sealed class ModrinthDependency
{
    public string ProjectId { get; init; } = "";
    public string VersionId { get; init; } = "";
    public string DependencyType { get; init; } = "";
}

    public sealed class ModrinthVersionDownload
{
    internal ModrinthVersionDownload WithFileName(string name) => new()
    {
        Id = Id, Name = Name, VersionNumber = VersionNumber, FileName = name, FileUrl = FileUrl,
        FileSize = FileSize, Sha512 = Sha512, Sha1 = Sha1, GameVersions = GameVersions, Loaders = Loaders, Dependencies = Dependencies
    };
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string VersionNumber { get; init; } = "";
    public string FileName { get; init; } = "";
    public string FileUrl { get; init; } = "";
    public long FileSize { get; init; }
    public string? Sha512 { get; init; }
    public string? Sha1 { get; init; }
    public string[] GameVersions { get; init; } = Array.Empty<string>();
    public string[] Loaders { get; init; } = Array.Empty<string>();
    public List<ModrinthDependency> Dependencies { get; init; } = new();
}

/// <summary>Minimal Modrinth API v2 client: search with exact game-version/loader facets, version lookup and downloads.</summary>
public static class ModrinthApiService
{
    private const string ApiBase = "https://api.modrinth.com/v2";

    private static readonly SocketsHttpHandler HttpHandler = new()
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(15),
        MaxConnectionsPerServer = 6,
        AutomaticDecompression = System.Net.DecompressionMethods.All
    };

    private static readonly HttpClient Http = new(HttpHandler)
    {
        Timeout = TimeSpan.FromSeconds(45),
        DefaultRequestHeaders =
        {
            { "User-Agent", "ZenithLauncher/1.0 (ZenithMGT)" },
            { "Accept", "application/json" }
        }
    };

    private const int MaxIconRedirects = 5;
    private const int MaxIconBytes = 8 * 1024 * 1024;

    private static readonly HttpClient IconHttp = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
        MaxConnectionsPerServer = 8,
        AutomaticDecompression = System.Net.DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromSeconds(15),
        DefaultRequestHeaders =
        {
            { "User-Agent", "ZenithLauncher/1.0 (ZenithMGT)" }
        }
    };

    private static readonly ZenithLauncher.Common.Utils.LruCache<string, byte[]> IconMemoryCache = new(20, comparer: StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Task<byte[]?>> InFlightIcons = new(StringComparer.OrdinalIgnoreCase);

    public static void ClearMemoryCache() => IconMemoryCache.Clear();
    private static readonly string IconDiskCacheDir = Path.Combine(ZenithPaths.AppDataDir, "cache", "icons");

    public static async Task<ModrinthSearchPage?> SearchAsync(
        string query, string gameVersion, IReadOnlyList<string> loaderFacets, int offset, int limit = 20, CancellationToken cancellationToken = default)
        => await SearchAsync(query, gameVersion, loaderFacets, null, "relevance", offset, limit, cancellationToken);

    public static async Task<ModrinthSearchPage?> SearchAsync(
        string query, string gameVersion, IReadOnlyList<string> loaderFacets, string? projectType, string sortIndex, int offset, int limit = 20, CancellationToken cancellationToken = default)
        => await SearchAsync(query, gameVersion, loaderFacets, projectType, sortIndex, Array.Empty<string>(), offset, limit, cancellationToken);

    public static async Task<ModrinthSearchPage?> SearchAsync(
        string query, string gameVersion, IReadOnlyList<string> loaderFacets, string? projectType, string sortIndex, IReadOnlyList<string> categoryTags, int offset, int limit = 20, CancellationToken cancellationToken = default, IReadOnlyList<string>? gameVersions = null)
        => await SearchAsync(query, gameVersion, loaderFacets, !string.IsNullOrWhiteSpace(projectType) ? new[] { projectType } : null, sortIndex, categoryTags, offset, limit, cancellationToken, gameVersions);

    public static async Task<ModrinthSearchPage?> SearchAsync(
        string query, string gameVersion, IReadOnlyList<string> loaderFacets, IReadOnlyList<string>? projectTypes, string sortIndex, IReadOnlyList<string> categoryTags, int offset, int limit = 20, CancellationToken cancellationToken = default, IReadOnlyList<string>? gameVersions = null)
    {
        var facets = new List<string[]>();
        if (gameVersions != null && gameVersions.Count > 0)
        {
            var cleanVersions = gameVersions.Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => $"versions:{v.Trim()}")
                .Distinct()
                .ToArray();
            if (cleanVersions.Length > 0)
                facets.Add(cleanVersions);
        }
        else if (!string.IsNullOrWhiteSpace(gameVersion))
            facets.Add(new[] { $"versions:{gameVersion}" });
        if (loaderFacets.Count > 0)
        {
            var cleanLoaders = loaderFacets.Where(l => !string.IsNullOrWhiteSpace(l))
                .Select(l =>
                {
                    var trim = l.Trim().ToLowerInvariant();
                    if (trim == "neoforged") trim = "neoforge";
                    return $"categories:{trim}";
                })
                .Distinct()
                .ToArray();
            if (cleanLoaders.Length > 0)
                facets.Add(cleanLoaders);
        }
        if (projectTypes != null && projectTypes.Count > 0)
        {
            var cleanTypes = projectTypes.Where(pt => !string.IsNullOrWhiteSpace(pt))
                .Select(pt => $"project_type:{pt.Trim()}")
                .Distinct()
                .ToArray();
            if (cleanTypes.Length > 0)
                facets.Add(cleanTypes);
        }
        var resTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "16x", "32x", "48x", "64x", "128x", "256x", "512x+", "8x-"
        };
        var selectedResolutions = new List<string>();

        if (categoryTags.Count > 0)
        {
            var resList = new List<string>();
            var otherList = new List<string>();

            foreach (var t in categoryTags)
            {
                if (string.IsNullOrWhiteSpace(t)) continue;
                var trimmed = t.Trim().ToLowerInvariant();
                if (resTags.Contains(trimmed))
                {
                    resList.Add(trimmed);
                    selectedResolutions.Add(trimmed);
                }
                else
                {
                    otherList.Add(trimmed);
                }
            }

            // Resolution facets: if one or more resolutions selected, group them in an OR facet
            if (resList.Count > 0)
            {
                facets.Add(resList.Select(r => $"categories:{r}").Distinct().ToArray());
            }

            bool isModpack = projectTypes != null && projectTypes.Contains("modpack");
            bool isShader = projectTypes != null && projectTypes.Contains("shader");

            // General category tags: each category is its own facet (or grouped OR facet for aliases)
            foreach (var cat in otherList.Distinct())
            {
                if (isModpack)
                {
                    if (cat == "exploration")
                    {
                        facets.Add(new[] { "categories:adventure" });
                        continue;
                    }
                }
                else if (isShader)
                {
                    switch (cat)
                    {
                        case "realistic":
                            facets.Add(new[] { "categories:realistic", "categories:semi-realistic" });
                            continue;
                        case "vanilla" or "vanilla-like":
                            facets.Add(new[] { "categories:vanilla-like" });
                            continue;
                        case "fantasy":
                            facets.Add(new[] { "categories:fantasy" });
                            continue;
                        case "performance":
                            facets.Add(new[] { "categories:low", "categories:potato", "categories:medium" });
                            continue;
                        case "soft":
                            facets.Add(new[] { "categories:atmosphere", "categories:bloom" });
                            continue;
                        case "vibrant":
                            facets.Add(new[] { "categories:colored-lighting", "categories:bloom" });
                            continue;
                    }
                }

                facets.Add(new[] { $"categories:{cat}" });
            }
        }

        var url = $"{ApiBase}/search?limit={limit}&offset={offset}&index={Uri.EscapeDataString(sortIndex)}";
        if (!string.IsNullOrWhiteSpace(query))
            url += "&query=" + Uri.EscapeDataString(query.Trim());
        url += "&facets=" + Uri.EscapeDataString(JsonSerializer.Serialize(facets));

        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        return ParseSearchPage(doc.RootElement, selectedResolutions, query);
    }

    private static ModrinthSearchPage? ParseSearchPage(JsonElement root, IReadOnlyList<string> selectedResolutions, string? query = null)
    {
        var hits = new List<CatalogHit>();
        var totalHits = root.TryGetProperty("total_hits", out var th) ? th.GetInt32() : 0;
        var offset = root.TryGetProperty("offset", out var off) ? off.GetInt32() : 0;
        var limit = root.TryGetProperty("limit", out var lim) ? lim.GetInt32() : 20;

        if (root.TryGetProperty("hits", out var hitsArr) && hitsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var hit in hitsArr.EnumerateArray())
            {
                var cats = GetStringArray(hit, "categories");
                var addCats = GetStringArray(hit, "additional_categories");
                var allCats = cats.Concat(addCats).ToArray();

                if (selectedResolutions.Count > 0 &&
                    !allCats.Any(c => selectedResolutions.Contains(c, StringComparer.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var loaders = cats.Where(c => c is "fabric" or "forge" or "neoforge" or "neoforged" or "quilt" or "iris" or "optifine").ToArray();
                var otherCats = cats.Where(c => c is not "fabric" and not "forge" and not "neoforge" and not "neoforged" and not "quilt" and not "iris" and not "optifine").ToArray();
                var updatedStr = GetString(hit, "date_modified");
                DateTime.TryParse(updatedStr, out var updated);
                hits.Add(new CatalogHit
                {
                    Source = ContentSource.Modrinth,
                    ProjectId = GetString(hit, "project_id") ?? "",
                    Slug = GetString(hit, "slug") ?? "",
                    Title = GetString(hit, "title") ?? GetString(hit, "slug") ?? "",
                    Author = GetString(hit, "author") ?? "",
                    Description = GetString(hit, "description") ?? "",
                    Downloads = GetLong(hit, "downloads"),
                    Follows = GetLong(hit, "follows"),
                    IconUrl = GetString(hit, "icon_url") ?? "",
                    GameVersions = GetStringArray(hit, "versions"),
                    Categories = otherCats,
                    Loaders = loaders,
                    Updated = updated,
                    ProjectType = GetString(hit, "project_type") ?? "mod"
                });
            }
        }

        if (!string.IsNullOrWhiteSpace(query) && hits.Count > 1)
        {
            var trimmed = query.Trim();
            hits.Sort((a, b) =>
            {
                bool aExact = string.Equals(a.Title, trimmed, StringComparison.OrdinalIgnoreCase) || string.Equals(a.Slug, trimmed, StringComparison.OrdinalIgnoreCase);
                bool bExact = string.Equals(b.Title, trimmed, StringComparison.OrdinalIgnoreCase) || string.Equals(b.Slug, trimmed, StringComparison.OrdinalIgnoreCase);
                if (aExact && !bExact) return -1;
                if (!aExact && bExact) return 1;

                bool aStarts = a.Title.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase) || a.Slug.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase);
                bool bStarts = b.Title.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase) || b.Slug.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase);
                if (aStarts && !bStarts) return -1;
                if (!aStarts && bStarts) return 1;

                return 0;
            });
        }

        return new ModrinthSearchPage(hits, offset, limit, totalHits)
        {
            Consumed = hitsArr.ValueKind == JsonValueKind.Array ? hitsArr.GetArrayLength() : 0
        };
    }

    internal static async Task<string> ResolveVersionProjectAsync(string versionId, CancellationToken token)
    {
        using var response = await Http.GetAsync($"{ApiBase}/version/{Uri.EscapeDataString(versionId)}", token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        return GetString(doc.RootElement, "project_id") ?? "";
    }

    /// <summary>Finds the newest version of a project that matches the exact game version and loader(s).</summary>
    public static async Task<ModrinthVersionDownload?> GetLatestVersionAsync(
        string projectId, string gameVersion, IReadOnlyList<string> loaderFacets, CancellationToken token = default,
        string? requiredVersionId = null)
    {
        var url = $"{ApiBase}/project/{Uri.EscapeDataString(projectId)}/version";
        var queryParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(gameVersion))
            queryParts.Add($"game_versions={Uri.EscapeDataString(JsonSerializer.Serialize(new[] { gameVersion }))}");
        if (loaderFacets.Count > 0)
            queryParts.Add($"loaders={Uri.EscapeDataString(JsonSerializer.Serialize(loaderFacets))}");
        if (queryParts.Count > 0)
            url += "?" + string.Join("&", queryParts);

        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;

        foreach (var v in doc.RootElement.EnumerateArray())
        {
            if (!string.IsNullOrWhiteSpace(requiredVersionId) && GetString(v, "id") != requiredVersionId) continue;
            if (!v.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) continue;

            JsonElement chosen = default;
            var found = false;
            foreach (var f in files.EnumerateArray().Take(8))
            {
                if (f.TryGetProperty("primary", out var pr) && pr.ValueKind == JsonValueKind.True)
                {
                    chosen = f;
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                foreach (var f in files.EnumerateArray().Take(8))
                {
                    chosen = f;
                    found = true;
                    break;
                }
            }
            if (!found) continue;

            var fileName = GetString(chosen, "filename");
            var fileUrl = GetString(chosen, "url");
            if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(fileUrl)) continue;

            var deps = new List<ModrinthDependency>();
            if (v.TryGetProperty("dependencies", out var depsEl) && depsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in depsEl.EnumerateArray())
                {
                    var type = GetString(d, "dependency_type") ?? "";
                    var pid = GetString(d, "project_id") ?? "";
                    var vid = GetString(d, "version_id") ?? "";
                    if (!string.IsNullOrWhiteSpace(pid) || type == "required")
                        deps.Add(new ModrinthDependency { ProjectId = pid, VersionId = vid, DependencyType = type });
                }
            }

            var gameVers = GetStringArray(v, "game_versions");
            var loaders = GetStringArray(v, "loaders");

            string? sha512 = null, sha1 = null;
            if (chosen.TryGetProperty("hashes", out var hashesEl) && hashesEl.ValueKind == JsonValueKind.Object)
            {
                sha512 = GetString(hashesEl, "sha512");
                sha1 = GetString(hashesEl, "sha1");
            }

            return new ModrinthVersionDownload
            {
                Id = GetString(v, "id") ?? "",
                Name = GetString(v, "name") ?? "",
                VersionNumber = GetString(v, "version_number") ?? "",
                FileName = fileName,
                FileUrl = fileUrl,
                FileSize = GetLong(chosen, "size"),
                Sha512 = sha512,
                Sha1 = sha1,
                GameVersions = gameVers,
                Loaders = loaders,
                Dependencies = deps
            };
        }

        return null;
    }

    private const long MaxDownloadBytes = 256L * 1024 * 1024;

    public static async Task<byte[]?> DownloadAsync(string url, CancellationToken token = default)
    {
        if (!IsSafePublicHttpsUrl(url, out var uri) || uri == null)
            return null;
        try
        {
            var currentUri = uri;
            HttpResponseMessage? response = null;
            try
            {
                for (int hop = 0; ; hop++)
                {
                    response = await Http.GetAsync(currentUri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                    if (response.StatusCode is System.Net.HttpStatusCode.MovedPermanently
                        or System.Net.HttpStatusCode.Found
                        or System.Net.HttpStatusCode.SeeOther
                        or System.Net.HttpStatusCode.TemporaryRedirect
                        or System.Net.HttpStatusCode.PermanentRedirect)
                    {
                        var loc = response.Headers.Location;
                        response.Dispose();
                        response = null;
                        if (loc == null || hop >= MaxIconRedirects)
                            return null;
                        var nextUri = loc.IsAbsoluteUri ? loc : new Uri(currentUri, loc);
                        if (!IsSafePublicHttpsUrl(nextUri.AbsoluteUri, out var safeNext) || safeNext == null)
                            return null;
                        currentUri = safeNext;
                        continue;
                    }
                    break;
                }

                if (response == null || !response.IsSuccessStatusCode)
                    return null;
                var contentLength = response.Content.Headers.ContentLength;
                if (contentLength.HasValue && contentLength.Value > MaxDownloadBytes)
                    return null;

                await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var ms = new MemoryStream();
                var buffer = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    if (ms.Length + read > MaxDownloadBytes)
                        return null;
                    ms.Write(buffer, 0, read);
                }
                return ms.ToArray();
            }
            finally
            {
                response?.Dispose();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Modrinth download failed: {ex.Message}");
            return null;
        }
    }

    public static async Task<byte[]?> GetIconAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;

        // 1. Memory cache (only for smaller thumbnails <= 128KB to prevent heap bloat)
        if (IconMemoryCache.TryGet(url, out var memBytes))
            return memBytes;

        // 2. Disk cache
        string hash = ComputeHash(url);
        string diskPath = Path.Combine(IconDiskCacheDir, $"{hash}.bin");

        try
        {
            if (File.Exists(diskPath))
            {
                var diskBytes = await File.ReadAllBytesAsync(diskPath).ConfigureAwait(false);
                if (diskBytes.Length > 0)
                {
                    if (diskBytes.Length <= 131072)
                    {


                        IconMemoryCache.Set(url, diskBytes);
                    }
                    return diskBytes;
                }
            }
        }
        catch { }

        // 3. Network fetch with in-flight deduplication
        var inFlight = InFlightIcons.GetOrAdd(url, static u => FetchAndCacheIconAsync(u));
        try
        {
            return await inFlight.ConfigureAwait(false);
        }
        finally
        {
            InFlightIcons.TryRemove(new KeyValuePair<string, Task<byte[]?>>(url, inFlight));
        }
    }

    internal static bool IsSafePublicHttpsUrl(string? url, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed))
            return false;
        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(parsed.UserInfo))
            return false;

        var host = parsed.DnsSafeHost;
        if (string.IsNullOrWhiteSpace(host) ||
            host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
            return false;

        if (IPAddress.TryParse(host, out var ip))
        {
            if (ip.IsIPv4MappedToIPv6)
                ip = ip.MapToIPv4();

            if (IPAddress.IsLoopback(ip) ||
                ip.Equals(IPAddress.Any) ||
                ip.Equals(IPAddress.IPv6Any) ||
                ip.Equals(IPAddress.Broadcast) ||
                ip.IsIPv6LinkLocal ||
                ip.IsIPv6SiteLocal ||
                ip.IsIPv6Multicast)
                return false;

            var bytes = ip.GetAddressBytes();
            if (bytes.Length == 4)
            {
                if (bytes[0] == 0 ||
                    bytes[0] == 10 ||
                    bytes[0] == 127 ||
                    (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) ||
                    (bytes[0] == 169 && bytes[1] == 254) ||
                    (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
                    (bytes[0] == 192 && bytes[1] == 168) ||
                    bytes[0] >= 224)
                    return false;
            }
            else if (bytes.Length == 16 && (bytes[0] & 0xFE) == 0xFC)
            {
                return false; // fc00::/7 unique local IPv6
            }
        }

        uri = parsed;
        return true;
    }

    private static async Task<byte[]?> FetchAndCacheIconAsync(string url)
    {
        if (!IsSafePublicHttpsUrl(url, out var currentUri) || currentUri == null)
            return null;

        try
        {
            HttpResponseMessage? response = null;
            try
            {
                for (var hop = 0; ; hop++)
                {
                    response = await IconHttp.GetAsync(currentUri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                    if (response.StatusCode is HttpStatusCode.MovedPermanently
                        or HttpStatusCode.Found
                        or HttpStatusCode.SeeOther
                        or HttpStatusCode.TemporaryRedirect
                        or HttpStatusCode.PermanentRedirect)
                    {
                        var location = response.Headers.Location;
                        response.Dispose();
                        response = null;
                        if (location == null || hop >= MaxIconRedirects)
                            return null;
                        var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                        if (!IsSafePublicHttpsUrl(nextUri.AbsoluteUri, out currentUri) || currentUri == null)
                            return null;
                        continue;
                    }
                    break;
                }

                if (!response.IsSuccessStatusCode)
                    return null;

                var contentLength = response.Content.Headers.ContentLength;
                if (contentLength.HasValue && contentLength.Value > MaxIconBytes)
                    return null;

                await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var ms = new MemoryStream();
                var buffer = new byte[8192];
                int read;
                while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                {
                    if (ms.Length + read > MaxIconBytes)
                        return null;
                    ms.Write(buffer, 0, read);
                }

                var bytes = ms.ToArray();
                if (bytes.Length == 0)
                    return null;

                if (bytes.Length <= 131072)
                {
                    IconMemoryCache.Set(url, bytes);
                }

                string hash = ComputeHash(url);
                string diskPath = Path.Combine(IconDiskCacheDir, $"{hash}.bin");
                _ = Task.Run(() =>
                {
                    string tmpPath = Path.Combine(IconDiskCacheDir, $"{hash}.{Guid.NewGuid():N}.tmp");
                    try
                    {
                        Directory.CreateDirectory(IconDiskCacheDir);
                        File.WriteAllBytes(tmpPath, bytes);
                        File.Move(tmpPath, diskPath, overwrite: true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        try { if (File.Exists(tmpPath)) File.Delete(tmpPath); }
                        catch (Exception delEx) when (delEx is IOException or UnauthorizedAccessException)
                        {
                            LauncherLog.Warn($"Icon cache temp cleanup failed: {delEx.Message}");
                        }
                    }
                });

                return bytes;
            }
            finally
            {
                response?.Dispose();
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return null;
        }
    }

    private static string ComputeHash(string input)
    {
        using var md5 = System.Security.Cryptography.MD5.Create();
        var hash = md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static async Task<ModrinthFullProject?> GetFullProjectAsync(string projectId, CancellationToken cancellationToken = default)
    {
        try
        {
            using var projResp = await Http.GetAsync($"{ApiBase}/project/{Uri.EscapeDataString(projectId)}", HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            projResp.EnsureSuccessStatusCode();
            await using var projStream = await projResp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(projStream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var r = doc.RootElement;

            // Get team members for creators section
            var team = new List<ModrinthTeamMember>();
            var ownerAuthor = "";
            var ownerAvatar = "";
            try
            {
                using var teamResp = await Http.GetAsync($"{ApiBase}/project/{Uri.EscapeDataString(projectId)}/members", HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if (teamResp.IsSuccessStatusCode)
                {
                    await using var teamStream = await teamResp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    using var teamDoc = await JsonDocument.ParseAsync(teamStream, cancellationToken: cancellationToken).ConfigureAwait(false);
                    foreach (var m in teamDoc.RootElement.EnumerateArray())
                    {
                        var userId = "";
                        var username = "";
                        var avatar = "";
                        if (m.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object)
                        {
                            userId = GetString(u, "id") ?? "";
                            username = GetString(u, "username") ?? "";
                            avatar = GetString(u, "avatar_url") ?? "";
                        }
                        else
                        {
                            username = GetString(m, "username") ?? "";
                            avatar = GetString(m, "avatar_url") ?? "";
                        }
                        var role = GetString(m, "role") ?? "";
                        if (!string.IsNullOrWhiteSpace(username))
                        {
                            team.Add(new ModrinthTeamMember { Id = userId, Username = username, Role = role, AvatarUrl = avatar });
                            if (string.Equals(role, "Owner", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(ownerAuthor))
                            {
                                ownerAuthor = username;
                                ownerAvatar = avatar;
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch { }

            // License
            var licenseId = "";
            var licenseName = "";
            if (r.TryGetProperty("license", out var lic) && lic.ValueKind == JsonValueKind.Object)
            {
                licenseId = GetString(lic, "id") ?? "";
                licenseName = GetString(lic, "name") ?? "";
            }

            // Gallery
            var gallery = new List<ModrinthGalleryItem>();
            if (r.TryGetProperty("gallery", out var galArr) && galArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var g in galArr.EnumerateArray())
                {
                    var url = GetString(g, "url") ?? "";
                    if (string.IsNullOrWhiteSpace(url)) continue;
                    var featured = g.TryGetProperty("featured", out var feat) && feat.ValueKind == JsonValueKind.True;
                    var title = GetString(g, "title") ?? "";
                    var desc = GetString(g, "description") ?? "";
                    var created = DateTime.TryParse(GetString(g, "created"), out var cdt) ? cdt : default;
                    gallery.Add(new ModrinthGalleryItem
                    {
                        Url = url,
                        Featured = featured,
                        Title = title,
                        Description = desc,
                        Created = created
                    });
                }
            }

            return new ModrinthFullProject
            {
                Id = GetString(r, "id") ?? "",
                Slug = GetString(r, "slug") ?? "",
                Title = GetString(r, "title") ?? "",
                Author = ownerAuthor,
                AuthorAvatarUrl = ownerAvatar,
                Description = GetString(r, "description") ?? "",
                Body = GetString(r, "body") ?? "",
                ProjectType = GetString(r, "project_type") ?? "",
                Downloads = GetLong(r, "downloads"),
                Follows = GetLong(r, "follows"),
                IconUrl = GetString(r, "icon_url") ?? "",
                SourceUrl = GetString(r, "source_url") ?? "",
                IssuesUrl = GetString(r, "issues_url") ?? "",
                WikiUrl = GetString(r, "wiki_url") ?? "",
                DiscordUrl = GetString(r, "discord_url") ?? "",
                LicenseId = licenseId,
                LicenseName = licenseName,
                GameVersions = GetStringArray(r, "game_versions"),
                Loaders = GetStringArray(r, "loaders"),
                Categories = GetStringArray(r, "categories"),
                ClientSide = GetString(r, "client_side") ?? "",
                ServerSide = GetString(r, "server_side") ?? "",
                DateModified = DateTime.TryParse(GetString(r, "date_modified"), out var dm) ? dm : default,
                DateCreated = DateTime.TryParse(GetString(r, "date_created"), out var dc) ? dc : default,
                TeamMembers = team,
                Gallery = gallery,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    public static async Task<List<ModrinthProjectVersion>> GetProjectVersionsAsync(
        string projectId, string[]? gameVersions = null, string[]? loaders = null, CancellationToken cancellationToken = default)
    {
        try
        {
            var url = $"{ApiBase}/project/{Uri.EscapeDataString(projectId)}/version";
            var parts = new List<string>();
            if (gameVersions is { Length: > 0 })
                parts.Add($"game_versions={Uri.EscapeDataString(JsonSerializer.Serialize(gameVersions))}");
            if (loaders is { Length: > 0 })
                parts.Add($"loaders={Uri.EscapeDataString(JsonSerializer.Serialize(loaders))}");
            if (parts.Count > 0) url += "?" + string.Join("&", parts);

            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var versions = new List<ModrinthProjectVersion>();

            foreach (var v in doc.RootElement.EnumerateArray())
            {
                var files = new List<ModrinthVersionFile>();
                if (v.TryGetProperty("files", out var filesArr))
                {
                    foreach (var f in filesArr.EnumerateArray())
                    {
                        string? sha512 = null, sha1 = null;
                        if (f.TryGetProperty("hashes", out var fh) && fh.ValueKind == JsonValueKind.Object)
                        {
                            sha512 = GetString(fh, "sha512");
                            sha1 = GetString(fh, "sha1");
                        }
                        files.Add(new ModrinthVersionFile
                        {
                            Url = GetString(f, "url") ?? "",
                            Filename = GetString(f, "filename") ?? "",
                            FileSize = GetLong(f, "size"),
                            Sha512 = sha512,
                            Sha1 = sha1,
                            IsPrimary = f.TryGetProperty("primary", out var pr) && pr.ValueKind == JsonValueKind.True,
                        });
                    }
                }

                var dependencies = new List<ModrinthDependency>();
                if (v.TryGetProperty("dependencies", out var depsArr) && depsArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var d in depsArr.EnumerateArray())
                    {
                        var depProjectId = GetString(d, "project_id") ?? "";
                        var depType = GetString(d, "dependency_type") ?? "";
                        if (!string.IsNullOrWhiteSpace(depType))
                        {
                            dependencies.Add(new ModrinthDependency
                            {
                                ProjectId = depProjectId,
                                VersionId = GetString(d, "version_id") ?? "",
                                DependencyType = depType,
                            });
                        }
                    }
                }

                versions.Add(new ModrinthProjectVersion
                {
                    Id = GetString(v, "id") ?? "",
                    ProjectId = GetString(v, "project_id") ?? projectId,
                    Name = GetString(v, "name") ?? "",
                    VersionNumber = GetString(v, "version_number") ?? "",
                    Changelog = GetString(v, "changelog") ?? "",
                    VersionType = GetString(v, "version_type") ?? "release",
                    DatePublished = DateTime.TryParse(GetString(v, "date_published"), out var dp) ? dp : default,
                    Downloads = GetLong(v, "downloads"),
                    AuthorId = GetString(v, "author_id") ?? "",
                    GameVersions = GetStringArray(v, "game_versions"),
                    Loaders = GetStringArray(v, "loaders"),
                    Files = files,
                    Dependencies = dependencies,
                });
            }
            return versions;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { return new List<ModrinthProjectVersion>(); }
    }

    private static string? GetString(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int GetInt(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

    private static long GetLong(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;

    private static string[] GetStringArray(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array) return Array.Empty<string>();
        var list = new List<string>();
        foreach (var item in v.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String) list.Add(item.GetString() ?? "");
        return list.ToArray();
    }

    public static async Task<Models.ModrinthUserProfile?> GetUserProfileAsync(string usernameOrId, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(usernameOrId)) return null;
        try
        {
            var url = $"{ApiBase}/user/{Uri.EscapeDataString(usernameOrId)}";
            using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            var r = doc.RootElement;
            DateTime.TryParse(GetString(r, "created"), out var created);

            var profile = new Models.ModrinthUserProfile
            {
                Id = GetString(r, "id") ?? "",
                Username = GetString(r, "username") ?? usernameOrId,
                Name = GetString(r, "name") ?? "",
                Bio = GetString(r, "bio") ?? "",
                AvatarUrl = GetString(r, "avatar_url") ?? "",
                Created = created,
                Role = GetString(r, "role") ?? "developer"
            };
            profile.LoadAvatar();
            return profile;
        }
        catch
        {
            return null;
        }
    }

    public static async Task<List<ViewModels.Items.ModrinthProjectItemViewModel>> GetUserProjectsAsync(string usernameOrId, CancellationToken token = default)
    {
        var result = new List<ViewModels.Items.ModrinthProjectItemViewModel>();
        if (string.IsNullOrWhiteSpace(usernameOrId)) return result;
        try
        {
            var url = $"{ApiBase}/user/{Uri.EscapeDataString(usernameOrId)}/projects";
            using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return result;

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var id = GetString(item, "id") ?? "";
                if (string.IsNullOrWhiteSpace(id)) continue;

                var rawLoaders = GetStringArray(item, "loaders");
                var formattedLoaders = (rawLoaders ?? Array.Empty<string>())
                    .Select(Models.ModrinthFullProject.FormatPlatformName)
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Distinct()
                    .ToArray();

                DateTime.TryParse(GetString(item, "updated"), out var updated);

                var vm = new ViewModels.Items.ModrinthProjectItemViewModel
                {
                    ProjectId = id,
                    Slug = GetString(item, "slug") ?? id,
                    Title = GetString(item, "title") ?? "",
                    Author = usernameOrId,
                    Description = GetString(item, "description") ?? "",
                    Downloads = GetLong(item, "downloads"),
                    IconUrl = GetString(item, "icon_url") ?? "",
                    GameVersions = GetStringArray(item, "game_versions"),
                    Loaders = formattedLoaders,
                    Categories = GetStringArray(item, "categories"),
                    ProjectType = GetString(item, "project_type") ?? "mod",
                    Updated = updated
                };
                if (!string.IsNullOrWhiteSpace(vm.IconUrl))
                {
                    _ = Task.Run(async () =>
                    {
                        var bytes = await GetIconAsync(vm.IconUrl);
                        if (bytes is { Length: > 0 }) vm.SetIcon(bytes);
                    });
                }
                result.Add(vm);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { LauncherLog.Error("Modrinth author projects request failed", ex); }
        return result;
    }

}

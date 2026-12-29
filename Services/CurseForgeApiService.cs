using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.Services;

public static class CurseForgeApiService
{
    private const int MaxRedirects = 5;
    private const long MaxDownloadBytes = 256L * 1024 * 1024;
    private const int MaxMemoryCacheEntries = 256;
    private static readonly TimeSpan MemoryCacheTtl = TimeSpan.FromMinutes(5);
    internal static bool AllowLoopbackForTests { get; set; } = false;

    private sealed record CacheEntry<T>(T Value, DateTimeOffset ExpiresAtUtc);

    private static readonly ConcurrentDictionary<string, CacheEntry<ModrinthFullProject>> ProjectDetailsCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, CacheEntry<List<ModrinthProjectVersion>>> ProjectVersionsCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, CacheEntry<List<CurseForgeProjectFileOption>>> ProjectFilesCache = new(StringComparer.OrdinalIgnoreCase);

    internal static void ClearMemoryCache()
    {
        ProjectDetailsCache.Clear();
        ProjectVersionsCache.Clear();
        ProjectFilesCache.Clear();
    }

    private static bool CanUseMemoryCache(string? callerApiKey) =>
        string.IsNullOrWhiteSpace(callerApiKey);

    private static string BuildCacheKey(string projectId) =>
        $"{ApiBaseUrl.TrimEnd('/')}|{projectId.Trim()}";

    private static bool TryGetCached<T>(ConcurrentDictionary<string, CacheEntry<T>> cache, string key, out T value)
    {
        if (cache.TryGetValue(key, out var entry))
        {
            if (entry.ExpiresAtUtc > DateTimeOffset.UtcNow)
            {
                value = entry.Value;
                return true;
            }
            cache.TryRemove(key, out _);
        }
        value = default!;
        return false;
    }

    private static void SetCached<T>(ConcurrentDictionary<string, CacheEntry<T>> cache, string key, T value)
    {
        var now = DateTimeOffset.UtcNow;
        if (cache.Count >= MaxMemoryCacheEntries)
        {
            foreach (var kvp in cache)
            {
                if (kvp.Value.ExpiresAtUtc <= now)
                    cache.TryRemove(kvp.Key, out _);
            }
            if (cache.Count >= MaxMemoryCacheEntries)
                cache.Clear();
        }
        cache[key] = new CacheEntry<T>(value, now.Add(MemoryCacheTtl));
    }

    private static SocketsHttpHandler CreateSafeHandler(
        Func<bool> allowLoopbackProvider,
        System.Net.DecompressionMethods decompression,
        TimeSpan pooledLifetime,
        TimeSpan idleTimeout,
        int maxConnections)
    {
        var handler = NetworkUrlSafety.CreateSafeSocketsHttpHandler(
            allowLoopbackProvider: allowLoopbackProvider,
            decompression: decompression,
            useCookies: false,
            pooledConnectionLifetime: pooledLifetime);
        handler.PooledConnectionIdleTimeout = idleTimeout;
        handler.MaxConnectionsPerServer = maxConnections;
        return handler;
    }

    private static readonly HttpClient Http = new(
        CreateSafeHandler(() => AllowLoopbackForTests, System.Net.DecompressionMethods.All, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(15), 8))
    {
        Timeout = TimeSpan.FromSeconds(45)
    };

    private static readonly HttpClient DownloadHttp = new(
        CreateSafeHandler(() => false, System.Net.DecompressionMethods.None, TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(30), 6))
    {
        Timeout = TimeSpan.FromMinutes(5)
    };

    // Standard CurseForge Minecraft GameId
    public const int MinecraftGameId = 432;
    // CurseForge Worlds / Custom Maps classId
    public const int CustomMapsClassId = 17;

    public const string DefaultProxyBaseUrl = "https://cf-curseforge-proxy.elijahsydorenko.workers.dev/v1";
    public const string DirectApiBaseUrl = "https://api.curseforge.com/v1";

    private static string? _apiBaseUrlOverride;

    /// <summary>
    /// When true, sends requests directly to api.curseforge.com instead of the default proxy worker.
    /// </summary>
    public static bool UseDirectApi { get; set; }

    /// <summary>
    /// Base API URL. Can point directly to CurseForge ("https://api.curseforge.com/v1")
    /// or to a reverse proxy / Cloudflare Worker ("https://cf-curseforge-proxy.elijahsydorenko.workers.dev/v1")
    /// which automatically attaches the secret API key server-side.
    /// </summary>
    public static string ApiBaseUrl
    {
        get => !string.IsNullOrWhiteSpace(_apiBaseUrlOverride)
            ? _apiBaseUrlOverride!
            : (UseDirectApi ? DirectApiBaseUrl : DefaultProxyBaseUrl);
        set => _apiBaseUrlOverride = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string? _lastErrorMessage;
    internal static string? LastErrorMessage => System.Threading.Volatile.Read(ref _lastErrorMessage);
    internal static void ClearLastError() => SetLastError(null);

    private static void SetLastError(string? message) => System.Threading.Volatile.Write(ref _lastErrorMessage, message);

    private static string FormatEndpointFailure(System.Net.HttpStatusCode? statusCode = null)
    {
        bool direct = IsDirectCurseForgeApi();
        if (statusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            return L10n.T(direct ? "cf_error_invalid_key" : "cf_error_proxy_failed");
        return L10n.T(direct ? "cf_error_direct_failed" : "cf_error_proxy_failed");
    }

    /// <summary>
    /// Default embedded API key for CurseForge if caller doesn't provide one.
    /// </summary>
    public static string DefaultApiKey { get; set; } = "";

    internal static HttpRequestMessage CreateRequest(HttpMethod method, string pathAndQuery, string? callerApiKey)
    {
        var baseUri = ApiBaseUrl.TrimEnd('/');
        var url = $"{baseUri}/{pathAndQuery.TrimStart('/')}";
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("Accept", "application/json");

        var key = !string.IsNullOrWhiteSpace(callerApiKey) ? callerApiKey.Trim() : DefaultApiKey?.Trim();
        if (!string.IsNullOrWhiteSpace(key) && !IsDefaultProxyUrl())
        {
            request.Headers.Add("x-api-key", key);
        }

        return request;
    }

    private static bool IsDefaultProxyUrl()
        => string.Equals(
            ApiBaseUrl.TrimEnd('/'),
            DefaultProxyBaseUrl.TrimEnd('/'),
            StringComparison.OrdinalIgnoreCase);

    private static bool IsDirectCurseForgeApi()
        => Uri.TryCreate(ApiBaseUrl, UriKind.Absolute, out var uri) &&
           uri.Host.Equals("api.curseforge.com", StringComparison.OrdinalIgnoreCase);

    private static async Task<HttpResponseMessage> SendSafeAsync(
        HttpRequestMessage request,
        HttpCompletionOption completionOption,
        CancellationToken token,
        HttpClient? client = null,
        bool requireHttpsOnly = false,
        bool? allowLoopbackOverride = null)
    {
        var httpClient = client ?? Http;
        var allowLoopback = allowLoopbackOverride ?? AllowLoopbackForTests;
        var initialUri = request.RequestUri
            ?? throw new InvalidOperationException("Request URI is missing.");
        var initialIsHttps = string.Equals(initialUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        if (requireHttpsOnly)
        {
            if (!NetworkUrlSafety.IsSafePublicHttpsUrl(initialUri.AbsoluteUri, out _, allowLoopback: allowLoopback))
                throw new HttpRequestException($"Blocked unsafe download URL: '{initialUri}'.");
        }
        else if (!NetworkUrlSafety.IsSafePublicHttpOrHttpsUrl(initialUri.AbsoluteUri, out _, allowLoopback: allowLoopback))
        {
            throw new HttpRequestException($"Blocked unsafe CurseForge URL: '{initialUri}'.");
        }

        var currentUri = initialUri;
        var method = request.Method;
        var hasApiKey = request.Headers.TryGetValues("x-api-key", out var keyVals);
        var apiKey = hasApiKey ? keyVals?.FirstOrDefault() : null;
        var wasHttps = initialIsHttps;

        byte[]? bodyBytes = null;
        MediaTypeHeaderValue? bodyContentType = null;
        if (request.Content != null)
        {
            bodyBytes = await request.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            bodyContentType = request.Content.Headers.ContentType;
        }

        for (var hop = 0; ; hop++)
        {
            HttpResponseMessage response;
            if (hop == 0)
            {
                if (!wasHttps && request.Headers.Contains("x-api-key"))
                    request.Headers.Remove("x-api-key");
                response = await httpClient.SendAsync(request, completionOption, token).ConfigureAwait(false);
            }
            else
            {
                using var nextReq = new HttpRequestMessage(method, currentUri);
                nextReq.Headers.Add("Accept", "application/json");
                if (!string.IsNullOrEmpty(apiKey) &&
                    string.Equals(currentUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                {
                    nextReq.Headers.Add("x-api-key", apiKey);
                }
                if (bodyBytes != null)
                {
                    nextReq.Content = new ByteArrayContent(bodyBytes);
                    if (bodyContentType != null)
                        nextReq.Content.Headers.ContentType = bodyContentType;
                }
                response = await httpClient.SendAsync(nextReq, completionOption, token).ConfigureAwait(false);
            }

            if (NetworkUrlSafety.IsRedirectStatus(response.StatusCode))
            {
                var location = response.Headers.Location;
                var status = response.StatusCode;
                response.Dispose();
                if (location == null || hop >= MaxRedirects)
                    throw new HttpRequestException("CurseForge request redirect missing Location or exceeded redirect limit.");

                var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                try
                {
                    NetworkUrlSafety.ValidateRedirectTarget(
                        initialUri,
                        currentUri,
                        nextUri,
                        requireHttps: requireHttpsOnly || wasHttps,
                        allowLoopback: allowLoopback);
                }
                catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException)
                {
                    throw new HttpRequestException(ex.Message, ex);
                }

                if (!NetworkUrlSafety.IsSameOrigin(nextUri, currentUri))
                    apiKey = null; // Never forward x-api-key across origins (scheme/host/port).

                if (status is System.Net.HttpStatusCode.MovedPermanently
                    or System.Net.HttpStatusCode.Found
                    or System.Net.HttpStatusCode.SeeOther)
                {
                    method = HttpMethod.Get;
                    bodyBytes = null;
                    bodyContentType = null;
                }

                wasHttps |= string.Equals(nextUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
                currentUri = nextUri;
                continue;
            }

            return response;
        }
    }

    public static async Task<CurseForgeSearchResult?> SearchMapsAsync(
        string query,
        string? gameVersion,
        int offset,
        int pageSize,
        string? apiKey = null,
        CancellationToken token = default)
        => await SearchProjectsAsync(query, "world", gameVersion, null, offset, pageSize, "Downloads", apiKey, token);

    internal static int ResolveSearchClassId(string? projectType) =>
        (projectType?.Trim().ToLowerInvariant()) switch
        {
            "modpack" => 4471,
            "mod" => 6,
            "resourcepack" => 12,
            "world" => 17,
            "shader" => 6552,
            "datapack" => 6945,
            "plugin" => 5,
            _ => 6
        };

    internal static bool MatchesFileFilters(JsonElement project, IReadOnlyList<string> versions, IReadOnlyList<string> loaders)
    {
        if (!project.TryGetProperty("latestFilesIndexes", out var files) || files.ValueKind != JsonValueKind.Array) return false;
        foreach (var file in files.EnumerateArray())
        {
            if (file.ValueKind != JsonValueKind.Object) continue;
            var version = file.TryGetProperty("gameVersion", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var type = file.TryGetProperty("modLoader", out var m) && m.ValueKind == JsonValueKind.Number && m.TryGetInt32(out var t) ? t : 0;
            var loader = type switch { 1 => "forge", 2 => "cauldron", 3 => "liteloader", 4 => "fabric", 5 => "quilt", 6 => "neoforge", _ => "" };
            if ((versions.Count == 0 || versions.Any(x => string.Equals(x, version, StringComparison.OrdinalIgnoreCase))) &&
                (loaders.Count == 0 || loaders.Contains(loader, StringComparer.OrdinalIgnoreCase))) return true;
        }
        return false;
    }
    public static async Task<CurseForgeSearchResult?> SearchProjectsAsync(
        string query,
        string? projectType,
        string? gameVersion,
        string? loader,
        int offset,
        int pageSize,
        string? sortOption = "Relevance",
        string? apiKey = null,
        CancellationToken token = default)
    {
        var (result, error) = await SearchProjectsWithErrorAsync(
            query, projectType, gameVersion, loader, offset, pageSize, sortOption, apiKey, token).ConfigureAwait(false);
        SetLastError(error);
        return result;
    }

    internal static async Task<(CurseForgeSearchResult? Result, string? Error)> SearchProjectsWithErrorAsync(
        string query,
        string? projectType,
        string? gameVersion,
        string? loader,
        int offset,
        int pageSize,
        string? sortOption = "Relevance",
        string? apiKey = null,
        CancellationToken token = default, IReadOnlyList<string>? versionFilters = null, IReadOnlyList<string>? loaderFilters = null)
    {
        var effectiveKey = !string.IsNullOrWhiteSpace(apiKey) ? apiKey.Trim() : DefaultApiKey?.Trim();
        if (string.IsNullOrWhiteSpace(effectiveKey) && IsDirectCurseForgeApi())
            return (null, L10n.T("cf_error_key_required"));

        var selectedVersions = (versionFilters ?? []).Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var selectedLoaders = (loaderFilters ?? []).Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var multi = selectedVersions.Length > 1 || selectedLoaders.Length > 1;
        // CurseForge's single-facet API cannot express OR selections. Page raw rows,
        // then require a common file index matching (any version) AND (any loader).
        if (selectedVersions.Length > 1) gameVersion = null;
        if (selectedLoaders.Length > 1) loader = null;
        var classId = ResolveSearchClassId(projectType);

        var sortField = (sortOption?.ToLowerInvariant()) switch
        {
            "downloads" => 6,
            "newest" => 11,
            "recently updated" or "updated" => 3,
            _ => 1
        };

        var path = $"mods/search?gameId={MinecraftGameId}&classId={classId}&index={offset}&pageSize={pageSize}&sortField={sortField}&sortOrder=desc";

        if (!string.IsNullOrWhiteSpace(query))
            path += $"&searchFilter={Uri.EscapeDataString(query.Trim())}";

        if (!string.IsNullOrWhiteSpace(gameVersion) && !gameVersion.Equals("All versions", StringComparison.OrdinalIgnoreCase))
            path += $"&gameVersion={Uri.EscapeDataString(gameVersion.Trim())}";

        if (!string.IsNullOrWhiteSpace(loader) && !loader.Equals("Any loader", StringComparison.OrdinalIgnoreCase))
        {
            var ldrLower = loader.Trim().ToLowerInvariant();
            var modLoaderType = ldrLower switch
            {
                "forge" => 1,
                "cauldron" => 2,
                "liteloader" => 3,
                "fabric" => 4,
                "quilt" => 5,
                "neoforge" or "neoforged" => 6,
                _ => 0
            };
            if (modLoaderType > 0)
                path += $"&modLoaderType={modLoaderType}";
        }

        using var request = CreateRequest(HttpMethod.Get, path, apiKey);
        HttpResponseMessage response;
        try
        {
            response = await SendSafeAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            LauncherLog.Warn($"CurseForge search failed ({ApiBaseUrl}): {ex.Message}");
            return (null, FormatEndpointFailure());
        }
        using var _ = response;
        if (!response.IsSuccessStatusCode)
        {
            LauncherLog.Warn($"CurseForge search returned HTTP {(int)response.StatusCode} ({ApiBaseUrl}).");
            return (null, FormatEndpointFailure(response.StatusCode));
        }

        JsonDocument doc;
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (JsonException ex)
        {
            LauncherLog.Warn($"CurseForge search returned invalid JSON ({ApiBaseUrl}): {ex.Message}");
            return (null, FormatEndpointFailure());
        }
        using var docScope = doc;

        var hits = new List<CatalogHit>();
        var root = doc.RootElement;

        var totalCount = 0;
        if (root.TryGetProperty("pagination", out var pag) &&
            pag.ValueKind == JsonValueKind.Object &&
            pag.TryGetProperty("totalCount", out var tc) &&
            tc.ValueKind == JsonValueKind.Number)
            totalCount = tc.GetInt32();

        var resolvedType = projectType ?? "mod";

        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in data.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.Number
                    ? idProp.GetInt64().ToString()
                    : "";
                if (string.IsNullOrEmpty(id)) continue;
                var slug = item.TryGetProperty("slug", out var slugProp) && slugProp.ValueKind == JsonValueKind.String ? slugProp.GetString() ?? "" : "";
                var name = item.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String ? nameProp.GetString() ?? "" : "";
                var summary = item.TryGetProperty("summary", out var sumProp) && sumProp.ValueKind == JsonValueKind.String ? sumProp.GetString() ?? "" : "";
                var dl = item.TryGetProperty("downloadCount", out var dlProp) && dlProp.ValueKind == JsonValueKind.Number ? dlProp.GetInt64() : 0;

                var authorName = "";
                if (item.TryGetProperty("authors", out var authors) && authors.ValueKind == JsonValueKind.Array && authors.GetArrayLength() > 0)
                {
                    authorName = authors[0].TryGetProperty("name", out var aName) ? aName.GetString() ?? "" : "";
                }

                var iconUrl = ExtractLogoUrl(item);

                var cats = new List<string>();
                if (item.TryGetProperty("categories", out var catArr) && catArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var c in catArr.EnumerateArray())
                    {
                        if (c.TryGetProperty("name", out var cn) && cn.GetString() is { Length: > 0 } cns)
                            cats.Add(cns);
                    }
                }

                DateTime updated = default;
                if (item.TryGetProperty("dateModified", out var dateMod))
                    DateTime.TryParse(dateMod.GetString(), out updated);

                var versions = new List<string>();
                if (item.TryGetProperty("latestFilesIndexes", out var idxArr) && idxArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var idx in idxArr.EnumerateArray())
                    {
                        if (idx.TryGetProperty("gameVersion", out var gv) && gv.GetString() is { Length: > 0 } gvs)
                            versions.Add(gvs);
                    }
                }

                if (multi && !MatchesFileFilters(item, selectedVersions, selectedLoaders)) continue;
                hits.Add(new CatalogHit
                {
                    Source = ContentSource.CurseForge,
                    ProjectId = id,
                    Slug = slug,
                    Title = name,
                    Author = authorName,
                    Description = summary,
                    Downloads = dl,
                    IconUrl = iconUrl,
                    GameVersions = versions.Distinct().ToArray(),
                    Categories = cats.ToArray(),
                    Created = item.TryGetProperty("dateCreated", out var dc) && dc.ValueKind == JsonValueKind.String && DateTime.TryParse(dc.GetString(), out var created) ? created : default,
                    Updated = updated,
                    ProjectType = resolvedType
                });
            }
        }

        return (new CurseForgeSearchResult(hits, totalCount, offset, pageSize,
            data.ValueKind == JsonValueKind.Array ? data.GetArrayLength() : 0), null);
    }

    public static async Task<CurseForgeFileInfo?> GetLatestMapFileAsync(
        string projectId,
        string? gameVersion,
        string? apiKey = null,
        CancellationToken token = default)
        => await GetLatestProjectFileAsync(projectId, gameVersion, null, apiKey, token);

    public static async Task<CurseForgeFileInfo?> GetLatestProjectFileAsync(
        string projectId,
        string? gameVersion,
        string? loader,
        string? apiKey = null,
        CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return null;

        var file = await FetchLatestFileInternalAsync(projectId, gameVersion, loader, apiKey, token);
        if (file == null && !string.IsNullOrWhiteSpace(loader) && !loader.Equals("Any loader", StringComparison.OrdinalIgnoreCase))
        {
            file = await FetchLatestFileInternalAsync(projectId, gameVersion, null, apiKey, token);
        }
        if (file == null && !string.IsNullOrWhiteSpace(gameVersion) && !gameVersion.Equals("All versions", StringComparison.OrdinalIgnoreCase))
        {
            file = await FetchLatestFileInternalAsync(projectId, null, null, apiKey, token);
        }
        return file;
    }

    private static List<ModrinthDependency> RequiredDependencies(JsonElement file)
    {
        var result = new List<ModrinthDependency>();
        if (!file.TryGetProperty("dependencies", out var entries) || entries.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;
            if (!entry.TryGetProperty("relationType", out var rt) ||
                rt.ValueKind != JsonValueKind.Number ||
                !rt.TryGetInt32(out var relationType) ||
                relationType != 3)
                continue;
            result.Add(new ModrinthDependency
            {
                ProjectId = entry.TryGetProperty("modId", out var id) ? id.ToString() : "",
                DependencyType = "required"
            });
        }
        return result;
    }

    internal static Task<CurseForgeFileInfo?> GetStrictProjectFileAsync(
        string projectId,
        string? gameVersion,
        string? loader,
        string? apiKey = null,
        CancellationToken token = default) =>
        string.IsNullOrWhiteSpace(projectId)
            ? Task.FromResult<CurseForgeFileInfo?>(null)
            : FetchLatestFileInternalAsync(projectId, gameVersion, loader, apiKey, token, strict: true);

    internal static async Task<ModrinthVersionDownload?> GetCompatibleModAsync(string id, string game, string loader,
        string? key, CancellationToken token)
    {
        // Unlike catalog previews, installations may not fall back to another loader or game.
        var file = await FetchLatestFileInternalAsync(id, game, loader, key, token, strict: true);
        if (file == null) return null;
        return new ModrinthVersionDownload
        {
            Id = file.FileId.ToString(), FileName = file.FileName, FileUrl = file.DownloadUrl,
            VersionNumber = file.FileName, Sha1 = file.Sha1, Dependencies = file.Dependencies
        };
    }

    private static async Task<CurseForgeFileInfo?> FetchLatestFileInternalAsync(
        string projectId,
        string? gameVersion,
        string? loader,
        string? apiKey,
        CancellationToken token, bool strict = false)
    {
        var path = $"mods/{Uri.EscapeDataString(projectId.Trim())}/files?pageSize=20";
        if (!string.IsNullOrWhiteSpace(gameVersion) && !gameVersion.Equals("All versions", StringComparison.OrdinalIgnoreCase))
            path += $"&gameVersion={Uri.EscapeDataString(gameVersion.Trim())}";

        if (!string.IsNullOrWhiteSpace(loader) && !loader.Equals("Any loader", StringComparison.OrdinalIgnoreCase))
        {
            var ldrLower = loader.Trim().ToLowerInvariant();
            var modLoaderType = ldrLower switch
            {
                "forge" => 1,
                "cauldron" => 2,
                "liteloader" => 3,
                "fabric" => 4,
                "quilt" => 5,
                "neoforge" or "neoforged" => 6,
                _ => 0
            };
            if (modLoaderType > 0)
                path += $"&modLoaderType={modLoaderType}";
        }

        using var request = CreateRequest(HttpMethod.Get, path, apiKey);
        using var response = await SendSafeAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (strict && response.StatusCode != System.Net.HttpStatusCode.NotFound) response.EnsureSuccessStatusCode();
        if (!response.IsSuccessStatusCode) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);

        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in data.EnumerateArray())
            {
                var fileId = f.TryGetProperty("id", out var fid) ? fid.GetInt64() : 0;
                var fileName = f.TryGetProperty("fileName", out var fn) ? fn.GetString() ?? "" : "";
                var dlUrl = f.TryGetProperty("downloadUrl", out var du) ? du.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(dlUrl) && fileId > 0 && !string.IsNullOrWhiteSpace(fileName))
                {
                    dlUrl = $"https://edge.forgecdn.net/files/{fileId / 1000}/{fileId % 1000}/{Uri.EscapeDataString(fileName)}";
                }
                if (!string.IsNullOrWhiteSpace(dlUrl))
                {
                    var versions = f.TryGetProperty("gameVersions", out var array) && array.ValueKind == JsonValueKind.Array
                        ? array.EnumerateArray().Select(v => v.GetString() ?? "").ToArray() : Array.Empty<string>();
                    var platforms = new[] { "Forge", "NeoForge", "Fabric", "Quilt", "LiteLoader" };
                    var loaders = versions.Intersect(platforms, StringComparer.OrdinalIgnoreCase).ToArray();
                    if (strict && ((!string.IsNullOrWhiteSpace(gameVersion) && versions.Any(v => v.Length > 0 && char.IsDigit(v[0])) &&
                        !versions.Contains(gameVersion, StringComparer.OrdinalIgnoreCase)) ||
                        (loaders.Length > 0 && !string.IsNullOrWhiteSpace(loader) && !loaders.Contains(loader, StringComparer.OrdinalIgnoreCase))))
                        continue;
                    var displayName = f.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? "" : "";
                    return new CurseForgeFileInfo(fileId, fileName, dlUrl, !string.IsNullOrWhiteSpace(displayName) ? displayName : fileName)
                    {
                        Sha1 = ExtractSha1Hash(f),
                        Dependencies = RequiredDependencies(f)
                    };
                }
            }
        }
        return null;
    }

    public static async Task<List<CurseForgeProjectFileOption>> GetProjectFilesAsync(
        string projectId,
        string? apiKey = null,
        CancellationToken token = default)
    {
        var list = new List<CurseForgeProjectFileOption>();
        if (string.IsNullOrWhiteSpace(projectId)) return list;

        var cacheKey = BuildCacheKey(projectId);
        if (CanUseMemoryCache(apiKey) && TryGetCached(ProjectFilesCache, cacheKey, out var cached))
            return new List<CurseForgeProjectFileOption>(cached);

        const int pageSize = 50;
        const int maxPages = 5;
        try
        {
            for (int page = 0; page < maxPages; page++)
            {
                using var request = CreateRequest(HttpMethod.Get, $"mods/{Uri.EscapeDataString(projectId.Trim())}/files?pageSize={pageSize}&index={page * pageSize}", apiKey);
                using var response = await SendSafeAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    LauncherLog.Warn($"CurseForge GetProjectFilesAsync({projectId}) returned HTTP {(int)response.StatusCode}.");
                    break;
                }

                await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
                if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                    break;

                int pageCount = 0;
                foreach (var f in data.EnumerateArray())
                {
                    pageCount++;
                    var fileId = f.TryGetProperty("id", out var fid) && fid.ValueKind == JsonValueKind.Number ? fid.GetInt64() : 0;
                    var fileName = f.TryGetProperty("fileName", out var fn) && fn.ValueKind == JsonValueKind.String ? fn.GetString() ?? "" : "";
                    var displayName = f.TryGetProperty("displayName", out var dn) && dn.ValueKind == JsonValueKind.String ? dn.GetString() ?? "" : "";
                    var fileLen = f.TryGetProperty("fileLength", out var fl) && fl.ValueKind == JsonValueKind.Number ? fl.GetInt64() : 0;
                    var dlUrl = f.TryGetProperty("downloadUrl", out var du) && du.ValueKind == JsonValueKind.String ? du.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(dlUrl) && fileId > 0 && !string.IsNullOrWhiteSpace(fileName))
                        dlUrl = $"https://edge.forgecdn.net/files/{fileId / 1000}/{fileId % 1000}/{Uri.EscapeDataString(fileName)}";
                    if (string.IsNullOrWhiteSpace(dlUrl)) continue;

                    var gvs = new List<string>();
                    if (f.TryGetProperty("gameVersions", out var gvArr) && gvArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var g in gvArr.EnumerateArray())
                        {
                            var gs = g.ValueKind == JsonValueKind.String ? g.GetString() : null;
                            if (!string.IsNullOrWhiteSpace(gs)) gvs.Add(gs);
                        }
                    }

                    list.Add(new CurseForgeProjectFileOption(
                        fileId,
                        !string.IsNullOrWhiteSpace(displayName) ? displayName : fileName,
                        fileName,
                        dlUrl,
                        fileLen,
                        gvs.ToArray())
                    {
                        Sha1 = ExtractSha1Hash(f),
                        Dependencies = RequiredDependencies(f)
                    });
                }

                if (pageCount < pageSize) break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            LauncherLog.Warn($"CurseForge GetProjectFilesAsync({projectId}) failed: {ex.Message}");
        }
        if (CanUseMemoryCache(apiKey) && list.Count > 0)
            SetCached(ProjectFilesCache, cacheKey, new List<CurseForgeProjectFileOption>(list));
        return list;
    }

    public static async Task<List<CurseForgeFileInfo>> GetModFilesBatchAsync(
        IEnumerable<long> fileIds,
        string? apiKey = null,
        CancellationToken token = default)
    {
        var result = new List<CurseForgeFileInfo>();
        var idsList = fileIds.Distinct().Where(id => id > 0).ToList();
        if (idsList.Count == 0) return result;

        var effectiveKey = !string.IsNullOrWhiteSpace(apiKey) ? apiKey.Trim() : DefaultApiKey?.Trim();
        if (string.IsNullOrWhiteSpace(effectiveKey) && IsDirectCurseForgeApi())
        {
            var err = L10n.T("cf_error_key_required");
            SetLastError(err);
            throw new InvalidOperationException(err);
        }

        int failedChunks = 0;
        System.Net.HttpStatusCode? lastFailedStatus = null;
        foreach (var chunk in idsList.Chunk(50))
        {
            try
            {
                using var request = CreateRequest(HttpMethod.Post, "mods/files", apiKey);
                var payload = JsonSerializer.Serialize(new { fileIds = chunk });
                request.Content = new StringContent(payload, Encoding.UTF8, MediaTypeHeaderValue.Parse("application/json"));

                using var response = await SendSafeAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    failedChunks++;
                    lastFailedStatus = response.StatusCode;
                    LauncherLog.Warn($"CurseForge files batch returned HTTP {(int)response.StatusCode} ({ApiBaseUrl}).");
                    continue;
                }

                using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);

                if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (var f in data.EnumerateArray())
                    {
                        var fileId = f.TryGetProperty("id", out var fid) && fid.ValueKind == JsonValueKind.Number ? fid.GetInt64() : 0;
                        var modId = f.TryGetProperty("modId", out var mid) && mid.ValueKind == JsonValueKind.Number ? mid.GetInt64() : 0;
                        var fileName = f.TryGetProperty("fileName", out var fn) && fn.ValueKind == JsonValueKind.String ? fn.GetString() ?? "" : "";
                        var dlUrl = f.TryGetProperty("downloadUrl", out var du) && du.ValueKind == JsonValueKind.String
                            ? du.GetString() ?? ""
                            : "";
                        if (string.IsNullOrWhiteSpace(dlUrl) && fileId > 0 && !string.IsNullOrWhiteSpace(fileName))
                        {
                            dlUrl = $"https://edge.forgecdn.net/files/{fileId / 1000}/{fileId % 1000}/{Uri.EscapeDataString(fileName)}";
                        }
                        var fileLength = f.TryGetProperty("fileLength", out var fl) && fl.ValueKind == JsonValueKind.Number
                            ? fl.GetInt64()
                            : 0;
                        string? sha1 = null;
                        if (f.TryGetProperty("hashes", out var hashes) && hashes.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var h in hashes.EnumerateArray())
                            {
                                if (h.TryGetProperty("algo", out var algo) && algo.ValueKind == JsonValueKind.Number &&
                                    algo.GetInt32() == 1 && h.TryGetProperty("value", out var hv) && hv.ValueKind == JsonValueKind.String)
                                {
                                    sha1 = hv.GetString();
                                    break;
                                }
                            }
                        }
                        var displayName = f.TryGetProperty("displayName", out var dn) && dn.ValueKind == JsonValueKind.String ? dn.GetString() ?? "" : "";
                        if (fileId > 0 && !string.IsNullOrWhiteSpace(fileName))
                        {
                            result.Add(new CurseForgeFileInfo(fileId, fileName, dlUrl, !string.IsNullOrWhiteSpace(displayName) ? displayName : fileName)
                            {
                                ModId = modId,
                                FileLength = fileLength,
                                Sha1 = sha1
                            });
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                failedChunks++;
                LauncherLog.Warn($"Failed to fetch CurseForge files batch: {ex.Message}");
            }
        }

        if (failedChunks > 0 && result.Count == 0)
        {
            var err = FormatEndpointFailure(lastFailedStatus);
            SetLastError(err);
            throw new HttpRequestException(err);
        }

        return result;
    }

    public static async Task<Dictionary<long, CurseForgeModSummary>> GetModsBatchAsync(
        IEnumerable<long> modIds,
        string? apiKey = null,
        CancellationToken token = default)
    {
        var result = new Dictionary<long, CurseForgeModSummary>();
        var idsList = modIds.Distinct().Where(id => id > 0).ToList();
        if (idsList.Count == 0) return result;

        foreach (var chunk in idsList.Chunk(50))
        {
            try
            {
                using var request = CreateRequest(HttpMethod.Post, "mods", apiKey);
                var payload = JsonSerializer.Serialize(new { modIds = chunk });
                request.Content = new StringContent(payload, Encoding.UTF8, MediaTypeHeaderValue.Parse("application/json"));

                using var response = await SendSafeAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) continue;

                await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);

                if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in data.EnumerateArray())
                    {
                        var id = m.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number ? idEl.GetInt64() : 0;
                        if (id <= 0) continue;
                        var name = m.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String ? nameEl.GetString() ?? "" : "";
                        var slug = m.TryGetProperty("slug", out var slugEl) && slugEl.ValueKind == JsonValueKind.String ? slugEl.GetString() ?? "" : "";
                        var classId = m.TryGetProperty("classId", out var classEl) && classEl.ValueKind == JsonValueKind.Number ? classEl.GetInt32() : 6;
                        result[id] = new CurseForgeModSummary(id, name, slug, classId);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                LauncherLog.Warn($"Failed to fetch CurseForge mods batch: {ex.Message}");
            }
        }

        return result;
    }

    /// <summary>
    /// Computes the CurseForge MurmurHash2 fingerprint (whitespace bytes 9, 10, 13, 32 stripped).
    /// </summary>
    public static uint ComputeMurmur2Fingerprint(string filePath)
    {
        const int bufferSize = 64 * 1024;
        var buffer = new byte[bufferSize];
        long normLen = 0;

        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize))
        {
            int read;
            while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    byte b = buffer[i];
                    if (b is 9 or 10 or 13 or 32) continue;
                    normLen++;
                }
            }

            const uint m = 0x5bd1e995;
            const int r = 24;
            uint h = 1u ^ (uint)normLen;

            fs.Position = 0;
            uint k = 0;
            int shift = 0;
            while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    byte b = buffer[i];
                    if (b is 9 or 10 or 13 or 32) continue;
                    k |= (uint)b << shift;
                    shift += 8;
                    if (shift == 32)
                    {
                        k *= m;
                        k ^= k >> r;
                        k *= m;
                        h *= m;
                        h ^= k;
                        k = 0;
                        shift = 0;
                    }
                }
            }

            if (shift > 0)
            {
                h ^= k;
                h *= m;
            }

            h ^= h >> 13;
            h *= m;
            h ^= h >> 15;
            return h;
        }
    }

    public static async Task<Dictionary<uint, (long ProjectId, long FileId, string FileName)>> MatchFingerprintsAsync(
        IEnumerable<uint> fingerprints,
        string? apiKey = null,
        CancellationToken token = default)
    {
        var result = new Dictionary<uint, (long, long, string)>();
        var list = fingerprints.Distinct().ToList();
        if (list.Count == 0) return result;

        foreach (var chunk in list.Chunk(100))
        {
            try
            {
                using var request = CreateRequest(HttpMethod.Post, $"fingerprints/{MinecraftGameId}", apiKey);
                var payload = JsonSerializer.Serialize(new { fingerprints = chunk });
                request.Content = new StringContent(payload, Encoding.UTF8, MediaTypeHeaderValue.Parse("application/json"));

                using var response = await SendSafeAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) continue;

                await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);

                if (doc.RootElement.TryGetProperty("data", out var data) &&
                    data.TryGetProperty("exactMatches", out var matches) &&
                    matches.ValueKind == JsonValueKind.Array)
                {
                    foreach (var match in matches.EnumerateArray())
                    {
                        var modId = match.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number ? idEl.GetInt64() : 0;
                        if (!match.TryGetProperty("file", out var file) || file.ValueKind != JsonValueKind.Object) continue;
                        var fileId = file.TryGetProperty("id", out var fid) && fid.ValueKind == JsonValueKind.Number ? fid.GetInt64() : 0;
                        var fileName = file.TryGetProperty("fileName", out var fn) && fn.ValueKind == JsonValueKind.String ? fn.GetString() ?? "" : "";
                        var fp = file.TryGetProperty("fileFingerprint", out var fpe) && fpe.ValueKind == JsonValueKind.Number ? (uint)fpe.GetUInt64() : 0u;
                        if (modId > 0 && fileId > 0 && fp != 0)
                            result[fp] = (modId, fileId, fileName);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                LauncherLog.Warn($"CurseForge fingerprint lookup failed: {ex.Message}");
            }
        }

        return result;
    }

    public static async Task<List<ModrinthProjectVersion>> GetProjectVersionsAsync(
        string projectId,
        string? apiKey = null,
        CancellationToken token = default,
        string? gameVersion = null,
        string? loader = null, bool throwOnFailure = false)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return new();

        var gvFilter = !string.IsNullOrWhiteSpace(gameVersion) && !gameVersion.Equals("All versions", StringComparison.OrdinalIgnoreCase)
            ? gameVersion.Trim()
            : null;
        var modLoaderType = 0;
        if (!string.IsNullOrWhiteSpace(loader) && !loader.Equals("Any loader", StringComparison.OrdinalIgnoreCase))
        {
            modLoaderType = loader.Trim().ToLowerInvariant() switch
            {
                "forge" => 1,
                "cauldron" => 2,
                "liteloader" => 3,
                "fabric" => 4,
                "quilt" => 5,
                "neoforge" or "neoforged" => 6,
                _ => 0
            };
        }

        var cacheKey = gvFilter == null && modLoaderType == 0
            ? BuildCacheKey(projectId)
            : $"{BuildCacheKey(projectId)}|{gvFilter ?? ""}|{modLoaderType}";
        if (!throwOnFailure && CanUseMemoryCache(apiKey) && TryGetCached(ProjectVersionsCache, cacheKey, out var cached))
            return new List<ModrinthProjectVersion>(cached);

        const int pageSize = 50;
        const int maxPages = 5;
        var list = new List<ModrinthProjectVersion>();
        for (int page = 0; page < maxPages; page++)
        {
            var path = $"mods/{Uri.EscapeDataString(projectId.Trim())}/files?pageSize={pageSize}&index={page * pageSize}";
            if (gvFilter != null)
                path += $"&gameVersion={Uri.EscapeDataString(gvFilter)}";
            if (modLoaderType > 0)
                path += $"&modLoaderType={modLoaderType}";

            using var request = CreateRequest(HttpMethod.Get, path, apiKey);
            using var response = await SendSafeAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (throwOnFailure) response.EnsureSuccessStatusCode();
            if (!response.IsSuccessStatusCode) break;

            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            {
                if (throwOnFailure) throw new InvalidDataException("CurseForge returned an invalid project files list.");
                break;
            }

            int pageCount = 0;
            foreach (var f in data.EnumerateArray())
            {
                pageCount++;
                var fileId = f.TryGetProperty("id", out var fid) && fid.ValueKind == JsonValueKind.Number && fid.TryGetInt64(out var parsedId) ? parsedId : 0;
                var fileName = f.TryGetProperty("fileName", out var fn) && fn.ValueKind == JsonValueKind.String ? fn.GetString() ?? "" : "";
                var displayName = f.TryGetProperty("displayName", out var dn) && dn.ValueKind == JsonValueKind.String ? dn.GetString() ?? fileName : fileName;
                var dlUrl = f.TryGetProperty("downloadUrl", out var du) && du.ValueKind == JsonValueKind.String ? du.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(dlUrl) && fileId > 0 && !string.IsNullOrWhiteSpace(fileName))
                {
                    dlUrl = $"https://edge.forgecdn.net/files/{fileId / 1000}/{fileId % 1000}/{Uri.EscapeDataString(fileName)}";
                }
                var fileLength = f.TryGetProperty("fileLength", out var fl) && fl.ValueKind == JsonValueKind.Number && fl.TryGetInt64(out var parsedLen) ? parsedLen : 0;
                var downloads = f.TryGetProperty("downloadCount", out var dc) && dc.ValueKind == JsonValueKind.Number && dc.TryGetInt64(out var parsedDc) ? parsedDc : 0;
                var relType = f.TryGetProperty("releaseType", out var rt) && rt.ValueKind == JsonValueKind.Number && rt.TryGetInt32(out var parsedRt) ? parsedRt : 1;
                var verType = relType switch { 1 => "release", 2 => "beta", 3 => "alpha", _ => "release" };
                var fileDateStr = f.TryGetProperty("fileDate", out var fd) && fd.ValueKind == JsonValueKind.String ? fd.GetString() ?? "" : "";
                _ = DateTime.TryParse(fileDateStr, out var publishedDate);

                var gameVers = new List<string>();
                var loaders = new List<string>();
                if (f.TryGetProperty("gameVersions", out var gvArr) && gvArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var gv in gvArr.EnumerateArray())
                    {
                        var s = gv.ValueKind == JsonValueKind.String ? gv.GetString() : null;
                        if (string.IsNullOrWhiteSpace(s)) continue;
                        if (s.Equals("Client", StringComparison.OrdinalIgnoreCase) || s.Equals("Server", StringComparison.OrdinalIgnoreCase)) continue;
                        if (s.Equals("Forge", StringComparison.OrdinalIgnoreCase) ||
                            s.Equals("Fabric", StringComparison.OrdinalIgnoreCase) ||
                            s.Equals("NeoForge", StringComparison.OrdinalIgnoreCase) ||
                            s.Equals("Quilt", StringComparison.OrdinalIgnoreCase) ||
                            s.Equals("LiteLoader", StringComparison.OrdinalIgnoreCase))
                        {
                            loaders.Add(s);
                        }
                        else
                        {
                            gameVers.Add(s);
                        }
                    }
                }

                var files = new List<ModrinthVersionFile>();
                if (!string.IsNullOrWhiteSpace(dlUrl))
                {
                    files.Add(new ModrinthVersionFile
                    {
                        Url = dlUrl,
                        Filename = fileName,
                        FileSize = fileLength,
                        Sha1 = ExtractSha1Hash(f),
                        IsPrimary = true
                    });
                }

                list.Add(new ModrinthProjectVersion
                {
                    Id = fileId.ToString(),
                    ProjectId = projectId,
                    Name = displayName,
                    VersionNumber = displayName,
                    VersionType = verType,
                    DatePublished = publishedDate,
                    Downloads = downloads,
                    GameVersions = gameVers.Distinct().ToArray(),
                    Loaders = loaders.Distinct().ToArray(),
                    Dependencies = RequiredDependencies(f),
                    Files = files
                });
            }

            if (pageCount < pageSize) break;
        }
        if (!throwOnFailure && CanUseMemoryCache(apiKey) && list.Count > 0)
            SetCached(ProjectVersionsCache, cacheKey, new List<ModrinthProjectVersion>(list));
        return list;
    }

    public static async Task<byte[]?> DownloadAsync(string url, CancellationToken token = default)
    {
        if (!NetworkUrlSafety.IsSafePublicHttpsUrl(url, out var uri, allowLoopback: false) || uri == null)
            return null;

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await SendSafeAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            token,
            client: DownloadHttp,
            requireHttpsOnly: true,
            allowLoopbackOverride: false).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;

        var contentLength = response.Content.Headers.ContentLength;
        if (contentLength.HasValue && contentLength.Value > MaxDownloadBytes)
            throw new InvalidDataException($"Download exceeds maximum allowed size ({MaxDownloadBytes} bytes).");

        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxDownloadBytes)
                throw new InvalidDataException($"Download exceeds maximum allowed size ({MaxDownloadBytes} bytes).");
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    public static async Task<ModrinthFullProject?> GetFullProjectAsync(
        string projectId,
        string? apiKey = null,
        CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return null;

        var cacheKey = BuildCacheKey(projectId);
        if (CanUseMemoryCache(apiKey) && TryGetCached(ProjectDetailsCache, cacheKey, out var cached))
            return cached;

        var escapedId = Uri.EscapeDataString(projectId.Trim());
        var path = $"mods/{escapedId}";
        using var request = CreateRequest(HttpMethod.Get, path, apiKey);

        using var response = await SendSafeAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("data", out var item)) return null;

        var id = item.TryGetProperty("id", out var idProp) ? idProp.GetInt64().ToString() : projectId;
        var slug = item.TryGetProperty("slug", out var slugProp) ? slugProp.GetString() ?? "" : "";
        var name = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? "" : "";
        var summary = item.TryGetProperty("summary", out var sumProp) ? sumProp.GetString() ?? "" : "";
        var dl = item.TryGetProperty("downloadCount", out var dlProp) ? dlProp.GetInt64() : 0;

        var authorName = "";
        if (item.TryGetProperty("authors", out var authors) && authors.ValueKind == JsonValueKind.Array && authors.GetArrayLength() > 0)
        {
            authorName = authors[0].TryGetProperty("name", out var aName) ? aName.GetString() ?? "" : "";
        }

        var iconUrl = ExtractLogoUrl(item);

        var desc = summary;
        try
        {
            var descPath = $"mods/{escapedId}/description";
            using var descReq = CreateRequest(HttpMethod.Get, descPath, apiKey);
            using var descResp = await SendSafeAsync(descReq, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (descResp.IsSuccessStatusCode)
            {
                using var dStream = await descResp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var dDoc = await JsonDocument.ParseAsync(dStream, cancellationToken: token).ConfigureAwait(false);
                if (dDoc.RootElement.TryGetProperty("data", out var dData) && dData.GetString() is { Length: > 0 } bodyHtml)
                {
                    desc = bodyHtml;
                }
            }
        }
        catch { }

        var versions = new List<string>();
        if (item.TryGetProperty("latestFilesIndexes", out var idxArr) && idxArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var idx in idxArr.EnumerateArray())
            {
                if (idx.TryGetProperty("gameVersion", out var gv) && gv.GetString() is { Length: > 0 } gvs)
                    versions.Add(gvs);
            }
        }

        var pType = "mod";
        if (item.TryGetProperty("classId", out var cidProp))
        {
            pType = cidProp.GetInt32() switch
            {
                4471 => "modpack",
                6 => "mod",
                12 => "resourcepack",
                6552 => "shader",
                17 => "world",
                6945 => "datapack",
                _ => "mod"
            };
        }

        var fullProject = new ModrinthFullProject
        {
            Id = id,
            Slug = slug,
            Title = name,
            Description = summary,
            Body = desc,
            ProjectType = pType,
            Source = ContentSource.CurseForge,
            Author = authorName,
            Downloads = dl,
            IconUrl = iconUrl,
            GameVersions = versions.Distinct().ToArray(),
            ClientSide = "client",
            ServerSide = "optional"
        };
        if (CanUseMemoryCache(apiKey))
            SetCached(ProjectDetailsCache, cacheKey, fullProject);
        return fullProject;
    }

    private static string? ExtractSha1Hash(JsonElement fileElement)
    {
        if (!fileElement.TryGetProperty("hashes", out var hashes) || hashes.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var h in hashes.EnumerateArray())
        {
            if (h.TryGetProperty("algo", out var algo) && algo.ValueKind == JsonValueKind.Number &&
                algo.GetInt32() == 1 && h.TryGetProperty("value", out var hv) && hv.ValueKind == JsonValueKind.String)
            {
                return hv.GetString();
            }
        }
        return null;
    }

    internal static string ExtractLogoUrl(JsonElement item)
    {
        if (!item.TryGetProperty("logo", out var logo) || logo.ValueKind != JsonValueKind.Object)
            return "";

        var iconUrl = logo.TryGetProperty("thumbnailUrl", out var thumb) && thumb.ValueKind == JsonValueKind.String
            ? thumb.GetString() ?? ""
            : "";
        if (string.IsNullOrWhiteSpace(iconUrl))
        {
            iconUrl = logo.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String
                ? u.GetString() ?? ""
                : "";
        }
        return iconUrl;
    }
}

public record CurseForgeSearchResult(
    IReadOnlyList<CatalogHit> Hits,
    int TotalHits,
    int Offset,
    int Limit,
    int Consumed = 0
);

public record CurseForgeModSummary(long ModId, string Name, string Slug, int ClassId);

public record CurseForgeFileInfo(long FileId, string FileName, string DownloadUrl, string DisplayName = "")
{
    public long ModId { get; init; }
    public long FileLength { get; init; }
    public string? Sha1 { get; init; }
    public List<ModrinthDependency> Dependencies { get; init; } = new();
}

public record CurseForgeProjectFileOption(
    long FileId,
    string DisplayName,
    string FileName,
    string DownloadUrl,
    long FileLength,
    string[] GameVersions)
{
    public string? Sha1 { get; init; }
    public List<ModrinthDependency> Dependencies { get; init; } = new();
}

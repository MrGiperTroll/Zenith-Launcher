using System;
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
    private static readonly SocketsHttpHandler HttpHandler = new()
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(15),
        MaxConnectionsPerServer = 8,
        AutomaticDecompression = System.Net.DecompressionMethods.All
    };

    private static readonly HttpClient Http = new(HttpHandler)
    {
        Timeout = TimeSpan.FromSeconds(45)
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
        => ApiBaseUrl.Contains("api.curseforge.com", StringComparison.OrdinalIgnoreCase);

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
        CancellationToken token = default)
    {
        var effectiveKey = !string.IsNullOrWhiteSpace(apiKey) ? apiKey.Trim() : DefaultApiKey?.Trim();
        if (string.IsNullOrWhiteSpace(effectiveKey) && IsDirectCurseForgeApi())
            return (null, L10n.T("cf_error_key_required"));

        var classId = ResolveSearchClassId(projectType);

        var sortField = (sortOption?.ToLowerInvariant()) switch
        {
            "downloads" => 2,
            "newest" => 3,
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
            response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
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
        if (!file.TryGetProperty("dependencies", out var entries)) return result;
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.GetProperty("relationType").GetInt32() != 3) continue;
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
            VersionNumber = file.FileName, Dependencies = file.Dependencies
        };
    }

    private static async Task<CurseForgeFileInfo?> FetchLatestFileInternalAsync(
        string projectId,
        string? gameVersion,
        string? loader,
        string? apiKey,
        CancellationToken token, bool strict = false)
    {
        var path = $"mods/{projectId}/files?pageSize=20";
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
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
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
        const int pageSize = 50;
        const int maxPages = 5;
        try
        {
            for (int page = 0; page < maxPages; page++)
            {
                using var request = CreateRequest(HttpMethod.Get, $"mods/{projectId}/files?pageSize={pageSize}&index={page * pageSize}", apiKey);
                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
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

                using var response = await Http.SendAsync(request, token).ConfigureAwait(false);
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

                using var response = await Http.SendAsync(request, token).ConfigureAwait(false);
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

                using var response = await Http.SendAsync(request, token).ConfigureAwait(false);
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
        CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return new();

        var path = $"mods/{projectId}/files?pageSize=50";
        using var request = CreateRequest(HttpMethod.Get, path, apiKey);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return new();

        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);

        var list = new List<ModrinthProjectVersion>();
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in data.EnumerateArray())
            {
                var fileId = f.TryGetProperty("id", out var fid) ? fid.GetInt64() : 0;
                var fileName = f.TryGetProperty("fileName", out var fn) ? fn.GetString() ?? "" : "";
                var displayName = f.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? fileName : fileName;
                var dlUrl = f.TryGetProperty("downloadUrl", out var du) ? du.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(dlUrl) && fileId > 0 && !string.IsNullOrWhiteSpace(fileName))
                {
                    dlUrl = $"https://edge.forgecdn.net/files/{fileId / 1000}/{fileId % 1000}/{Uri.EscapeDataString(fileName)}";
                }
                var fileLength = f.TryGetProperty("fileLength", out var fl) ? fl.GetInt64() : 0;
                var downloads = f.TryGetProperty("downloadCount", out var dc) ? dc.GetInt64() : 0;
                var relType = f.TryGetProperty("releaseType", out var rt) ? rt.GetInt32() : 1;
                var verType = relType switch { 1 => "release", 2 => "beta", 3 => "alpha", _ => "release" };
                var fileDateStr = f.TryGetProperty("fileDate", out var fd) ? fd.GetString() ?? "" : "";
                _ = DateTime.TryParse(fileDateStr, out var publishedDate);

                var gameVers = new List<string>();
                var loaders = new List<string>();
                if (f.TryGetProperty("gameVersions", out var gvArr) && gvArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var gv in gvArr.EnumerateArray())
                    {
                        var s = gv.GetString();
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
        }
        return list;
    }

    public static async Task<byte[]?> DownloadAsync(string url, CancellationToken token = default)
    {
        using var response = await Http.GetAsync(url, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
    }

    public static async Task<ModrinthFullProject?> GetFullProjectAsync(
        string projectId,
        string? apiKey = null,
        CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return null;

        var path = $"mods/{projectId}";
        using var request = CreateRequest(HttpMethod.Get, path, apiKey);

        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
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
            var descPath = $"mods/{projectId}/description";
            using var descReq = CreateRequest(HttpMethod.Get, descPath, apiKey);
            using var descResp = await Http.SendAsync(descReq, token).ConfigureAwait(false);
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

        return new ModrinthFullProject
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
    public List<ModrinthDependency> Dependencies { get; init; } = new();
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

public interface ICatalogHttpClient
{
    Task<(int StatusCode, string Body)> SendAsync(
        HttpMethod method,
        string url,
        string? jsonBody = null,
        IReadOnlyDictionary<string, string>? headers = null,
        CancellationToken ct = default);

    Task DownloadToStreamAsync(
        string url,
        Stream destination,
        IProgress<double>? progress = null,
        CancellationToken ct = default);
}

internal sealed class DefaultCatalogHttpClient : ICatalogHttpClient
{
    private static readonly SocketsHttpHandler Handler = new()
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
        MaxConnectionsPerServer = 6,
        AutomaticDecompression = System.Net.DecompressionMethods.All
    };

    private static readonly HttpClient Client = new(Handler)
    {
        Timeout = TimeSpan.FromSeconds(45),
        DefaultRequestHeaders =
        {
            { "User-Agent", "ZenithLauncher/1.0 (ZenithMGT)" },
            { "Accept", "application/json" }
        }
    };

    public async Task<(int StatusCode, string Body)> SendAsync(
        HttpMethod method,
        string url,
        string? jsonBody = null,
        IReadOnlyDictionary<string, string>? headers = null,
        CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(method, url);
        if (jsonBody != null)
            req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        if (headers != null)
        {
            foreach (var (k, v) in headers)
                req.Headers.TryAddWithoutValidation(k, v);
        }

        using var resp = await Client.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ((int)resp.StatusCode, body);
    }

    public async Task DownloadToStreamAsync(
        string url,
        Stream destination,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        using var resp = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        var totalBytes = resp.Content.Headers.ContentLength;
        await using var source = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[65536];
        long readTotal = 0;
        int bytesRead;
        while ((bytesRead = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
            readTotal += bytesRead;
            if (totalBytes.HasValue && totalBytes.Value > 0)
                progress?.Report(Math.Clamp((double)readTotal / totalBytes.Value, 0d, 1d));
        }
        progress?.Report(1d);
    }
}

internal sealed record ModrinthHashVersionHit(string ProjectId, string VersionId, string VersionNumber);
internal sealed record ModrinthProjectSearchHit(string ProjectId, string Slug, string Title);

/// <summary>
/// HTTP query transport for Modrinth v2 and CurseForge v1 mod resolution endpoints.
/// </summary>
internal sealed class CatalogProviderHttpQueries
{
    private const string ModrinthApiBase = "https://api.modrinth.com/v2";

    private readonly ICatalogHttpClient _http;
    private readonly string? _curseForgeApiKey;

    public CatalogProviderHttpQueries(ICatalogHttpClient http, string? curseForgeApiKey)
    {
        _http = http;
        _curseForgeApiKey = curseForgeApiKey;
    }

    public ICatalogHttpClient Http => _http;

    public async Task<Dictionary<string, ModrinthHashVersionHit>> LookupModrinthByHashesAsync(
        List<string> hashes,
        string algorithm,
        CancellationToken ct)
    {
        var hits = new Dictionary<string, ModrinthHashVersionHit>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in hashes.Chunk(50))
        {
            try
            {
                var payload = JsonSerializer.Serialize(new { hashes = chunk, algorithm });
                var (status, body) = await _http.SendAsync(HttpMethod.Post, $"{ModrinthApiBase}/version_files", payload, null, ct).ConfigureAwait(false);
                if (status < 200 || status >= 300 || string.IsNullOrWhiteSpace(body))
                    continue;

                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    continue;

                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    var v = prop.Value;
                    var projectId = GetString(v, "project_id");
                    if (!string.IsNullOrWhiteSpace(projectId))
                        hits[prop.Name] = new ModrinthHashVersionHit(projectId, GetString(v, "id"), GetString(v, "version_number"));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
        return hits;
    }

    public async Task<Dictionary<string, (string Slug, string Title)>> FetchModrinthProjectsBatchAsync(
        List<string> projectIds,
        CancellationToken ct)
    {
        var map = new Dictionary<string, (string Slug, string Title)>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in projectIds.Chunk(50))
        {
            try
            {
                var encodedIds = Uri.EscapeDataString(JsonSerializer.Serialize(chunk));
                var (status, body) = await _http.SendAsync(HttpMethod.Get, $"{ModrinthApiBase}/projects?ids={encodedIds}", null, null, ct).ConfigureAwait(false);
                if (status < 200 || status >= 300 || string.IsNullOrWhiteSpace(body))
                    continue;

                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    var id = GetString(item, "id");
                    if (!string.IsNullOrWhiteSpace(id))
                        map[id] = (GetString(item, "slug"), GetString(item, "title"));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
        return map;
    }

    public async Task<ModrinthProjectSearchHit?> SearchModrinthProjectAsync(string query, string? expectedModId, CancellationToken ct)
    {
        try
        {
            var facets = Uri.EscapeDataString("[[\"project_type:mod\"]]");
            var url = $"{ModrinthApiBase}/search?query={Uri.EscapeDataString(query)}&facets={facets}&limit=5";
            var (status, body) = await _http.SendAsync(HttpMethod.Get, url, null, null, ct).ConfigureAwait(false);
            if (status < 200 || status >= 300 || string.IsNullOrWhiteSpace(body))
                return null;

            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("hits", out var hits) || hits.ValueKind != JsonValueKind.Array)
                return null;

            ModrinthProjectSearchHit? fallback = null;
            foreach (var h in hits.EnumerateArray())
            {
                var id = GetString(h, "project_id");
                var slug = GetString(h, "slug");
                var title = GetString(h, "title");
                if (string.IsNullOrWhiteSpace(id))
                    continue;

                var candidate = new ModrinthProjectSearchHit(id, slug, title);
                fallback ??= candidate;

                if (!string.IsNullOrWhiteSpace(expectedModId) &&
                    (string.Equals(slug, expectedModId, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(slug.Replace("-", ""), expectedModId.Replace("_", "").Replace("-", ""), StringComparison.OrdinalIgnoreCase)))
                {
                    return candidate;
                }
            }
            return fallback;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    public async Task<PluginCatalogVersionInfo?> QueryModrinthCompatibleVersionAsync(
        string projectId,
        string projectTitle,
        string? gameVersion,
        string? loader,
        CancellationToken ct)
    {
        try
        {
            var queryParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(loader))
                queryParts.Add("loaders=" + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { loader })));
            if (!string.IsNullOrWhiteSpace(gameVersion))
                queryParts.Add("game_versions=" + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { gameVersion })));

            var url = $"{ModrinthApiBase}/project/{Uri.EscapeDataString(projectId)}/version" +
                      (queryParts.Count > 0 ? "?" + string.Join("&", queryParts) : string.Empty);
            var (status, body) = await _http.SendAsync(HttpMethod.Get, url, null, null, ct).ConfigureAwait(false);
            if (status < 200 || status >= 300 || string.IsNullOrWhiteSpace(body))
                return null;

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return null;

            PluginCatalogVersionInfo? bestRelease = null;
            PluginCatalogVersionInfo? bestAny = null;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var gvs = ReadStringArray(item, "game_versions");
                var loaders = ReadStringArray(item, "loaders");
                if (!string.IsNullOrWhiteSpace(gameVersion) && gvs.Count > 0 &&
                    !gvs.Any(v => string.Equals(v, gameVersion, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!string.IsNullOrWhiteSpace(loader) && loaders.Count > 0 &&
                    !loaders.Any(l => string.Equals(ModVersionConstraintEvaluator.NormalizeLoaderName(l), loader, StringComparison.OrdinalIgnoreCase)))
                    continue;

                if (!TrySelectModrinthPrimaryFile(item, out var fileName, out var dlUrl, out var size, out var sha512, out var sha1))
                    continue;

                var info = new PluginCatalogVersionInfo
                {
                    Source = "modrinth",
                    ProjectId = projectId,
                    ProjectTitle = projectTitle,
                    VersionId = GetString(item, "id"),
                    VersionNumber = GetString(item, "version_number"),
                    FileName = fileName,
                    DownloadUrl = dlUrl,
                    FileSize = size,
                    Sha512 = sha512,
                    Sha1 = sha1,
                    GameVersions = gvs,
                    Loaders = loaders
                };

                bestAny ??= info;
                if (string.Equals(GetString(item, "version_type"), "release", StringComparison.OrdinalIgnoreCase))
                {
                    bestRelease = info;
                    break;
                }
            }

            return bestRelease ?? bestAny;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    public async Task<string?> SearchCurseForgeProjectIdAsync(string query, string? expectedModId, CancellationToken ct)
    {
        try
        {
            var baseUrl = CurseForgeApiService.ApiBaseUrl.TrimEnd('/');
            var url = $"{baseUrl}/mods/search?gameId={CurseForgeApiService.MinecraftGameId}&classId=6&searchFilter={Uri.EscapeDataString(query)}&pageSize=5";
            var (status, body) = await _http.SendAsync(HttpMethod.Get, url, null, BuildCurseForgeHeaders(), ct).ConfigureAwait(false);
            if (status < 200 || status >= 300 || string.IsNullOrWhiteSpace(body))
                return null;

            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return null;

            string? fallback = null;
            foreach (var item in data.EnumerateArray())
            {
                if (!item.TryGetProperty("id", out var idProp) || !idProp.TryGetInt64(out var id))
                    continue;
                var slug = GetString(item, "slug");
                fallback ??= id.ToString();
                if (!string.IsNullOrWhiteSpace(expectedModId) &&
                    string.Equals(slug, expectedModId, StringComparison.OrdinalIgnoreCase))
                    return id.ToString();
            }
            return fallback;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    public async Task<PluginCatalogVersionInfo?> QueryCurseForgeCompatibleVersionAsync(
        string projectId,
        string? gameVersion,
        string? loader,
        CancellationToken ct)
    {
        try
        {
            var baseUrl = CurseForgeApiService.ApiBaseUrl.TrimEnd('/');
            var qp = new List<string> { "pageSize=25" };
            if (!string.IsNullOrWhiteSpace(gameVersion))
                qp.Add("gameVersion=" + Uri.EscapeDataString(gameVersion));
            var cfLoaderType = loader switch
            {
                "forge" => 1,
                "fabric" => 4,
                "quilt" => 5,
                "neoforge" => 6,
                _ => 0
            };
            if (cfLoaderType > 0)
                qp.Add($"modLoaderType={cfLoaderType}");

            var url = $"{baseUrl}/mods/{Uri.EscapeDataString(projectId)}/files?{string.Join("&", qp)}";
            var (status, body) = await _http.SendAsync(HttpMethod.Get, url, null, BuildCurseForgeHeaders(), ct).ConfigureAwait(false);
            if (status < 200 || status >= 300 || string.IsNullOrWhiteSpace(body))
                return null;

            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var item in data.EnumerateArray())
            {
                var fileId = item.TryGetProperty("id", out var fid) && fid.TryGetInt64(out var fVal) ? fVal : 0;
                var fileName = GetString(item, "fileName");
                var dlUrl = GetString(item, "downloadUrl");
                if (string.IsNullOrWhiteSpace(dlUrl) && fileId > 0 && !string.IsNullOrWhiteSpace(fileName))
                    dlUrl = $"https://edge.forgecdn.net/files/{fileId / 1000}/{fileId % 1000}/{Uri.EscapeDataString(fileName)}";
                if (string.IsNullOrWhiteSpace(dlUrl) || string.IsNullOrWhiteSpace(fileName))
                    continue;

                var gvs = ReadStringArray(item, "gameVersions");
                if (!string.IsNullOrWhiteSpace(gameVersion) && gvs.Count > 0 &&
                    !gvs.Any(v => string.Equals(v, gameVersion, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!string.IsNullOrWhiteSpace(loader) && gvs.Count > 0 &&
                    gvs.Any(v => !char.IsDigit(v[0])) &&
                    !gvs.Any(v => string.Equals(ModVersionConstraintEvaluator.NormalizeLoaderName(v), loader, StringComparison.OrdinalIgnoreCase)))
                    continue;

                string? sha1 = null;
                if (item.TryGetProperty("hashes", out var hashes) && hashes.ValueKind == JsonValueKind.Array)
                {
                    foreach (var h in hashes.EnumerateArray())
                    {
                        if (h.TryGetProperty("algo", out var algo) && algo.TryGetInt32(out var algoInt) && algoInt == 1)
                            sha1 = GetString(h, "value");
                    }
                }

                var fileLen = item.TryGetProperty("fileLength", out var fl) && fl.TryGetInt64(out var len) ? len : 0;
                var displayName = GetString(item, "displayName");
                return new PluginCatalogVersionInfo
                {
                    Source = "curseforge",
                    ProjectId = projectId,
                    VersionId = fileId.ToString(),
                    VersionNumber = string.IsNullOrWhiteSpace(displayName) ? fileName : displayName,
                    FileName = fileName,
                    DownloadUrl = dlUrl,
                    FileSize = fileLen,
                    Sha1 = sha1,
                    GameVersions = gvs,
                    Loaders = loader != null ? new[] { loader } : Array.Empty<string>()
                };
            }
            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    private IReadOnlyDictionary<string, string>? BuildCurseForgeHeaders()
    {
        var key = !string.IsNullOrWhiteSpace(_curseForgeApiKey)
            ? _curseForgeApiKey.Trim()
            : (!string.IsNullOrWhiteSpace(CurseForgeApiService.DefaultApiKey) ? CurseForgeApiService.DefaultApiKey.Trim() : null);
        return string.IsNullOrWhiteSpace(key)
            ? null
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["x-api-key"] = key };
    }

    private static bool TrySelectModrinthPrimaryFile(
        JsonElement versionElem,
        out string fileName,
        out string url,
        out long size,
        out string? sha512,
        out string? sha1)
    {
        fileName = string.Empty;
        url = string.Empty;
        size = 0;
        sha512 = null;
        sha1 = null;

        if (!versionElem.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
            return false;

        JsonElement? chosen = null;
        foreach (var f in files.EnumerateArray())
        {
            chosen ??= f;
            if (f.TryGetProperty("primary", out var primary) && primary.ValueKind == JsonValueKind.True)
            {
                chosen = f;
                break;
            }
        }

        if (!chosen.HasValue)
            return false;

        var sel = chosen.Value;
        fileName = GetString(sel, "filename");
        url = GetString(sel, "url");
        size = sel.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var sVal) ? sVal : 0;
        if (sel.TryGetProperty("hashes", out var hashes) && hashes.ValueKind == JsonValueKind.Object)
        {
            sha512 = GetStringOrNull(hashes, "sha512");
            sha1 = GetStringOrNull(hashes, "sha1");
        }
        return !string.IsNullOrWhiteSpace(fileName) && !string.IsNullOrWhiteSpace(url);
    }

    private static string GetString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? string.Empty : string.Empty;

    private static string? GetStringOrNull(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static IReadOnlyList<string> ReadStringArray(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();
        var list = new List<string>();
        foreach (var item in el.EnumerateArray())
        {
            var s = item.GetString();
            if (!string.IsNullOrWhiteSpace(s))
                list.Add(s);
        }
        return list;
    }
}

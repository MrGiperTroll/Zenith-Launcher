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
    private const int MaxRedirects = 5;
    private const int MaxJsonResponseBytes = 16 * 1024 * 1024;
    private const long MaxDownloadBytes = 256L * 1024 * 1024;

    private static readonly SocketsHttpHandler Handler = new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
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

    private static readonly HashSet<string> SensitiveRedirectHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "x-api-key",
        "Authorization",
        "Cookie",
        "Proxy-Authorization"
    };

    public async Task<(int StatusCode, string Body)> SendAsync(
        HttpMethod method,
        string url,
        string? jsonBody = null,
        IReadOnlyDictionary<string, string>? headers = null,
        CancellationToken ct = default)
    {
        var bodyBytes = jsonBody != null ? Encoding.UTF8.GetBytes(jsonBody) : null;
        using var resp = await SendWithSafeRedirectsAsync(method, url, bodyBytes, headers, ct).ConfigureAwait(false);
        var contentLength = resp.Content.Headers.ContentLength;
        if (contentLength.HasValue && contentLength.Value > MaxJsonResponseBytes)
            throw new InvalidOperationException("Catalog HTTP response exceeded size limit.");

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxJsonResponseBytes)
                throw new InvalidOperationException("Catalog HTTP response exceeded size limit.");
            ms.Write(buffer, 0, read);
        }

        return ((int)resp.StatusCode, Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length));
    }

    public async Task DownloadToStreamAsync(
        string url,
        Stream destination,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        using var resp = await SendWithSafeRedirectsAsync(HttpMethod.Get, url, null, null, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        var totalBytes = resp.Content.Headers.ContentLength;
        if (totalBytes.HasValue && totalBytes.Value > MaxDownloadBytes)
            throw new InvalidOperationException("Catalog mod download exceeded size limit.");

        await using var source = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[65536];
        long readTotal = 0;
        int bytesRead;
        while ((bytesRead = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
        {
            readTotal += bytesRead;
            if (readTotal > MaxDownloadBytes)
                throw new InvalidOperationException("Catalog mod download exceeded size limit.");
            await destination.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
            if (totalBytes.HasValue && totalBytes.Value > 0)
                progress?.Report(Math.Clamp((double)readTotal / totalBytes.Value, 0d, 1d));
        }
        progress?.Report(1d);
    }

    private static async Task<HttpResponseMessage> SendWithSafeRedirectsAsync(
        HttpMethod method,
        string url,
        byte[]? bodyBytes,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var initialUri) ||
            (initialUri.Scheme != Uri.UriSchemeHttp && initialUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Only http:// and https:// URLs are supported.", nameof(url));
        }

        var currentUri = initialUri;
        var currentMethod = method;
        var currentBody = bodyBytes;
        bool crossOrigin = false;

        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            using var req = new HttpRequestMessage(currentMethod, currentUri);
            if (currentBody != null && currentMethod != HttpMethod.Get && currentMethod != HttpMethod.Head)
            {
                var content = new ByteArrayContent(currentBody);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json")
                {
                    CharSet = Encoding.UTF8.WebName
                };
                req.Content = content;
            }
            if (headers != null)
            {
                foreach (var (k, v) in headers)
                {
                    if (crossOrigin && SensitiveRedirectHeaders.Contains(k))
                        continue;
                    req.Headers.TryAddWithoutValidation(k, v);
                }
            }

            var resp = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!PluginHostHttpOperations.IsRedirectStatus(resp.StatusCode) || resp.Headers.Location == null)
                return resp;

            var location = resp.Headers.Location;
            var status = resp.StatusCode;
            resp.Dispose();

            if (hop == MaxRedirects)
                throw new HttpRequestException($"Exceeded maximum redirect count ({MaxRedirects}).");

            var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
            if (nextUri.Scheme != Uri.UriSchemeHttp && nextUri.Scheme != Uri.UriSchemeHttps)
                throw new HttpRequestException("Redirect to a non-HTTP(S) scheme is forbidden.");
            if (string.Equals(currentUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(nextUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            {
                throw new HttpRequestException("HTTPS to HTTP redirect downgrade is forbidden.");
            }

            if (!PluginHostHttpOperations.IsSameOrigin(initialUri, nextUri))
                crossOrigin = true;

            if (status == System.Net.HttpStatusCode.SeeOther ||
                ((status == System.Net.HttpStatusCode.MovedPermanently || status == System.Net.HttpStatusCode.Found) &&
                 currentMethod != HttpMethod.Get && currentMethod != HttpMethod.Head))
            {
                currentMethod = HttpMethod.Get;
                currentBody = null;
            }

            currentUri = nextUri;
        }

        throw new HttpRequestException($"Exceeded maximum redirect count ({MaxRedirects}).");
    }
}

internal sealed record ModrinthHashVersionHit(string ProjectId, string VersionId, string VersionNumber);
internal sealed record ModrinthProjectSearchHit(string ProjectId, string Slug, string Title);
internal sealed record ModrinthVersionDependencyHit(string ProjectId, string VersionId, string DependencyType);

/// <summary>
/// HTTP query transport for Modrinth v2 and CurseForge v1 mod resolution endpoints.
/// </summary>
internal sealed partial class CatalogProviderHttpQueries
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
            catch (Exception ex) { LauncherLog.Warn($"Modrinth hash lookup failed: {ex.GetType().Name}"); }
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
            catch (Exception ex) { LauncherLog.Warn($"Modrinth project batch failed: {ex.GetType().Name}"); }
        }
        return map;
    }

    public async Task<ModrinthProjectSearchHit?> TryGetModrinthProjectAsync(string idOrSlug, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idOrSlug))
            return null;

        try
        {
            var url = $"{ModrinthApiBase}/project/{Uri.EscapeDataString(idOrSlug.Trim())}";
            var (status, body) = await _http.SendAsync(HttpMethod.Get, url, null, null, ct).ConfigureAwait(false);
            if (status < 200 || status >= 300 || string.IsNullOrWhiteSpace(body))
                return null;

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            var projectType = GetString(doc.RootElement, "project_type");
            if (!string.IsNullOrWhiteSpace(projectType) && !string.Equals(projectType, "mod", StringComparison.OrdinalIgnoreCase))
                return null;

            var id = GetString(doc.RootElement, "id");
            var slug = GetString(doc.RootElement, "slug");
            var title = GetString(doc.RootElement, "title");
            return string.IsNullOrWhiteSpace(id) ? null : new ModrinthProjectSearchHit(id, slug, title);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    public async Task<IReadOnlyList<ModrinthVersionDependencyHit>> FetchModrinthVersionDependenciesAsync(string versionId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(versionId))
            return Array.Empty<ModrinthVersionDependencyHit>();

        try
        {
            var url = $"{ModrinthApiBase}/version/{Uri.EscapeDataString(versionId.Trim())}";
            var (status, body) = await _http.SendAsync(HttpMethod.Get, url, null, null, ct).ConfigureAwait(false);
            if (status < 200 || status >= 300 || string.IsNullOrWhiteSpace(body))
                return Array.Empty<ModrinthVersionDependencyHit>();

            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("dependencies", out var deps) || deps.ValueKind != JsonValueKind.Array)
                return Array.Empty<ModrinthVersionDependencyHit>();

            var list = new List<ModrinthVersionDependencyHit>();
            foreach (var dep in deps.EnumerateArray())
            {
                var projId = GetString(dep, "project_id");
                if (string.IsNullOrWhiteSpace(projId))
                    continue;
                list.Add(new ModrinthVersionDependencyHit(
                    projId,
                    GetString(dep, "version_id"),
                    GetString(dep, "dependency_type")));
            }
            return list;
        }
        catch (OperationCanceledException) { throw; }
        catch { return Array.Empty<ModrinthVersionDependencyHit>(); }
    }

    public async Task<List<ModrinthProjectSearchHit>> SearchModrinthProjectsAsync(
        string query,
        string? expectedModId,
        string? loader,
        CancellationToken ct)
    {
        var output = new List<ModrinthProjectSearchHit>();
        try
        {
            var facets = Uri.EscapeDataString("[[\"project_type:mod\"]]");
            var url = $"{ModrinthApiBase}/search?query={Uri.EscapeDataString(query)}&facets={facets}&limit=10";
            var (status, body) = await _http.SendAsync(HttpMethod.Get, url, null, null, ct).ConfigureAwait(false);
            if (status < 200 || status >= 300 || string.IsNullOrWhiteSpace(body))
                return output;

            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("hits", out var hits) || hits.ValueKind != JsonValueKind.Array)
                return output;

            var ranked = new List<(ModrinthProjectSearchHit Hit, int Score, long Downloads, int Order)>();
            int order = 0;
            foreach (var h in hits.EnumerateArray())
            {
                var id = GetString(h, "project_id");
                var slug = GetString(h, "slug");
                var title = GetString(h, "title");
                if (string.IsNullOrWhiteSpace(id))
                    continue;

                var downloads = h.TryGetProperty("downloads", out var dlEl) && dlEl.TryGetInt64(out var dl) ? dl : 0L;
                var cats = ReadStringArray(h, "categories");

                int score = ScoreProjectMatch(expectedModId, slug, title);
                if (!string.IsNullOrWhiteSpace(loader) && cats.Any(c => string.Equals(ModVersionConstraintEvaluator.NormalizeLoaderName(c), loader, StringComparison.OrdinalIgnoreCase)))
                    score += 30;

                ranked.Add((new ModrinthProjectSearchHit(id, slug, title), score, downloads, order++));
            }

            output.AddRange(ranked
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.Downloads)
                .ThenBy(x => x.Order)
                .Select(x => x.Hit));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { LauncherLog.Warn($"Modrinth search failed: {ex.GetType().Name}"); }
        return output;
    }

    public async Task<PluginCatalogVersionInfo?> QueryModrinthCompatibleVersionAsync(
        string projectId,
        string projectTitle,
        string? gameVersion,
        string? loader,
        string? versionRange,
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

            PluginCatalogVersionInfo? rangedRelease = null;
            PluginCatalogVersionInfo? rangedAny = null;
            PluginCatalogVersionInfo? bestRelease = null;
            PluginCatalogVersionInfo? bestAny = null;
            bool hasRange = !string.IsNullOrWhiteSpace(versionRange);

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

                var verNumber = GetString(item, "version_number");
                var info = new PluginCatalogVersionInfo
                {
                    Source = "modrinth",
                    ProjectId = projectId,
                    ProjectTitle = projectTitle,
                    VersionId = GetString(item, "id"),
                    VersionNumber = verNumber,
                    FileName = fileName,
                    DownloadUrl = dlUrl,
                    FileSize = size,
                    Sha512 = sha512,
                    Sha1 = sha1,
                    GameVersions = gvs,
                    Loaders = loaders
                };

                bool isRelease = string.Equals(GetString(item, "version_type"), "release", StringComparison.OrdinalIgnoreCase);
                bool rangeMatched = !hasRange || MatchesVersionConstraint(verNumber, versionRange!, loader);

                bestAny ??= info;
                if (isRelease) bestRelease ??= info;
                if (rangeMatched)
                {
                    rangedAny ??= info;
                    if (isRelease)
                    {
                        rangedRelease = info;
                        break;
                    }
                }
            }

            return hasRange
                ? (rangedRelease ?? rangedAny)
                : (rangedRelease ?? rangedAny ?? bestRelease ?? bestAny);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    private static readonly System.Text.RegularExpressions.Regex LeadingTheArticleRegex = new(
        @"^the[\s_-]+",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex AddonIndicatorRegex = new(
        @"(?:addons?|fixes|fix|patches|patch|compat|safety|extensions?|tweaks)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    internal static string NormalizeLookupToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var trimmed = LeadingTheArticleRegex.Replace(raw.Trim(), string.Empty);
        var chars = trimmed.ToLowerInvariant()
            .Where(char.IsLetterOrDigit)
            .ToArray();
        return new string(chars);
    }

    internal static int ScoreProjectMatch(string? expectedModId, string? slug, string? title)
    {
        var expectedToken = NormalizeLookupToken(expectedModId);
        if (string.IsNullOrEmpty(expectedToken))
            return 0;

        var slugToken = NormalizeLookupToken(slug);
        var titleToken = NormalizeLookupToken(title);

        int score = 0;
        if (slugToken == expectedToken)
            score += 200;
        else if (titleToken == expectedToken)
            score += 160;
        else if (slugToken.StartsWith(expectedToken, StringComparison.Ordinal) ||
                 titleToken.StartsWith(expectedToken, StringComparison.Ordinal))
            score += 60;
        else if (slugToken.Contains(expectedToken, StringComparison.Ordinal) ||
                 titleToken.Contains(expectedToken, StringComparison.Ordinal))
            score += 20;

        if (!AddonIndicatorRegex.IsMatch(expectedModId ?? string.Empty))
        {
            var combined = $"{slug} {title}";
            if (AddonIndicatorRegex.IsMatch(combined))
                score -= 120;
        }

        return score;
    }

    internal static bool MatchesVersionConstraint(string? candidateVersion, string versionRange, string? loader, string? gameVersion = null)
    {
        if (string.IsNullOrWhiteSpace(candidateVersion) || string.IsNullOrWhiteSpace(versionRange))
            return true;

        var loaderList = string.IsNullOrWhiteSpace(loader) ? null : new[] { loader };
        var rangeList = new[] { versionRange };

        // Strip trailing '+1.20.1' / '-forge' build tags when testing Maven/SemVer ranges
        var normalized = candidateVersion.Trim();
        if (normalized.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[..^4];
        int plusIdx = normalized.IndexOf('+');
        if (plusIdx > 0)
            normalized = normalized[..plusIdx];

        if (ModVersionConstraintEvaluator.IsMinecraftSatisfied(normalized, rangeList, loaderList))
            return true;

        // CurseForge displayName/fileName often embeds mod name and MC version (e.g., "tacz-1.20.1-1.1.6-hotfix").
        var tokens = System.Text.RegularExpressions.Regex.Matches(normalized, @"\d+\.\d+(?:\.\d+)*(?:-[A-Za-z0-9.]+)?");
        for (int i = tokens.Count - 1; i >= 0; i--)
        {
            var token = tokens[i].Value;
            if (!string.IsNullOrWhiteSpace(gameVersion) &&
                string.Equals(token, gameVersion.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;

            if (ModVersionConstraintEvaluator.IsMinecraftSatisfied(token, rangeList, loaderList))
                return true;
        }

        return false;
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

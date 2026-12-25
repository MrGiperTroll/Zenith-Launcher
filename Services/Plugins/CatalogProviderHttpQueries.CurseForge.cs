using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

internal sealed partial class CatalogProviderHttpQueries
{
    public async Task<List<(string ProjectId, string Title)>> SearchCurseForgeProjectsAsync(
        string query,
        string? expectedModId,
        string? slugCandidate,
        CancellationToken ct)
    {
        var results = new List<(string ProjectId, string Title, int Score, long Downloads)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var baseUrl = CurseForgeApiService.ApiBaseUrl.TrimEnd('/');

        if (!string.IsNullOrWhiteSpace(slugCandidate))
        {
            var slugUrl = $"{baseUrl}/mods/search?gameId={CurseForgeApiService.MinecraftGameId}&classId=6&slug={Uri.EscapeDataString(slugCandidate)}&pageSize=5";
            await CollectCurseForgeHitsAsync(slugUrl, expectedModId, results, seen, ct).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            var searchUrl = $"{baseUrl}/mods/search?gameId={CurseForgeApiService.MinecraftGameId}&classId=6&searchFilter={Uri.EscapeDataString(query)}&sortField=6&sortOrder=desc&pageSize=10";
            await CollectCurseForgeHitsAsync(searchUrl, expectedModId, results, seen, ct).ConfigureAwait(false);
        }

        return results
            .OrderByDescending(r => r.Score)
            .ThenByDescending(r => r.Downloads)
            .Select(r => (r.ProjectId, r.Title))
            .ToList();
    }

    private async Task CollectCurseForgeHitsAsync(
        string url,
        string? expectedModId,
        List<(string ProjectId, string Title, int Score, long Downloads)> target,
        HashSet<string> seen,
        CancellationToken ct)
    {
        try
        {
            var (status, body) = await _http.SendAsync(HttpMethod.Get, url, null, BuildCurseForgeHeaders(url), ct).ConfigureAwait(false);
            if (status < 200 || status >= 300 || string.IsNullOrWhiteSpace(body))
                return;

            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return;

            foreach (var item in data.EnumerateArray())
            {
                if (!item.TryGetProperty("id", out var idProp) || !idProp.TryGetInt64(out var id))
                    continue;

                var idStr = id.ToString();
                if (!seen.Add(idStr))
                    continue;

                var slug = GetString(item, "slug");
                var name = GetString(item, "name");
                var downloads = item.TryGetProperty("downloadCount", out var dlProp) && dlProp.ValueKind == JsonValueKind.Number
                    ? (long)dlProp.GetDouble()
                    : 0L;

                int score = ScoreProjectMatch(expectedModId, slug, name);

                target.Add((idStr, string.IsNullOrWhiteSpace(name) ? slug : name, score, downloads));
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { LauncherLog.Warn($"CurseForge search failed: {ex.GetType().Name}"); }
    }

    public async Task<PluginCatalogVersionInfo?> QueryCurseForgeCompatibleVersionAsync(
        string projectId,
        string? projectTitle,
        string? gameVersion,
        string? loader,
        string? versionRange,
        CancellationToken ct)
    {
        try
        {
            var baseUrl = CurseForgeApiService.ApiBaseUrl.TrimEnd('/');
            var cfLoaderType = loader switch
            {
                "forge" => 1,
                "fabric" => 4,
                "quilt" => 5,
                "neoforge" => 6,
                _ => 0
            };

            var qpStrict = new List<string> { "pageSize=25" };
            if (!string.IsNullOrWhiteSpace(gameVersion))
                qpStrict.Add("gameVersion=" + Uri.EscapeDataString(gameVersion));
            if (cfLoaderType > 0)
                qpStrict.Add($"modLoaderType={cfLoaderType}");

            var strictMatch = await QueryCurseForgeFilesUrlAsync(
                $"{baseUrl}/mods/{Uri.EscapeDataString(projectId)}/files?{string.Join("&", qpStrict)}",
                projectId, projectTitle, gameVersion, loader, versionRange, ct).ConfigureAwait(false);
            if (strictMatch != null || cfLoaderType <= 0)
                return strictMatch;

            // Some CurseForge projects omit modLoaderType index metadata even though gameVersions strings tag the loader
            var qpRelaxed = new List<string> { "pageSize=25" };
            if (!string.IsNullOrWhiteSpace(gameVersion))
                qpRelaxed.Add("gameVersion=" + Uri.EscapeDataString(gameVersion));

            return await QueryCurseForgeFilesUrlAsync(
                $"{baseUrl}/mods/{Uri.EscapeDataString(projectId)}/files?{string.Join("&", qpRelaxed)}",
                projectId, projectTitle, gameVersion, loader, versionRange, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    private async Task<PluginCatalogVersionInfo?> QueryCurseForgeFilesUrlAsync(
        string url,
        string projectId,
        string? projectTitle,
        string? gameVersion,
        string? loader,
        string? versionRange,
        CancellationToken ct)
    {
        var (status, body) = await _http.SendAsync(HttpMethod.Get, url, null, BuildCurseForgeHeaders(url), ct).ConfigureAwait(false);
        if (status < 200 || status >= 300 || string.IsNullOrWhiteSpace(body))
            return null;

        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return null;

        PluginCatalogVersionInfo? fallback = null;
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
                gvs.Any(v => v.Length > 0 && !char.IsDigit(v[0])) &&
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
            var versionText = string.IsNullOrWhiteSpace(displayName) ? fileName : displayName;
            var info = new PluginCatalogVersionInfo
            {
                Source = "curseforge",
                ProjectId = projectId,
                ProjectTitle = projectTitle ?? string.Empty,
                VersionId = fileId.ToString(),
                VersionNumber = versionText,
                FileName = fileName,
                DownloadUrl = dlUrl,
                FileSize = fileLen,
                Sha1 = sha1,
                GameVersions = gvs,
                Loaders = loader != null ? new[] { loader } : Array.Empty<string>()
            };

            var matched = string.IsNullOrWhiteSpace(versionRange)
                || MatchesVersionConstraint(versionText, versionRange, loader, gameVersion)
                || MatchesVersionConstraint(fileName, versionRange, loader, gameVersion);
            if (matched)
                return info;
        }

        return string.IsNullOrWhiteSpace(versionRange) ? fallback : null;
    }

    private IReadOnlyDictionary<string, string>? BuildCurseForgeHeaders(string url)
    {
        if (IsDefaultProxyUrl(url))
            return null;

        var key = !string.IsNullOrWhiteSpace(_curseForgeApiKey)
            ? _curseForgeApiKey.Trim()
            : (!string.IsNullOrWhiteSpace(CurseForgeApiService.DefaultApiKey) ? CurseForgeApiService.DefaultApiKey.Trim() : null);
        return string.IsNullOrWhiteSpace(key)
            ? null
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["x-api-key"] = key };
    }

    private static bool IsDefaultProxyUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var target))
            return false;
        if (!Uri.TryCreate(CurseForgeApiService.DefaultProxyBaseUrl, UriKind.Absolute, out var proxy))
            return false;

        return string.Equals(target.Scheme, proxy.Scheme, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(target.Host, proxy.Host, StringComparison.OrdinalIgnoreCase) &&
               target.Port == proxy.Port;
    }
}

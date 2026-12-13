using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

public sealed partial class CatalogModResolverService
{
    private const string FabricApiModrinthProjectId = "P7dR8mSH";
    private static readonly System.Text.RegularExpressions.Regex FabricApiSubmoduleVersionedRegex = new(
        @"^fabric-[a-z0-9-]+-v\d+$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Returns true when <paramref name="modId"/> is an internal Fabric API JiJ submodule
    /// (e.g. fabric-resource-loader-v0, fabric-api-base, fabric-lifecycle-events-v1).
    /// </summary>
    public static bool IsFabricApiSubmodule(string? modId)
    {
        if (string.IsNullOrWhiteSpace(modId))
            return false;

        var clean = modId.Trim().ToLowerInvariant();
        if (!clean.StartsWith("fabric-", StringComparison.Ordinal))
            return false;

        if (clean is "fabric-api" or "fabric-loader" or "fabric-language-kotlin" or "fabric-language-scala" or "fabric-carpet")
            return false;

        return clean is "fabric-api-base" or "fabric-api-deprecated" or "fabric-renderer-indigo"
            || FabricApiSubmoduleVersionedRegex.IsMatch(clean);
    }

    private static bool IsFabricApiInstalledAlongside(string? requesterFilePath)
    {
        if (string.IsNullOrWhiteSpace(requesterFilePath))
            return false;

        var modsDir = Path.GetDirectoryName(requesterFilePath);
        if (string.IsNullOrWhiteSpace(modsDir) || !Directory.Exists(modsDir))
            return false;

        try
        {
            foreach (var jar in Directory.EnumerateFiles(modsDir, "*.jar"))
            {
                if (jar.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!ModMetaReader.TryReadDetailedMetadata(jar, out var meta))
                    continue;

                if (string.Equals(meta.ModId, "fabric-api", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(meta.ModId, "fabric", StringComparison.OrdinalIgnoreCase) ||
                    meta.Provides.Any(p => string.Equals(p, "fabric-api", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LauncherLog.Warn($"[CatalogModResolver] Could not scan mods dir '{modsDir}': {ex.Message}");
        }

        return false;
    }

    public async Task<PluginCatalogVersionInfo?> FindCompatibleVersionAsync(
        PluginCatalogFindRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var normalizedSource = (request.Source ?? "auto").Trim().ToLowerInvariant();
        var rawLoader = ModVersionConstraintEvaluator.NormalizeLoaderName(request.Loader);
        var loader = string.IsNullOrEmpty(rawLoader) ? null : rawLoader.ToLowerInvariant();
        var gameVersion = string.IsNullOrWhiteSpace(request.GameVersion) ? null : request.GameVersion.Trim();
        var versionRange = string.IsNullOrWhiteSpace(request.VersionRange) ? null : request.VersionRange.Trim();
        var projectId = request.ProjectId?.Trim() ?? string.Empty;
        var effectiveModId = request.ModId;
        var effectiveQuery = request.Query;

        // Fabric API JiJ submodule handling: never search/install standalone submodules like fabric-resource-loader-v0.
        if (string.IsNullOrEmpty(projectId) && (IsFabricApiSubmodule(effectiveModId) || IsFabricApiSubmodule(effectiveQuery)))
        {
            if (IsFabricApiInstalledAlongside(request.RequesterFilePath))
                return null;

            projectId = FabricApiModrinthProjectId;
            effectiveModId = "fabric-api";
            effectiveQuery = "fabric-api";
            versionRange = null;
        }

        if (normalizedSource is "auto" or "modrinth")
        {
            if (!string.IsNullOrEmpty(projectId) && !IsNumericProjectId(projectId))
            {
                var directMatch = await _queries.QueryModrinthCompatibleVersionAsync(
                    projectId, string.Empty, gameVersion, loader, versionRange, ct).ConfigureAwait(false);
                if (directMatch != null)
                    return directMatch;
            }
            else if (string.IsNullOrEmpty(projectId))
            {
                // Tier 0: Exact catalog dependency graph from requesting mod's hash/version
                if (!string.IsNullOrWhiteSpace(request.RequesterFilePath))
                {
                    var depMatch = await TryResolveFromRequesterDependenciesAsync(
                        request.RequesterFilePath, request.ModId, gameVersion, loader, versionRange, ct).ConfigureAwait(false);
                    if (depMatch != null)
                        return depMatch;
                }

                // Tier 1: Direct Modrinth slug lookup (avoids search indexing gaps on underscores like mezz_config -> mezzconfig)
                var triedModrinthIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var slug in BuildSlugCandidates(effectiveModId, effectiveQuery, request.FileNameHint))
                {
                    var proj = await _queries.TryGetModrinthProjectAsync(slug, ct).ConfigureAwait(false);
                    if (proj == null || !triedModrinthIds.Add(proj.ProjectId))
                        continue;

                    var match = await _queries.QueryModrinthCompatibleVersionAsync(
                        proj.ProjectId, proj.Title, gameVersion, loader, versionRange, ct).ConfigureAwait(false);
                    if (match != null)
                        return match;
                }

                // Tier 2: Multi-query, multi-candidate ranked Modrinth search
                foreach (var query in BuildSearchQueries(effectiveModId, effectiveQuery, request.FileNameHint))
                {
                    var hits = await _queries.SearchModrinthProjectsAsync(query, effectiveModId, loader, ct).ConfigureAwait(false);
                    foreach (var hit in hits.Take(5))
                    {
                        if (!triedModrinthIds.Add(hit.ProjectId))
                            continue;

                        var match = await _queries.QueryModrinthCompatibleVersionAsync(
                            hit.ProjectId, hit.Title, gameVersion, loader, versionRange, ct).ConfigureAwait(false);
                        if (match != null)
                            return match;
                    }
                }
            }
        }

        if (normalizedSource is "auto" or "curseforge")
        {
            if (IsNumericProjectId(request.ProjectId))
            {
                var cfMatch = await _queries.QueryCurseForgeCompatibleVersionAsync(
                    request.ProjectId!.Trim(), null, gameVersion, loader, versionRange, ct).ConfigureAwait(false);
                if (cfMatch != null)
                    return cfMatch;
            }
            else
            {
                // Tier 3: CurseForge exact slug + popularity-sorted multi-candidate search
                var triedCfIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var slugCandidates = BuildSlugCandidates(effectiveModId, effectiveQuery, request.FileNameHint);
                var searchQueries = BuildSearchQueries(effectiveModId, effectiveQuery, request.FileNameHint);

                for (int i = 0; i < Math.Max(slugCandidates.Count, searchQueries.Count); i++)
                {
                    var slugCand = i < slugCandidates.Count ? slugCandidates[i] : null;
                    var queryCand = i < searchQueries.Count ? searchQueries[i] : string.Empty;
                    if (string.IsNullOrWhiteSpace(slugCand) && string.IsNullOrWhiteSpace(queryCand))
                        continue;

                    var cfHits = await _queries.SearchCurseForgeProjectsAsync(queryCand, request.ModId, slugCand, ct).ConfigureAwait(false);
                    foreach (var (cfId, cfTitle) in cfHits.Take(5))
                    {
                        if (!triedCfIds.Add(cfId))
                            continue;

                        var cfMatch = await _queries.QueryCurseForgeCompatibleVersionAsync(
                            cfId, cfTitle, gameVersion, loader, versionRange, ct).ConfigureAwait(false);
                        if (cfMatch != null)
                            return cfMatch;
                    }
                }
            }
        }

        return null;
    }

    private async Task<PluginCatalogVersionInfo?> TryResolveFromRequesterDependenciesAsync(
        string requesterFilePath,
        string? requiredModId,
        string? gameVersion,
        string? loader,
        string? versionRange,
        CancellationToken ct)
    {
        try
        {
            if (!File.Exists(requesterFilePath))
                return null;

            var hashes = await ComputeFileHashesAsync(requesterFilePath, ct).ConfigureAwait(false);
            var by512 = await _queries.LookupModrinthByHashesAsync(new List<string> { hashes.Sha512 }, "sha512", ct).ConfigureAwait(false);
            ModrinthHashVersionHit? hit = by512.Values.FirstOrDefault();
            if (hit == null)
            {
                var by1 = await _queries.LookupModrinthByHashesAsync(new List<string> { hashes.Sha1 }, "sha1", ct).ConfigureAwait(false);
                hit = by1.Values.FirstOrDefault();
            }

            if (hit == null || string.IsNullOrWhiteSpace(hit.VersionId))
                return null;

            var deps = await _queries.FetchModrinthVersionDependenciesAsync(hit.VersionId, ct).ConfigureAwait(false);
            if (deps.Count == 0)
                return null;

            var depProjIds = deps
                .Select(d => d.ProjectId)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (depProjIds.Count == 0)
                return null;

            var metaMap = await _queries.FetchModrinthProjectsBatchAsync(depProjIds, ct).ConfigureAwait(false);
            var targetToken = CatalogProviderHttpQueries.NormalizeLookupToken(requiredModId);

            // Rank required dependencies matching the requested modId token first
            var orderedCandidates = deps
                .Select(d =>
                {
                    metaMap.TryGetValue(d.ProjectId, out var meta);
                    var slugTok = CatalogProviderHttpQueries.NormalizeLookupToken(meta.Slug);
                    var titleTok = CatalogProviderHttpQueries.NormalizeLookupToken(meta.Title);
                    int score = string.Equals(d.DependencyType, "required", StringComparison.OrdinalIgnoreCase) ? 10 : 0;
                    if (!string.IsNullOrEmpty(targetToken))
                    {
                        if (slugTok == targetToken || titleTok == targetToken) score += 200;
                        else if (slugTok.Contains(targetToken, StringComparison.Ordinal) || targetToken.Contains(slugTok, StringComparison.Ordinal) && slugTok.Length >= 4) score += 80;
                    }
                    return (d.ProjectId, Title: meta.Title ?? string.Empty, Score: score);
                })
                .Where(c => c.Score >= 80 || (!string.IsNullOrEmpty(targetToken) && deps.Count(x => string.Equals(x.DependencyType, "required", StringComparison.OrdinalIgnoreCase)) == 1 && c.Score >= 10))
                .OrderByDescending(c => c.Score)
                .Select(c => c.ProjectId)
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var depProjId in orderedCandidates)
            {
                metaMap.TryGetValue(depProjId, out var meta);
                var match = await _queries.QueryModrinthCompatibleVersionAsync(
                    depProjId, meta.Title ?? string.Empty, gameVersion, loader, versionRange, ct).ConfigureAwait(false);
                if (match != null)
                    return match;
            }

            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    internal static List<string> BuildSlugCandidates(string? modId, string? query, string? fileName)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddSlug(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return;
            var s = raw.Trim().ToLowerInvariant();
            if (s.Length < 2 || s.Any(c => !(char.IsLetterOrDigit(c) || c == '-' || c == '_')))
                return;
            if (seen.Add(s))
                list.Add(s);
        }

        if (!string.IsNullOrWhiteSpace(modId))
        {
            var rawId = modId.Trim().ToLowerInvariant();
            if (IsFabricApiSubmodule(rawId))
                AddSlug("fabric-api");
            AddSlug(rawId);
            AddSlug(rawId.Replace('_', '-'));
            AddSlug(rawId.Replace("_", string.Empty).Replace("-", string.Empty));

            if (rawId.EndsWith("_api", StringComparison.Ordinal) || rawId.EndsWith("-api", StringComparison.Ordinal))
                AddSlug(rawId[..^4]);
            else
                AddSlug(rawId.Replace('_', '-') + "-api");

            int trailingDigits = 0;
            while (trailingDigits < rawId.Length && char.IsDigit(rawId[rawId.Length - 1 - trailingDigits]))
                trailingDigits++;
            var trimmedDigits = trailingDigits > 0 ? rawId[..^trailingDigits] : rawId;
            if (trimmedDigits.Length >= 3 && trimmedDigits != rawId)
                AddSlug(trimmedDigits.Replace('_', '-'));
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            var qLower = query.Trim().ToLowerInvariant();
            if (!qLower.Contains(' '))
                AddSlug(qLower.Replace('_', '-'));
            else
            {
                AddSlug(qLower.Replace(' ', '-'));
                AddSlug(qLower.Replace(" ", string.Empty));
            }
        }

        return list;
    }

    internal static List<string> BuildSearchQueries(string? modId, string? query, string? fileName)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return;
            var clean = raw.Trim();
            if (clean.Length >= 2 && seen.Add(clean))
                list.Add(clean);
        }

        if (!string.IsNullOrWhiteSpace(modId))
        {
            var trimmed = modId.Trim();
            // Spaced/compact queries fix Modrinth zero-hit queries on underscore modIds (e.g., mezz_config -> "mezz config" / "mezzconfig")
            if (trimmed.Contains('_'))
            {
                Add(trimmed.Replace('_', ' ').Replace('-', ' '));
                Add(trimmed.Replace("_", string.Empty).Replace("-", string.Empty));
                Add(trimmed);
            }
            else
            {
                Add(trimmed);
                Add(trimmed.Replace('-', ' '));
            }
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim();
            if (q.Contains('_'))
                Add(q.Replace('_', ' '));
            Add(q);
        }

        if (!string.IsNullOrWhiteSpace(fileName))
        {
            var clean = StripDisabledSuffix(Path.GetFileName(fileName));
            if (clean.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                clean = clean[..^4];
            var stripped = FileNameVersionSuffixRegex.Replace(clean, string.Empty).Replace('-', ' ').Replace('_', ' ').Trim();
            Add(stripped);
        }

        return list;
    }
}

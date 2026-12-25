using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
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
            if ((new DirectoryInfo(modsDir).Attributes & FileAttributes.ReparsePoint) != 0)
                return false;

            var fullModsDir = Path.GetFullPath(modsDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var modsPrefix = fullModsDir + Path.DirectorySeparatorChar;
            foreach (var jar in Directory.EnumerateFiles(fullModsDir, "*.jar"))
            {
                if (jar.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                    continue;
                var fullJar = Path.GetFullPath(jar);
                if (!fullJar.StartsWith(modsPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                if ((File.GetAttributes(fullJar) & FileAttributes.ReparsePoint) != 0)
                    continue;
                if (!ModMetaReader.TryReadDetailedMetadata(fullJar, out var meta))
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
        var candidates = await FindCompatibleCandidatesAsync(request, maxCandidates: 1, ct).ConfigureAwait(false);
        return candidates.FirstOrDefault();
    }

    public Task<PluginCatalogInstallResult> FindAndInstallCompatibleModAsync(
        InstanceModel instance,
        PluginCatalogFindRequest findRequest,
        string? replaceFileName = null,
        IProgress<double>? progress = null,
        Action<string>? onInstanceMutated = null,
        CancellationToken ct = default)
        => FindAndInstallCompatibleModAsync(instance, findRequest, replaceFileName, progress, onInstanceMutated, requireHash: false, ct);

    internal async Task<PluginCatalogInstallResult> FindAndInstallCompatibleModAsync(
        InstanceModel instance,
        PluginCatalogFindRequest findRequest,
        string? replaceFileName,
        IProgress<double>? progress,
        Action<string>? onInstanceMutated,
        bool requireHash,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(findRequest);

        var candidates = await FindCompatibleCandidatesAsync(findRequest, maxCandidates: 6, ct).ConfigureAwait(false);
        if (candidates.Count == 0)
        {
            return FailInstall(
                instance.Id,
                $"No compatible release found for '{findRequest.ModId ?? findRequest.Query ?? findRequest.ProjectId}'.");
        }

        PluginCatalogInstallResult? lastResult = null;
        foreach (var candidate in candidates.Take(6))
        {
            ct.ThrowIfCancellationRequested();
            var installReq = new PluginCatalogInstallRequest
            {
                InstanceId = instance.Id,
                Version = candidate,
                ReplaceFileName = replaceFileName,
                ModId = findRequest.ModId,
                VersionRange = findRequest.VersionRange
            };

            var res = await InstallResolvedModAsync(instance, installReq, progress, onInstanceMutated, requireHash, ct).ConfigureAwait(false);
            if (res.Success)
                return res;

            lastResult = res;
            LauncherLog.Info($"[CatalogModResolver] Candidate '{candidate.Source}:{candidate.FileName}' rejected: {res.Error}");
        }

        return lastResult ?? FailInstall(instance.Id, "All candidate mod archives failed verification.");
    }

    internal async Task<List<PluginCatalogVersionInfo>> FindCompatibleCandidatesAsync(
        PluginCatalogFindRequest request,
        int maxCandidates = 6,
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
                return new List<PluginCatalogVersionInfo>();

            projectId = FabricApiModrinthProjectId;
            effectiveModId = "fabric-api";
            effectiveQuery = "fabric-api";
            versionRange = null;
        }

        var scoredCandidates = new List<(PluginCatalogVersionInfo Info, int Score, int Order)>();
        var seenVersions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int order = 0;

        void AddCandidate(PluginCatalogVersionInfo? info, int bonusScore = 0)
        {
            if (info == null || string.IsNullOrWhiteSpace(info.DownloadUrl))
                return;
            var key = $"{info.Source}:{info.ProjectId}:{info.VersionId}:{info.FileName}";
            if (!seenVersions.Add(key))
                return;
            int score = bonusScore + CatalogProviderHttpQueries.ScoreProjectMatch(effectiveModId, info.FileName, info.ProjectTitle);
            scoredCandidates.Add((info, score, order++));
        }

        if (normalizedSource is "auto" or "modrinth")
        {
            if (!string.IsNullOrEmpty(projectId) && !IsNumericProjectId(projectId))
            {
                var directMatch = await _queries.QueryModrinthCompatibleVersionAsync(
                    projectId, string.Empty, gameVersion, loader, versionRange, ct).ConfigureAwait(false);
                AddCandidate(directMatch, bonusScore: 500);
            }
            else if (string.IsNullOrEmpty(projectId))
            {
                // Tier 0: Exact catalog dependency graph from requesting mod's hash/version
                if (!string.IsNullOrWhiteSpace(request.RequesterFilePath))
                {
                    var depMatch = await TryResolveFromRequesterDependenciesAsync(
                        request.RequesterFilePath, request.ModId, gameVersion, loader, versionRange, ct).ConfigureAwait(false);
                    AddCandidate(depMatch, bonusScore: 400);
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
                    AddCandidate(match, bonusScore: 250 + CatalogProviderHttpQueries.ScoreProjectMatch(effectiveModId, proj.Slug, proj.Title));
                    if (maxCandidates == 1 && scoredCandidates.Count >= 1 && scoredCandidates[0].Score >= 300)
                        break;
                }

                // Tier 2: Multi-query, multi-candidate ranked Modrinth search
                if (!(maxCandidates == 1 && scoredCandidates.Count >= 1 && scoredCandidates[0].Score >= 300))
                {
                    foreach (var query in BuildSearchQueries(effectiveModId, effectiveQuery, request.FileNameHint))
                    {
                        var hits = await _queries.SearchModrinthProjectsAsync(query, effectiveModId, loader, ct).ConfigureAwait(false);
                        foreach (var hit in hits.Take(5))
                        {
                            if (!triedModrinthIds.Add(hit.ProjectId))
                                continue;

                            var match = await _queries.QueryModrinthCompatibleVersionAsync(
                                hit.ProjectId, hit.Title, gameVersion, loader, versionRange, ct).ConfigureAwait(false);
                            AddCandidate(match, bonusScore: CatalogProviderHttpQueries.ScoreProjectMatch(effectiveModId, hit.Slug, hit.Title));
                            if (scoredCandidates.Count >= maxCandidates * 2)
                                break;
                        }
                        if (scoredCandidates.Count >= maxCandidates * 2)
                            break;
                    }
                }
            }
        }

        // Query CurseForge when source allows it AND we either need more candidates or don't have a high-confidence exact Modrinth match yet.
        bool hasHighConfidenceMatch = scoredCandidates.Any(c => c.Score >= 300);
        if (normalizedSource is "curseforge" || (normalizedSource is "auto" && (!hasHighConfidenceMatch || maxCandidates > 1)))
        {
            if (IsNumericProjectId(request.ProjectId))
            {
                var cfMatch = await _queries.QueryCurseForgeCompatibleVersionAsync(
                    request.ProjectId!.Trim(), null, gameVersion, loader, versionRange, ct).ConfigureAwait(false);
                AddCandidate(cfMatch, bonusScore: 500);
            }
            else if (string.IsNullOrEmpty(projectId) || normalizedSource is "curseforge")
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

                    var cfHits = await _queries.SearchCurseForgeProjectsAsync(queryCand, effectiveModId, slugCand, ct).ConfigureAwait(false);
                    foreach (var (cfId, cfTitle) in cfHits.Take(5))
                    {
                        if (!triedCfIds.Add(cfId))
                            continue;

                        var cfMatch = await _queries.QueryCurseForgeCompatibleVersionAsync(
                            cfId, cfTitle, gameVersion, loader, versionRange, ct).ConfigureAwait(false);
                        AddCandidate(cfMatch, bonusScore: CatalogProviderHttpQueries.ScoreProjectMatch(effectiveModId, null, cfTitle));
                        if (scoredCandidates.Count >= maxCandidates * 3)
                            break;
                    }
                    if (scoredCandidates.Count >= maxCandidates * 3)
                        break;
                }
            }
        }

        return scoredCandidates
            .OrderByDescending(c => c.Score)
            .ThenBy(c => c.Order)
            .Take(Math.Max(1, maxCandidates))
            .Select(c => c.Info)
            .ToList();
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
            if (!File.Exists(requesterFilePath) || (File.GetAttributes(requesterFilePath) & FileAttributes.ReparsePoint) != 0)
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
            AddSlug("the-" + rawId.Replace('_', '-'));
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
                AddSlug("the-" + qLower.Replace(' ', '-'));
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
                foreach (var suffix in new[] { "forest", "craft", "delight", "tweaks", "overhaul", "origins", "dungeons", "dungeon", "compat", "storage" })
                {
                    if (trimmed.Length > suffix.Length + 2 &&
                        trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                        !trimmed.Contains('-') && !trimmed.Contains(' '))
                    {
                        Add($"{trimmed[..^suffix.Length]} {suffix}");
                    }
                }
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

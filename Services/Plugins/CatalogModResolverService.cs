using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Services.Plugins;

/// <summary>
/// Resolves installed mod jars to Modrinth/CurseForge projects, finds loader/game-version
/// compatible updates, and performs verified atomic replacement with off-tree backups.
/// </summary>
public sealed class CatalogModResolverService
{
    private static readonly Regex FileNameVersionSuffixRegex = new(
        @"[-_](?:v?\d+\.\d+.*|mc\d+\.\d+.*|fabric.*|forge.*|neoforge.*|quilt.*)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly CatalogProviderHttpQueries _queries;

    public CatalogModResolverService(ICatalogHttpClient? httpClient = null, string? curseForgeApiKey = null)
    {
        _queries = new CatalogProviderHttpQueries(httpClient ?? new DefaultCatalogHttpClient(), curseForgeApiKey);
    }

    public async Task<PluginCatalogIdentifyResult> IdentifyModFileAsync(string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return new PluginCatalogIdentifyResult();

        var results = await IdentifyModFilesAsync(new[] { filePath }, ct).ConfigureAwait(false);
        return results.TryGetValue(filePath, out var match)
            ? match
            : new PluginCatalogIdentifyResult { FilePath = filePath, FileName = Path.GetFileName(filePath) };
    }

    public async Task<IReadOnlyDictionary<string, PluginCatalogIdentifyResult>> IdentifyModFilesAsync(
        IReadOnlyList<string> filePaths,
        CancellationToken ct = default)
    {
        var output = new Dictionary<string, PluginCatalogIdentifyResult>(StringComparer.OrdinalIgnoreCase);
        if (filePaths == null || filePaths.Count == 0)
            return output;

        var entries = new List<ScannedFileEntry>();
        foreach (var rawPath in filePaths)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
                continue;

            var hashes = await ComputeFileHashesAsync(rawPath, ct).ConfigureAwait(false);
            ModMetaReader.TryReadDetailedMetadata(rawPath, out var meta);
            entries.Add(new ScannedFileEntry(rawPath, Path.GetFileName(rawPath), hashes.Sha1, hashes.Sha512, meta));
        }

        if (entries.Count == 0)
            return output;

        var resolvedBySha512 = await _queries.LookupModrinthByHashesAsync(
            entries.Select(e => e.Sha512).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            "sha512",
            ct).ConfigureAwait(false);

        var remainingForSha1 = entries
            .Where(e => !resolvedBySha512.ContainsKey(e.Sha512))
            .Select(e => e.Sha1)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var resolvedBySha1 = remainingForSha1.Count > 0
            ? await _queries.LookupModrinthByHashesAsync(remainingForSha1, "sha1", ct).ConfigureAwait(false)
            : new Dictionary<string, ModrinthHashVersionHit>(StringComparer.OrdinalIgnoreCase);

        var allProjectIds = resolvedBySha512.Values.Concat(resolvedBySha1.Values)
            .Select(v => v.ProjectId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var projectMetaById = await _queries.FetchModrinthProjectsBatchAsync(allProjectIds, ct).ConfigureAwait(false);

        var registryCache = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();

            if (resolvedBySha512.TryGetValue(entry.Sha512, out var hit512))
            {
                output[entry.FilePath] = BuildIdentifiedResult(entry, hit512, projectMetaById);
                continue;
            }

            if (resolvedBySha1.TryGetValue(entry.Sha1, out var hit1))
            {
                output[entry.FilePath] = BuildIdentifiedResult(entry, hit1, projectMetaById);
                continue;
            }

            output[entry.FilePath] = await TryIdentifyFallbackAsync(entry, registryCache, ct).ConfigureAwait(false);
        }

        return output;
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
        var projectId = request.ProjectId?.Trim() ?? string.Empty;
        var projectTitle = string.Empty;

        if (normalizedSource is "auto" or "modrinth")
        {
            if (string.IsNullOrEmpty(projectId) || !IsNumericProjectId(projectId))
            {
                if (string.IsNullOrEmpty(projectId))
                {
                    var query = BuildSearchCandidate(request.ModId, request.Query, request.FileNameHint);
                    if (!string.IsNullOrEmpty(query))
                    {
                        var searched = await _queries.SearchModrinthProjectAsync(query, request.ModId, ct).ConfigureAwait(false);
                        if (searched != null)
                        {
                            projectId = searched.ProjectId;
                            projectTitle = searched.Title;
                        }
                    }
                }

                if (!string.IsNullOrEmpty(projectId) && !IsNumericProjectId(projectId))
                {
                    var match = await _queries.QueryModrinthCompatibleVersionAsync(projectId, projectTitle, gameVersion, loader, ct).ConfigureAwait(false);
                    if (match != null)
                        return match;
                }
            }
        }

        if (normalizedSource is "auto" or "curseforge")
        {
            var cfId = IsNumericProjectId(request.ProjectId) ? request.ProjectId!.Trim() : null;
            if (string.IsNullOrEmpty(cfId))
            {
                var query = BuildSearchCandidate(request.ModId, request.Query, request.FileNameHint);
                if (!string.IsNullOrEmpty(query))
                    cfId = await _queries.SearchCurseForgeProjectIdAsync(query, request.ModId, ct).ConfigureAwait(false);
            }

            if (!string.IsNullOrEmpty(cfId))
            {
                var cfMatch = await _queries.QueryCurseForgeCompatibleVersionAsync(cfId, gameVersion, loader, ct).ConfigureAwait(false);
                if (cfMatch != null)
                    return cfMatch;
            }
        }

        return null;
    }

    public async Task<PluginCatalogInstallResult> InstallResolvedModAsync(
        InstanceModel instance,
        PluginCatalogInstallRequest request,
        IProgress<double>? progress = null,
        Action<string>? onInstanceMutated = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(request);

        var downloadUrl = !string.IsNullOrWhiteSpace(request.DownloadUrl)
            ? request.DownloadUrl.Trim()
            : request.Version?.DownloadUrl?.Trim();
        var rawFileName = !string.IsNullOrWhiteSpace(request.FileName)
            ? request.FileName.Trim()
            : request.Version?.FileName?.Trim();
        var expectedSha512 = !string.IsNullOrWhiteSpace(request.ExpectedSha512)
            ? request.ExpectedSha512.Trim()
            : request.Version?.Sha512?.Trim();
        var expectedSha1 = !string.IsNullOrWhiteSpace(request.ExpectedSha1)
            ? request.ExpectedSha1.Trim()
            : request.Version?.Sha1?.Trim();
        var projectId = !string.IsNullOrWhiteSpace(request.ProjectId)
            ? request.ProjectId.Trim()
            : request.Version?.ProjectId?.Trim();

        if (string.IsNullOrWhiteSpace(instance.Path))
            return FailInstall(instance.Id, "Instance path is empty.");
        if (string.IsNullOrWhiteSpace(downloadUrl) || !Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return FailInstall(instance.Id, "Invalid mod download URL.");
        }

        var fileName = SanitizeJarFileName(rawFileName);
        if (fileName == null)
            return FailInstall(instance.Id, "Invalid target mod file name.");

        var instanceRoot = Path.GetFullPath(instance.Path);
        var modsDir = Path.GetFullPath(Path.Combine(instanceRoot, "mods"));
        Directory.CreateDirectory(modsDir);

        var destPath = Path.GetFullPath(Path.Combine(modsDir, fileName));
        if (!IsDirectChildOfDirectory(destPath, modsDir))
            return FailInstall(instance.Id, "Target mod path escapes the mods directory.");

        var partPath = Path.Combine(modsDir, $".{fileName}.{Guid.NewGuid():N}.part");
        string? backupPath = null;
        try
        {
            await using (var partStream = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await _queries.Http.DownloadToStreamAsync(downloadUrl, partStream, progress, ct).ConfigureAwait(false);
            }

            var downloadedInfo = new FileInfo(partPath);
            if (!downloadedInfo.Exists || downloadedInfo.Length == 0)
                return FailInstall(instance.Id, "Downloaded mod archive is empty.");

            if (!string.IsNullOrWhiteSpace(expectedSha512) || !string.IsNullOrWhiteSpace(expectedSha1))
            {
                var actual = await ComputeFileHashesAsync(partPath, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(expectedSha512) &&
                    !string.Equals(actual.Sha512, expectedSha512, StringComparison.OrdinalIgnoreCase))
                {
                    return FailInstall(instance.Id, $"SHA-512 verification failed for '{fileName}'.");
                }
                if (!string.IsNullOrWhiteSpace(expectedSha1) &&
                    !string.Equals(actual.Sha1, expectedSha1, StringComparison.OrdinalIgnoreCase))
                {
                    return FailInstall(instance.Id, $"SHA-1 verification failed for '{fileName}'.");
                }
            }

            // Backups strictly reside outside mods/ so ModConflictAudit never detects stale duplicates.
            var backupDir = Path.Combine(instanceRoot, ".zenith_backups", "mods");
            if (!string.IsNullOrWhiteSpace(request.ReplaceFileName))
            {
                var replaceName = SanitizeJarFileName(request.ReplaceFileName);
                if (replaceName == null)
                    return FailInstall(instance.Id, "Invalid ReplaceFileName.");

                backupPath = BackupExistingMod(modsDir, backupDir, replaceName);
            }

            if (File.Exists(destPath))
            {
                var secondaryBackup = BackupExistingMod(modsDir, backupDir, fileName);
                backupPath ??= secondaryBackup;
            }

            File.Move(partPath, destPath, overwrite: true);

            if (!string.IsNullOrWhiteSpace(projectId))
                ContentInstalledRegistry.MarkInstalled(instanceRoot, projectId, fileName);

            onInstanceMutated?.Invoke(instance.Id);
            return new PluginCatalogInstallResult
            {
                Success = true,
                InstanceId = instance.Id,
                InstalledFileName = fileName,
                InstalledPath = destPath,
                BackupFilePath = backupPath
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return FailInstall(instance.Id, ex.Message); }
        finally
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
        }
    }

    private async Task<PluginCatalogIdentifyResult> TryIdentifyFallbackAsync(
        ScannedFileEntry entry,
        Dictionary<string, Dictionary<string, string>> registryCache,
        CancellationToken ct)
    {
        var modsDir = Path.GetDirectoryName(entry.FilePath);
        var instanceDir = string.IsNullOrEmpty(modsDir) ? null : Path.GetDirectoryName(modsDir);
        if (!string.IsNullOrEmpty(instanceDir))
        {
            if (!registryCache.TryGetValue(instanceDir, out var reg))
            {
                reg = ContentInstalledRegistry.LoadMap(instanceDir);
                registryCache[instanceDir] = reg;
            }

            var normalizedFile = StripDisabledSuffix(entry.FileName);
            foreach (var (projectId, savedFile) in reg)
            {
                if (string.Equals(StripDisabledSuffix(savedFile), normalizedFile, StringComparison.OrdinalIgnoreCase))
                {
                    return new PluginCatalogIdentifyResult
                    {
                        Found = true,
                        FilePath = entry.FilePath,
                        FileName = entry.FileName,
                        Sha1 = entry.Sha1,
                        Sha512 = entry.Sha512,
                        Source = "local-registry",
                        ProjectId = projectId,
                        Title = entry.Meta?.Name ?? normalizedFile,
                        ModId = entry.Meta?.ModId
                    };
                }
            }
        }

        var query = BuildSearchCandidate(entry.Meta?.ModId, entry.Meta?.Name, entry.FileName);
        if (!string.IsNullOrEmpty(query))
        {
            var searched = await _queries.SearchModrinthProjectAsync(query, entry.Meta?.ModId, ct).ConfigureAwait(false);
            if (searched != null)
            {
                return new PluginCatalogIdentifyResult
                {
                    Found = true,
                    FilePath = entry.FilePath,
                    FileName = entry.FileName,
                    Sha1 = entry.Sha1,
                    Sha512 = entry.Sha512,
                    Source = "modrinth-search",
                    ProjectId = searched.ProjectId,
                    Slug = searched.Slug,
                    Title = searched.Title,
                    ModId = entry.Meta?.ModId
                };
            }
        }

        return new PluginCatalogIdentifyResult
        {
            Found = false,
            FilePath = entry.FilePath,
            FileName = entry.FileName,
            Sha1 = entry.Sha1,
            Sha512 = entry.Sha512,
            Title = entry.Meta?.Name ?? StripDisabledSuffix(entry.FileName),
            ModId = entry.Meta?.ModId
        };
    }

    private static string? BackupExistingMod(string modsDir, string backupDir, string candidateFileName)
    {
        var candidatePath = ResolveExistingModCandidate(modsDir, candidateFileName);
        if (candidatePath == null || !IsDirectChildOfDirectory(candidatePath, modsDir))
            return null;

        Directory.CreateDirectory(backupDir);
        var actualName = Path.GetFileName(candidatePath);
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");
        var backupPath = Path.Combine(backupDir, $"{stamp}_{actualName}");
        File.Move(candidatePath, backupPath, overwrite: true);
        return backupPath;
    }

    private static string? ResolveExistingModCandidate(string modsDir, string fileName)
    {
        var exact = Path.GetFullPath(Path.Combine(modsDir, fileName));
        if (File.Exists(exact))
            return exact;

        var altName = fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
            ? fileName[..^".disabled".Length]
            : fileName + ".disabled";
        var alt = Path.GetFullPath(Path.Combine(modsDir, altName));
        return File.Exists(alt) ? alt : null;
    }

    private static PluginCatalogIdentifyResult BuildIdentifiedResult(
        ScannedFileEntry entry,
        ModrinthHashVersionHit hit,
        IReadOnlyDictionary<string, (string Slug, string Title)> projectMeta)
    {
        projectMeta.TryGetValue(hit.ProjectId, out var meta);
        return new PluginCatalogIdentifyResult
        {
            Found = true,
            FilePath = entry.FilePath,
            FileName = entry.FileName,
            Sha1 = entry.Sha1,
            Sha512 = entry.Sha512,
            Source = "modrinth",
            ProjectId = hit.ProjectId,
            Slug = meta.Slug ?? string.Empty,
            Title = !string.IsNullOrWhiteSpace(meta.Title) ? meta.Title : (entry.Meta?.Name ?? entry.FileName),
            VersionId = hit.VersionId,
            VersionNumber = hit.VersionNumber,
            ModId = entry.Meta?.ModId
        };
    }

    private static string BuildSearchCandidate(string? modId, string? query, string? fileName)
    {
        if (!string.IsNullOrWhiteSpace(modId))
            return modId.Trim();
        if (!string.IsNullOrWhiteSpace(query))
            return query.Trim();
        if (string.IsNullOrWhiteSpace(fileName))
            return string.Empty;

        var clean = StripDisabledSuffix(Path.GetFileName(fileName));
        if (clean.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            clean = clean[..^4];
        return FileNameVersionSuffixRegex.Replace(clean, string.Empty).Replace('-', ' ').Replace('_', ' ').Trim();
    }

    private static string? SanitizeJarFileName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return null;
        var name = Path.GetFileName(rawName.Trim());
        if (!string.Equals(name, rawName.Trim(), StringComparison.Ordinal) ||
            name.Contains("..", StringComparison.Ordinal) ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null;
        return name;
    }

    private static bool IsDirectChildOfDirectory(string candidateFullPath, string directoryFullPath)
    {
        var dirWithSep = directoryFullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return candidateFullPath.StartsWith(dirWithSep, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNumericProjectId(string? id) => !string.IsNullOrWhiteSpace(id) && id.All(char.IsDigit);

    private static string StripDisabledSuffix(string name) =>
        name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? name[..^".disabled".Length] : name;

    private static async Task<(string Sha1, string Sha512)> ComputeFileHashesAsync(string path, CancellationToken ct)
    {
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, useAsync: true);
        var buffer = new byte[65536];
        int read;
        while ((read = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
        {
            sha1.AppendData(buffer, 0, read);
            sha512.AppendData(buffer, 0, read);
        }
        return (
            Convert.ToHexStringLower(sha1.GetHashAndReset()),
            Convert.ToHexStringLower(sha512.GetHashAndReset()));
    }

    private static PluginCatalogInstallResult FailInstall(string instanceId, string error) => new()
    {
        Success = false,
        InstanceId = instanceId,
        Error = error
    };

    private sealed record ScannedFileEntry(string FilePath, string FileName, string Sha1, string Sha512, ModDetailedMetadata? Meta);
}

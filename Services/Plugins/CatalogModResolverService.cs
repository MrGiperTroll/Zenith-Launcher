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
public sealed partial class CatalogModResolverService
{
    private static readonly Regex FileNameVersionSuffixRegex = new(
        @"[-_](?:v?\d+(?:[._-]\d+)+.*|v?\d+\.\d+.*|mc\d+.*|fabric.*|forge.*|neoforge.*|quilt.*)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly CatalogProviderHttpQueries _queries;

    internal Action<string, string>? MoveFileForTest { get; set; }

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

    public Task<PluginCatalogInstallResult> InstallResolvedModAsync(
        InstanceModel instance,
        PluginCatalogInstallRequest request,
        IProgress<double>? progress = null,
        Action<string>? onInstanceMutated = null,
        CancellationToken ct = default)
        => InstallResolvedModAsync(instance, request, progress, onInstanceMutated, requireHash: false, ct);

    internal async Task<PluginCatalogInstallResult> InstallResolvedModAsync(
        InstanceModel instance,
        PluginCatalogInstallRequest request,
        IProgress<double>? progress,
        Action<string>? onInstanceMutated,
        bool requireHash,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(request);

        if (instance.IsRunning || instance.IsLaunching)
            return FailInstall(instance.Id, "Cannot install or replace mods while the profile is running or launching.");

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
        if (string.IsNullOrWhiteSpace(downloadUrl) ||
            !NetworkUrlSafety.IsSafePublicHttpOrHttpsUrl(downloadUrl, out var uri, allowLoopback: PluginHostHttpOperations.AllowLoopbackForTests) ||
            uri == null)
        {
            return FailInstall(instance.Id, "Invalid or unsafe mod download URL.");
        }

        var hasSha512 = !string.IsNullOrWhiteSpace(expectedSha512);
        var hasSha1 = !string.IsNullOrWhiteSpace(expectedSha1);
        if (hasSha512 && !IsValidHex(expectedSha512!, 128))
            return FailInstall(instance.Id, "Invalid expected SHA-512 hash format.");
        if (hasSha1 && !IsValidHex(expectedSha1!, 40))
            return FailInstall(instance.Id, "Invalid expected SHA-1 hash format.");
        if (requireHash && !hasSha512 && !hasSha1)
            return FailInstall(instance.Id, "Refusing to install unverified mod archive without SHA-512 or SHA-1 hash.");

        var fileName = SanitizeJarFileName(rawFileName, allowDisabled: false);
        if (fileName == null)
            return FailInstall(instance.Id, "Invalid target mod file name.");
        var operation = PluginOperations.BeginMod(instance, projectId ?? "", fileName, !string.IsNullOrEmpty(request.ReplaceFileName));
        fileName = operation?.Value ?? fileName;

        var instanceRoot = Path.GetFullPath(instance.Path);
        var modsDir = Path.GetFullPath(Path.Combine(instanceRoot, "mods"));
        Directory.CreateDirectory(modsDir);
        if ((new DirectoryInfo(modsDir).Attributes & FileAttributes.ReparsePoint) != 0)
            return FailInstall(instance.Id, "Target mods directory must not be a reparse point.");

        var destPath = Path.GetFullPath(Path.Combine(modsDir, fileName));
        if (!IsDirectChildOfDirectory(destPath, modsDir))
            return FailInstall(instance.Id, "Target mod path escapes the mods directory.");

        var partPath = Path.Combine(modsDir, $".{fileName}.{Guid.NewGuid():N}.part");
        var backups = new List<(string OriginalPath, string BackupPath)>();
        bool moveSucceeded = false;
        bool rolledBack = false;
        try
        {
            await using (var partStream = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await _queries.Http.DownloadToStreamAsync(downloadUrl, partStream, progress, ct).ConfigureAwait(false);
            }

            var downloadedInfo = new FileInfo(partPath);
            if (!downloadedInfo.Exists || downloadedInfo.Length == 0)
                return FailInstall(instance.Id, "Downloaded mod archive is empty.");

            if (hasSha512 || hasSha1)
            {
                var actual = await ComputeFileHashesAsync(partPath, ct).ConfigureAwait(false);
                if (hasSha512 && !string.Equals(actual.Sha512, expectedSha512, StringComparison.OrdinalIgnoreCase))
                    return FailInstall(instance.Id, $"SHA-512 verification failed for '{fileName}'.");
                if (hasSha1 && !string.Equals(actual.Sha1, expectedSha1, StringComparison.OrdinalIgnoreCase))
                    return FailInstall(instance.Id, $"SHA-1 verification failed for '{fileName}'.");
            }

            ct.ThrowIfCancellationRequested();

            ModDetailedMetadata? downloadedMeta = null;
            bool hasDownloadedMeta = ModMetaReader.TryReadDetailedMetadata(partPath, out downloadedMeta);

            if (!string.IsNullOrWhiteSpace(request.ModId))
            {
                var normalizedExpected = NormalizeRequestedModId(request.ModId);
                var foundId = hasDownloadedMeta && !string.IsNullOrWhiteSpace(downloadedMeta?.ModId)
                    ? downloadedMeta!.ModId.Trim()
                    : string.Empty;

                if (!string.IsNullOrEmpty(foundId))
                {
                    if (!MatchesRequestedModId(downloadedMeta!, request.ModId) &&
                        !MatchesRequestedModId(downloadedMeta!, normalizedExpected))
                    {
                        return FailInstall(instance.Id, $"Downloaded archive '{fileName}' does not contain mod '{request.ModId}' (found '{foundId}').");
                    }
                }
                else if (!MatchesContainerArchiveCandidate(normalizedExpected, request.ModId, fileName, request.Version?.ProjectTitle, request.Version?.FileName))
                {
                    return FailInstall(instance.Id, $"Downloaded archive '{fileName}' does not contain mod '{request.ModId}' (found 'unknown').");
                }
            }

            if (!string.IsNullOrWhiteSpace(request.VersionRange))
            {
                var actualVer = hasDownloadedMeta ? downloadedMeta?.Version : null;
                if (string.IsNullOrWhiteSpace(actualVer) ||
                    !CatalogProviderHttpQueries.MatchesVersionConstraint(actualVer, request.VersionRange, instance.LoaderType, instance.Version))
                {
                    return FailInstall(instance.Id, $"Downloaded archive '{fileName}' version '{actualVer ?? "unknown"}' does not satisfy '{request.VersionRange}'.");
                }
            }

            // Backups strictly reside outside mods/ so ModConflictAudit never detects stale duplicates.
            var backupDir = Catalog.ProfileContentPath.Check(instanceRoot, Path.Combine(instanceRoot, ".zenith_backups", "mods"));
            bool replacingDisabled = false;
            if (!string.IsNullOrWhiteSpace(request.ReplaceFileName))
            {
                var replaceName = SanitizeJarFileName(request.ReplaceFileName, allowDisabled: true);
                if (replaceName == null)
                    return FailInstall(instance.Id, "Invalid ReplaceFileName.");

                replacingDisabled = replaceName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                if (BackupExistingMod(modsDir, backupDir, replaceName) is { } primaryBackup)
                    backups.Add(primaryBackup);
            }

            var rawEffectiveModId = !string.IsNullOrWhiteSpace(request.ModId)
                ? request.ModId.Trim()
                : (hasDownloadedMeta && !string.IsNullOrWhiteSpace(downloadedMeta?.ModId) ? downloadedMeta!.ModId.Trim() : null);
            var effectiveModId = string.IsNullOrWhiteSpace(rawEffectiveModId)
                ? null
                : NormalizeRequestedModId(rawEffectiveModId);

            if (!string.IsNullOrWhiteSpace(effectiveModId))
                BackupAllModsByModId(modsDir, backupDir, effectiveModId, partPath, replacingDisabled, backups);

            if (File.Exists(destPath))
            {
                if (BackupExistingMod(modsDir, backupDir, fileName) is { } secondaryBackup)
                    backups.Add(secondaryBackup);
            }

            ct.ThrowIfCancellationRequested();
            if (MoveFileForTest != null)
                MoveFileForTest(partPath, destPath);
            else
                File.Move(partPath, destPath, overwrite: true);
            moveSucceeded = true;

            if (!string.IsNullOrWhiteSpace(projectId))
            {
                var source = ResolveContentSource(request.Version?.Source, uri);
                try
                {
                    ContentInstalledRegistry.MarkInstalled(instanceRoot, projectId, fileName, source);
                }
                catch (Exception regEx)
                {
                    var rollbackErrors = RollbackInstalledFile(destPath, backups);
                    rolledBack = true;
                    if (rollbackErrors.Count > 0)
                        throw new IOException($"Registry update failed ({regEx.Message}); backup recovery failed: {string.Join("; ", rollbackErrors)}", regEx);
                    throw;
                }
            }

            onInstanceMutated?.Invoke(instance.Id);
            instance.Operations?.Complete(operation);
            return new PluginCatalogInstallResult
            {
                Success = true,
                InstanceId = instance.Id,
                InstalledFileName = fileName,
                InstalledPath = destPath,
                BackupFilePath = backups.Count > 0 ? backups[0].BackupPath : null
            };
        }
        catch (OperationCanceledException)
        {
            if (!moveSucceeded && !rolledBack)
                RestoreBackups(backups);
            throw;
        }
        catch (Exception ex)
        {
            var recoveryFailures = !moveSucceeded && !rolledBack ? RestoreBackups(backups) : Array.Empty<string>();
            var message = recoveryFailures.Count > 0
                ? $"{ex.Message} (Backup recovery failed: {string.Join("; ", recoveryFailures)})"
                : ex.Message;
            return FailInstall(instance.Id, message);
        }
        finally
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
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

        foreach (var query in BuildSearchQueries(entry.Meta?.ModId, entry.Meta?.Name, entry.FileName))
        {
            var hits = await _queries.SearchModrinthProjectsAsync(query, entry.Meta?.ModId, null, ct).ConfigureAwait(false);
            var searched = hits.FirstOrDefault();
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

    internal static string NormalizeRequestedModId(string? rawModId)
    {
        if (string.IsNullOrWhiteSpace(rawModId))
            return string.Empty;

        var clean = StripDisabledSuffix(rawModId.Trim());
        if (clean.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            clean = clean[..^4];

        var stripped = FileNameVersionSuffixRegex.Replace(clean, string.Empty).Trim(' ', '-', '_');
        return string.IsNullOrWhiteSpace(stripped) ? clean : stripped;
    }

    private static bool MatchesContainerArchiveCandidate(
        string normalizedExpected,
        string rawExpected,
        string fileName,
        string? projectTitle,
        string? versionFileName)
    {
        var expectedToken = CatalogProviderHttpQueries.NormalizeLookupToken(normalizedExpected);
        if (string.IsNullOrEmpty(expectedToken))
            expectedToken = CatalogProviderHttpQueries.NormalizeLookupToken(rawExpected);
        if (string.IsNullOrEmpty(expectedToken))
            return false;

        var fileBaseToken = CatalogProviderHttpQueries.NormalizeLookupToken(NormalizeRequestedModId(fileName));
        var versionBaseToken = CatalogProviderHttpQueries.NormalizeLookupToken(NormalizeRequestedModId(versionFileName));
        var titleToken = CatalogProviderHttpQueries.NormalizeLookupToken(projectTitle);

        return string.Equals(fileBaseToken, expectedToken, StringComparison.Ordinal)
            || string.Equals(versionBaseToken, expectedToken, StringComparison.Ordinal)
            || string.Equals(titleToken, expectedToken, StringComparison.Ordinal)
            || (titleToken.Length >= 4 && expectedToken.Length >= 4 &&
                (titleToken.StartsWith(expectedToken, StringComparison.Ordinal) ||
                 expectedToken.StartsWith(titleToken, StringComparison.Ordinal)));
    }

    private static bool MatchesRequestedModId(ModDetailedMetadata meta, string expectedModId)
    {
        var expected = expectedModId.Trim();
        if (string.Equals(meta.ModId, expected, StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(expected, "fabric-api", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(meta.ModId, "fabric", StringComparison.OrdinalIgnoreCase))
            return true;
        return meta.Provides.Any(p => string.Equals(p, expected, StringComparison.OrdinalIgnoreCase));
    }

    private static void BackupAllModsByModId(
        string modsDir,
        string backupDir,
        string modId,
        string skipPath,
        bool includeDisabled,
        List<(string OriginalPath, string BackupPath)> backups)
    {
        if (!Directory.Exists(modsDir))
            return;

        var fullSkip = Path.GetFullPath(skipPath);
        foreach (var existingFile in Directory.EnumerateFiles(modsDir, "*", SearchOption.TopDirectoryOnly))
        {
            var fullExisting = Path.GetFullPath(existingFile);
            if (string.Equals(fullExisting, fullSkip, StringComparison.OrdinalIgnoreCase))
                continue;

            var name = Path.GetFileName(fullExisting);
            bool isEnabledJar = name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
            bool isDisabledJar = name.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase);
            if (!isEnabledJar && !(includeDisabled && isDisabledJar))
                continue;

            if ((File.GetAttributes(fullExisting) & FileAttributes.ReparsePoint) != 0)
                continue;

            if (!ModMetaReader.TryReadDetailedMetadata(fullExisting, out var meta) ||
                string.IsNullOrWhiteSpace(meta.ModId))
                continue;

            if (!string.Equals(meta.ModId.Trim(), modId, StringComparison.OrdinalIgnoreCase))
                continue;

            if (BackupExistingModPath(modsDir, backupDir, fullExisting) is { } backup)
                backups.Add(backup);
        }
    }

    private static (string OriginalPath, string BackupPath)? BackupExistingMod(string modsDir, string backupDir, string candidateFileName)
    {
        var candidatePath = ResolveExistingModCandidate(modsDir, candidateFileName);
        if (candidatePath == null)
            return null;
        return BackupExistingModPath(modsDir, backupDir, candidatePath);
    }

    private static (string OriginalPath, string BackupPath)? BackupExistingModPath(string modsDir, string backupDir, string candidatePath)
    {
        if (!File.Exists(candidatePath) || !IsDirectChildOfDirectory(candidatePath, modsDir))
            return null;
        if ((File.GetAttributes(candidatePath) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException($"Refusing to move reparse point mod file '{candidatePath}'.");

        Directory.CreateDirectory(backupDir);
        var actualName = Path.GetFileName(candidatePath);
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");
        string backupPath;
        do
        {
            var nonce = Guid.NewGuid().ToString("N")[..8];
            backupPath = Path.Combine(backupDir, $"{stamp}_{nonce}_{actualName}");
        }
        while (File.Exists(backupPath));

        File.Move(candidatePath, backupPath, overwrite: false);
        return (candidatePath, backupPath);
    }

    private static IReadOnlyList<string> RestoreBackups(IReadOnlyList<(string OriginalPath, string BackupPath)> backups)
    {
        var failures = new List<string>();
        for (int i = backups.Count - 1; i >= 0; i--)
        {
            var (originalPath, backupPath) = backups[i];
            try
            {
                if (!File.Exists(backupPath))
                    continue;

                if (!File.Exists(originalPath))
                    File.Move(backupPath, originalPath, overwrite: false);
                else
                    failures.Add($"'{backupPath}' (target '{originalPath}' already exists)");
            }
            catch (Exception ex)
            {
                LauncherLog.Error($"Failed to restore mod backup '{backupPath}' to '{originalPath}'", ex);
                failures.Add($"'{backupPath}' ({ex.Message})");
            }
        }
        return failures;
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

    private static IReadOnlyList<string> RollbackInstalledFile(
        string installedPath,
        IReadOnlyList<(string OriginalPath, string BackupPath)> backups)
    {
        var failures = new List<string>();
        try
        {
            if (File.Exists(installedPath))
                File.Delete(installedPath);
        }
        catch (Exception ex)
        {
            failures.Add($"delete '{installedPath}' ({ex.Message})");
        }

        failures.AddRange(RestoreBackups(backups));
        return failures;
    }

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static string? SanitizeJarFileName(string? rawName, bool allowDisabled)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return null;

        var trimmed = rawName.Trim();
        var name = Path.GetFileName(trimmed);
        if (!string.Equals(name, trimmed, StringComparison.Ordinal) ||
            name.Contains("..", StringComparison.Ordinal) ||
            name.Contains(':', StringComparison.Ordinal) ||
            name.EndsWith('.') ||
            name.EndsWith(' ') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return null;
        }

        bool isJar = name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
        bool isDisabledJar = allowDisabled && name.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase);
        if (!isJar && !isDisabledJar)
            return null;

        var stem = name.Split('.')[0];
        if (ReservedWindowsNames.Contains(stem))
            return null;

        return name;
    }

    private static bool IsValidHex(string value, int expectedLength)
    {
        if (value.Length != expectedLength)
            return false;
        foreach (var ch in value)
        {
            if (!Uri.IsHexDigit(ch))
                return false;
        }
        return true;
    }

    private static ContentSource ResolveContentSource(string? sourceHint, Uri downloadUri)
    {
        if (!string.IsNullOrWhiteSpace(sourceHint))
        {
            var normalized = sourceHint.Trim().ToLowerInvariant();
            if (normalized.Contains("modrinth", StringComparison.Ordinal))
                return ContentSource.Modrinth;
            if (normalized.Contains("curseforge", StringComparison.Ordinal))
                return ContentSource.CurseForge;
        }

        var host = downloadUri.Host;
        if (host.EndsWith("modrinth.com", StringComparison.OrdinalIgnoreCase))
            return ContentSource.Modrinth;
        if (host.EndsWith("forgecdn.net", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith("curseforge.com", StringComparison.OrdinalIgnoreCase))
            return ContentSource.CurseForge;

        return ContentSource.All;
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

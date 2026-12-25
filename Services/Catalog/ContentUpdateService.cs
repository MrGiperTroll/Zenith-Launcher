using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.Models.Catalog;

namespace ZenithLauncher.Services.Catalog;

/// <summary>
/// Checks for updates to installed mods, resource packs, and shaders via Modrinth batch SHA-512 API
/// (with CurseForge registry fallback) and applies verified atomic updates with off-tree backups.
/// </summary>
public sealed class ContentUpdateService
{
    public const string ModrinthUpdateEndpoint = "https://api.modrinth.com/v2/version_files/update";
    public const int ModrinthHashBatchSize = 100;

    private const int MaxRedirects = 5;
    private const long MaxContentDownloadBytes = 512L * 1024 * 1024; // 512 MB

    private static readonly HttpClient SharedHttpClient = CreateClient(new HttpClientHandler { AllowAutoRedirect = false });

    private readonly HttpClient _httpClient;
    private readonly string? _curseForgeApiKey;
    private readonly string _modrinthEndpoint;

    public ContentUpdateService(string? curseForgeApiKey = null)
        : this(SharedHttpClient, curseForgeApiKey, ModrinthUpdateEndpoint)
    {
    }

    public ContentUpdateService(
        HttpMessageHandler handler,
        string? curseForgeApiKey = null,
        string modrinthEndpoint = ModrinthUpdateEndpoint)
        : this(CreateClient(handler), curseForgeApiKey, modrinthEndpoint)
    {
    }

    public ContentUpdateService(
        HttpClient httpClient,
        string? curseForgeApiKey = null,
        string modrinthEndpoint = ModrinthUpdateEndpoint)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _curseForgeApiKey = curseForgeApiKey;
        _modrinthEndpoint = string.IsNullOrWhiteSpace(modrinthEndpoint) ? ModrinthUpdateEndpoint : modrinthEndpoint;
    }

    private static HttpClient CreateClient(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ZenithLauncher", "1.1"));
        return client;
    }

    public async Task<IReadOnlyList<ContentUpdateCandidate>> CheckUpdatesAsync(
        InstanceModel instance,
        string contentType,
        IReadOnlyList<string>? filePaths = null,
        CancellationToken cancellationToken = default,
        bool strict = false)
    {
        ArgumentNullException.ThrowIfNull(instance);

        var normalizedType = NormalizeContentType(contentType);
        var (subfolder, allowedExtensions) = ResolveContentLayout(normalizedType);

        if (string.IsNullOrWhiteSpace(instance.Path))
            return Array.Empty<ContentUpdateCandidate>();

        var targetDir = Path.Combine(instance.Path, subfolder);
        var scannedFiles = await Task.Run(
            () => ScanAndHashFiles(targetDir, allowedExtensions, filePaths, cancellationToken, strict),
            cancellationToken).ConfigureAwait(false);

        if (scannedFiles.Count == 0)
            return Array.Empty<ContentUpdateCandidate>();

        var candidates = new List<ContentUpdateCandidate>();
        var matchedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var loaders = ResolveModrinthLoaders(normalizedType, instance.LoaderType);
        var gameVersions = string.IsNullOrWhiteSpace(instance.Version)
            ? new List<string>()
            : new List<string> { instance.Version.Trim() };

        var distinctHashes = scannedFiles
            .Select(f => f.Sha512)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var modrinthMatches = new Dictionary<string, ModrinthVersionUpdateDto>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in distinctHashes.Chunk(ModrinthHashBatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = await QueryModrinthUpdateBatchAsync(chunk, loaders, gameVersions, cancellationToken)
                .ConfigureAwait(false);
            foreach (var kvp in batch)
                modrinthMatches[kvp.Key] = kvp.Value;
        }

        foreach (var file in scannedFiles)
        {
            if (!modrinthMatches.TryGetValue(file.Sha512, out var latest))
                continue;

            matchedPaths.Add(file.FullPath);
            var primary = latest.Files.FirstOrDefault(f => f.Primary) ?? latest.Files.FirstOrDefault();
            if (primary == null || !IsHttpsUrl(primary.Url) || string.IsNullOrWhiteSpace(primary.FileName))
                continue;

            string? remoteSha512 = null;
            if (primary.Hashes != null && primary.Hashes.TryGetValue("sha512", out var sha) && !string.IsNullOrWhiteSpace(sha))
                remoteSha512 = sha.Trim();

            if (!string.IsNullOrWhiteSpace(remoteSha512) &&
                string.Equals(remoteSha512, file.Sha512, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(remoteSha512) &&
                string.Equals(primary.FileName, file.EffectiveFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            candidates.Add(new ContentUpdateCandidate(
                CurrentFilePath: file.FullPath,
                IsDisabled: file.IsDisabled,
                ProjectId: latest.ProjectId,
                VersionId: latest.Id,
                CurrentVersionName: file.EffectiveFileName,
                LatestVersionNumber: !string.IsNullOrWhiteSpace(latest.VersionNumber) ? latest.VersionNumber : latest.Name,
                DownloadUrl: primary.Url.Trim(),
                NewFileName: primary.FileName.Trim(),
                ExpectedSha512: remoteSha512,
                Source: "Modrinth"));
        }

        // CurseForge fallback for unmatched files that have a CurseForge ProjectId in ContentInstalledRegistry
        var unmatched = scannedFiles.Where(f => !matchedPaths.Contains(f.FullPath)).ToList();
        if (unmatched.Count > 0)
        {
            var registry = ContentInstalledRegistry.LoadMap(instance.Path);
            if (registry.Count > 0)
            {
                await CheckCurseForgeRegistryUpdatesAsync(
                    instance, normalizedType, unmatched, registry, candidates, cancellationToken, strict).ConfigureAwait(false);
            }
        }

        return candidates;
    }

    public async Task<ContentUpdateApplyResult> ApplyUpdateAsync(
        InstanceModel instance,
        string contentType,
        ContentUpdateCandidate candidate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(candidate);

        if (string.IsNullOrWhiteSpace(instance.Path))
            return new ContentUpdateApplyResult(false, null, null, "Instance path is empty.");

        if (!IsHttpsUrl(candidate.DownloadUrl))
        {
            return new ContentUpdateApplyResult(false, null, null, "Invalid download URL.");
        }

        var normalizedType = NormalizeContentType(contentType);
        var (subfolder, _) = ResolveContentLayout(normalizedType);

        var sanitizedNewName = SanitizeFileName(StripDisabledSuffix(candidate.NewFileName));
        if (sanitizedNewName == null)
            return new ContentUpdateApplyResult(false, null, null, "Invalid target file name.");
        var operation = normalizedType == "mod" ? Plugins.PluginOperations.BeginMod(instance, candidate.ProjectId ?? "", sanitizedNewName, true) : null;
        sanitizedNewName = operation?.Value ?? sanitizedNewName;

        var instanceRoot = Path.GetFullPath(instance.Path);
        var targetDir = Path.GetFullPath(Path.Combine(instanceRoot, subfolder));
        Directory.CreateDirectory(targetDir);

        var finalFileName = candidate.IsDisabled ? sanitizedNewName + ".disabled" : sanitizedNewName;
        var destPath = Path.GetFullPath(Path.Combine(targetDir, finalFileName));
        if (!IsDirectChildOfDirectory(destPath, targetDir))
            return new ContentUpdateApplyResult(false, null, null, "Target path escapes the content directory.");

        var tmpPath = Path.Combine(targetDir, $".{sanitizedNewName}.{Guid.NewGuid():N}.tmp");
        var moves = new List<(string From, string To)>();
        void Backup(string path, string directory) => moves.Add((path, MoveToBackup(path, directory)));
        void Rollback()
        {
            for (int i = moves.Count - 1; i >= 0; i--)
                RestoreBackupIfNeeded(moves[i].To, moves[i].From);
        }

        try
        {
            await DownloadToFileAsync(candidate.DownloadUrl, tmpPath, cancellationToken).ConfigureAwait(false);

            var downloadedInfo = new FileInfo(tmpPath);
            if (!downloadedInfo.Exists || downloadedInfo.Length == 0)
                return new ContentUpdateApplyResult(false, null, null, "Downloaded file is empty.");

            if (!string.IsNullOrWhiteSpace(candidate.ExpectedSha512))
            {
                var actualSha512 = ComputeFileSha512(tmpPath);
                if (!string.Equals(actualSha512, candidate.ExpectedSha512.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    LauncherLog.Error($"[ContentUpdate] SHA-512 mismatch for '{sanitizedNewName}'. Expected {candidate.ExpectedSha512}, got {actualSha512}.");
                    return new ContentUpdateApplyResult(false, null, null, $"SHA-512 verification failed for '{sanitizedNewName}'.");
                }
            }
            else if (!string.IsNullOrWhiteSpace(candidate.ExpectedSha1))
            {
                using var fs = File.OpenRead(tmpPath);
                var actualSha1 = Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(fs));
                if (!string.Equals(actualSha1, candidate.ExpectedSha1.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    LauncherLog.Error($"[ContentUpdate] SHA-1 mismatch for '{sanitizedNewName}'. Expected {candidate.ExpectedSha1}, got {actualSha1}.");
                    return new ContentUpdateApplyResult(false, null, null, $"SHA-1 verification failed for '{sanitizedNewName}'.");
                }
            }

            // Backups strictly reside in <instancePath>\.zenith_backups\<subfolder>\ (never inside mods/resourcepacks/shaderpacks)
            var backupDir = Path.Combine(instanceRoot, ".zenith_backups", subfolder);

            if (!string.IsNullOrWhiteSpace(candidate.CurrentFilePath) && File.Exists(candidate.CurrentFilePath))
            {
                var currentFull = Path.GetFullPath(candidate.CurrentFilePath);
                if (IsDirectChildOfDirectory(currentFull, targetDir))
                {
                    Backup(currentFull, backupDir);
                }
            }

            if (File.Exists(destPath))
            {
                Backup(destPath, backupDir);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(tmpPath, destPath);
            moves.Add((tmpPath, destPath));
            cancellationToken.ThrowIfCancellationRequested();

            if (!string.IsNullOrWhiteSpace(candidate.ProjectId))
                ContentInstalledRegistry.MarkInstalled(instanceRoot, candidate.ProjectId, sanitizedNewName,
                    string.Equals(candidate.Source, "CurseForge", StringComparison.OrdinalIgnoreCase) ? ContentSource.CurseForge : ContentSource.Modrinth);

            instance.Operations?.Complete(operation);
            return new ContentUpdateApplyResult(true, destPath, moves.Count > 1 ? moves[0].To : null, null);
        }
        catch (OperationCanceledException)
        {
            Rollback();
            throw;
        }
        catch (Exception ex)
        {
            Rollback();
            LauncherLog.Error($"[ContentUpdate] Failed to apply update '{sanitizedNewName}'", ex);
            return new ContentUpdateApplyResult(false, null, null, ex.Message);
        }
        finally
        {
            SafeDeleteTempFile(tmpPath);
        }
    }

    public async Task<IReadOnlyList<ContentUpdateApplyResult>> ApplyUpdatesAsync(
        InstanceModel instance,
        string contentType,
        IReadOnlyList<ContentUpdateCandidate> candidates,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(candidates);

        var results = new List<ContentUpdateApplyResult>(candidates.Count);
        int total = candidates.Count;

        for (int i = 0; i < total; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = candidates[i];
            progress?.Report(new ContentUpdateProgress(i, total, item.NewFileName, "Updating"));

            var res = await ApplyUpdateAsync(instance, contentType, item, cancellationToken).ConfigureAwait(false);
            results.Add(res);

            progress?.Report(new ContentUpdateProgress(
                i + 1,
                total,
                item.NewFileName,
                res.Success ? "Updated" : (res.Error ?? "Failed")));
        }

        return results;
    }

    private async Task<Dictionary<string, ModrinthVersionUpdateDto>> QueryModrinthUpdateBatchAsync(
        IReadOnlyList<string> hashes,
        List<string> loaders,
        List<string> gameVersions,
        CancellationToken cancellationToken)
    {
        var payload = new ModrinthVersionFilesUpdateRequest
        {
            Hashes = hashes.ToList(),
            Algorithm = "sha512",
            Loaders = loaders,
            GameVersions = gameVersions
        };

        var json = JsonSerializer.Serialize(payload, LauncherJsonContext.Compact.ModrinthVersionFilesUpdateRequest);
        using var request = new HttpRequestMessage(HttpMethod.Post, _modrinthEndpoint)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        try
        {
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var statusCode = (int)response.StatusCode;
                LauncherLog.Error($"[ContentUpdate] Modrinth update batch returned HTTP {statusCode}");
                throw new HttpRequestException($"Modrinth API returned HTTP {statusCode}.", null, response.StatusCode);
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body))
                return new(StringComparer.OrdinalIgnoreCase);

            var parsed = JsonSerializer.Deserialize(body, LauncherJsonContext.Compact.DictionaryStringModrinthVersionUpdateDto);
            return parsed != null
                ? new Dictionary<string, ModrinthVersionUpdateDto>(parsed, StringComparer.OrdinalIgnoreCase)
                : new(StringComparer.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[ContentUpdate] Modrinth batch query failed: {ex.Message}", ex);
            throw new HttpRequestException($"Modrinth API request failed: {ex.Message}", ex);
        }
    }

    private async Task CheckCurseForgeRegistryUpdatesAsync(
        InstanceModel instance,
        string normalizedType,
        List<ScannedContentFile> unmatched,
        Dictionary<string, string> registry,
        List<ContentUpdateCandidate> candidates,
        CancellationToken cancellationToken, bool strict)
    {
        var fileToProjectId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (projectId, savedFile) in registry)
        {
            if (TryExtractCurseForgeId(projectId, out _) && !string.IsNullOrWhiteSpace(savedFile))
                fileToProjectId[StripDisabledSuffix(savedFile)] = projectId;
        }

        if (fileToProjectId.Count == 0)
            return;

        foreach (var file in unmatched)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!fileToProjectId.TryGetValue(file.EffectiveFileName, out var rawProjectId))
                continue;
            if (!TryExtractCurseForgeId(rawProjectId, out var numericId))
                continue;

            try
            {
                var versions = await CurseForgeApiService.GetProjectVersionsAsync(numericId, _curseForgeApiKey, cancellationToken)
                    .ConfigureAwait(false);
                if (versions.Count == 0)
                    continue;

                var compatible = versions.Where(v =>
                {
                    if (!string.IsNullOrWhiteSpace(instance.Version) &&
                        v.GameVersions is { Length: > 0 } &&
                        !v.GameVersions.Any(gv => string.Equals(gv, instance.Version, StringComparison.OrdinalIgnoreCase)))
                    {
                        return false;
                    }

                    if (normalizedType == "mod" &&
                        !string.IsNullOrWhiteSpace(instance.LoaderType) &&
                        !instance.LoaderType.Equals("Vanilla", StringComparison.OrdinalIgnoreCase) &&
                        v.Loaders is { Length: > 0 } &&
                        !v.Loaders.Any(l => string.Equals(l, instance.LoaderType, StringComparison.OrdinalIgnoreCase)))
                    {
                        return false;
                    }

                    var f = v.Files.FirstOrDefault(x => x.IsPrimary) ?? v.Files.FirstOrDefault();
                    return f != null && IsHttpsUrl(f.Url) && !string.IsNullOrWhiteSpace(f.Filename);
                })
                .OrderByDescending(v => v.DatePublished)
                .FirstOrDefault();

                if (compatible == null)
                    continue;

                var primaryFile = compatible.Files.FirstOrDefault(x => x.IsPrimary) ?? compatible.Files.FirstOrDefault();
                if (primaryFile == null)
                    continue;

                if (string.Equals(primaryFile.Filename, file.EffectiveFileName, StringComparison.OrdinalIgnoreCase))
                    continue;

                candidates.Add(new ContentUpdateCandidate(
                    CurrentFilePath: file.FullPath,
                    IsDisabled: file.IsDisabled,
                    ProjectId: rawProjectId,
                    VersionId: compatible.Id,
                    CurrentVersionName: file.EffectiveFileName,
                    LatestVersionNumber: !string.IsNullOrWhiteSpace(compatible.VersionNumber) ? compatible.VersionNumber : compatible.Name,
                    DownloadUrl: primaryFile.Url.Trim(),
                    NewFileName: primaryFile.Filename.Trim(),
                    ExpectedSha512: null,
                    Source: "CurseForge",
                    ExpectedSha1: primaryFile.Sha1));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (strict) throw;
                LauncherLog.Warn($"[ContentUpdate] CurseForge check failed for project '{rawProjectId}': {ex.Message}");
            }
        }
    }

    private async Task DownloadToFileAsync(string url, string destinationPath, CancellationToken cancellationToken)
    {
        if (!IsHttpsUrl(url))
            throw new HttpRequestException("Only https:// download URLs are allowed.");

        var currentUri = new Uri(url, UriKind.Absolute);
        HttpResponseMessage? response = null;
        try
        {
            for (var hop = 0; ; hop++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
                response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
                if (response.RequestMessage?.RequestUri is { } finalReqUri &&
                    !string.Equals(finalReqUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                {
                    throw new HttpRequestException("Blocked HTTPS-to-HTTP redirect downgrade.");
                }

                if (response.StatusCode is System.Net.HttpStatusCode.MovedPermanently
                    or System.Net.HttpStatusCode.Found
                    or System.Net.HttpStatusCode.SeeOther
                    or System.Net.HttpStatusCode.TemporaryRedirect
                    or System.Net.HttpStatusCode.PermanentRedirect)
                {
                    var location = response.Headers.Location;
                    response.Dispose();
                    response = null;
                    if (location == null || hop >= MaxRedirects)
                        throw new HttpRequestException("Redirect missing Location or exceeded redirect limit.");
                    var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                    if (!IsHttpsUrl(nextUri.AbsoluteUri))
                        throw new HttpRequestException("Blocked HTTPS-to-HTTP downgrade or unsupported redirect scheme.");
                    currentUri = nextUri;
                    continue;
                }

                break;
            }

            response.EnsureSuccessStatusCode();
            var contentLength = response.Content.Headers.ContentLength;
            if (contentLength.HasValue && contentLength.Value > MaxContentDownloadBytes)
                throw new InvalidDataException($"Download exceeds maximum allowed size ({MaxContentDownloadBytes} bytes).");

            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var target = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            var buffer = new byte[81920];
            long written = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                written += read;
                if (written > MaxContentDownloadBytes)
                    throw new InvalidDataException($"Download exceeds maximum allowed size ({MaxContentDownloadBytes} bytes).");
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            response?.Dispose();
        }
    }

    private static bool IsHttpsUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) &&
        Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) &&
        string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    private static List<ScannedContentFile> ScanAndHashFiles(
        string targetDir,
        string[] allowedExtensions,
        IReadOnlyList<string>? explicitPaths,
        CancellationToken cancellationToken, bool strict)
    {
        var results = new List<ScannedContentFile>();
        IEnumerable<string> paths;

        if (explicitPaths != null && explicitPaths.Count > 0)
        {
            paths = explicitPaths;
        }
        else
        {
            if (!Directory.Exists(targetDir))
                return results;
            paths = Directory.GetFiles(targetDir);
        }

        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                continue;

            var fileName = Path.GetFileName(path);
            var isDisabled = fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            var effectiveName = isDisabled ? fileName[..^".disabled".Length] : fileName;
            var effectiveExt = Path.GetExtension(effectiveName);

            if (!allowedExtensions.Contains(effectiveExt, StringComparer.OrdinalIgnoreCase))
                continue;

            try
            {
                var sha512 = ComputeFileSha512(path);
                results.Add(new ScannedContentFile(path, effectiveName, isDisabled, sha512));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (strict) throw;
                LauncherLog.Warn($"[ContentUpdate] Skipping unreadable file '{path}': {ex.Message}");
            }
        }

        return results;
    }

    private static string ComputeFileSha512(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var hash = SHA512.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string MoveToBackup(string sourcePath, string backupDir)
    {
        Directory.CreateDirectory(backupDir);
        var fileName = Path.GetFileName(sourcePath);
        var backupPath = Path.Combine(backupDir, fileName);
        if (File.Exists(backupPath))
        {
            var stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmssfff");
            var nameOnly = Path.GetFileNameWithoutExtension(fileName);
            var ext = Path.GetExtension(fileName);
            backupPath = Path.Combine(backupDir, $"{nameOnly}.{stamp}{ext}");
        }

        File.Move(sourcePath, backupPath);
        return backupPath;
    }

    private static void RestoreBackupIfNeeded(string? backupPath, string? originalPath)
    {
        if (string.IsNullOrWhiteSpace(backupPath) || string.IsNullOrWhiteSpace(originalPath))
            return;

        try
        {
            if (File.Exists(backupPath) && !File.Exists(originalPath))
                File.Move(backupPath, originalPath);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[ContentUpdate] Failed to restore backup '{backupPath}' to '{originalPath}'", ex);
        }
    }

    private static void SafeDeleteTempFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LauncherLog.Warn($"[ContentUpdate] Failed to delete temp file '{path}': {ex.Message}");
        }
    }

    private static string NormalizeContentType(string? contentType)
    {
        return (contentType?.Trim().ToLowerInvariant()) switch
        {
            "resourcepack" or "resourcepacks" or "resource packs" => "resourcepack",
            "shader" or "shaders" or "shaderpack" or "shaderpacks" or "shader packs" => "shader",
            _ => "mod"
        };
    }

    private static (string Subfolder, string[] AllowedExtensions) ResolveContentLayout(string normalizedType)
    {
        return normalizedType switch
        {
            "resourcepack" => ("resourcepacks", new[] { ".zip", ".rar", ".7z" }),
            "shader" => ("shaderpacks", new[] { ".zip", ".rar", ".7z" }),
            _ => ("mods", new[] { ".jar" })
        };
    }

    private static List<string> ResolveModrinthLoaders(string normalizedType, string? instanceLoader)
    {
        if (normalizedType == "resourcepack")
            return new List<string> { "minecraft" };

        if (normalizedType == "shader")
            return new List<string> { "iris", "optifine" };

        var ldr = instanceLoader?.Trim().ToLowerInvariant() ?? "";
        if (string.IsNullOrWhiteSpace(ldr) || ldr == "vanilla")
            return new List<string>();

        if (ldr == "neoforged")
            ldr = "neoforge";

        return new List<string> { ldr };
    }

    private static bool TryExtractCurseForgeId(string? projectId, out string numericId)
    {
        numericId = string.Empty;
        if (string.IsNullOrWhiteSpace(projectId))
            return false;

        var trimmed = projectId.Trim();
        if (trimmed.StartsWith("cf-", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[3..];

        if (trimmed.Length > 0 && trimmed.All(char.IsDigit))
        {
            numericId = trimmed;
            return true;
        }
        return false;
    }

    private static string StripDisabledSuffix(string fileName) =>
        fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
            ? fileName[..^".disabled".Length]
            : fileName;

    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    internal static string? SanitizeFileName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return null;

        if (rawName.EndsWith(' ') || rawName.EndsWith('.'))
            return null;

        var trimmed = rawName.Trim();
        if (trimmed is "." or ".." ||
            trimmed.Contains('/') || trimmed.Contains('\\') || trimmed.Contains("..") || trimmed.Contains(':'))
            return null;

        if (trimmed.EndsWith('.') || trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null;

        foreach (var ch in trimmed)
        {
            if (ch < 0x20)
                return null;
        }

        if (WindowsPathSafety.IsWindowsReservedName(trimmed))
            return null;

        return trimmed;
    }

    private static bool IsDirectChildOfDirectory(string fullPath, string fullParentDir)
    {
        var parent = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(parent))
            return false;

        var normParent = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var normExpected = fullParentDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(normParent, normExpected, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record ScannedContentFile(
        string FullPath,
        string EffectiveFileName,
        bool IsDisabled,
        string Sha512);
}

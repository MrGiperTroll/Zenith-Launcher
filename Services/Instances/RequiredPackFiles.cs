using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services.Instances;

internal static class RequiredPackFiles
{
    private sealed record Artifact(string Destination, string RelativePath, string[] Urls, long? Size = null, string? Sha512 = null, string? Sha1 = null, CurseForgeManualFile? ManualFallback = null);
    private sealed record ManifestEntry(long ProjectId, long FileId);

    private static readonly HashSet<string> ProtectedPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zenith-installed.json",
        ".zenith-modpack-files.json",
        ".zenith_backups",
        "instance.json"
    };

    internal static string Under(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':') || relative.Contains('\0'))
            throw new InvalidDataException(L10n.T("mp_invalid_modpack"));

        var segments = relative.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || ProtectedPaths.Contains(segments[0]))
            throw new InvalidDataException(L10n.T("mp_invalid_modpack"));

        foreach (var seg in segments)
        {
            if (!WindowsPathSafety.IsSinglePathSegment(seg))
                throw new InvalidDataException(L10n.T("mp_invalid_modpack"));
        }

        var path = Path.GetFullPath(Path.Combine(root, relative));
        if (!WindowsPathSafety.IsUnderDirectory(path, root))
            throw new InvalidDataException(L10n.T("mp_invalid_modpack"));

        if (Directory.Exists(root))
        {
            try
            {
                var resolvedRoot = WindowsPathSafety.ResolveFinalPathWithAncestors(root);
                var resolvedPath = WindowsPathSafety.ResolveFinalPathWithAncestors(path);
                if (!WindowsPathSafety.IsUnderDirectory(resolvedPath, resolvedRoot))
                    throw new InvalidDataException(L10n.T("mp_invalid_modpack"));
            }
            catch (IOException ex)
            {
                throw new InvalidDataException(L10n.T("mp_invalid_modpack"), ex);
            }
        }
        return path;
    }

    private static bool IsValidHex(string? value, int expectedLength)
    {
        if (value == null || value.Length != expectedLength)
            return false;
        foreach (var ch in value)
        {
            if (!Uri.IsHexDigit(ch))
                return false;
        }
        return true;
    }

    private static IEnumerable<JsonElement> Files(JsonElement root)
    {
        if (!root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException(L10n.T("mp_invalid_modpack"));
        return files.EnumerateArray();
    }

    internal static List<ModrinthOptionalFile> ParseModrinthOptionalFiles(JsonElement index, string root)
    {
        var optionals = new List<ModrinthOptionalFile>();
        foreach (var file in Files(index))
        {
            if (!file.TryGetProperty("env", out var env) || !env.TryGetProperty("client", out var client) ||
                !string.Equals(client.GetString(), "optional", StringComparison.OrdinalIgnoreCase))
                continue;

            var rel = file.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";
            var dest = Under(root, rel);
            var urls = file.TryGetProperty("downloads", out var dls) && dls.ValueKind == JsonValueKind.Array
                ? dls.EnumerateArray().Select(u => u.GetString() ?? "").Where(url => InstanceImportService.IsSafeHttpsRemoteUrl(url, out _)).ToArray()
                : Array.Empty<string>();
            if (urls.Length == 0) continue;

            string? Hash(string key) => file.TryGetProperty("hashes", out var hashes) && hashes.TryGetProperty(key, out var hash)
                ? hash.GetString() : null;
            var folder = Path.GetDirectoryName(rel.Replace('\\', '/'))?.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "files";
            optionals.Add(new ModrinthOptionalFile(
                rel.Replace('\\', '/'),
                Path.GetFileName(dest),
                file.TryGetProperty("fileSize", out var size) && size.ValueKind == JsonValueKind.Number ? size.GetInt64() : null,
                folder,
                urls,
                Hash("sha512"),
                Hash("sha1")));
        }
        return optionals;
    }

    internal static async Task<IReadOnlyList<string>> ModrinthAsync(
        JsonElement index,
        string root,
        CancellationToken ct,
        Action<string>? status = null,
        IReadOnlySet<string>? selectedOptionalPaths = null,
        string? packName = null,
        Func<string, IReadOnlyList<ModrinthOptionalFile>, CancellationToken, Task<IReadOnlySet<string>?>>? optionalPrompt = null)
    {
        var optionals = ParseModrinthOptionalFiles(index, root);
        IReadOnlySet<string>? chosenOptionals = selectedOptionalPaths;
        if (chosenOptionals == null && optionals.Count > 0)
        {
            var prompt = optionalPrompt ?? PackInstallPrompts.SelectOptionalFilesAsync;
            if (prompt != null)
            {
                var displayName = !string.IsNullOrWhiteSpace(packName)
                    ? packName
                    : (index.TryGetProperty("name", out var n) ? n.GetString() ?? "Modpack" : "Modpack");
                chosenOptionals = await prompt(displayName, optionals, ct);
                if (chosenOptionals == null)
                    throw new OperationCanceledException(ct);
            }
        }

        var plan = new List<Artifact>();
        foreach (var file in Files(index))
        {
            ct.ThrowIfCancellationRequested();
            var rel = (file.GetProperty("path").GetString() ?? "").Replace('\\', '/');
            if (file.TryGetProperty("env", out var env) && env.TryGetProperty("client", out var client))
            {
                var clientEnv = client.GetString();
                if (string.Equals(clientEnv, "unsupported", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(clientEnv, "optional", StringComparison.OrdinalIgnoreCase) &&
                    (chosenOptionals == null || !chosenOptionals.Contains(rel)))
                    continue;
            }
            var path = Under(root, rel);
            var urls = file.GetProperty("downloads").EnumerateArray().Select(u => u.GetString() ?? "")
                .Where(url => InstanceImportService.IsSafeHttpsRemoteUrl(url, out _)).ToArray();
            if (urls.Length == 0) throw Missing(path);
            string? Hash(string key) => file.TryGetProperty("hashes", out var hashes) && hashes.TryGetProperty(key, out var hash)
                ? hash.GetString()?.Trim() : null;
            var sha512 = Hash("sha512");
            var sha1 = Hash("sha1");
            if (sha512 != null && !IsValidHex(sha512, 128))
                throw new InvalidDataException(L10n.T("mp_invalid_modpack"));
            if (sha1 != null && !IsValidHex(sha1, 40))
                throw new InvalidDataException(L10n.T("mp_invalid_modpack"));
            if (sha512 == null && sha1 == null)
                throw new InvalidDataException(L10n.T("mp_invalid_modpack"));
            var fileSize = file.TryGetProperty("fileSize", out var size) && size.ValueKind == JsonValueKind.Number ? size.GetInt64() : (long?)null;
            if (fileSize is <= 0)
                throw new InvalidDataException(L10n.T("mp_invalid_modpack"));
            plan.Add(new(path, rel, urls, fileSize, sha512, sha1));
        }
        await DownloadAsync(plan, "mp_installing_files_progress", ct, status, allowManualFallback: null);
        return plan.Select(p => p.RelativePath).ToList();
    }

    internal static async Task<IReadOnlyList<string>> CurseForgeAsync(
        JsonElement manifest,
        string root,
        string? apiKey,
        CancellationToken ct,
        Action<string>? status = null,
        Func<IEnumerable<long>, string?, CancellationToken, Task<List<CurseForgeFileInfo>>>? resolve = null,
        Func<IEnumerable<long>, string?, CancellationToken, Task<Dictionary<long, CurseForgeModSummary>>>? resolveMods = null,
        Func<string, IReadOnlyList<CurseForgeManualFile>, CancellationToken, Task<ManualDownloadResolution>>? manualResolve = null,
        string? packName = null,
        bool skipWorlds = false)
    {
        var entries = Files(manifest)
            .Where(f => !f.TryGetProperty("required", out var r) || r.ValueKind != JsonValueKind.False)
            .Select(f => new ManifestEntry(
                f.TryGetProperty("projectID", out var pid) && pid.ValueKind == JsonValueKind.Number ? pid.GetInt64() : 0,
                f.GetProperty("fileID").GetInt64()))
            .GroupBy(e => e.FileId)
            .Select(g => g.First())
            .ToArray();
        var ids = entries.Select(e => e.FileId).ToArray();
        ct.ThrowIfCancellationRequested();
        if (ids.Length == 0) return Array.Empty<string>();
        if (ids.Any(i => i <= 0)) throw new InvalidDataException(L10n.T("mp_invalid_modpack"));

        status?.Invoke(string.Format(L10n.T("mp_fetching_pack_files"), ids.Length));
        resolve ??= CurseForgeApiService.GetModFilesBatchAsync;
        var resolvedList = await resolve(ids, apiKey, ct);
        var resolved = resolvedList
            .Where(x => x.FileId > 0)
            .GroupBy(x => x.FileId)
            .ToDictionary(g => g.Key, g => g.First());
        ct.ThrowIfCancellationRequested();

        var projectIds = entries
            .Select(e => e.ProjectId > 0 ? e.ProjectId : (resolved.TryGetValue(e.FileId, out var fi) ? fi.ModId : 0))
            .Where(pid => pid > 0)
            .Distinct()
            .ToArray();

        Dictionary<long, CurseForgeModSummary> modSummaries;
        if (projectIds.Length > 0)
        {
            resolveMods ??= CurseForgeApiService.GetModsBatchAsync;
            modSummaries = await resolveMods(projectIds, apiKey, ct);
        }
        else
        {
            modSummaries = new Dictionary<long, CurseForgeModSummary>();
        }
        ct.ThrowIfCancellationRequested();

        var resolver = manualResolve ?? PackInstallPrompts.ResolveManualDownloadsAsync;
        var plan = new List<Artifact>();
        var missing = new List<CurseForgeManualFile>();
        var installedRelativePaths = new List<string>();
        var downloadedWorldDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            var projectId = entry.ProjectId;
            resolved.TryGetValue(entry.FileId, out var info);
            if (projectId <= 0 && info != null)
                projectId = info.ModId;

            modSummaries.TryGetValue(projectId, out var summary);
            var classId = summary?.ClassId ?? 6;
            if (skipWorlds && classId == 17)
                continue;
            var folder = PackInstallPrompts.ResolveCurseForgeFolder(classId);

            if (info == null || string.IsNullOrWhiteSpace(info.FileName) || Path.GetFileName(info.FileName) != info.FileName)
            {
                if (resolver == null)
                    throw Missing(entry.FileId.ToString());
                var browserUrl = PackInstallPrompts.GetCurseForgeBrowserUrl(projectId, entry.FileId, summary?.Slug, classId);
                var safeName = info != null && !string.IsNullOrWhiteSpace(info.FileName) && Path.GetFileName(info.FileName) == info.FileName
                    ? info.FileName
                    : $"file-{entry.FileId}{(classId == 6 ? ".jar" : ".zip")}";
                missing.Add(new CurseForgeManualFile(
                    projectId, entry.FileId, safeName,
                    summary?.Name ?? info?.DisplayName ?? $"#{entry.FileId}", folder, browserUrl, info?.FileLength ?? 0, info?.Sha1));
                continue;
            }

            var relPath = $"{folder}/{info.FileName}";
            var dest = Under(Path.Combine(root, folder), info.FileName);
            if (classId == 17 && info.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                downloadedWorldDestinations.Add(dest);

            var manualInfo = new CurseForgeManualFile(
                projectId,
                entry.FileId,
                info.FileName,
                !string.IsNullOrWhiteSpace(summary?.Name) ? summary.Name : (string.IsNullOrWhiteSpace(info.DisplayName) ? info.FileName : info.DisplayName),
                folder,
                PackInstallPrompts.GetCurseForgeBrowserUrl(projectId, entry.FileId, summary?.Slug, classId),
                info.FileLength,
                info.Sha1);

            if (string.IsNullOrWhiteSpace(info.DownloadUrl))
            {
                if (resolver == null)
                    throw Missing(info.FileName);
                missing.Add(manualInfo);
                continue;
            }
            if (!InstanceImportService.IsSafeHttpsRemoteUrl(info.DownloadUrl, out _))
                throw new InvalidDataException(L10n.T("mp_invalid_modpack"));

            plan.Add(new(dest, relPath, [info.DownloadUrl], info.FileLength > 0 ? info.FileLength : null, Sha1: info.Sha1, ManualFallback: manualInfo));
        }

        var failedManual = await DownloadAsync(plan, "mp_downloading_mods_progress", ct, status, allowManualFallback: resolver != null ? missing : null);
        foreach (var artifact in plan)
        {
            if (failedManual != null && failedManual.Contains(artifact.Destination))
                continue;
            if (downloadedWorldDestinations.Contains(artifact.Destination) && File.Exists(artifact.Destination))
            {
                var savesDir = Path.Combine(root, "saves");
                try
                {
                    var worldName = Path.GetFileNameWithoutExtension(artifact.Destination);
                    var destDir = Under(savesDir, worldName);
                    ZipHelper.SafeExtractZip(artifact.Destination, destDir, overwriteFiles: true);
                    File.Delete(artifact.Destination);
                    installedRelativePaths.Add($"saves/{worldName}");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LauncherLog.Warn($"[PackInstall] Failed extracting world archive '{artifact.Destination}': {ex.Message}");
                }
            }
            else
            {
                installedRelativePaths.Add(artifact.RelativePath);
            }
        }

        if (missing.Count > 0)
        {
            if (resolver == null)
                throw Missing(missing[0].FileName);

            var displayName = !string.IsNullOrWhiteSpace(packName)
                ? packName
                : (manifest.TryGetProperty("name", out var n) ? n.GetString() ?? "Modpack" : "Modpack");

            while (missing.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var decision = await resolver(displayName, missing, ct);
                if (decision.Action == ManualDownloadAction.Cancel)
                    throw new OperationCanceledException(ct);
                if (decision.Action == ManualDownloadAction.SkipRemaining)
                {
                    LauncherLog.Warn($"[PackInstall] Skipped {missing.Count} unavailable CurseForge file(s) for '{displayName}'.");
                    break;
                }

                var remaining = new List<CurseForgeManualFile>();
                foreach (var item in missing)
                {
                    if (!decision.MatchedLocalPaths.TryGetValue(item.FileId, out var localPath) ||
                        !PackInstallPrompts.VerifyOptionalSha1(localPath, item.Sha1))
                    {
                        remaining.Add(item);
                        continue;
                    }

                    var targetDir = Path.Combine(root, item.TargetFolder);
                    Directory.CreateDirectory(targetDir);
                    if (string.Equals(item.TargetFolder, "saves", StringComparison.OrdinalIgnoreCase) &&
                        localPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        var worldName = Path.GetFileNameWithoutExtension(item.FileName);
                        var worldDir = Under(targetDir, worldName);
                        ZipHelper.SafeExtractZip(localPath, worldDir, overwriteFiles: true);
                        installedRelativePaths.Add($"{item.TargetFolder}/{worldName}");
                    }
                    else
                    {
                        var destFile = Under(targetDir, item.FileName);
                        File.Copy(localPath, destFile, overwrite: true);
                        installedRelativePaths.Add($"{item.TargetFolder}/{item.FileName}");
                    }
                }
                missing = remaining;
            }
        }

        return installedRelativePaths;
    }

    private static InvalidDataException Missing(string path) => new(string.Format(L10n.T("cb_download_failed"), Path.GetFileName(path)));

    private static async Task<HashSet<string>?> DownloadAsync(
        List<Artifact> plan,
        string key,
        CancellationToken ct,
        Action<string>? status,
        List<CurseForgeManualFile>? allowManualFallback)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in plan)
        {
            if (!paths.Add(file.Destination) || !paths.Add(file.Destination + ".part") || !paths.Add(file.Destination + ".part.validator"))
                throw Missing(file.Destination);
        }

        var failedDestinations = allowManualFallback != null ? new ConcurrentBag<string>() : null;
        var failedManual = allowManualFallback != null ? new ConcurrentBag<CurseForgeManualFile>() : null;
        int done = 0;
        status?.Invoke(string.Format(L10n.T(key), 0, plan.Count));
        using var gate = new SemaphoreSlim(6);
        await Task.WhenAll(plan.Select(async file =>
        {
            await gate.WaitAsync(ct);
            try
            {
                Exception? lastMirrorError = null;
                bool verified = false;
                foreach (var url in file.Urls)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        await ResilientDownloadService.DownloadFileAsync([url], file.Destination, ct: ct, maxRounds: 2);
                        await using var stream = File.OpenRead(file.Destination);
                        if ((file.Size.HasValue && file.Size.Value != stream.Length) || stream.Length == 0)
                            throw Missing(file.Destination);
                        if (file.Sha512 != null || file.Sha1 != null)
                        {
                            var digest = file.Sha512 != null
                                ? await SHA512.HashDataAsync(stream, ct)
                                : await SHA1.HashDataAsync(stream, ct);
                            if (!Convert.ToHexString(digest).Equals(file.Sha512 ?? file.Sha1, StringComparison.OrdinalIgnoreCase))
                                throw Missing(file.Destination);
                        }
                        verified = true;
                        break;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception mirrorEx)
                    {
                        lastMirrorError = mirrorEx;
                        DeleteArtifactTempFiles(file.Destination);
                        LauncherLog.Warn($"[PackInstall] Mirror failed for '{file.RelativePath}' ({url}): {mirrorEx.Message}");
                    }
                }
                if (!verified)
                    throw lastMirrorError ?? Missing(file.Destination);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (allowManualFallback != null && file.ManualFallback != null)
            {
                LauncherLog.Warn($"[PackInstall] Direct download unavailable for '{file.ManualFallback.FileName}': {ex.Message}");
                failedDestinations!.Add(file.Destination);
                failedManual!.Add(file.ManualFallback);
                DeleteArtifactTempFiles(file.Destination);
            }
            finally
            {
                status?.Invoke(string.Format(L10n.T(key), Interlocked.Increment(ref done), plan.Count));
                gate.Release();
            }
        }));

        if (allowManualFallback != null && failedManual != null)
        {
            allowManualFallback.AddRange(failedManual);
            return new HashSet<string>(failedDestinations!, StringComparer.OrdinalIgnoreCase);
        }
        return null;
    }

    private static void DeleteArtifactTempFiles(string destination)
    {
        foreach (var candidate in new[] { destination, destination + ".part", destination + ".part.validator" })
        {
            try
            {
                if (File.Exists(candidate)) File.Delete(candidate);
            }
            catch (IOException ex)
            {
                LauncherLog.Warn($"[PackInstall] Cleanup failed for '{candidate}': {ex.Message}");
            }
            catch (UnauthorizedAccessException ex)
            {
                LauncherLog.Warn($"[PackInstall] Cleanup failed for '{candidate}': {ex.Message}");
            }
        }
    }
}

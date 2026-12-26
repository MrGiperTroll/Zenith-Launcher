using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.Services.Instances;

namespace ZenithLauncher.Services.Catalog;

internal sealed class ModpackTrackedFiles
{
    public string Version { get; set; } = string.Empty;
    public List<string> Files { get; set; } = new();
}

public sealed record ModpackUpdateInfo(
    string VersionId,
    string VersionName,
    string FileName,
    string DownloadUrl,
    ContentSource Source,
    DateTime DatePublished,
    string? ExpectedSha512 = null,
    string? ExpectedSha1 = null);

public sealed record ModpackUpdateResult(
    bool Success,
    string NewVersion,
    int UpdatedFiles,
    int RemovedFiles,
    string? BackupDir = null,
    string? Error = null);

/// <summary>
/// Checks for newer releases of installed Modrinth/CurseForge modpacks and performs
/// safe in-place updates preserving worlds, options, servers, and manually added mods.
/// </summary>
public static class ModpackUpdateService
{
    internal const string TrackingFileName = ".zenith-modpack-files.json";

    private static readonly HashSet<string> ProtectedTopLevelEntries = new(StringComparer.OrdinalIgnoreCase)
    {
        "saves",
        "screenshots",
        "logs",
        "crash-reports",
        "natives",
        "options.txt",
        "optionsof.txt",
        "servers.dat",
        "servers.dat_old",
        "usercache.json",
        "instance.json",
        "icon.png",
        "icon.jpg",
        "icon.jpeg",
        "icon.webp",
        "icon.ico",
        ".zenith_backups",
        ".zenith-installed.json",
        TrackingFileName
    };

    internal static void SaveTrackedFiles(string instancePath, string version, IEnumerable<string> relativePaths)
    {
        var normalized = relativePaths
            .Select(p => p.Replace('\\', '/').TrimStart('/'))
            .Where(p => !string.IsNullOrWhiteSpace(p) && !IsProtectedRelativePath(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var data = new ModpackTrackedFiles { Version = version ?? string.Empty, Files = normalized };
        var json = JsonSerializer.Serialize(data, LauncherJsonContext.Default.ModpackTrackedFiles);
        AtomicFileWriter.WriteAllText(Path.Combine(instancePath, TrackingFileName), json);
    }

    internal static ModpackTrackedFiles? LoadTrackedFiles(string instancePath)
    {
        var path = Path.Combine(instancePath, TrackingFileName);
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), LauncherJsonContext.Default.ModpackTrackedFiles);
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[ModpackUpdate] Failed reading '{path}': {ex.Message}");
            return null;
        }
    }

    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    internal static List<string> EnumerateRelativeFiles(string rootDir)
    {
        var result = new List<string>();
        if (!Directory.Exists(rootDir)) return result;
        foreach (var file in EnumerateNonReparseFiles(rootDir))
        {
            var rel = Path.GetRelativePath(rootDir, file).Replace('\\', '/');
            if (!IsProtectedRelativePath(rel))
                result.Add(rel);
        }
        return result;
    }

    private static IEnumerable<string> EnumerateNonReparseFiles(string rootDir, CancellationToken ct = default)
    {
        if (!Directory.Exists(rootDir))
            yield break;

        if ((File.GetAttributes(rootDir) & FileAttributes.ReparsePoint) != 0)
            yield break;

        var stack = new Stack<string>();
        stack.Push(rootDir);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                ct.ThrowIfCancellationRequested();
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    continue;
                yield return file;
            }
            foreach (var subDir in Directory.EnumerateDirectories(dir))
            {
                ct.ThrowIfCancellationRequested();
                if ((File.GetAttributes(subDir) & FileAttributes.ReparsePoint) != 0)
                    continue;
                stack.Push(subDir);
            }
        }
    }

    internal static bool IsProtectedRelativePath(string relativePath)
    {
        var norm = relativePath.Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrWhiteSpace(norm)) return true;
        var sep = norm.IndexOf('/');
        var top = sep >= 0 ? norm[..sep] : norm;
        return ProtectedTopLevelEntries.Contains(top);
    }

    public static async Task<ModpackUpdateInfo?> CheckForUpdateAsync(
        InstanceModel instance,
        string? curseForgeApiKey = null,
        CancellationToken ct = default)
    {
        if (instance == null || !instance.HasModpackIdentity)
            return null;

        List<ModrinthProjectVersion> versions = instance.ModpackSource == ContentSource.CurseForge
            ? await CurseForgeApiService.GetProjectVersionsAsync(instance.ModpackId, curseForgeApiKey, ct).ConfigureAwait(false)
            : await ModrinthApiService.GetProjectVersionsAsync(instance.ModpackId, cancellationToken: ct).ConfigureAwait(false);

        if (versions.Count == 0)
            return null;

        var candidates = versions
            .Where(v => v.Files.Any(f => IsHttpsUrl(f.Url)))
            .ToList();
        if (candidates.Count == 0)
            return null;

        var current = (instance.ModpackVersion ?? string.Empty).Trim();
        bool currentIsPrerelease =
            current.Contains("alpha", StringComparison.OrdinalIgnoreCase) ||
            current.Contains("beta", StringComparison.OrdinalIgnoreCase) ||
            current.Contains("-rc", StringComparison.OrdinalIgnoreCase);
        if (!currentIsPrerelease && candidates.Any(v => string.Equals(v.VersionType, "release", StringComparison.OrdinalIgnoreCase)))
        {
            candidates = candidates
                .Where(v => string.Equals(v.VersionType, "release", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        ModrinthProjectVersion? latest = null;
        string candidateVer = string.Empty;
        foreach (var candidate in candidates.OrderByDescending(v => v.DatePublished))
        {
            var verText = !string.IsNullOrWhiteSpace(candidate.VersionNumber) ? candidate.VersionNumber.Trim() : candidate.Name.Trim();
            if (!string.IsNullOrWhiteSpace(current) && IsDowngradeVersion(verText, current))
                continue;
            latest = candidate;
            candidateVer = verText;
            break;
        }
        if (latest == null)
            return null;

        if (!string.IsNullOrWhiteSpace(current) &&
            (string.Equals(current, candidateVer, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(current, latest.Id, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(current, latest.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var primary = latest.Files.FirstOrDefault(f => f.IsPrimary && IsHttpsUrl(f.Url))
            ?? latest.Files.First(f => IsHttpsUrl(f.Url));
        return new ModpackUpdateInfo(
            latest.Id,
            string.IsNullOrWhiteSpace(candidateVer) ? latest.Id : candidateVer,
            primary.Filename,
            primary.Url,
            instance.ModpackSource!.Value,
            latest.DatePublished,
            primary.Sha512,
            primary.Sha1);
    }

    internal static bool IsDowngradeVersion(string? candidateVer, string? currentVer)
    {
        if (!TryParseSemVerLike(candidateVer, out var cand, out var candPre) ||
            !TryParseSemVerLike(currentVer, out var curr, out var currPre))
            return false;

        var maxLen = Math.Max(cand.Length, curr.Length);
        for (var i = 0; i < maxLen; i++)
        {
            var c = i < cand.Length ? cand[i] : 0;
            var cur = i < curr.Length ? curr[i] : 0;
            if (c != cur)
                return c < cur;
        }
        if (candPre == currPre) return false;
        if (candPre) return true; // 1.0.0-beta < 1.0.0
        return false;
    }

    private static bool TryParseSemVerLike(string? raw, out int[] parts, out bool isPrerelease)
    {
        parts = Array.Empty<int>();
        isPrerelease = false;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim().TrimStart('v', 'V');
        var plusIdx = trimmed.IndexOf('+');
        if (plusIdx >= 0) trimmed = trimmed[..plusIdx];
        var dashIdx = trimmed.IndexOf('-');
        if (dashIdx >= 0)
        {
            isPrerelease = dashIdx + 1 < trimmed.Length;
            trimmed = trimmed[..dashIdx];
        }
        if (trimmed.Length == 0)
            return false;

        var tokens = trimmed.Split('.');
        if (tokens.Length is < 1 or > 5)
            return false;

        var parsed = new int[tokens.Length];
        for (var i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].Length == 0 || !int.TryParse(tokens[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out parsed[i]))
                return false;
        }
        parts = parsed;
        return true;
    }

    private static bool IsHttpsUrl(string? url) =>
        NetworkUrlSafety.IsSafePublicHttpsUrl(url, out _, allowLoopback: false);

    private static string SanitizeArchiveFileName(string? fileName)
    {
        var raw = Path.GetFileName(string.IsNullOrWhiteSpace(fileName) ? "pack.zip" : fileName.Trim());
        if (string.IsNullOrWhiteSpace(raw) || raw.Contains(':') || raw.EndsWith('.') || raw.EndsWith(' ') ||
            raw.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || WindowsPathSafety.IsWindowsReservedName(raw))
            return "pack.zip";

        return raw;
    }

    public static async Task<ModpackUpdateResult> ApplyUpdateAsync(
        IInstanceService instanceService,
        InstanceModel instance,
        ModpackUpdateInfo update,
        string? curseForgeApiKey = null,
        Action<string>? status = null,
        CancellationToken ct = default)
    {
        if (!IsHttpsUrl(update.DownloadUrl))
            return new ModpackUpdateResult(false, instance.ModpackVersion, 0, 0, Error: "Only https:// download URLs are allowed.");

        var tempDir = Path.Combine(ZenithPaths.StagingParentFor(instance.Path), $".mpupdate-{Guid.NewGuid():N}");
        var zipPath = Path.Combine(tempDir, SanitizeArchiveFileName(update.FileName));
        var extractDir = Path.Combine(tempDir, "extracted");
        var stagedDir = Path.Combine(tempDir, "staged");
        Directory.CreateDirectory(tempDir);

        try
        {
            status?.Invoke(string.Format(L10n.T("mp_downloading"), update.FileName));
            await ResilientDownloadService.DownloadFileAsync([update.DownloadUrl], zipPath, ct: ct, maxRounds: 2).ConfigureAwait(false);
            if (!CatalogDownloadHelper.VerifyExpectedDigest(zipPath, update.ExpectedSha512, update.ExpectedSha1))
            {
                try { File.Delete(zipPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    LauncherLog.Warn($"[ModpackUpdate] Failed removing unverified archive '{zipPath}': {ex.Message}");
                }
                return new ModpackUpdateResult(false, instance.ModpackVersion, 0, 0, Error: $"Checksum verification failed for '{update.FileName}'.");
            }
            ZipHelper.SafeExtractZip(zipPath, extractDir, overwriteFiles: true);
            return await ApplyExtractedArchiveAsync(instanceService, instance, extractDir, stagedDir, update.VersionName, curseForgeApiKey, status, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            LauncherLog.Error($"[ModpackUpdate] Failed updating '{instance.Name}'", ex);
            return new ModpackUpdateResult(false, instance.ModpackVersion, 0, 0, Error: ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LauncherLog.Warn($"[ModpackUpdate] Temp cleanup failed: {ex.Message}");
            }
        }
    }

    internal static async Task<ModpackUpdateResult> ApplyExtractedArchiveAsync(
        IInstanceService instanceService,
        InstanceModel instance,
        string extractDir,
        string stagedDir,
        string newPackVersion,
        string? curseForgeApiKey = null,
        Action<string>? status = null,
        CancellationToken ct = default,
        Func<IEnumerable<long>, string?, CancellationToken, Task<List<CurseForgeFileInfo>>>? cfResolve = null,
        Func<IEnumerable<long>, string?, CancellationToken, Task<Dictionary<long, CurseForgeModSummary>>>? cfResolveMods = null)
    {
        using var usage = instanceService.BeginProfileUse(instance, editing: true);
        using var mutation = instanceService.BeginExternalMutationScope();
        Directory.CreateDirectory(stagedDir);

        var mrIndex = Path.Combine(extractDir, "modrinth.index.json");
        if (!File.Exists(mrIndex))
            mrIndex = Directory.GetFiles(extractDir, "modrinth.index.json", SearchOption.AllDirectories).FirstOrDefault() ?? "";
        var cfManifest = Path.Combine(extractDir, "manifest.json");
        if (!File.Exists(cfManifest))
            cfManifest = Directory.GetFiles(extractDir, "manifest.json", SearchOption.AllDirectories).FirstOrDefault() ?? "";

        string newMcVer = instance.Version;
        string newLoader = instance.LoaderType;
        string newLoaderVer = instance.LoaderVersion;
        IReadOnlyList<string> downloadedRelPaths;

        if (File.Exists(mrIndex))
        {
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(mrIndex, ct).ConfigureAwait(false));
            var root = doc.RootElement;
            if (root.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Object)
            {
                if (deps.TryGetProperty("minecraft", out var mv) && mv.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(mv.GetString()))
                    newMcVer = mv.GetString()!;
                if (deps.TryGetProperty("fabric-loader", out var fl) && fl.ValueKind == JsonValueKind.String) { newLoader = "Fabric"; newLoaderVer = fl.GetString() ?? ""; }
                else if (deps.TryGetProperty("quilt-loader", out var ql) && ql.ValueKind == JsonValueKind.String) { newLoader = "Quilt"; newLoaderVer = ql.GetString() ?? ""; }
                else if (deps.TryGetProperty("forge", out var fg) && fg.ValueKind == JsonValueKind.String) { newLoader = "Forge"; newLoaderVer = fg.GetString() ?? ""; }
                else if (deps.TryGetProperty("neoforge", out var nf) && nf.ValueKind == JsonValueKind.String) { newLoader = "NeoForge"; newLoaderVer = nf.GetString() ?? ""; }
                else { newLoader = "Vanilla"; newLoaderVer = ""; }
            }

            var baseDir = Path.GetDirectoryName(mrIndex) ?? extractDir;
            CopyOverridesExcludingProtected(Path.Combine(baseDir, "overrides"), stagedDir, ct);
            CopyOverridesExcludingProtected(Path.Combine(baseDir, "client-overrides"), stagedDir, ct);
            downloadedRelPaths = await RequiredPackFiles.ModrinthAsync(root, stagedDir, ct, status, packName: instance.Name).ConfigureAwait(false);
        }
        else if (File.Exists(cfManifest))
        {
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(cfManifest, ct).ConfigureAwait(false));
            var root = doc.RootElement;
            if (root.TryGetProperty("minecraft", out var mc) && mc.ValueKind == JsonValueKind.Object)
            {
                if (mc.TryGetProperty("version", out var mv) && mv.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(mv.GetString()))
                    newMcVer = mv.GetString()!;
                if (mc.TryGetProperty("modLoaders", out var mlList) && mlList.ValueKind == JsonValueKind.Array && mlList.GetArrayLength() > 0)
                {
                    var prim = mlList.EnumerateArray().FirstOrDefault(l => l.TryGetProperty("primary", out var p) && p.ValueKind == JsonValueKind.True);
                    if (prim.ValueKind == JsonValueKind.Undefined) prim = mlList.EnumerateArray().First();
                    var idStr = prim.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() ?? "" : "";
                    if (idStr.StartsWith("fabric-", StringComparison.OrdinalIgnoreCase)) { newLoader = "Fabric"; newLoaderVer = idStr[7..]; }
                    else if (idStr.StartsWith("quilt-", StringComparison.OrdinalIgnoreCase)) { newLoader = "Quilt"; newLoaderVer = idStr[6..]; }
                    else if (idStr.StartsWith("neoforge-", StringComparison.OrdinalIgnoreCase)) { newLoader = "NeoForge"; newLoaderVer = idStr[9..]; }
                    else if (idStr.StartsWith("forge-", StringComparison.OrdinalIgnoreCase)) { newLoader = "Forge"; newLoaderVer = idStr[6..]; }
                    else { newLoader = "Vanilla"; newLoaderVer = ""; }
                }
                else
                {
                    newLoader = "Vanilla";
                    newLoaderVer = "";
                }
            }

            var baseDir = Path.GetDirectoryName(cfManifest) ?? extractDir;
            var ovName = root.TryGetProperty("overrides", out var ovEl) && ovEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(ovEl.GetString())
                ? ovEl.GetString()! : "overrides";
            CopyOverridesExcludingProtected(RequiredPackFiles.Under(baseDir, ovName), stagedDir, ct);
            downloadedRelPaths = await RequiredPackFiles.CurseForgeAsync(
                root, stagedDir, curseForgeApiKey, ct, status, resolve: cfResolve, resolveMods: cfResolveMods, packName: instance.Name, skipWorlds: true).ConfigureAwait(false);
        }
        else
        {
            throw new InvalidDataException(L10n.T("mp_invalid_modpack"));
        }

        var stagedFiles = EnumerateRelativeFiles(stagedDir)
            .Concat(downloadedRelPaths.Select(p => p.Replace('\\', '/').TrimStart('/')))
            .Where(p => !IsProtectedRelativePath(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var newFileSet = new HashSet<string>(stagedFiles, StringComparer.OrdinalIgnoreCase);

        var previousTracked = LoadTrackedFiles(instance.Path);
        var toRemove = previousTracked?.Files
            .Where(p => !IsProtectedRelativePath(p) && !newFileSet.Contains(p))
            .ToList() ?? new List<string>();

        var backupDir = Path.Combine(
            instance.Path,
            ".zenith_backups",
            "modpack",
            $"{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}"[..26]);
        var trackingPath = Path.Combine(instance.Path, TrackingFileName);
        var hadTrackingFile = File.Exists(trackingPath);
        byte[]? prevTrackingBytes = hadTrackingFile ? await File.ReadAllBytesAsync(trackingPath, ct).ConfigureAwait(false) : null;
        var undo = new Stack<Func<Task>>();
        var prevMeta = (instance.Version, instance.LoaderType, instance.LoaderVersion, instance.ModpackVersion);
        int removedCount = 0;
        int updatedCount = 0;

        try
        {
            foreach (var rel in toRemove)
            {
                ct.ThrowIfCancellationRequested();
                var livePath = RequiredPackFiles.Under(instance.Path, rel);
                if (!File.Exists(livePath)) continue;
                var backupPath = RequiredPackFiles.Under(backupDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                File.Move(livePath, backupPath);
                undo.Push(() =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(livePath)!);
                    if (File.Exists(backupPath)) File.Move(backupPath, livePath, overwrite: true);
                    return Task.CompletedTask;
                });
                removedCount++;
            }

            foreach (var rel in stagedFiles)
            {
                ct.ThrowIfCancellationRequested();
                var stagedPath = RequiredPackFiles.Under(stagedDir, rel);
                if (!File.Exists(stagedPath)) continue;
                var livePath = RequiredPackFiles.Under(instance.Path, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(livePath)!);

                if (File.Exists(livePath))
                {
                    var backupPath = RequiredPackFiles.Under(backupDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                    File.Move(livePath, backupPath, overwrite: true);
                    // Register rollback immediately after moving livePath aside so a failed second move restores it.
                    undo.Push(() =>
                    {
                        if (File.Exists(backupPath))
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(livePath)!);
                            File.Move(backupPath, livePath, overwrite: true);
                        }
                        return Task.CompletedTask;
                    });
                    File.Move(stagedPath, livePath);
                }
                else
                {
                    File.Move(stagedPath, livePath);
                    undo.Push(() =>
                    {
                        if (File.Exists(livePath)) File.Delete(livePath);
                        return Task.CompletedTask;
                    });
                }
                updatedCount++;
            }

            SaveTrackedFiles(instance.Path, newPackVersion, stagedFiles);
            undo.Push(() =>
            {
                if (hadTrackingFile && prevTrackingBytes != null)
                    AtomicFileWriter.WriteAllText(trackingPath, System.Text.Encoding.UTF8.GetString(prevTrackingBytes));
                else if (File.Exists(trackingPath))
                    File.Delete(trackingPath);
                return Task.CompletedTask;
            });

            await RunOnUiThreadAsync(() =>
                (instance.Version, instance.LoaderType, instance.LoaderVersion, instance.ModpackVersion) =
                    (newMcVer, newLoader, newLoaderVer, newPackVersion)).ConfigureAwait(false);
            undo.Push(async () =>
            {
                await RunOnUiThreadAsync(() =>
                    (instance.Version, instance.LoaderType, instance.LoaderVersion, instance.ModpackVersion) = prevMeta)
                    .ConfigureAwait(false);
                instanceService.SaveInstance(instance);
            });
            instanceService.SaveInstance(instance);
            return new ModpackUpdateResult(true, newPackVersion, updatedCount, removedCount, Directory.Exists(backupDir) ? backupDir : null);
        }
        catch (Exception ex)
        {
            var rollbackErrors = new List<string>();
            while (undo.TryPop(out var restore))
            {
                try { await restore().ConfigureAwait(false); }
                catch (Exception rbEx)
                {
                    LauncherLog.Error($"[ModpackUpdate] Rollback step failed: {rbEx.Message}");
                    rollbackErrors.Add(rbEx.Message);
                }
            }
            if (ex is OperationCanceledException) throw;
            var errorMsg = rollbackErrors.Count > 0 && Directory.Exists(backupDir)
                ? $"{ex.Message} (Rollback incomplete; backup at: {backupDir})"
                : ex.Message;
            return new ModpackUpdateResult(false, prevMeta.ModpackVersion, 0, 0, Directory.Exists(backupDir) ? backupDir : null, Error: errorMsg);
        }
    }

    private static Task RunOnUiThreadAsync(Action action)
    {
        if (Avalonia.Application.Current == null || Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }
        return Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(action).GetTask();
    }

    private static void CopyOverridesExcludingProtected(string sourceDir, string destDir, CancellationToken ct)
    {
        if (!Directory.Exists(sourceDir)) return;
        foreach (var file in EnumerateNonReparseFiles(sourceDir, ct))
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(sourceDir, file).Replace('\\', '/');
            if (IsProtectedRelativePath(rel)) continue;
            var dest = RequiredPackFiles.Under(destDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }
    }
}

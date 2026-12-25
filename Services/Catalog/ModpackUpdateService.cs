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
    DateTime DatePublished);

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

    internal static List<string> EnumerateRelativeFiles(string rootDir)
    {
        var result = new List<string>();
        if (!Directory.Exists(rootDir)) return result;
        foreach (var file in Directory.GetFiles(rootDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(rootDir, file).Replace('\\', '/');
            if (!IsProtectedRelativePath(rel))
                result.Add(rel);
        }
        return result;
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
            .Where(v => v.Files.Any(f => !string.IsNullOrWhiteSpace(f.Url)))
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

        var latest = candidates
            .OrderByDescending(v => v.DatePublished)
            .FirstOrDefault();
        if (latest == null)
            return null;

        var candidateVer = !string.IsNullOrWhiteSpace(latest.VersionNumber) ? latest.VersionNumber.Trim() : latest.Name.Trim();
        if (!string.IsNullOrWhiteSpace(current) &&
            (string.Equals(current, candidateVer, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(current, latest.Id, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(current, latest.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var primary = latest.Files.FirstOrDefault(f => f.IsPrimary) ?? latest.Files.First();
        return new ModpackUpdateInfo(
            latest.Id,
            string.IsNullOrWhiteSpace(candidateVer) ? latest.Id : candidateVer,
            primary.Filename,
            primary.Url,
            instance.ModpackSource!.Value,
            latest.DatePublished);
    }

    public static async Task<ModpackUpdateResult> ApplyUpdateAsync(
        IInstanceService instanceService,
        InstanceModel instance,
        ModpackUpdateInfo update,
        string? curseForgeApiKey = null,
        Action<string>? status = null,
        CancellationToken ct = default)
    {
        var tempDir = Path.Combine(ZenithPaths.StagingParentFor(instance.Path), $".mpupdate-{Guid.NewGuid():N}");
        var zipPath = Path.Combine(tempDir, Path.GetFileName(string.IsNullOrWhiteSpace(update.FileName) ? "pack.zip" : update.FileName));
        var extractDir = Path.Combine(tempDir, "extracted");
        var stagedDir = Path.Combine(tempDir, "staged");
        Directory.CreateDirectory(tempDir);

        try
        {
            status?.Invoke(string.Format(L10n.T("mp_downloading"), update.FileName));
            await ResilientDownloadService.DownloadFileAsync([update.DownloadUrl], zipPath, ct: ct, maxRounds: 2).ConfigureAwait(false);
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
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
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
        var undo = new Stack<Action>();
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
                    File.Move(stagedPath, livePath);
                    undo.Push(() =>
                    {
                        if (File.Exists(livePath)) File.Delete(livePath);
                        if (File.Exists(backupPath)) File.Move(backupPath, livePath, overwrite: true);
                    });
                }
                else
                {
                    File.Move(stagedPath, livePath);
                    undo.Push(() => { if (File.Exists(livePath)) File.Delete(livePath); });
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
            });

            await RunOnUiThreadAsync(() =>
                (instance.Version, instance.LoaderType, instance.LoaderVersion, instance.ModpackVersion) =
                    (newMcVer, newLoader, newLoaderVer, newPackVersion)).ConfigureAwait(false);
            undo.Push(() =>
            {
                RunOnUiThreadSync(() =>
                    (instance.Version, instance.LoaderType, instance.LoaderVersion, instance.ModpackVersion) = prevMeta);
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
                try { restore(); }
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

    private static void RunOnUiThreadSync(Action action)
    {
        if (Avalonia.Application.Current == null || Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            action();
            return;
        }
        Avalonia.Threading.Dispatcher.UIThread.Post(action);
    }

    private static void CopyOverridesExcludingProtected(string sourceDir, string destDir, CancellationToken ct)
    {
        if (!Directory.Exists(sourceDir)) return;
        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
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

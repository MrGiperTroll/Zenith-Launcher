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
    [System.Text.Json.Serialization.JsonRequired]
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

    internal static void SaveTrackedFiles(string instancePath, string version, IEnumerable<string> relativePaths) =>
        AtomicFileWriter.WriteAllText(Path.Combine(instancePath, TrackingFileName), TrackingJson(version, relativePaths));

    private static string TrackingJson(string version, IEnumerable<string> relativePaths)
    {
        var normalized = relativePaths
            .Select(p => p.Replace('\\', '/').TrimStart('/'))
            .Where(p => !string.IsNullOrWhiteSpace(p) && !IsProtectedRelativePath(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var data = new ModpackTrackedFiles { Version = version ?? string.Empty, Files = normalized };
        return JsonSerializer.Serialize(data, LauncherJsonContext.Default.ModpackTrackedFiles);
    }

    internal static ModpackTrackedFiles? LoadTrackedFiles(string instancePath)
    {
        var path = Path.Combine(instancePath, TrackingFileName);
        if (!File.Exists(path)) return null;
        var data = JsonSerializer.Deserialize(File.ReadAllText(path), LauncherJsonContext.Default.ModpackTrackedFiles);
        if (data?.Files == null || data.Files.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException($"Invalid pack ownership registry: '{path}'.");
        return data;
    }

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
            ? await CurseForgeApiService.GetProjectVersionsAsync(instance.ModpackId, curseForgeApiKey, ct, throwOnFailure: true).ConfigureAwait(false)
            : await ModrinthApiService.GetProjectVersionsAsync(instance.ModpackId, cancellationToken: ct, throwOnFailure: true).ConfigureAwait(false);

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
        if (candPre.Length == 0 || currPre.Length == 0)
            return candPre.Length != 0 && currPre.Length == 0;
        for (int i = 0; i < Math.Min(candPre.Length, currPre.Length); i++)
        {
            var left = candPre[i];
            var right = currPre[i];
            bool ln = left.All(char.IsAsciiDigit), rn = right.All(char.IsAsciiDigit);
            if (ln != rn) return ln;
            // Numeric identifiers have no size limit and no leading zeroes.
            if (ln && left.Length != right.Length) return left.Length < right.Length;
            int order = string.CompareOrdinal(left, right);
            if (order != 0) return order < 0;
        }
        return candPre.Length < currPre.Length;
    }

    private static bool TryParseSemVerLike(string? raw, out int[] parts, out string[] prerelease)
    {
        parts = Array.Empty<int>();
        prerelease = [];
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim().TrimStart('v', 'V');
        var plusIdx = trimmed.IndexOf('+');
        if (plusIdx >= 0) trimmed = trimmed[..plusIdx];
        var dashIdx = trimmed.IndexOf('-');
        if (dashIdx >= 0)
        {
            prerelease = trimmed[(dashIdx + 1)..].Split('.');
            if (prerelease.Any(id => id.Length == 0 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') ||
                                     (id.Length > 1 && id[0] == '0' && id.All(char.IsAsciiDigit))))
                return false;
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

        string? backupDir = null;
        var previousVersion = instance.ModpackVersion;
        try
        {
            var owned = new HashSet<string>(previousTracked?.Files ?? [], StringComparer.OrdinalIgnoreCase);
            var after = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var rel in toRemove) after[rel] = null;
            foreach (var rel in stagedFiles)
            {
                ct.ThrowIfCancellationRequested();
                var live = RequiredPackFiles.Under(instance.Path, rel);
                // A matching filename alone does not establish pack ownership.
                // Even identical bytes remain user-owned; taking ownership could
                // remove a manually managed file in the following pack update.
                if ((!owned.Contains(rel) && Path.Exists(live)) ||
                    (rel.StartsWith("mods/", StringComparison.OrdinalIgnoreCase) && Path.Exists(live + ".disabled")))
                    throw new IOException(L10n.T("cp_duplicate") + ": " + live);
                after[rel] = PackUpdateJournal.Hash(RequiredPackFiles.Under(stagedDir, rel));
            }
            var tracking = TrackingJson(newPackVersion, stagedFiles);
            after[TrackingFileName] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(tracking)));
            backupDir = PackUpdateJournal.Prepare(instance, after, ct);
            int removed = 0;
            foreach (var rel in toRemove)
            {
                ct.ThrowIfCancellationRequested();
                var live = RequiredPackFiles.Under(instance.Path, rel);
                if (File.Exists(live)) { File.Delete(live); removed++; }
            }
            foreach (var rel in stagedFiles)
            {
                ct.ThrowIfCancellationRequested();
                var live = RequiredPackFiles.Under(instance.Path, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(live)!);
                File.Move(RequiredPackFiles.Under(stagedDir, rel), live, true);
            }
            ct.ThrowIfCancellationRequested();
            AtomicFileWriter.WriteAllText(Path.Combine(instance.Path, TrackingFileName), tracking);
            await RunOnUiThreadAsync(() =>
                (instance.Version, instance.LoaderType, instance.LoaderVersion, instance.ModpackVersion) =
                    (newMcVer, newLoader, newLoaderVer, newPackVersion)).ConfigureAwait(false);
            instanceService.SaveInstance(instance);
            PackUpdateJournal.Complete(instance);
            return new(true, newPackVersion, stagedFiles.Count, removed, Directory.Exists(backupDir) ? backupDir : null);
        }
        catch (Exception failure)
        {
            if (backupDir != null)
            {
                try { await PackUpdateJournal.RecoverAsync(instanceService, instance, RunOnUiThreadAsync).ConfigureAwait(false); }
                catch (Exception rollback)
                {
                    LauncherLog.Error($"Modpack rollback incomplete; backups at {backupDir}", rollback);
                    return new(false, previousVersion, 0, 0, backupDir,
                        $"{failure.Message} (Rollback incomplete: {rollback.Message}; backup: {backupDir})");
                }
            }
            if (failure is OperationCanceledException) throw;
            return new(false, previousVersion, 0, 0, backupDir, failure.Message);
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

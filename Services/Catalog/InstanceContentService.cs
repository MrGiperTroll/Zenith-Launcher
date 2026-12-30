using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.ViewModels.Dialogs;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.Services.Catalog;

/// <summary>
/// Stateless helpers for "Add to Instance" version resolution, compatibility checks,
/// NBT world discovery, project artifact downloading, and installed-file matching.
/// </summary>
public static class InstanceContentService
{
    public sealed record ScannedWorldInfo(
        string FolderName,
        string DisplayName,
        string WorldDir,
        string MetaSummary,
        bool IsInstalled);

    public static Task<List<AddVersionOption>> FetchAddVersionOptionsAsync(
        ModrinthProjectItemViewModel project,
        Func<string>? getCurseForgeApiKey,
        CancellationToken ct) =>
        FetchAddVersionOptionsAsync(CatalogFirstPageCache.Snapshot(project), getCurseForgeApiKey, ct);

    internal static async Task<List<AddVersionOption>> FetchAddVersionOptionsAsync(
        CatalogHit project,
        Func<string>? getCurseForgeApiKey,
        CancellationToken ct, ContentProviders? providers = null)
    {
        var fetched = new List<AddVersionOption>();
        if (project.Source == ContentSource.CurseForge)
        {
            var apiKey = getCurseForgeApiKey?.Invoke() ?? "";
            var cfFiles = await CurseForgeApiService.GetProjectFilesAsync(project.ProjectId, apiKey, ct);
            foreach (var f in cfFiles.Take(25))
            {
                var cleanGvs = f.GameVersions
                    .Where(v => !string.IsNullOrWhiteSpace(v) &&
                                !v.TrimStart('.').Equals("minecraft", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                var gv = string.Join(", ", cleanGvs.Take(4));
                fetched.Add(new AddVersionOption(
                    f.FileId.ToString(),
                    f.DisplayName,
                    gv,
                    f.FileName,
                    f.DownloadUrl,
                    cleanGvs,
                    Array.Empty<string>(),
                    IsAuto: false,
                    Dependencies: f.Dependencies,
                    Sha1: f.Sha1));
            }
        }
        else
        {
            var versions = project.Source == ContentSource.Plugin
                ? await (providers ?? throw new OperationCanceledException()).VersionsAsync(project, ct)
                : await ModrinthApiService.GetProjectVersionsAsync(project.ProjectId, cancellationToken: ct);
            ct.ThrowIfCancellationRequested();
            foreach (var v in versions.Take(30))
            {
                var pf = v.Files.FirstOrDefault(f => f.IsPrimary) ?? v.Files.FirstOrDefault();
                if (pf == null || string.IsNullOrWhiteSpace(pf.Url)) continue;
                var cleanGvs = v.GameVersions
                    .Where(g => !string.IsNullOrWhiteSpace(g) &&
                                !g.TrimStart('.').Equals("minecraft", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                var cleanLoaders = v.Loaders
                    .Where(l => !string.IsNullOrWhiteSpace(l) &&
                                !l.TrimStart('.').Equals("minecraft", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                var gv = string.Join(", ", cleanGvs.Take(3));
                var ld = string.Join(", ", cleanLoaders.Take(2));
                var sub = !string.IsNullOrWhiteSpace(gv) && !string.IsNullOrWhiteSpace(ld)
                    ? $"{gv} • {ld}"
                    : (!string.IsNullOrWhiteSpace(gv) ? gv : ld);
                var label = !string.IsNullOrWhiteSpace(v.VersionNumber) ? v.VersionNumber : v.Name;
                fetched.Add(new AddVersionOption(
                    v.Id,
                    label,
                    sub,
                    pf.Filename,
                    pf.Url,
                    cleanGvs,
                    cleanLoaders,
                    IsAuto: false,
                    Dependencies: v.Dependencies,
                    Sha512: pf.Sha512,
                    Sha1: pf.Sha1));
            }
        }
        return fetched;
    }

    internal static AddVersionOption ToAddVersionOption(ModrinthProjectVersion version)
    {
        var file = version.Files.FirstOrDefault(f => f.IsPrimary) ?? version.Files.FirstOrDefault();
        return new AddVersionOption(version.Id,
            string.IsNullOrWhiteSpace(version.VersionNumber) ? version.Name : version.VersionNumber,
            string.Join(", ", version.GameVersions.Concat(version.Loaders)),
            file?.Filename ?? "", file?.Url ?? "", version.GameVersions, version.Loaders,
            Dependencies: version.Dependencies, Sha512: file?.Sha512, Sha1: file?.Sha1);
    }

    public static bool IsInstanceCompatible(
        InstanceModel inst,
        ModrinthProjectItemViewModel project,
        AddVersionOption? selectedAddVersion,
        string? selectedProjectType) =>
        IsInstanceCompatible(inst, CatalogFirstPageCache.Snapshot(project), selectedAddVersion, selectedProjectType);

    internal static bool IsInstanceCompatible(
        InstanceModel inst,
        CatalogHit project,
        AddVersionOption? selectedAddVersion,
        string? selectedProjectType)
    {
        var mcVer = (inst.Version ?? "").Trim();
        var verPool = selectedAddVersion is { IsAuto: false, GameVersions.Length: > 0 }
            ? selectedAddVersion.GameVersions
            : project.GameVersions;

        bool verOk = verPool == null || verPool.Length == 0 || string.IsNullOrEmpty(mcVer) ||
                     verPool.Any(v => v.Equals(mcVer, StringComparison.OrdinalIgnoreCase));
        if (!verOk) return false;

        var resolvedType = string.IsNullOrWhiteSpace(project.ProjectType) ? selectedProjectType : project.ProjectType;
        var typeLower = (resolvedType ?? "").ToLowerInvariant();
        if (typeLower is "mod" or "modpack")
        {
            var loaderPool = selectedAddVersion is { IsAuto: false, Loaders.Length: > 0 }
                ? selectedAddVersion.Loaders
                : project.Loaders;

            var meaningfulLoaders = (loaderPool ?? Array.Empty<string>())
                .Where(l => !string.IsNullOrWhiteSpace(l) &&
                            !l.Equals("minecraft", StringComparison.OrdinalIgnoreCase) &&
                            !l.Equals("datapack", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (meaningfulLoaders.Length > 0)
            {
                var instLoader = (inst.LoaderType ?? "Vanilla").Trim();
                if (instLoader.Equals("Vanilla", StringComparison.OrdinalIgnoreCase))
                    return false;
                if (!meaningfulLoaders.Any(l => l.Equals(instLoader, StringComparison.OrdinalIgnoreCase)))
                    return false;
            }
        }

        return true;
    }

    public static List<ScannedWorldInfo> ScanSavesWorlds(
        InstanceModel instance,
        ModrinthProjectItemViewModel? targetProject,
        IReadOnlyCollection<string>? modalVersionNames,
        Func<string, IReadOnlyCollection<string>>? getTrackedFilesForFolder,
        Func<bool> shouldAbort) =>
        ScanWorlds(instance, targetProject == null ? null : CatalogFirstPageCache.Snapshot(targetProject),
            modalVersionNames, getTrackedFilesForFolder, shouldAbort);

    internal static List<ScannedWorldInfo> ScanWorlds(
        InstanceModel instance,
        CatalogHit? targetProject,
        IReadOnlyCollection<string>? modalVersionNames,
        Func<string, IReadOnlyCollection<string>>? getTrackedFilesForFolder,
        Func<bool> shouldAbort)
    {
        var scanned = new List<ScannedWorldInfo>();
        var savesDir = Path.Combine(instance.Path, "saves");
        if (!Directory.Exists(savesDir))
            return scanned;

        foreach (var worldDir in Directory.GetDirectories(savesDir))
        {
            if (shouldAbort()) return scanned;

            var folderName = Path.GetFileName(worldDir);
            string worldDisplayName = folderName;
            var metaParts = new List<string>();
            try
            {
                var levelDat = Path.Combine(worldDir, "level.dat");
                if (File.Exists(levelDat))
                {
                    var data = ServersDatService.ReadNbtFile(levelDat);
                    if (data != null)
                    {
                        var level = data;
                        if (level.TryGetValue("Data", out var inner) && inner is Dictionary<string, object?> innerDict)
                            level = innerDict;
                        if (level.TryGetValue("LevelName", out var ln) && ln is string lns && !string.IsNullOrWhiteSpace(lns))
                            worldDisplayName = lns;
                        if (level.TryGetValue("GameType", out var gtObj) && gtObj is IConvertible gtConv)
                        {
                            var mode = Convert.ToInt32(gtConv) switch
                            {
                                1 => "Creative",
                                2 => "Adventure",
                                3 => "Spectator",
                                _ => "Survival"
                            };
                            metaParts.Add(mode);
                        }
                        if (level.TryGetValue("LastPlayed", out var lpObj) && lpObj is IConvertible lpConv)
                        {
                            var lpMs = Convert.ToInt64(lpConv);
                            if (lpMs > 0)
                            {
                                var dt = DateTimeOffset.FromUnixTimeMilliseconds(lpMs).LocalDateTime;
                                metaParts.Add(dt.ToString("dd.MM.yyyy"));
                            }
                        }
                    }
                }
            }
            catch { }

            var dpFolder = Path.Combine(worldDir, "datapacks");
            var tracked = getTrackedFilesForFolder?.Invoke(dpFolder) ?? Array.Empty<string>();
            bool isInstalledInWorld = targetProject != null &&
                (ContentInstalledRegistry.ResolveFlags(instance.Path, ContentType.DataPack, folderName, [targetProject])[0] ||
                 FindMatchingProjectFiles(dpFolder, targetProject, tracked, modalVersionNames).Count > 0);

            scanned.Add(new ScannedWorldInfo(folderName, worldDisplayName, worldDir, string.Join(" • ", metaParts), isInstalledInWorld));
        }

        return scanned;
    }

    public static Task<(string fileName, string destPath)> DownloadProjectArtifactToFileAsync(
        ModrinthProjectItemViewModel project,
        InstanceModel instance,
        bool includeLoaderFilter,
        AddVersionOption? selectedAddVersion,
        Func<string>? getCurseForgeApiKey,
        Action<string> setStatus,
        Func<string, string> resolveDestPath,
        CancellationToken ct = default) =>
        DownloadProjectArtifactToFileAsync(CatalogFirstPageCache.Snapshot(project), instance, includeLoaderFilter, selectedAddVersion, getCurseForgeApiKey, setStatus, resolveDestPath, ct);

    internal static async Task<(string fileName, string destPath)> DownloadProjectArtifactToFileAsync(
        CatalogHit project,
        InstanceModel instance,
        bool includeLoaderFilter,
        AddVersionOption? selectedAddVersion,
        Func<string>? getCurseForgeApiKey,
        Action<string> setStatus,
        Func<string, string> resolveDestPath,
        CancellationToken ct = default, ICatalogDownloadService? downloads = null, string? registryWorld = null)
    {
        string fileUrl;
        string fileName;
        string? expectedSha512 = null;
        string? expectedSha1 = null;

        if (selectedAddVersion is { IsAuto: false } picked)
        {
            if (string.IsNullOrWhiteSpace(picked.FileUrl) || string.IsNullOrWhiteSpace(picked.FileName))
                throw new InvalidOperationException(string.Format(L10n.T("cb_no_download_file"), project.Title));
            fileUrl = picked.FileUrl;
            fileName = picked.FileName;
            expectedSha512 = picked.Sha512;
            expectedSha1 = picked.Sha1;
        }
        else if (project.Source == ContentSource.CurseForge)
        {
            var apiKey = getCurseForgeApiKey?.Invoke() ?? "";
            var loader = includeLoaderFilter ? instance.LoaderType : null;
            var fileInfo = await CurseForgeApiService.GetStrictProjectFileAsync(project.ProjectId, instance.Version, loader, apiKey, ct);
            if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
                throw new InvalidOperationException(string.Format(L10n.T("mp_no_compat_ver"), project.Title));

            fileUrl = fileInfo.DownloadUrl;
            fileName = fileInfo.FileName;
            expectedSha1 = fileInfo.Sha1;
        }
        else
        {
            ct.ThrowIfCancellationRequested();
            var mcVer = instance.Version;
            var loaders = includeLoaderFilter ? CatalogMergeHelper.MapLoaders(instance.LoaderType) : Array.Empty<string>();
            var versions = await ModrinthApiService.GetProjectVersionsAsync(
                project.ProjectId,
                gameVersions: !string.IsNullOrWhiteSpace(mcVer) ? new[] { mcVer } : null,
                loaders: loaders.Length > 0 ? loaders : null,
                cancellationToken: ct);
            ct.ThrowIfCancellationRequested();

            var targetVer = SelectCompatibleModrinthVersion(versions, mcVer, instance.LoaderType, includeLoaderFilter);
            if (targetVer == null || targetVer.Files == null || targetVer.Files.Count == 0)
                throw new InvalidOperationException(string.Format(L10n.T("mp_no_compat_ver"), project.Title));

            var primaryFile = targetVer.Files.FirstOrDefault(f => f.IsPrimary) ?? targetVer.Files[0];
            if (string.IsNullOrWhiteSpace(primaryFile.Url))
                throw new InvalidOperationException("No file URL.");

            fileUrl = primaryFile.Url;
            fileName = primaryFile.Filename;
            expectedSha512 = primaryFile.Sha512;
            expectedSha1 = primaryFile.Sha1;
        }

        var safeFileName = CatalogDownloadHelper.SanitizeFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeFileName) || !WindowsPathSafety.IsSinglePathSegment(safeFileName))
            throw new InvalidDataException($"Invalid target file name: '{fileName}'");
        fileName = safeFileName;

        var destPath = resolveDestPath(fileName);
        var resolvedName = Path.GetFileName(destPath);
        if (string.IsNullOrWhiteSpace(destPath) || string.IsNullOrWhiteSpace(resolvedName) || !WindowsPathSafety.IsSinglePathSegment(resolvedName))
            throw new InvalidDataException($"Invalid target path: '{destPath}'");

        var dir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var verifyHash = !string.IsNullOrWhiteSpace(expectedSha512) || !string.IsNullOrWhiteSpace(expectedSha1);
        async Task<bool> Fetch(string path)
        {
            if (downloads != null)
            {
                if (!await downloads.DownloadAsync([fileUrl], path, fileName, null, setStatus, ct))
                    return false;
            }
            else await ResilientDownloadService.DownloadFileAsync([fileUrl], path, ct: ct,
                progress: CatalogDownloadHelper.CreateDownloadProgress(fileName, setStatus, ct), maxRounds: 2);
            if (verifyHash && !CatalogDownloadHelper.VerifyExpectedDigest(path, expectedSha512, expectedSha1))
                throw new InvalidDataException($"Hash verification failed for '{fileName}'.");
            return true;
        }
        if (registryWorld != null)
        {
            if (!await ContentInstalledRegistry.InstallFileAsync(instance.Path, destPath, project.ProjectId, project.Source,
                    registryWorld, Fetch, ct))
                throw new IOException(string.Format(L10n.T("cb_download_failed"), fileName));
        }
        else
        {
            var stage = Path.Combine(dir ?? string.Empty, $".zenith-{Guid.NewGuid():N}.tmp");
            try
            {
                if (!await Fetch(stage) || new FileInfo(stage) is not { Exists: true, Length: > 0 })
                    throw new IOException(string.Format(L10n.T("cb_download_failed"), fileName));
                ct.ThrowIfCancellationRequested();
                File.Move(stage, destPath, overwrite: true);
            }
            finally { ContentInstalledRegistry.CleanScratch(stage); }
        }

        if (!File.Exists(destPath) || new FileInfo(destPath).Length == 0)
            throw new Exception("Download failed.");

        return (fileName, destPath);
    }

    internal static ModrinthProjectVersion? SelectCompatibleModrinthVersion(
        IReadOnlyList<ModrinthProjectVersion> versions,
        string? gameVersion,
        string? loaderType,
        bool includeLoaderFilter)
    {
        if (versions == null || versions.Count == 0) return null;
        var mcVer = (gameVersion ?? "").Trim();
        var mappedLoaders = includeLoaderFilter ? CatalogMergeHelper.MapLoaders(loaderType) : Array.Empty<string>();

        foreach (var v in versions)
        {
            if (v.Files == null || v.Files.Count == 0) continue;
            if (!string.IsNullOrEmpty(mcVer) &&
                (v.GameVersions == null || !v.GameVersions.Contains(mcVer, StringComparer.OrdinalIgnoreCase)))
                continue;
            if (includeLoaderFilter)
            {
                var versionLoaders = (v.Loaders ?? Array.Empty<string>())
                    .Where(l => !string.IsNullOrWhiteSpace(l) &&
                                !l.Equals("minecraft", StringComparison.OrdinalIgnoreCase) &&
                                !l.Equals("datapack", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (versionLoaders.Length > 0)
                {
                    if (mappedLoaders.Length == 0 || !versionLoaders.Intersect(mappedLoaders, StringComparer.OrdinalIgnoreCase).Any())
                        continue;
                }
            }
            return v;
        }
        return null;
    }

    public static string ResolveProjectTargetDir(InstanceModel instance, string? projectType, string? fallbackType)
    {
        var resolved = string.IsNullOrWhiteSpace(projectType) ? fallbackType : projectType;
        var subDir = CatalogProjectLookup.NormalizeProjectTypeKey(resolved) switch
        {
            "resourcepack" => "resourcepacks",
            "shader" => "shaderpacks",
            "datapack" => throw new InvalidOperationException(L10n.T("cb_select_world_first")),
            "world" => "saves",
            _ => "mods"
        };
        return Path.Combine(instance.Path, subDir);
    }

    // Without a tracked filename accept only the exact artifact, never a prefix or a directory.
    internal static string? ExactFileName(ModrinthProjectItemViewModel project) =>
        ExactFileName(CatalogFirstPageCache.Snapshot(project));

    internal static string? ExactFileName(CatalogHit project)
    {
        if (string.IsNullOrWhiteSpace(project.Slug)) return null;
        return project.ProjectType switch
        {
            "mod" => project.Slug + ".jar",
            "resourcepack" or "shader" or "datapack" => project.Slug + ".zip",
            _ => null
        };
    }

    public static List<string> FindMatchingProjectFiles(
        string folder,
        ModrinthProjectItemViewModel project,
        IReadOnlyCollection<string>? sessionTrackedNames,
        IReadOnlyCollection<string>? modalVersionFileNames = null) =>
        project == null ? [] : FindMatchingProjectFiles(folder, CatalogFirstPageCache.Snapshot(project), sessionTrackedNames, modalVersionFileNames);

    internal static List<string> FindMatchingProjectFiles(
        string folder,
        CatalogHit project,
        IReadOnlyCollection<string>? sessionTrackedNames,
        IReadOnlyCollection<string>? modalVersionFileNames = null)
    {
        var matches = new List<string>();
        if (!Directory.Exists(folder) || project == null) return matches;

        var knownNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (sessionTrackedNames != null) knownNames.UnionWith(sessionTrackedNames);
        if (modalVersionFileNames != null) knownNames.UnionWith(modalVersionFileNames);
        var exactName = knownNames.Count == 0 ? ExactFileName(project) : null;
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var raw = Path.GetFileName(file);
            var name = raw.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                ? raw[..^".disabled".Length] : raw;
            if (knownNames.Contains(raw) || knownNames.Contains(name) ||
                string.Equals(name, exactName, StringComparison.OrdinalIgnoreCase))
                matches.Add(file);
        }

        return matches;
    }

    public static bool CheckIfProjectInstalledInInstance(
        InstanceModel instance,
        ModrinthProjectItemViewModel project,
        string? fallbackType,
        Func<string, IReadOnlyCollection<string>>? getTrackedFilesForFolder,
        IReadOnlyCollection<string>? modalVersionFileNames = null) =>
        CheckIfProjectInstalledInInstance(instance, CatalogFirstPageCache.Snapshot(project), fallbackType, getTrackedFilesForFolder, modalVersionFileNames);

    internal static bool CheckIfProjectInstalledInInstance(
        InstanceModel instance,
        CatalogHit project,
        string? fallbackType,
        Func<string, IReadOnlyCollection<string>>? getTrackedFilesForFolder,
        IReadOnlyCollection<string>? modalVersionFileNames = null)
    {
        if (project.Source == ContentSource.Plugin)
            return ContentInstalledRegistry.IsMarkedInstalled(instance.Path, ContentType.Mod, "", project.ProjectId, project.Source);
        var resolvedType = string.IsNullOrWhiteSpace(project.ProjectType) ? fallbackType : project.ProjectType;
        var contentType = CatalogProjectLookup.ResolveTargetContentType(resolvedType);

        if (contentType == ContentType.World)
            return ContentInstalledRegistry.ResolveFlags(instance.Path, ContentType.World, "", [project])[0];

        if (contentType == ContentType.DataPack)
        {
            var saves = Path.Combine(instance.Path, "saves");
            if (!Directory.Exists(saves)) return false;
            foreach (var worldDir in Directory.GetDirectories(saves))
            {
                var worldName = Path.GetFileName(worldDir);
                if (ContentInstalledRegistry.ResolveFlags(instance.Path, ContentType.DataPack, worldName, [project])[0])
                    return true;
                var dpDir = Path.Combine(worldDir, "datapacks");
                var tracked = getTrackedFilesForFolder?.Invoke(dpDir) ?? Array.Empty<string>();
                if (FindMatchingProjectFiles(dpDir, project, tracked, modalVersionFileNames).Count > 0)
                    return true;
            }
            return false;
        }

        if (ContentInstalledRegistry.ResolveFlags(instance.Path, contentType, "", [project])[0])
            return true;

        var targetDir = ResolveProjectTargetDir(instance, project.ProjectType, fallbackType);
        var dirTracked = getTrackedFilesForFolder?.Invoke(targetDir) ?? Array.Empty<string>();
        return FindMatchingProjectFiles(targetDir, project, dirTracked, modalVersionFileNames).Count > 0;
    }
}

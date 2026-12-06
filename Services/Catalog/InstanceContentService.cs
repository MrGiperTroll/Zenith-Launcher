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

    public static async Task<List<AddVersionOption>> FetchAddVersionOptionsAsync(
        ModrinthProjectItemViewModel project,
        Func<string>? getCurseForgeApiKey,
        CancellationToken ct)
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
                    IsAuto: false));
            }
        }
        else
        {
            var versions = await ModrinthApiService.GetProjectVersionsAsync(project.ProjectId);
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
                    IsAuto: false));
            }
        }
        return fetched;
    }

    public static bool IsInstanceCompatible(
        InstanceModel inst,
        ModrinthProjectItemViewModel project,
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

        var typeLower = (project.ProjectType ?? selectedProjectType ?? "").ToLowerInvariant();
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
                FindMatchingProjectFiles(dpFolder, targetProject, tracked, modalVersionNames).Count > 0;

            scanned.Add(new ScannedWorldInfo(folderName, worldDisplayName, worldDir, string.Join(" • ", metaParts), isInstalledInWorld));
        }

        return scanned;
    }

    public static async Task<(string fileName, string destPath)> DownloadProjectArtifactToFileAsync(
        ModrinthProjectItemViewModel project,
        InstanceModel instance,
        bool includeLoaderFilter,
        AddVersionOption? selectedAddVersion,
        Func<string>? getCurseForgeApiKey,
        Action<string> setStatus,
        Func<string, string> resolveDestPath,
        CancellationToken ct = default)
    {
        string fileUrl;
        string fileName;

        if (selectedAddVersion is { IsAuto: false } picked &&
            !string.IsNullOrWhiteSpace(picked.FileUrl) &&
            !string.IsNullOrWhiteSpace(picked.FileName))
        {
            fileUrl = picked.FileUrl;
            fileName = picked.FileName;
        }
        else if (project.Source == ContentSource.CurseForge)
        {
            var apiKey = getCurseForgeApiKey?.Invoke() ?? "";
            var loader = includeLoaderFilter ? instance.LoaderType : null;
            var fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, instance.Version, loader, apiKey, ct);
            if ((fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl)) && !string.IsNullOrWhiteSpace(loader))
                fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, instance.Version, null, apiKey, ct);
            if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
                fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, null, null, apiKey, ct);
            if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
                throw new Exception($"No downloadable file found on CurseForge for {project.Title}.");

            fileUrl = fileInfo.DownloadUrl;
            fileName = fileInfo.FileName;
        }
        else
        {
            ct.ThrowIfCancellationRequested();
            var mcVer = instance.Version;
            var mrLoader = (instance.LoaderType ?? "").ToLowerInvariant();
            var versions = await ModrinthApiService.GetProjectVersionsAsync(
                project.ProjectId,
                includeLoaderFilter && !string.IsNullOrWhiteSpace(mrLoader) && mrLoader != "vanilla" ? new[] { mrLoader } : null,
                !string.IsNullOrWhiteSpace(mcVer) ? new[] { mcVer } : null);

            if (versions.Count == 0)
                versions = await ModrinthApiService.GetProjectVersionsAsync(project.ProjectId);
            ct.ThrowIfCancellationRequested();

            var targetVer = versions.FirstOrDefault(v => v.GameVersions.Contains(mcVer)) ?? versions.FirstOrDefault();
            if (targetVer == null || targetVer.Files == null || targetVer.Files.Count == 0)
                throw new Exception("No compatible version found.");

            var primaryFile = targetVer.Files.FirstOrDefault(f => f.IsPrimary) ?? targetVer.Files[0];
            if (string.IsNullOrWhiteSpace(primaryFile.Url))
                throw new Exception("No file URL.");

            fileUrl = primaryFile.Url;
            fileName = primaryFile.Filename;
        }

        var destPath = resolveDestPath(fileName);
        var dir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        try
        {
            await ResilientDownloadService.DownloadFileAsync(
                new[] { fileUrl },
                destPath,
                ct: ct,
                progress: CatalogDownloadHelper.CreateDownloadProgress(fileName, setStatus),
                maxRounds: 2);
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(destPath + ".part")) File.Delete(destPath + ".part"); } catch { }
            throw;
        }

        if (!File.Exists(destPath) || new FileInfo(destPath).Length == 0)
            throw new Exception("Download failed.");

        return (fileName, destPath);
    }

    public static string ResolveProjectTargetDir(InstanceModel instance, string? projectType, string? fallbackType)
    {
        var subDir = (projectType ?? fallbackType) switch
        {
            "resourcepack" => "resourcepacks",
            "shader" => "shaderpacks",
            "datapack" => Path.Combine("saves", "datapacks"),
            _ => "mods"
        };
        return Path.Combine(instance.Path, subDir);
    }

    public static List<string> FindMatchingProjectFiles(
        string folder,
        ModrinthProjectItemViewModel project,
        IReadOnlyCollection<string>? sessionTrackedNames,
        IReadOnlyCollection<string>? modalVersionFileNames = null)
    {
        var matches = new List<string>();
        if (!Directory.Exists(folder) || project == null) return matches;

        var slug = project.Slug?.ToLowerInvariant() ?? "";
        var title = project.Title?.ToLowerInvariant() ?? "";
        var titleCompact = title.Replace(" ", "").Replace("-", "");
        var titleDashed = title.Replace(" ", "-");
        var id = project.ProjectId?.ToLowerInvariant() ?? "";

        var knownNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (sessionTrackedNames != null)
        {
            foreach (var t in sessionTrackedNames)
                knownNames.Add(t);
        }
        if (modalVersionFileNames != null)
        {
            foreach (var name in modalVersionFileNames)
            {
                if (!string.IsNullOrWhiteSpace(name))
                    knownNames.Add(name);
            }
        }

        foreach (var file in Directory.GetFiles(folder))
        {
            var rawName = Path.GetFileName(file);
            var baseName = rawName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                ? rawName[..^".disabled".Length]
                : rawName;
            var fn = baseName.ToLowerInvariant();
            var fnCompact = fn.Replace("-", "").Replace("_", "").Replace(" ", "");

            bool matched = knownNames.Contains(rawName) || knownNames.Contains(baseName)
                || (!string.IsNullOrEmpty(slug) && fn.Contains(slug))
                || (!string.IsNullOrEmpty(id) && fn.Contains(id))
                || (!string.IsNullOrEmpty(titleDashed) && fn.Contains(titleDashed))
                || (titleCompact.Length >= 4 && fnCompact.Contains(titleCompact));

            if (matched)
                matches.Add(file);
        }

        return matches;
    }

    public static bool CheckIfProjectInstalledInInstance(
        InstanceModel instance,
        ModrinthProjectItemViewModel project,
        string? fallbackType,
        Func<string, IReadOnlyCollection<string>>? getTrackedFilesForFolder,
        IReadOnlyCollection<string>? modalVersionFileNames = null)
    {
        if (project.ProjectType == "datapack")
        {
            var saves = Path.Combine(instance.Path, "saves");
            if (!Directory.Exists(saves)) return false;
            foreach (var worldDir in Directory.GetDirectories(saves))
            {
                var dpDir = Path.Combine(worldDir, "datapacks");
                var tracked = getTrackedFilesForFolder?.Invoke(dpDir) ?? Array.Empty<string>();
                if (FindMatchingProjectFiles(dpDir, project, tracked, modalVersionFileNames).Count > 0)
                    return true;
            }
            return false;
        }

        var targetDir = ResolveProjectTargetDir(instance, project.ProjectType, fallbackType);
        var dirTracked = getTrackedFilesForFolder?.Invoke(targetDir) ?? Array.Empty<string>();
        return FindMatchingProjectFiles(targetDir, project, dirTracked, modalVersionFileNames).Count > 0;
    }
}

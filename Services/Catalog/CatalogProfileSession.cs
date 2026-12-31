using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.ViewModels.Dialogs;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Catalog;

internal sealed class CatalogProfileSession(IInstanceService instances)
{
    private readonly object _sessionInstalledLock = new();
    private readonly Dictionary<string, HashSet<string>> _sessionInstalledFiles = new(StringComparer.OrdinalIgnoreCase);

    internal IEnumerable<string> Groups() => instances.GetInstances()
        .Select(i => (i.Group ?? "").Trim())
        .Where(g => !string.IsNullOrWhiteSpace(g))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(g => g, StringComparer.OrdinalIgnoreCase);

    internal List<(InstanceModel Inst, bool Compatible)> Candidates(CatalogHit targetProject,
        string query, string group, AddVersionOption? selectedVersion, string projectType, bool compatibleOnly)
    {
        var allInstances = instances.GetInstances().ToList();
        var q = query?.Trim().ToLowerInvariant() ?? "";
        var grpFilter = (group ?? "").Trim();
        var candidateList = new List<(InstanceModel Inst, bool Compatible)>();
        foreach (var inst in allInstances)
        {
            if (!string.IsNullOrEmpty(q) &&
                !inst.Name.ToLowerInvariant().Contains(q) &&
                !(inst.Version ?? "").ToLowerInvariant().Contains(q) &&
                !(inst.LoaderType ?? "").ToLowerInvariant().Contains(q))
                continue;

            if (!string.IsNullOrEmpty(grpFilter) &&
                !string.Equals((inst.Group ?? "").Trim(), grpFilter, StringComparison.OrdinalIgnoreCase))
                continue;

            bool isCompatible = InstanceContentService.IsInstanceCompatible(inst, targetProject, selectedVersion, projectType);
            if (compatibleOnly && !isCompatible)
                continue;

            candidateList.Add((inst, isCompatible));
        }
        return candidateList.OrderByDescending(x => x.Compatible)
            .ThenByDescending(x => x.Inst.LastPlayed ?? DateTime.MinValue)
            .ThenBy(x => x.Inst.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static List<string> Worlds(string path)
    {
        var worlds = new List<string>();
        var savesDir = Path.Combine(path, "saves");
        if (Directory.Exists(savesDir))
        {
            try
            {
                foreach (var dir in Directory.GetDirectories(savesDir))
                {
                    var name = Path.GetFileName(dir);
                    if (File.Exists(Path.Combine(dir, "level.dat")))
                        worlds.Add(name);
                }
            }
            catch (Exception ex)
            {
                LauncherLog.Error($"Failed to scan worlds in '{savesDir}': {ex.Message}");
            }
        }
        return worlds;
    }

    private static bool IsModpackInstanceMatch(InstanceModel instance, CatalogHit project)
    {
        if (project.ProjectType != "modpack" || string.IsNullOrWhiteSpace(project.ProjectId) ||
            !string.Equals(instance.ModpackId, project.ProjectId, StringComparison.Ordinal))
            return false;

        // Legacy profiles have no source. CurseForge IDs are numeric; an all-digit
        // legacy ID alone cannot prove which catalog owns the installation.
        return instance.ModpackSource is { } source
            ? source == project.Source
            : project.Source == ContentSource.Modrinth && !project.ProjectId.All(char.IsAsciiDigit);
    }

    private static string[] NormalizeGameVersions(IReadOnlyCollection<string>? versions) =>
        versions == null || versions.Count == 0
            ? []
            : versions.Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

    private static bool MatchesGameVersion(InstanceModel instance, string gameVersion) =>
        string.Equals((instance.Version ?? "").Trim(), gameVersion, StringComparison.OrdinalIgnoreCase);

    internal InstanceModel? ResolveSinglePack(CatalogHit project, IReadOnlyCollection<string>? selectedGameVersions = null)
    {
        var filterVersions = NormalizeGameVersions(selectedGameVersions);
        var matches = instances.GetInstances()
            .Where(i => IsModpackInstanceMatch(i, project) &&
                        (filterVersions.Length == 0 || filterVersions.Any(v => MatchesGameVersion(i, v))))
            .Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    internal bool HasPackVersion(CatalogHit project, ModrinthProjectVersion version) =>
        instances.GetInstances().Any(i => IsModpackInstanceMatch(i, project) &&
            !string.IsNullOrEmpty(i.ModpackVersion) &&
            (string.Equals(i.ModpackVersion, version.VersionNumber, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(i.ModpackVersion, version.Id, StringComparison.OrdinalIgnoreCase) ||
             (!string.IsNullOrEmpty(version.PrimaryFileName) &&
              string.Equals(i.ModpackVersion, version.PrimaryFileName, StringComparison.OrdinalIgnoreCase))));

    internal async Task<bool> DeletePackAsync(CatalogHit project, string? confirmedId,
        IReadOnlyCollection<string>? selectedGameVersions = null)
    {
        var instance = ResolveSinglePack(project, selectedGameVersions);
        if (instance == null || instance.Id != confirmedId) return false;
        await instances.DeleteInstanceAsync(instance.Id);
        return true;
    }

    internal readonly record struct InstalledState(bool Installed, string? Game = null, string? Pack = null);

    internal Task<InstalledState[]> StatesAsync(IReadOnlyList<CatalogHit> items, string? path,
        string type, string world, Func<bool> stale, IReadOnlyCollection<string>? selectedGameVersions = null)
    {
        if (path != null)
            return Task.Run(() => ContentInstalledRegistry.ResolveFlags(path,
                CatalogProjectLookup.ResolveTargetContentType(type), world, items, stale)
                .Select(flag => new InstalledState(flag)).ToArray());

        var profiles = instances.GetInstances().ToList();
        var filterVersions = NormalizeGameVersions(selectedGameVersions);
        return Task.Run(() =>
        {
            var states = new InstalledState[items.Count];
            for (int index = 0; index < items.Count && !stale(); index++)
            {
                var item = items[index];
                var matches = profiles.Where(i => IsModpackInstanceMatch(i, item)).ToList();
                if (matches.Count == 0) continue;

                if (filterVersions.Length == 0)
                {
                    var match = matches[0];
                    states[index] = new(true, match.Version ?? "", match.ModpackVersion ?? "");
                }
                else if (filterVersions.Length == 1)
                {
                    var match = matches.FirstOrDefault(i => MatchesGameVersion(i, filterVersions[0]));
                    if (match != null)
                        states[index] = new(true, match.Version ?? "", match.ModpackVersion ?? "");
                }
                else if (filterVersions.All(v => matches.Any(i => MatchesGameVersion(i, v))))
                {
                    var match = matches.FirstOrDefault(i => MatchesGameVersion(i, filterVersions[0])) ?? matches[0];
                    states[index] = new(true, match.Version ?? "", match.ModpackVersion ?? "");
                }
            }
            return states;
        });
    }

    internal static bool DeleteContent(InstanceModel target, CatalogHit project, string fallback, string world)
    {
        var type = string.IsNullOrWhiteSpace(project.ProjectType) ? fallback : project.ProjectType;
        var content = CatalogProjectLookup.ResolveTargetContentType(type);
        var op = content == ContentType.Mod ? target.Operations?.Begin(PluginApi.PluginOperationKind.ModDelete, target.Id, project.ProjectId, "delete") : null;
        var deleted = ContentInstalledRegistry.DeleteArtifact(target.Path, content, world, project, op);
        if (deleted) target.Operations?.Complete(op);
        return deleted;
    }

    internal Task<bool[]> CheckCandidatesAsync(IReadOnlyList<InstanceModel> candidates, CatalogHit project,
        string fallback, IReadOnlyCollection<string> names, Func<bool> stale) => Task.Run(() =>
    {
        var flags = new bool[candidates.Count];
        for (int index = 0; index < candidates.Count && !stale(); index++)
            flags[index] = InstanceContentService.CheckIfProjectInstalledInInstance(candidates[index], project,
                fallback, dir => GetTrackedFilesSnapshot(project.ProjectId, dir), names);
        return flags;
    });

    internal Task<List<InstanceContentService.ScannedWorldInfo>> ScanWorldsAsync(InstanceModel instance,
        CatalogHit? project, IReadOnlyCollection<string>? names, Func<bool> stale) => Task.Run(() =>
            InstanceContentService.ScanWorlds(instance, project, names,
                project == null ? null : dir => GetTrackedFilesSnapshot(project.ProjectId, dir), stale));

    private static string Folder(InstanceModel instance, CatalogHit project, string fallback, string? world) =>
        world == null ? InstanceContentService.ResolveProjectTargetDir(instance, project.ProjectType, fallback)
            : Path.Combine(instance.Path, "saves", world, "datapacks");

    internal async Task InstallAsync(CatalogHit project, InstanceModel instance, string fallback,
        string? world, AddVersionOption? version, Func<string>? apiKey, Action<string> status,
        CancellationToken ct = default,
        Func<ModrinthDependency, CancellationToken, Task<ModrinthVersionDownload?>>? resolveModOverride = null,
        Func<ModrinthVersionDownload, string, CancellationToken, Task<bool>>? downloadModOverride = null,
        ContentProviders? providers = null, ICatalogDownloadService? downloads = null)
    {
        var targetFolder = Folder(instance, project, fallback, world);
        if (project.Source == ContentSource.Plugin)
        {
            if (providers == null || downloads == null || project.ProjectType != "mod") throw new OperationCanceledException();
            var mod = await ProviderInstall.ModAsync(providers, downloads, project, instance,
                version is { IsAuto: false } ? version.Id : null, status, ct);
            TrackInstalledFile(targetFolder, project.ProjectId, mod.FileName);
            return;
        }



        var effectiveType = string.IsNullOrWhiteSpace(project.ProjectType) ? fallback : project.ProjectType;
        var resolvedType = CatalogProjectLookup.ResolveTargetContentType(effectiveType);

        if (world == null && resolvedType == ContentType.DataPack)
            throw new InvalidOperationException(L10n.T("cb_select_world_first"));

        if (world == null && resolvedType == ContentType.World)
        {
            var savesDir = ContentType.World.InstallFolder(instance.Path);
            string? tempZip = null;
            try
            {
                var (_, downloadedZip) = await InstanceContentService.DownloadProjectArtifactToFileAsync(
                    project,
                    instance,
                    includeLoaderFilter: false,
                    version,
                    apiKey,
                    status,
                    name =>
                    {
                        var safe = CatalogInstallCoordinator.SanitizeTempFileName(name, "map.zip");
                        tempZip = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_{safe}");
                        return tempZip;
                    },
                    ct,
                    downloads);

                status(L10n.T("cb_extracting_map"));
                var destMapDir = await CatalogInstallCoordinator.ExtractWorldArchiveAsync(downloadedZip, savesDir, project.Title, ct);
                var worldFolderName = Path.GetFileName(destMapDir);
                ContentInstalledRegistry.MarkInstalled(instance.Path, project.ProjectId, worldFolderName, project.Source);
                TrackInstalledFile(savesDir, project.ProjectId, worldFolderName);
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempZip))
                {
                    try { if (File.Exists(tempZip)) File.Delete(tempZip); }
                    catch (Exception ex) { LauncherLog.Error($"Failed to clean temp map archive '{tempZip}': {ex.Message}"); }
                }
            }
            return;
        }

        if (world == null && resolvedType == ContentType.Mod)
        {
            ModrinthVersionDownload? selectedDownload = null;
            if (version is { IsAuto: false } picked)
            {
                if (string.IsNullOrWhiteSpace(picked.FileUrl) || string.IsNullOrWhiteSpace(picked.FileName))
                    throw new InvalidOperationException(string.Format(L10n.T("cb_no_download_file"), project.Title));
                selectedDownload = new ModrinthVersionDownload
                {
                    Id = picked.Id,
                    VersionNumber = picked.Label,
                    FileName = picked.FileName,
                    FileUrl = picked.FileUrl,
                    Sha512 = picked.Sha512,
                    Sha1 = picked.Sha1,
                    GameVersions = picked.GameVersions,
                    Loaders = picked.Loaders,
                    Dependencies = picked.Dependencies?.ToList() ?? new()
                };
            }

            if (downloads != null) downloadModOverride ??= (file, path, token) =>
                downloads.DownloadAsync([file.FileUrl], path, file.FileName, file.Sha256, status, token);
            var (result, resolvedVersion, message) = await CatalogInstallCoordinator.InstallModGraphCoreAsync(
                project, instance, selectedDownload, apiKey, status, ct, resolveModOverride, downloadModOverride);
            if (result.Status != ModInstallStatus.Installed || resolvedVersion == null)
                throw new InvalidOperationException(message);

            var destPath = Path.Combine(targetFolder, resolvedVersion.FileName);
            TrackInstalledFile(targetFolder, project.ProjectId, resolvedVersion.FileName);
            await CatalogDownloadHelper.CacheProjectIconAsync(project.IconUrl, project.ProjectId, destPath,
                includeFileNameKey: true, ct);
            return;
        }

        var includeLoader = world == null && effectiveType is "mod" or "modpack";
        Directory.CreateDirectory(targetFolder);
        var (_, dest) = await InstanceContentService.DownloadProjectArtifactToFileAsync(
            project, instance, includeLoader, version, apiKey, status,
            name =>
            {
                var safe = CatalogDownloadHelper.SanitizeFileName(name);
                if (string.IsNullOrWhiteSpace(safe) || !WindowsPathSafety.IsSinglePathSegment(safe))
                    throw new InvalidDataException($"Invalid target file name: '{name}'");
                return Path.Combine(targetFolder, safe);
            }, ct, downloads, registryWorld: world ?? "");
        TrackInstalledFile(targetFolder, project.ProjectId, Path.GetFileName(dest));
        if (world == null)
            await CatalogDownloadHelper.CacheProjectIconAsync(project.IconUrl, project.ProjectId, dest,
                includeFileNameKey: true, ct);
    }

    internal async Task<bool> RemoveAndCheckRemainingAsync(CatalogHit project, InstanceModel instance,
        string fallback, string? world, IReadOnlyCollection<string>? modalVersionNames)
    {
        var effectiveType = string.IsNullOrWhiteSpace(project.ProjectType) ? fallback : project.ProjectType;
        var contentType = CatalogProjectLookup.ResolveTargetContentType(effectiveType);
        var targetFolder = Folder(instance, project, fallback, world);
        var tracked = GetTrackedFilesSnapshot(project.ProjectId, targetFolder);
        var op = contentType == ContentType.Mod ? instance.Operations?.Begin(PluginApi.PluginOperationKind.ModDelete, instance.Id, project.ProjectId, "delete") : null;

        await Task.Run(() =>
        {
            var deleted = ContentInstalledRegistry.DeleteArtifact(instance.Path, contentType, world ?? "", project, op);
            if (deleted || project.Source == ContentSource.Plugin)
            {
                if (!deleted)
                    throw new FileNotFoundException(string.Format(L10n.T("cb_delete_not_found"), project.Title));
                return;
            }
            var matches = InstanceContentService.FindMatchingProjectFiles(targetFolder, project, tracked, modalVersionNames);
            if (matches.Count == 0)
                throw new FileNotFoundException(string.Format(L10n.T("cb_delete_not_found"), project.Title));
            foreach (var file in matches)
            {
                Plugins.PluginOperations.BackupIfRequested(op, instance.Path, file);
                File.Delete(file);
            }
            ContentInstalledRegistry.RemoveEntry(instance.Path, contentType, world ?? "", project);
        });
        instance.Operations?.Complete(op);
        UntrackInstalledFolder(targetFolder, project.ProjectId);

        var instancesSnapshot = instances.GetInstances().ToList();
        return await Task.Run(() =>
            instancesSnapshot.Any(i => InstanceContentService.CheckIfProjectInstalledInInstance(
                i,
                project,
                fallback,
                dir => GetTrackedFilesSnapshot(project.ProjectId, dir),
                modalVersionNames)));
    }

    private IReadOnlyCollection<string> GetTrackedFilesSnapshot(string? projectId, string folder)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return Array.Empty<string>();
        lock (_sessionInstalledLock)
        {
            return _sessionInstalledFiles.TryGetValue($"{projectId}|{folder}", out var tracked)
                ? tracked.ToArray()
                : Array.Empty<string>();
        }
    }

    private void TrackInstalledFile(string folder, string projectId, string fileName)
    {
        if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(fileName)) return;
        var key = $"{projectId}|{folder}";
        lock (_sessionInstalledLock)
        {
            if (!_sessionInstalledFiles.TryGetValue(key, out var set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _sessionInstalledFiles[key] = set;
            }
            set.Add(fileName);
        }
    }

    private void UntrackInstalledFolder(string folder, string projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return;
        lock (_sessionInstalledLock)
        {
            _sessionInstalledFiles.Remove($"{projectId}|{folder}");
        }
    }
}

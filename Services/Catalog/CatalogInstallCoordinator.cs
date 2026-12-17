using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Catalog;

internal enum CatalogDestination { Pack, SelectedProfile, TargetFile, TargetWorld, TargetContent }
internal sealed record CatalogInstallation(CatalogDestination Destination, string? Version = null, string? Message = null);

// A separate operation per command: concurrent downloads never share progress or completion callbacks.
internal sealed class CatalogInstallCoordinator(IInstanceService instances, Func<string>? getApiKey,
    Func<string> selectedVersion, Func<string> projectType, Action<string> status,
    Action started, Action<CatalogInstallation> installed, ContentProviders? providers = null, ICatalogDownloadService? downloads = null,
    Func<string, string, IReadOnlyList<string>, CancellationToken, Task<ModrinthVersionDownload?>>? resolveModrinthLatest = null)
{
    private readonly ICatalogDownloadService _downloads = downloads ?? new CatalogDownloadService();
    private Task<bool> StreamDownloadAsync(
        IReadOnlyList<string> urls,
        string destPath,
        string displayName,
        CancellationToken ct,
        int maxRounds = 2) =>
        _downloads.DownloadAsync(urls, destPath, displayName, null, status, ct, maxRounds);

    private async Task DownloadAndInstallModpackArchiveAsync(
        CatalogHit project,
        string downloadUrl,
        string fileName,
        string installedVersion,
        CancellationToken token, string? sha256 = null)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"zenith_modpack_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var zipPath = Path.Combine(tempDir, Path.GetFileName(fileName));

        bool zipDownloaded;
        try
        {
            zipDownloaded = await _downloads.DownloadAsync([downloadUrl], zipPath, fileName, sha256, status, token);
        }
        catch
        {
            try { Directory.Delete(tempDir, true); } catch { }
            throw;
        }

        if (token.IsCancellationRequested || !zipDownloaded)
        {
            try { Directory.Delete(tempDir, true); } catch { }
            if (!token.IsCancellationRequested && !zipDownloaded)
                status(L10n.T("mp_download_failed_plain"));
            return;
        }

        var instance = await ModpackInstallerService.InstallModpackFromZipAsync(
            project,
            zipPath,
            tempDir,
            instances,
            getApiKey,
            selectedVersion(),
            status,
            installedVersion,
            token);
        if (instance != null)
        {
            var resolvedVersion = !string.IsNullOrWhiteSpace(instance.ModpackVersion) ? instance.ModpackVersion : installedVersion;
            installed(new(CatalogDestination.Pack, resolvedVersion, Message: string.Format(L10n.T("cb_installed_item"), project.Title)));
        }
    }

    internal async Task InstallAsync(CatalogHit project, ModrinthProjectVersion? selected, CancellationToken token)
    {
        if (project.Source == ContentSource.Plugin)
        {
            if (providers == null) throw new OperationCanceledException();
            started();
            if (project.ProjectType == "modpack")
            {
                using var linked = providers.Link(project, token);
                var pack = await ProviderInstall.ResolveAsync(providers, project, selected?.Id, selectedVersion(), null, linked.Token);
                var file = pack.Files.Single();
                await DownloadAndInstallModpackArchiveAsync(project, file.Url, file.Filename, pack.VersionNumber, linked.Token, file.Sha256);
            }
            else if (instances.GetSelectedInstance() is { } target)
            {
                var mod = await ProviderInstall.ModAsync(providers, _downloads, project, target, selected?.Id, status, token);
                installed(new(CatalogDestination.SelectedProfile, mod.VersionNumber));
            }
            else status(L10n.T("mp_select_profile_first"));
            return;
        }
        if (selected != null)
        {
            var file = PrimaryFile(selected);
            if (file == null) return;
            if (IsWorldProject(project))
            {
                var targetInstance = instances.GetSelectedInstance();
                if (targetInstance == null)
                {
                    status(L10n.T("mp_select_profile_first"));
                    return;
                }
                started();
                status(L10n.T("mp_downloading_map"));
                await DownloadAndExtractWorldAsync(
                    project,
                    targetInstance,
                    file.Url,
                    file.Filename,
                    CatalogDestination.SelectedProfile,
                    selected.VersionNumber,
                    string.Format(L10n.T("mp_installed_to"), project.Title, targetInstance.Name),
                    token);
                return;
            }
            if (!IsModpackProject(project) && IsModProject(project))
            {
                var targetInstance = instances.GetSelectedInstance();
                if (targetInstance == null)
                {
                    status(L10n.T("mp_select_profile_first"));
                    return;
                }
                var download = new ModrinthVersionDownload
                {
                    Id = selected.Id,
                    VersionNumber = selected.VersionNumber,
                    FileName = file.Filename,
                    FileUrl = file.Url,
                    GameVersions = selected.GameVersions,
                    Loaders = selected.Loaders,
                    Dependencies = selected.Dependencies
                };
                await InstallModGraphAsync(project, targetInstance, download, token, CatalogDestination.SelectedProfile);
                return;
            }
            await InstallVersionAsync(project, file.Url, file.Filename, selected.VersionNumber, token);
            return;
        }
        if (project.Source == ContentSource.CurseForge)
        {
            var apiKey = getApiKey?.Invoke() ?? "";
            started();

            if (IsWorldProject(project))
            {
                await InstallCurseForgeWorldAsync(project, apiKey, token);
                return;
            }
            if (IsModpackProject(project))
            {
                status(string.Format(L10n.T("mp_fetching_modpack"), project.Title));
                var fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, selectedVersion(), null, apiKey, token);
                if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
                {
                    fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, null, null, apiKey, token);
                }
                if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
                {
                    status(string.Format(L10n.T("cb_no_download_file"), project.Title));
                    return;
                }

                var installedVer = !string.IsNullOrWhiteSpace(fileInfo.DisplayName)
                    ? fileInfo.DisplayName
                    : (fileInfo.FileId > 0 ? fileInfo.FileId.ToString() : fileInfo.FileName);
                status(string.Format(L10n.T("mp_downloading"), fileInfo.FileName));
                await DownloadAndInstallModpackArchiveAsync(project, fileInfo.DownloadUrl, fileInfo.FileName, installedVer, token);
                return;
            }

            await InstallCurseForgeContentToSelectedAsync(project, apiKey, token);
            return;
        }

        if (IsWorldProject(project))
        {
            var targetInstance = instances.GetSelectedInstance();
            if (targetInstance == null)
            {
                status(L10n.T("mp_select_profile_first"));
                return;
            }
            var worldVersion = await ResolveModrinthLatestAsync(project.ProjectId, selectedVersion(), Array.Empty<string>(), token);
            if (worldVersion == null || string.IsNullOrWhiteSpace(worldVersion.FileUrl))
            {
                status(string.Format(L10n.T("mp_no_compat_ver"), project.Title));
                return;
            }
            started();
            status(L10n.T("mp_downloading_map"));
            await DownloadAndExtractWorldAsync(
                project,
                targetInstance,
                worldVersion.FileUrl,
                worldVersion.FileName,
                CatalogDestination.SelectedProfile,
                worldVersion.VersionNumber,
                string.Format(L10n.T("mp_installed_to"), project.Title, targetInstance.Name),
                token);
            return;
        }

        if (!IsModpackProject(project) && IsModProject(project))
        {
            var targetInstance = instances.GetSelectedInstance();
            if (targetInstance == null)
            {
                status(L10n.T("mp_select_profile_first"));
                return;
            }
            await InstallModGraphAsync(project, targetInstance, null, token, CatalogDestination.SelectedProfile);
            return;
        }

        var version = await ResolveModrinthLatestAsync(project.ProjectId, selectedVersion(), Array.Empty<string>(), token);
        if (version == null)
        {
            status(string.Format(L10n.T("mp_no_compat_ver"), project.Title));
            return;
        }
        if (!string.IsNullOrWhiteSpace(version.FileUrl))
            await InstallVersionAsync(project, version.FileUrl, version.FileName, version.VersionNumber, token);
    }

    private Task<ModrinthVersionDownload?> ResolveModrinthLatestAsync(string projectId, string gameVersion, IReadOnlyList<string> loaders, CancellationToken token) =>
        resolveModrinthLatest != null
            ? resolveModrinthLatest(projectId, gameVersion, loaders, token)
            : ModrinthApiService.GetLatestVersionAsync(projectId, gameVersion, loaders, token);

    private string ResolveProjectType(CatalogHit project) =>
        string.IsNullOrWhiteSpace(project.ProjectType) ? projectType() : project.ProjectType;

    internal bool IsModpackProject(CatalogHit project) =>
        string.Equals(ResolveProjectType(project), "modpack", StringComparison.OrdinalIgnoreCase);

    private bool IsWorldProject(CatalogHit project) =>
        string.Equals(ResolveProjectType(project), "world", StringComparison.OrdinalIgnoreCase);

    private bool IsModProject(CatalogHit project) =>
        CatalogProjectLookup.ResolveTargetContentType(ResolveProjectType(project)) == ContentType.Mod;

    private static ModrinthVersionFile? PrimaryFile(ModrinthProjectVersion version)
    {
        var file = version.Files.FirstOrDefault(f => f.IsPrimary) ?? version.Files.FirstOrDefault();
        return string.IsNullOrWhiteSpace(file?.Url) ? null : file;
    }

    private Task InstallVersionAsync(CatalogHit project, string url, string name, string version, CancellationToken token)
    {
        started();
        status(L10n.T("mi_installing"));
        return IsModpackProject(project)
            ? DownloadAndInstallModpackArchiveAsync(project, url, name, version, token)
            : InstallContentFileToSelectedAsync(project, url, name, version, cacheIcon: false, token);
    }

    internal static async Task<string> ExtractWorldArchiveAsync(
        string zipPath,
        string savesDir,
        string mapTitle,
        CancellationToken token)
    {
        Directory.CreateDirectory(savesDir);
        var mapDirName = CatalogDownloadHelper.SanitizeFolderName(mapTitle);
        var destMapDir = Path.Combine(savesDir, mapDirName);
        if (Directory.Exists(destMapDir))
        {
            int counter = 1;
            while (Directory.Exists($"{destMapDir} ({counter})")) counter++;
            destMapDir = $"{destMapDir} ({counter})";
        }
        Directory.CreateDirectory(destMapDir);

        try
        {
            await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                ZipHelper.SafeExtractZip(zipPath, destMapDir, overwriteFiles: true);
                token.ThrowIfCancellationRequested();
                var macOsxDir = Path.Combine(destMapDir, "__MACOSX");
                if (Directory.Exists(macOsxDir))
                    Directory.Delete(macOsxDir, recursive: true);
                var subDirs = Directory.GetDirectories(destMapDir)
                    .Where(d => !string.Equals(Path.GetFileName(d), "__MACOSX", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                var rootFiles = Directory.GetFiles(destMapDir);
                if (subDirs.Length == 1 && rootFiles.Length == 0 && File.Exists(Path.Combine(subDirs[0], "level.dat")))
                {
                    var stagedNested = Path.Combine(destMapDir, $"__unwrap_{Guid.NewGuid():N}");
                    Directory.Move(subDirs[0], stagedNested);
                    foreach (var f in Directory.GetFiles(stagedNested))
                        File.Move(f, Path.Combine(destMapDir, Path.GetFileName(f)), true);
                    foreach (var d in Directory.GetDirectories(stagedNested))
                        Directory.Move(d, Path.Combine(destMapDir, Path.GetFileName(d)));
                    Directory.Delete(stagedNested);
                }
            }, token);
        }
        catch
        {
            try { if (Directory.Exists(destMapDir)) Directory.Delete(destMapDir, recursive: true); } catch { }
            throw;
        }

        return destMapDir;
    }

    private async Task<bool> DownloadAndExtractWorldAsync(
        CatalogHit project,
        InstanceModel target,
        string downloadUrl,
        string fileName,
        CatalogDestination destination,
        string? installedVersion,
        string successMessage,
        CancellationToken token)
    {
        var savesDir = Path.Combine(target.Path, "saves");
        var safeFileName = SanitizeTempFileName(fileName, "map.zip");
        var tempZip = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_{safeFileName}");
        try
        {
            var downloaded = await StreamDownloadAsync(new[] { downloadUrl }, tempZip, safeFileName, token);
            if (token.IsCancellationRequested || !downloaded)
            {
                if (!token.IsCancellationRequested)
                    status(string.Format(L10n.T("cb_failed_map"), project.Title));
                return false;
            }

            status(L10n.T("cb_extracting_map"));
            string destMapDir;
            try
            {
                destMapDir = await ExtractWorldArchiveAsync(tempZip, savesDir, project.Title, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LauncherLog.Error("Failed to extract map", ex);
                status(string.Format(L10n.T("cb_failed_map"), project.Title));
                return false;
            }

            ContentInstalledRegistry.MarkInstalled(target.Path, project.ProjectId, Path.GetFileName(destMapDir), project.Source);
            installed(new(destination, installedVersion, successMessage));
            return true;
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); }
            catch (Exception ex) { LauncherLog.Error($"Failed to clean temp map archive '{tempZip}': {ex.Message}"); }
        }
    }

    private async Task InstallCurseForgeWorldAsync(CatalogHit project, string apiKey, CancellationToken token)
    {
        status(L10n.T("cb_fetching_map"));
        var fileInfo = await CurseForgeApiService.GetLatestMapFileAsync(project.ProjectId, selectedVersion(), apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
        {
            status(string.Format(L10n.T("cb_no_map_file"), project.Title));
            return;
        }
        status(L10n.T("mp_downloading_map"));
        var targetInstance = instances.GetSelectedInstance();
        if (targetInstance == null)
        {
            status(L10n.T("mp_select_profile_first"));
            return;
        }
        await DownloadAndExtractWorldAsync(
            project,
            targetInstance,
            fileInfo.DownloadUrl,
            fileInfo.FileName,
            CatalogDestination.SelectedProfile,
            null,
            string.Format(L10n.T("mp_installed_to"), project.Title, targetInstance.Name),
            token);
    }

    internal static string SanitizeTempFileName(string? fileName, string fallback = "download.bin")
    {
        var leaf = Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(leaf) || leaf is "." or "..")
            return fallback;

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(leaf.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or ".." ? fallback : cleaned;
    }

    private async Task InstallCurseForgeContentToSelectedAsync(CatalogHit project, string apiKey, CancellationToken token)
    {
        var targetInstance = instances.GetSelectedInstance();
        if (targetInstance == null)
        {
            status(L10n.T("mp_select_profile_first"));
            return;
        }

        if (IsModProject(project))
        {
            await InstallModGraphAsync(project, targetInstance, null, token, CatalogDestination.SelectedProfile);
            return;
        }

        status(string.Format(L10n.T("cb_fetching_details"), project.Title));
        var fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, targetInstance.Version, targetInstance.LoaderType, apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
            fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, targetInstance.Version, null, apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
            fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, null, null, apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
        {
            status(string.Format(L10n.T("mp_no_compat_file"), project.Title));
            return;
        }

        var cfVersion = !string.IsNullOrWhiteSpace(fileInfo.DisplayName)
            ? fileInfo.DisplayName
            : (fileInfo.FileId > 0 ? fileInfo.FileId.ToString() : fileInfo.FileName);
        status(string.Format(L10n.T("mp_downloading"), fileInfo.FileName));
        await InstallContentFileToSelectedAsync(project, fileInfo.DownloadUrl, fileInfo.FileName, cfVersion, cacheIcon: true, token);
    }

    private async Task InstallContentFileToSelectedAsync(
        CatalogHit project,
        string downloadUrl,
        string fileName,
        string? version,
        bool cacheIcon,
        CancellationToken token)
    {
        var targetInstance = instances.GetSelectedInstance();
        if (targetInstance == null)
        {
            status(L10n.T("mp_select_profile_first"));
            return;
        }
        var targetDir = InstanceContentService.ResolveProjectTargetDir(targetInstance, project.ProjectType, projectType());
        var sanitizedFileName = CatalogDownloadHelper.SanitizeFileName(fileName);
        if (string.IsNullOrWhiteSpace(sanitizedFileName) || sanitizedFileName is "." or "..")
            throw new InvalidDataException($"Invalid target file name: '{fileName}'");
        var operation = Path.GetFileName(targetDir) == "mods" ? Plugins.PluginOperations.BeginMod(targetInstance, project.ProjectId, sanitizedFileName) : null;
        fileName = CatalogDownloadHelper.SanitizeFileName(operation?.Value ?? sanitizedFileName);
        if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or "..")
            throw new InvalidDataException($"Invalid target file name: '{fileName}'");
        Directory.CreateDirectory(targetDir);
        var destPath = Path.Combine(targetDir, fileName);
        var downloaded = await StreamDownloadAsync(new[] { downloadUrl }, destPath, fileName, token);
        if (token.IsCancellationRequested) return;
        if (!downloaded)
        {
            status(L10n.T("mp_download_failed_plain"));
            return;
        }
        targetInstance.Operations?.Complete(operation);
        if (cacheIcon)
        {
            await CatalogDownloadHelper.CacheProjectIconAsync(project.IconUrl, project.ProjectId, destPath, includeFileNameKey: true, token);
        }
        ContentInstalledRegistry.MarkInstalled(targetInstance.Path, project.ProjectId, Path.GetFileName(destPath), project.Source);
        var msg = string.Format(L10n.T("mp_installed_to"), project.Title, targetInstance.Name);
        installed(new(CatalogDestination.SelectedProfile, version, Message: msg));
        status(msg);
    }

    internal async Task InstallToTargetAsync(CatalogHit project, InstanceModel target, string effectiveVersion,
        string world, ModrinthProjectVersion? selected, CancellationToken token)
    {
        if (project.Source == ContentSource.Plugin)
        {
            if (providers == null || project.ProjectType != "mod") throw new OperationCanceledException();
            started();
            var mod = await ProviderInstall.ModAsync(providers, _downloads, project, target, selected?.Id, status, token);
            installed(new(CatalogDestination.TargetFile, mod.VersionNumber));
            return;
        }
        var itemType = CatalogProjectLookup.ResolveTargetContentType(
            string.IsNullOrWhiteSpace(project.ProjectType) ? projectType() : project.ProjectType);
        if (itemType == ContentType.DataPack && string.IsNullOrWhiteSpace(world))
        {
            status(L10n.T("cb_select_world_first"));
            return;
        }

        if (selected != null)
        {
            var file = PrimaryFile(selected);
            if (file == null)
            {
                status(string.Format(L10n.T("cb_no_download_file"), project.Title));
                return;
            }
            started();
            status(L10n.T("mi_installing"));
            var download = new ModrinthVersionDownload
            {
                Id = selected.Id, VersionNumber = selected.VersionNumber, FileName = file.Filename, FileUrl = file.Url,
                GameVersions = selected.GameVersions, Loaders = selected.Loaders, Dependencies = selected.Dependencies
            };
            if (itemType == ContentType.Mod)
                await InstallModGraphAsync(project, target, download, token);
            else if (itemType == ContentType.World)
                await DownloadAndExtractWorldAsync(project, target, file.Url, file.Filename, CatalogDestination.TargetWorld, selected.VersionNumber, string.Format(L10n.T("cb_installed_worlds"), project.Title), token);
            else
                await InstallTargetFileAsync(project, target, itemType, world, download, false, token);
            return;
        }

        if (itemType == ContentType.Mod)
        {
            await InstallModGraphAsync(project, target, null, token);
            return;
        }
        var gameVersion = !string.IsNullOrWhiteSpace(effectiveVersion) ? effectiveVersion : (target.Version ?? "");
        if (itemType == ContentType.World)
        {
            if (project.Source == ContentSource.CurseForge)
            {
                await InstallCurseForgeWorldToTargetAsync(project, target, gameVersion, token);
                return;
            }

            started();
            DiscordPresenceService.SetInstallingContent(project.Title);
            status(string.Format(L10n.T("cb_resolving_for"), project.Title));
            var worldVersion = await ResolveModrinthLatestAsync(project.ProjectId, gameVersion, Array.Empty<string>(), token);
            if (worldVersion == null || string.IsNullOrWhiteSpace(worldVersion.FileUrl))
            {
                status(string.Format(L10n.T("mp_no_compat_ver"), project.Title));
                return;
            }
            status(string.Format(L10n.T("cb_downloading_item"), project.Title));
            await DownloadAndExtractWorldAsync(
                project,
                target,
                worldVersion.FileUrl,
                worldVersion.FileName,
                CatalogDestination.TargetWorld,
                worldVersion.VersionNumber,
                string.Format(L10n.T("cb_installed_worlds"), project.Title),
                token);
            return;
        }

        if (project.Source == ContentSource.CurseForge)
        {
            await InstallCurseForgeContentToTargetAsync(project, target, itemType, gameVersion, world, token);
            return;
        }

        started();
        DiscordPresenceService.SetInstallingContent(project.Title);
        status(string.Format(L10n.T("cb_resolving_for"), project.Title));

        var loaders = Array.Empty<string>();
        var version = await ResolveModrinthLatestAsync(project.ProjectId, gameVersion, loaders, token);
        if (version == null || string.IsNullOrWhiteSpace(version.FileUrl))
        {
            status(string.Format(L10n.T("mp_no_compat_ver"), project.Title));
            return;
        }
        await InstallTargetFileAsync(project, target, itemType, world, version, true, token);
    }

    private async Task InstallTargetFileAsync(CatalogHit project, InstanceModel target, ContentType itemType,
        string world, ModrinthVersionDownload version, bool announce, CancellationToken token)
    {
        var targetFolder = itemType.InstallFolder(target.Path, world);
        Directory.CreateDirectory(targetFolder);
        var fileName = CatalogDownloadHelper.SanitizeFileName(version.FileName);
        var dest = Path.Combine(targetFolder, fileName);

        if (announce) status(string.Format(L10n.T("mp_downloading"), version.FileName));
        var downloaded = await StreamDownloadAsync(new[] { version.FileUrl }, dest, version.FileName, token);
        if (token.IsCancellationRequested) return;
        if (!downloaded)
        {
            status(string.Format(L10n.T("cb_download_failed"), version.FileName));
            return;
        }

        if (itemType is ContentType.Shader or ContentType.DataPack)
            await CatalogDownloadHelper.CacheProjectIconAsync(project.IconUrl, project.ProjectId, dest, includeFileNameKey: false, token);

        ContentInstalledRegistry.MarkInstalled(target.Path, project.ProjectId, Path.GetFileName(dest), project.Source,
            itemType == ContentType.DataPack ? world : "");
        installed(new(CatalogDestination.TargetFile, version.VersionNumber,
            string.Format(L10n.T("cb_installed_file"), project.Title, version.FileName)));
    }

    private async Task InstallCurseForgeWorldToTargetAsync(
        CatalogHit project,
        InstanceModel target,
        string gameVersion,
        CancellationToken token)
    {
        var apiKey = getApiKey?.Invoke() ?? "";
        started();
        status(L10n.T("cb_fetching_map"));

        var fileInfo = await CurseForgeApiService.GetLatestMapFileAsync(project.ProjectId, gameVersion, apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
        {
            status(string.Format(L10n.T("cb_no_map_file"), project.Title));
            return;
        }

        status(string.Format(L10n.T("cb_downloading_item"), project.Title));
        await DownloadAndExtractWorldAsync(
            project,
            target,
            fileInfo.DownloadUrl,
            fileInfo.FileName,
            CatalogDestination.TargetWorld,
            null,
            string.Format(L10n.T("cb_installed_worlds"), project.Title),
            token);
    }

    private async Task InstallCurseForgeContentToTargetAsync(
        CatalogHit project,
        InstanceModel target,
        ContentType itemType,
        string gameVersion,
        string world, CancellationToken token)
    {
        var apiKey = getApiKey?.Invoke() ?? "";
        started();
        status(string.Format(L10n.T("cb_fetching_details"), project.Title));

        var loader = itemType == ContentType.Mod ? target.LoaderType : null;
        var fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, gameVersion, loader, apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
        {
            status(string.Format(L10n.T("cb_no_download_file"), project.Title));
            return;
        }

        status(L10n.T("mi_installing"));
        var targetDir = itemType.InstallFolder(target.Path, world);
        Directory.CreateDirectory(targetDir);
        var destPath = Path.Combine(targetDir, CatalogDownloadHelper.SanitizeFileName(fileInfo.FileName));

        var downloaded = await StreamDownloadAsync(new[] { fileInfo.DownloadUrl }, destPath, fileInfo.FileName, token);
        if (token.IsCancellationRequested || !downloaded)
        {
            if (!token.IsCancellationRequested)
                status(string.Format(L10n.T("cb_failed_download"), project.Title));
            return;
        }

        if (itemType is ContentType.Shader or ContentType.DataPack)
            await CatalogDownloadHelper.CacheProjectIconAsync(project.IconUrl, project.ProjectId, destPath, includeFileNameKey: false, token);

        ContentInstalledRegistry.MarkInstalled(target.Path, project.ProjectId, Path.GetFileName(destPath), project.Source,
                itemType == ContentType.DataPack ? world : "");
        installed(new(CatalogDestination.TargetContent, Message: string.Format(L10n.T("cb_installed_item"), project.Title)));
    }

    internal static async Task<(ModInstallResult Result, ModrinthVersionDownload? Version, string Message)> InstallModGraphCoreAsync(
        CatalogHit project,
        InstanceModel target,
        ModrinthVersionDownload? selected,
        Func<string>? getApiKey,
        Action<string> status,
        CancellationToken token,
        Func<ModrinthDependency, CancellationToken, Task<ModrinthVersionDownload?>>? resolveOverride = null,
        Func<ModrinthVersionDownload, string, CancellationToken, Task<bool>>? downloadOverride = null)
    {
        var game = target.Version ?? "";
        var loaders = CatalogMergeHelper.MapLoaders(target.LoaderType);
        var provider = project.Source;
        var key = provider == ContentSource.CurseForge ? getApiKey?.Invoke() : null;
        Task<ModrinthVersionDownload?> Resolve(ModrinthDependency dependency, CancellationToken ct) =>
            resolveOverride != null
                ? resolveOverride(dependency, ct)
                : provider == ContentSource.CurseForge
                    ? CurseForgeApiService.GetCompatibleModAsync(dependency.ProjectId, game, target.LoaderType, key, ct)
                    : ModrinthApiService.GetLatestVersionAsync(dependency.ProjectId, game, loaders, ct, dependency.VersionId);
        Task<bool> Download(ModrinthVersionDownload file, string path, CancellationToken ct) =>
            downloadOverride != null
                ? downloadOverride(file, path, ct)
                : CatalogDownloadHelper.StreamDownloadAsync([file.FileUrl], path, file.FileName, sha256Hex: null, status, ct, maxRounds: 2);

        status(string.Format(L10n.T("cb_resolving_for"), project.Title));
        var version = selected ?? await Resolve(new ModrinthDependency { ProjectId = project.ProjectId }, token);
        token.ThrowIfCancellationRequested();
        var result = version == null
            ? new ModInstallResult(ModInstallStatus.Incompatible, project.ProjectId)
            : await RequiredModInstaller.InstallAsync(target.Path, provider, project.ProjectId, version, game, loaders,
                Resolve, Download, token, target);
        version = result.Published ?? version;
        var message = result.Status switch
        {
            ModInstallStatus.Cancelled => L10n.T("install_cancelled"),
            ModInstallStatus.MissingRequiredDependency => string.Format(L10n.T("cb_required_missing"), result.ProjectId),
            ModInstallStatus.Incompatible => string.Format(L10n.T("mp_no_compat_ver"), result.ProjectId),
            ModInstallStatus.Installed when result.Dependencies > 0 => string.Format(L10n.T("cb_installed_deps"), project.Title, result.Dependencies),
            ModInstallStatus.Installed => string.Format(L10n.T("cb_installed_item"), project.Title),
            _ => string.Format(L10n.T("cb_download_failed"), result.ProjectId)
        };
        status(message);
        return (result, version, message);
    }

    private async Task InstallModGraphAsync(CatalogHit project, InstanceModel target,
        ModrinthVersionDownload? selected, CancellationToken token,
        CatalogDestination destination = CatalogDestination.TargetFile)
    {
        started();
        DiscordPresenceService.SetInstallingContent(project.Title);
        var (result, version, message) = await InstallModGraphCoreAsync(
            project, target, selected, getApiKey, status, token,
            downloadOverride: (file, path, ct) => StreamDownloadAsync([file.FileUrl], path, file.FileName, ct));
        if (result.Status != ModInstallStatus.Installed) return;
        installed(new(destination, version!.VersionNumber, message));
    }
}

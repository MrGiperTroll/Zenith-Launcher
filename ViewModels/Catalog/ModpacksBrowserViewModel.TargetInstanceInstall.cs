using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.ViewModels;

public partial class ModpacksBrowserViewModel
{
    private string ResolveInstallGameVersion(InstanceModel target)
    {
        var activeVersion = EffectiveVersion;
        return !string.IsNullOrWhiteSpace(activeVersion) ? activeVersion : (target.Version ?? "");
    }

    private string[] ResolveInstallLoaders(InstanceModel target, ContentType itemType)
    {
        if (itemType != ContentType.Mod)
            return Array.Empty<string>();
        var activeLoaders = LoaderFacets;
        return activeLoaders.Length > 0 ? activeLoaders : CatalogMergeHelper.MapLoaders(target.LoaderType);
    }

    private async Task InstallToTargetInstanceLatestAsync(ModrinthProjectItemViewModel project)
    {
        var target = TargetInstance;
        if (target == null || project == null || project.IsInstalling) return;

        var itemType = ResolveTargetContentType(string.IsNullOrWhiteSpace(project.ProjectType) ? SelectedProjectType : project.ProjectType);
        var world = SelectedTargetWorld;
        if (itemType == ContentType.DataPack && string.IsNullOrWhiteSpace(world))
        {
            StatusText = L10n.T("cb_select_world_first");
            return;
        }

        var cts = new CancellationTokenSource();
        _installCts[project.ProjectId] = cts;
        var token = cts.Token;
        try
        {
            if (itemType == ContentType.Mod)
            {
                await InstallModGraphAsync(project, target, null, token);
                return;
            }
            var gameVersion = ResolveInstallGameVersion(target);
            if (itemType == ContentType.World)
            {
                await InstallCurseForgeWorldToTargetAsync(project, target, gameVersion, token);
                return;
            }

            if (project.Source == ContentSource.CurseForge)
            {
                await InstallCurseForgeContentToTargetAsync(project, target, itemType, gameVersion, token);
                return;
            }

            project.IsInstalling = true;
            OnPropertyChanged(nameof(ReinstallText));
            DiscordPresenceService.SetInstallingContent(project.Title);
            StatusText = string.Format(L10n.T("cb_resolving_for"), project.Title);

            var loaders = ResolveInstallLoaders(target, itemType);
            var version = await ModrinthApiService.GetLatestVersionAsync(project.ProjectId, gameVersion, loaders, token);
            if (version == null || string.IsNullOrWhiteSpace(version.FileUrl))
            {
                StatusText = string.Format(L10n.T("mp_no_compat_ver"), project.Title);
                return;
            }

            var targetFolder = itemType.InstallFolder(target.Path, world);
            Directory.CreateDirectory(targetFolder);
            var fileName = CatalogDownloadHelper.SanitizeFileName(version.FileName);
            var dest = Path.Combine(targetFolder, fileName);

            StatusText = string.Format(L10n.T("mp_downloading"), version.FileName);
            var downloaded = await StreamDownloadAsync(new[] { version.FileUrl }, dest, version.FileName, token);
            if (token.IsCancellationRequested) return;
            if (!downloaded)
            {
                StatusText = string.Format(L10n.T("cb_download_failed"), version.FileName);
                return;
            }

            if (itemType is ContentType.Shader or ContentType.DataPack)
                await CatalogDownloadHelper.CacheProjectIconAsync(project.IconUrl, project.ProjectId, dest, includeFileNameKey: false, token);

            ContentInstalledRegistry.MarkInstalled(target.Path, project.ProjectId, Path.GetFileName(dest), project.Source,
                itemType == ContentType.DataPack ? world : "");
            project.IsInstalled = true;
            project.InstalledVersion = version.VersionNumber;
            StatusText = string.Format(L10n.T("cb_installed_file"), project.Title, version.FileName);

            UpdateInstalledFlags();
            _onInstanceContentChanged?.Invoke();
            FlashInstalledFeedback();
        }
        catch (OperationCanceledException)
        {
            StatusText = L10n.T("install_cancelled");
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Target instance install failed for {project.Title}", ex);
            StatusText = string.Format(L10n.T("mp_install_failed"), ex.Message);
        }
        finally
        {
            if (_installCts.TryRemove(project.ProjectId, out var removedCts))
                removedCts.Dispose();
            project.IsInstalling = false;
            OnPropertyChanged(nameof(ReinstallText));
        }
    }

    private async Task InstallToTargetInstanceSpecificVersionAsync(ModrinthProjectItemViewModel project, ModrinthProjectVersion version)
    {
        var target = TargetInstance;
        if (target == null || project == null || project.IsInstalling) return;

        var itemType = ResolveTargetContentType(string.IsNullOrWhiteSpace(project.ProjectType) ? SelectedProjectType : project.ProjectType);
        var world = SelectedTargetWorld;
        if (itemType == ContentType.DataPack && string.IsNullOrWhiteSpace(world))
        {
            StatusText = L10n.T("cb_select_world_first");
            return;
        }

        var file = version.Files.FirstOrDefault(f => f.IsPrimary) ?? version.Files.FirstOrDefault();
        if (file == null || string.IsNullOrWhiteSpace(file.Url))
        {
            StatusText = string.Format(L10n.T("cb_no_download_file"), project.Title);
            return;
        }

        var cts = new CancellationTokenSource();
        _installCts[project.ProjectId] = cts;
        var token = cts.Token;
        try
        {
            project.IsInstalling = true;
            OnPropertyChanged(nameof(ReinstallText));
            StatusText = L10n.T("mi_installing");
            if (itemType == ContentType.Mod)
            {
                await InstallModGraphAsync(project, target, new ModrinthVersionDownload
                {
                    Id = version.Id, VersionNumber = version.VersionNumber, FileName = file.Filename, FileUrl = file.Url,
                    GameVersions = version.GameVersions, Loaders = version.Loaders, Dependencies = version.Dependencies
                }, token);
                return;
            }

            var targetFolder = itemType.InstallFolder(target.Path, world);
            Directory.CreateDirectory(targetFolder);
            var dest = Path.Combine(targetFolder, CatalogDownloadHelper.SanitizeFileName(file.Filename));

            var downloaded = await StreamDownloadAsync(new[] { file.Url }, dest, file.Filename, token);
            if (token.IsCancellationRequested) return;
            if (!downloaded)
            {
                StatusText = string.Format(L10n.T("cb_download_failed"), file.Filename);
                return;
            }

            if (itemType is ContentType.Shader or ContentType.DataPack)
                await CatalogDownloadHelper.CacheProjectIconAsync(project.IconUrl, project.ProjectId, dest, includeFileNameKey: false, token);

            ContentInstalledRegistry.MarkInstalled(target.Path, project.ProjectId, Path.GetFileName(dest), project.Source,
                itemType == ContentType.DataPack ? world : "");
            project.IsInstalled = true;
            project.InstalledVersion = version.VersionNumber;
            StatusText = string.Format(L10n.T("cb_installed_file"), project.Title, file.Filename);

            UpdateInstalledFlags();
            _onInstanceContentChanged?.Invoke();
            FlashInstalledFeedback();
        }
        catch (OperationCanceledException)
        {
            StatusText = L10n.T("install_cancelled");
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Target instance version install failed for {project.Title}", ex);
            StatusText = string.Format(L10n.T("mp_install_failed"), ex.Message);
        }
        finally
        {
            if (_installCts.TryRemove(project.ProjectId, out var removedCts))
                removedCts.Dispose();
            project.IsInstalling = false;
            OnPropertyChanged(nameof(ReinstallText));
        }
    }

    private async Task InstallCurseForgeWorldToTargetAsync(
        ModrinthProjectItemViewModel project,
        InstanceModel target,
        string gameVersion,
        CancellationToken token)
    {
        var apiKey = GetCurseForgeApiKey?.Invoke() ?? "";
        project.IsInstalling = true;
        OnPropertyChanged(nameof(ReinstallText));
        StatusText = L10n.T("cb_fetching_map");

        var fileInfo = await CurseForgeApiService.GetLatestMapFileAsync(project.ProjectId, gameVersion, apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
        {
            StatusText = string.Format(L10n.T("cb_no_map_file"), project.Title);
            return;
        }

        StatusText = string.Format(L10n.T("cb_downloading_item"), project.Title);
        var savesDir = Path.Combine(target.Path, "saves");
        Directory.CreateDirectory(savesDir);

        var tempZip = Path.Combine(Path.GetTempPath(), $"{project.ProjectId}_{fileInfo.FileId}.zip");
        try
        {
            var downloaded = await StreamDownloadAsync(new[] { fileInfo.DownloadUrl }, tempZip, fileInfo.FileName, token);
            if (token.IsCancellationRequested || !downloaded)
            {
                if (!token.IsCancellationRequested)
                    StatusText = string.Format(L10n.T("cb_failed_map"), project.Title);
                return;
            }

            StatusText = L10n.T("cb_extracting_map");
            var mapDirName = CatalogDownloadHelper.SanitizeFolderName(project.Title);
            var destMapDir = Path.Combine(savesDir, mapDirName);
            if (Directory.Exists(destMapDir))
            {
                int counter = 1;
                while (Directory.Exists($"{destMapDir} ({counter})")) counter++;
                destMapDir = $"{destMapDir} ({counter})";
            }
            Directory.CreateDirectory(destMapDir);

            await Task.Run(() =>
            {
                ZipHelper.SafeExtractZip(tempZip, destMapDir, overwriteFiles: true);
                var subDirs = Directory.GetDirectories(destMapDir);
                var rootFiles = Directory.GetFiles(destMapDir);
                if (subDirs.Length == 1 && rootFiles.Length == 0 && File.Exists(Path.Combine(subDirs[0], "level.dat")))
                {
                    var nested = subDirs[0];
                    foreach (var f in Directory.GetFiles(nested))
                        File.Move(f, Path.Combine(destMapDir, Path.GetFileName(f)), true);
                    foreach (var d in Directory.GetDirectories(nested))
                        Directory.Move(d, Path.Combine(destMapDir, Path.GetFileName(d)));
                    Directory.Delete(nested);
                }
            }, token);

            ContentInstalledRegistry.MarkInstalled(target.Path, project.ProjectId, Path.GetFileName(destMapDir), project.Source);
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); }
            catch (Exception ex) { LauncherLog.Error($"Failed to clean temp map archive '{tempZip}': {ex.Message}"); }
        }

        project.IsInstalled = true;
        RefreshTargetInstanceWorlds();
        UpdateInstalledFlags();
        StatusText = string.Format(L10n.T("cb_installed_worlds"), project.Title);
        FlashInstalledFeedback();
        _onInstanceContentChanged?.Invoke();
    }

    private async Task InstallCurseForgeContentToTargetAsync(
        ModrinthProjectItemViewModel project,
        InstanceModel target,
        ContentType itemType,
        string gameVersion,
        CancellationToken token)
    {
        var apiKey = GetCurseForgeApiKey?.Invoke() ?? "";
        project.IsInstalling = true;
        OnPropertyChanged(nameof(ReinstallText));
        StatusText = string.Format(L10n.T("cb_fetching_details"), project.Title);

        var loader = itemType == ContentType.Mod ? target.LoaderType : null;
        var world = SelectedTargetWorld;
        var fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, gameVersion, loader, apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
        {
            StatusText = string.Format(L10n.T("cb_no_download_file"), project.Title);
            return;
        }

        StatusText = L10n.T("mi_installing");
        var targetDir = itemType.InstallFolder(target.Path, world);
        Directory.CreateDirectory(targetDir);
        var destPath = Path.Combine(targetDir, CatalogDownloadHelper.SanitizeFileName(fileInfo.FileName));

        var downloaded = await StreamDownloadAsync(new[] { fileInfo.DownloadUrl }, destPath, fileInfo.FileName, token);
        if (token.IsCancellationRequested || !downloaded)
        {
            if (!token.IsCancellationRequested)
                StatusText = string.Format(L10n.T("cb_failed_download"), project.Title);
            return;
        }

        if (itemType is ContentType.Shader or ContentType.DataPack)
            await CatalogDownloadHelper.CacheProjectIconAsync(project.IconUrl, project.ProjectId, destPath, includeFileNameKey: false, token);

        ContentInstalledRegistry.MarkInstalled(target.Path, project.ProjectId, Path.GetFileName(destPath), project.Source,
                itemType == ContentType.DataPack ? world : "");
        project.IsInstalled = true;
        UpdateInstalledFlags();
        StatusText = string.Format(L10n.T("cb_installed_item"), project.Title);
        FlashInstalledFeedback();
        _onInstanceContentChanged?.Invoke();
    }

    private async Task InstallModGraphAsync(ModrinthProjectItemViewModel project, InstanceModel target,
        ModrinthVersionDownload? selected, CancellationToken token)
    {
        var game = target.Version ?? "";
        var loaders = CatalogMergeHelper.MapLoaders(target.LoaderType);
        var provider = project.Source;
        var key = provider == ContentSource.CurseForge ? GetCurseForgeApiKey?.Invoke() : null;
        Task<ModrinthVersionDownload?> Resolve(ModrinthDependency dependency, CancellationToken ct) =>
            provider == ContentSource.CurseForge
                ? CurseForgeApiService.GetCompatibleModAsync(dependency.ProjectId, game, target.LoaderType, key, ct)
                : ModrinthApiService.GetLatestVersionAsync(dependency.ProjectId, game, loaders, ct, dependency.VersionId);

        project.IsInstalling = true;
        OnPropertyChanged(nameof(ReinstallText));
        DiscordPresenceService.SetInstallingContent(project.Title);
        StatusText = string.Format(L10n.T("cb_resolving_for"), project.Title);
        var version = selected ?? await Resolve(new ModrinthDependency { ProjectId = project.ProjectId }, token);
        token.ThrowIfCancellationRequested();
        var result = version == null
            ? new ModInstallResult(ModInstallStatus.Incompatible, project.ProjectId)
            : await RequiredModInstaller.InstallAsync(target.Path, provider, project.ProjectId, version, game, loaders,
                Resolve, (file, path, ct) => StreamDownloadAsync([file.FileUrl], path, file.FileName, ct), token);
        StatusText = result.Status switch
        {
            ModInstallStatus.Cancelled => L10n.T("install_cancelled"),
            ModInstallStatus.MissingRequiredDependency => string.Format(L10n.T("cb_required_missing"), result.ProjectId),
            ModInstallStatus.Incompatible => string.Format(L10n.T("mp_no_compat_ver"), result.ProjectId),
            ModInstallStatus.Installed when result.Dependencies > 0 => string.Format(L10n.T("cb_installed_deps"), project.Title, result.Dependencies),
            ModInstallStatus.Installed => string.Format(L10n.T("cb_installed_item"), project.Title),
            _ => string.Format(L10n.T("cb_download_failed"), result.ProjectId)
        };
        if (result.Status != ModInstallStatus.Installed) return;
        project.IsInstalled = true;
        project.InstalledVersion = version!.VersionNumber;
        UpdateInstalledFlags();
        _onInstanceContentChanged?.Invoke();
        FlashInstalledFeedback();
    }

    private Task DeleteFromTargetInstanceAsync(ModrinthProjectItemViewModel project)
    {
        var target = TargetInstance;
        if (target == null || project == null) return Task.CompletedTask;

        try
        {
            var itemType = ResolveTargetContentType(string.IsNullOrWhiteSpace(project.ProjectType) ? SelectedProjectType : project.ProjectType);
            var deleted = ContentInstalledRegistry.DeleteInstalledProject(target.Path, itemType, SelectedTargetWorld, project);
            if (deleted)
            {
                project.IsInstalled = false;
                StatusText = string.Format(L10n.T("cb_deleted"), project.Title);
                UpdateInstalledFlags();
                _onInstanceContentChanged?.Invoke();
            }
            else
            {
                StatusText = string.Format(L10n.T("cb_delete_not_found"), project.Title);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Target instance delete failed for {project.Title}", ex);
            StatusText = string.Format(L10n.T("cs_delete_error"), ex.Message);
        }

        return Task.CompletedTask;
    }
}

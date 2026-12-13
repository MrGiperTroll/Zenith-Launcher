using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.ViewModels;

public partial class ModpacksBrowserViewModel
{
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task InstallAsync(ModrinthProjectItemViewModel project)
    {
        await InstallLatestAsync(project);
    }

    private Task<bool> StreamDownloadAsync(
        IReadOnlyList<string> urls,
        string destPath,
        string displayName,
        CancellationToken ct,
        int maxRounds = 2) =>
        CatalogDownloadHelper.StreamDownloadAsync(urls, destPath, displayName, sha256Hex: null, msg => StatusText = msg, ct, maxRounds);

    private async Task DownloadAndInstallModpackArchiveAsync(
        ModrinthProjectItemViewModel project,
        string downloadUrl,
        string fileName,
        string installedVersion,
        CancellationToken token)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"zenith_modpack_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var zipPath = Path.Combine(tempDir, Path.GetFileName(fileName));

        bool zipDownloaded;
        try
        {
            zipDownloaded = await StreamDownloadAsync(new[] { downloadUrl }, zipPath, fileName, token);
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
                StatusText = L10n.T("mp_download_failed_plain");
            return;
        }

        var instance = await ModpackInstallerService.InstallModpackFromZipAsync(
            project,
            zipPath,
            tempDir,
            _instanceService,
            GetCurseForgeApiKey,
            SelectedVersion,
            msg => StatusText = msg,
            installedVersion,
            token);
        if (instance != null)
        {
            project.IsInstalled = true;
            StatusText = string.Format(L10n.T("cb_installed_item"), project.Title);
            UpdateInstalledFlags();
            _onInstalled?.Invoke();
        }
    }

    private async Task InstallLatestAsync(ModrinthProjectItemViewModel project)
    {
        if (project == null || project.IsInstalling) return;
        var cts = new CancellationTokenSource();
        _installCts[project.ProjectId] = cts;
        var token = cts.Token;
        try
        {
            if (project.Source == ContentSource.CurseForge)
            {
                var apiKey = GetCurseForgeApiKey?.Invoke() ?? "";
                project.IsInstalling = true;
                OnPropertyChanged(nameof(ReinstallText));

                if (project.ProjectType == "world" || SelectedProjectType == "world")
                {
                    await InstallCurseForgeWorldAsync(project, apiKey, token);
                    return;
                }
                if (project.ProjectType == "modpack" || SelectedProjectType == "modpack")
                {
                    StatusText = string.Format(L10n.T("mp_fetching_modpack"), project.Title);
                    var fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, SelectedVersion, null, apiKey, token);
                    if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
                    {
                        fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, null, null, apiKey, token);
                    }
                    if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
                    {
                        StatusText = string.Format(L10n.T("cb_no_download_file"), project.Title);
                        return;
                    }

                    StatusText = string.Format(L10n.T("mp_downloading"), fileInfo.FileName);
                    await DownloadAndInstallModpackArchiveAsync(project, fileInfo.DownloadUrl, fileInfo.FileName, fileInfo.FileName, token);
                    return;
                }

                await InstallCurseForgeContentToSelectedAsync(project, apiKey, token);
                return;
            }

            if (project.ProjectType == "world" || SelectedProjectType == "world")
            {
                var worldVersion = await ModrinthApiService.GetLatestVersionAsync(project.ProjectId, SelectedVersion, Array.Empty<string>(), token);
                if (worldVersion == null)
                {
                    StatusText = string.Format(L10n.T("mp_no_compat_ver"), project.Title);
                }
                return;
            }

            var version = await ModrinthApiService.GetLatestVersionAsync(project.ProjectId, SelectedVersion, Array.Empty<string>(), token);
            if (version == null)
            {
                StatusText = string.Format(L10n.T("mp_no_compat_ver"), project.Title);
                return;
            }

            var file = version.FileUrl;
            if (string.IsNullOrWhiteSpace(file)) return;

            project.IsInstalling = true;
            OnPropertyChanged(nameof(ReinstallText));
            StatusText = L10n.T("mi_installing");

            if (SelectedProjectType != "modpack")
            {
                await InstallContentFileToSelectedAsync(project, file, version.FileName, cacheIcon: false, token);
                return;
            }

            await DownloadAndInstallModpackArchiveAsync(project, file, version.FileName, version.VersionNumber, token);
        }
        catch (OperationCanceledException)
        {
            StatusText = L10n.T("install_cancelled");
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to quick-install modpack {project.Title}", ex);
            StatusText = string.Format(L10n.T("mp_install_failed"), ex.Message);
        }
        finally
        {
            if (_installCts.TryRemove(project.ProjectId, out var removedCts))
            {
                removedCts.Dispose();
            }
            project.IsInstalling = false;
            OnPropertyChanged(nameof(ReinstallText));
        }
    }

    private async Task InstallCurseForgeWorldAsync(ModrinthProjectItemViewModel project, string apiKey, CancellationToken token)
    {
        StatusText = L10n.T("cb_fetching_map");
        var fileInfo = await CurseForgeApiService.GetLatestMapFileAsync(project.ProjectId, SelectedVersion, apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
        {
            StatusText = string.Format(L10n.T("cb_no_map_file"), project.Title);
            return;
        }
        StatusText = L10n.T("mp_downloading_map");
        var targetInstance = _instanceService.GetSelectedInstance();
        if (targetInstance == null)
        {
            StatusText = L10n.T("mp_select_profile_first");
            return;
        }
        var savesDir = Path.Combine(targetInstance.Path, "saves");
        Directory.CreateDirectory(savesDir);
        var tempZip = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_{fileInfo.FileName}");
        try
        {
            var mapDownloaded = await StreamDownloadAsync(new[] { fileInfo.DownloadUrl }, tempZip, fileInfo.FileName, token);
            if (!mapDownloaded)
            {
                StatusText = L10n.T("mp_download_failed_plain");
                return;
            }
            StatusText = L10n.T("mp_extracting_map");
            try
            {
                ZipHelper.SafeExtractZip(tempZip, savesDir, overwriteFiles: true);
            }
            catch (Exception ex)
            {
                LauncherLog.Error("Failed to extract map", ex);
            }
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
        }
        project.IsInstalled = true;
        StatusText = string.Format(L10n.T("mp_installed_to"), project.Title, targetInstance.Name);
    }

    private async Task InstallCurseForgeContentToSelectedAsync(ModrinthProjectItemViewModel project, string apiKey, CancellationToken token)
    {
        var targetInstance = _instanceService.GetSelectedInstance();
        if (targetInstance == null)
        {
            StatusText = L10n.T("mp_select_profile_first");
            return;
        }

        StatusText = string.Format(L10n.T("cb_fetching_details"), project.Title);
        var fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, targetInstance.Version, targetInstance.LoaderType, apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
            fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, targetInstance.Version, null, apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
            fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, null, null, apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
        {
            StatusText = string.Format(L10n.T("mp_no_compat_file"), project.Title);
            return;
        }

        StatusText = string.Format(L10n.T("mp_downloading"), fileInfo.FileName);
        await InstallContentFileToSelectedAsync(project, fileInfo.DownloadUrl, fileInfo.FileName, cacheIcon: true, token);
    }

    private async Task InstallContentFileToSelectedAsync(
        ModrinthProjectItemViewModel project,
        string downloadUrl,
        string fileName,
        bool cacheIcon,
        CancellationToken token)
    {
        var targetInstance = _instanceService.GetSelectedInstance();
        if (targetInstance == null)
        {
            StatusText = L10n.T("mp_select_profile_first");
            return;
        }
        var targetDir = InstanceContentService.ResolveProjectTargetDir(targetInstance, project.ProjectType, SelectedProjectType);
        Directory.CreateDirectory(targetDir);
        var destPath = Path.Combine(targetDir, fileName);
        var downloaded = await StreamDownloadAsync(new[] { downloadUrl }, destPath, fileName, token);
        if (token.IsCancellationRequested) return;
        if (!downloaded)
        {
            StatusText = L10n.T("mp_download_failed_plain");
            return;
        }
        if (cacheIcon)
        {
            await CatalogDownloadHelper.CacheProjectIconAsync(project.IconUrl, project.ProjectId, destPath, includeFileNameKey: true, token);
        }
        project.IsInstalled = true;
        StatusText = string.Format(L10n.T("mp_installed_to"), project.Title, targetInstance.Name);
    }

    [RelayCommand]
    private void InstallSelectedVersion(ModrinthProjectVersion? version)
    {
        if (version == null) return;
        if (SelectedProject == null && FullProject != null)
        {
            SelectedProject = new ModrinthProjectItemViewModel
            {
                ProjectId = FullProject.Id,
                Title = FullProject.Title,
                Description = FullProject.Description,
                IconUrl = FullProject.IconUrl,
                Slug = FullProject.Slug,
                Author = FullProject.Author
            };
        }
        if (SelectedProject == null) return;
        IsVersionSelectorOpen = false;
        _ = InstallSpecificVersionAsync(SelectedProject, version);
    }

    private async Task InstallSpecificVersionAsync(ModrinthProjectItemViewModel project, ModrinthProjectVersion version)
    {
        if (project == null || project.IsInstalling) return;
        if (TargetInstance != null)
        {
            await InstallToTargetInstanceSpecificVersionAsync(project, version);
            return;
        }
        if (IsDataPacksTab || string.Equals(project.ProjectType, "datapack", StringComparison.OrdinalIgnoreCase))
        {
            OpenAddToInstanceModal(project);
            return;
        }
        var file = version.Files.FirstOrDefault(f => f.IsPrimary) ?? version.Files.FirstOrDefault();
        if (file == null || string.IsNullOrWhiteSpace(file.Url)) return;
        var cts = new CancellationTokenSource();
        _installCts[project.ProjectId] = cts;
        var token = cts.Token;
        try
        {
            project.IsInstalling = true;
            OnPropertyChanged(nameof(ReinstallText));
            StatusText = L10n.T("mi_installing");
            if (SelectedProjectType != "modpack")
            {
                await InstallContentFileToSelectedAsync(project, file.Url, file.Filename, cacheIcon: false, token);
                return;
            }

            await DownloadAndInstallModpackArchiveAsync(project, file.Url, file.Filename, version.VersionNumber, token);
        }
        catch (OperationCanceledException)
        {
            StatusText = L10n.T("install_cancelled");
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to install modpack {project.Title}", ex);
            StatusText = string.Format(L10n.T("mp_install_failed"), ex.Message);
        }
        finally
        {
            if (_installCts.TryRemove(project.ProjectId, out var removedCts))
            {
                removedCts.Dispose();
            }
            project.IsInstalling = false;
            OnPropertyChanged(nameof(ReinstallText));
        }
    }
}

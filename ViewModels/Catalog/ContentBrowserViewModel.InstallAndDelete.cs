using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.ViewModels;

public partial class ContentBrowserViewModel
{
    [ObservableProperty]
    private ModrinthProjectItemViewModel? _pendingDelete;

    [ObservableProperty]
    private bool _isDetailsInstallButtonHovered;

    private readonly ConcurrentDictionary<string, CancellationTokenSource> _installCts = new();

    public bool IsReinstallConfirmOpen => false;
    public bool IsDeleteConfirmOpen => PendingDelete != null;
    public string DeleteItemName => PendingDelete?.Title ?? "";
    public string DeleteConfirmText =>
        PendingDelete == null ? "" : string.Format(L10n.T("cb_delete_confirm"), PendingDelete.Title);

    partial void OnPendingDeleteChanged(ModrinthProjectItemViewModel? value)
    {
        OnPropertyChanged(nameof(IsDeleteConfirmOpen));
        OnPropertyChanged(nameof(DeleteItemName));
    }

    partial void OnIsDetailsInstallButtonHoveredChanged(bool value)
    {
        OnPropertyChanged(nameof(ReinstallText));
    }

    public void CancelInstall(ModrinthProjectItemViewModel project)
    {
        if (_installCts.TryRemove(project.ProjectId, out var cts))
        {
            try
            {
                cts.Cancel();
                cts.Dispose();
            }
            catch { }
        }
        project.IsInstalling = false;
        StatusText = L10n.T("install_cancelled");
        OnPropertyChanged(nameof(ReinstallText));
    }

    /// <summary>Button text: "Install" for new content, "Reinstall" for already-installed same version, "Install" for different version.</summary>
    public string ReinstallText
    {
        get
        {
            if (_showInstallFeedback) return L10n.T("mi_installed");
            if (SelectedProject is { IsInstalling: true })
            {
                return IsDetailsInstallButtonHovered ? L10n.T("btn_cancel") : L10n.T("mi_installing");
            }
            return SelectedProject is { IsInstalled: true }
                && (SelectedVersionForDetails == null
                    || string.Equals(SelectedVersionForDetails.VersionNumber, SelectedProject.InstalledVersion, StringComparison.OrdinalIgnoreCase))
                ? L10n.T("mi_reinstall")
                : L10n.T("mi_install");
        }
    }

    private void FlashInstalledFeedback()
    {
        _showInstallFeedback = true;
        OnPropertyChanged(nameof(ReinstallText));
        _ = Task.Delay(2000).ContinueWith(_ =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                _showInstallFeedback = false;
                OnPropertyChanged(nameof(ReinstallText));
            });
        });
    }

    [RelayCommand]
    private void DeleteOrInstall(ModrinthProjectItemViewModel project)
    {
        if (project == null) return;
        if (project.IsInstalling)
        {
            CancelInstall(project);
            return;
        }
        if (project.IsInstalled)
        {
            PendingDelete = project;
            return;
        }
        _ = InstallLatestAsync(project);
    }

    /// <summary>Main action button: install new or reinstall selected/current version.</summary>
    [RelayCommand]
    private void MainAction()
    {
        if (SelectedProject == null) return;
        if (SelectedProject.IsInstalling)
        {
            CancelInstall(SelectedProject);
            return;
        }
        if (SelectedVersionForDetails != null)
        {
            InstallSelectedVersion(SelectedVersionForDetails);
            return;
        }
        if (!SelectedProject.IsInstalled)
        {
            _ = InstallLatestAsync(SelectedProject);
            return;
        }
        OpenVersionSelector(SelectedProject);
    }

    private Task<bool> StreamDownloadAsync(
        IReadOnlyList<string> urls,
        string destPath,
        string displayName,
        string? sha256Hex,
        CancellationToken ct) =>
        CatalogDownloadHelper.StreamDownloadAsync(urls, destPath, displayName, sha256Hex, msg => StatusText = msg, ct);

    private async Task InstallLatestAsync(ModrinthProjectItemViewModel project)
    {
        if (project == null || project.IsInstalling) return;
        var cts = new CancellationTokenSource();
        _installCts[project.ProjectId] = cts;
        var token = cts.Token;
        try
        {
            var itemType = project.ProjectType?.ToLowerInvariant() switch
            {
                "mod" => ContentType.Mod,
                "resourcepack" => ContentType.ResourcePack,
                "shader" => ContentType.Shader,
                "datapack" => ContentType.DataPack,
                "world" => ContentType.World,
                _ => SelectedContentType
            };

            if (itemType == ContentType.World)
            {
                var apiKey = GetCurseForgeApiKey?.Invoke() ?? "";
                project.IsInstalling = true;
                StatusText = L10n.T("cb_fetching_map");
                var fileInfo = await CurseForgeApiService.GetLatestMapFileAsync(project.ProjectId, _gameVersion, apiKey, token);
                if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
                {
                    StatusText = string.Format(L10n.T("cb_no_map_file"), project.Title);
                    project.IsInstalling = false;
                    return;
                }

                StatusText = string.Format(L10n.T("cb_downloading_item"), project.Title);
                var savesDir = Path.Combine(_instancePath, "saves");
                Directory.CreateDirectory(savesDir);

                var tempZip = Path.Combine(Path.GetTempPath(), $"{project.ProjectId}_{fileInfo.FileId}.zip");
                try
                {
                    var mapDownloaded = await StreamDownloadAsync(new[] { fileInfo.DownloadUrl }, tempZip, fileInfo.FileName, null, token);
                    if (!mapDownloaded)
                    {
                        StatusText = string.Format(L10n.T("cb_failed_map"), project.Title);
                        project.IsInstalling = false;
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
                            try { Directory.Delete(nested); } catch { }
                        }
                    });

                    MarkInstalled(project.ProjectId, Path.GetFileName(destMapDir));
                }
                finally
                {
                    try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                }
                project.IsInstalled = true;
                UpdateInstalledFlags();
                StatusText = string.Format(L10n.T("cb_installed_worlds"), project.Title);
                FlashInstalledFeedback();
                _refreshAll?.Invoke();
                return;
            }

            if (project.Source == ContentSource.CurseForge)
            {
                var apiKey = GetCurseForgeApiKey?.Invoke() ?? "";
                project.IsInstalling = true;
                StatusText = string.Format(L10n.T("cb_fetching_details"), project.Title);
                var fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, _gameVersion, _loaderType, apiKey, token);
                if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
                {
                    StatusText = string.Format(L10n.T("cb_no_download_file"), project.Title);
                    project.IsInstalling = false;
                    return;
                }

                StatusText = L10n.T("mi_installing");
                var targetDir = itemType.InstallFolder(_instancePath, SelectedWorld);
                Directory.CreateDirectory(targetDir);
                var destPath = Path.Combine(targetDir, fileInfo.FileName);

                var cfDownloaded = await StreamDownloadAsync(new[] { fileInfo.DownloadUrl }, destPath, fileInfo.FileName, null, token);
                if (!cfDownloaded)
                {
                    StatusText = string.Format(L10n.T("cb_failed_download"), project.Title);
                    project.IsInstalling = false;
                    return;
                }

                MarkInstalled(project.ProjectId, fileInfo.FileName);
                project.IsInstalled = true;
                UpdateInstalledFlags();
                StatusText = string.Format(L10n.T("cb_installed_item"), project.Title);
                FlashInstalledFeedback();
                _refreshAll?.Invoke();
                return;
            }

            var loaders = SelectedContentType == ContentType.Mod ? CatalogMergeHelper.MapLoaders(_loaderType) : Array.Empty<string>();
            var version = await ModrinthApiService.GetLatestVersionAsync(project.ProjectId, _gameVersion, loaders, token);
            if (version == null)
            {
                StatusText = string.Format(L10n.T("cb_download_failed"), project.Title);
                return;
            }

            var targetFolder = SelectedContentType.InstallFolder(_instancePath, SelectedWorld);
            if (string.IsNullOrWhiteSpace(version.FileUrl)) return;

            project.IsInstalling = true;
            OnPropertyChanged(nameof(ReinstallText));
            StatusText = string.Format(L10n.T("mi_installing"));

            var dest = Path.Combine(targetFolder, CatalogDownloadHelper.SanitizeFileName(version.FileName));
            Directory.CreateDirectory(targetFolder);
            var mrDownloaded = await StreamDownloadAsync(new[] { version.FileUrl }, dest, version.FileName, null, token);
            if (token.IsCancellationRequested) return;
            if (!mrDownloaded)
            {
                StatusText = string.Format(L10n.T("cb_download_failed"), version.FileName);
                return;
            }

            if (SelectedContentType is ContentType.Shader or ContentType.DataPack)
            {
                await CatalogDownloadHelper.CacheProjectIconAsync(project.IconUrl, project.ProjectId, dest, includeFileNameKey: false, token);
            }

            try { MarkInstalled(project.ProjectId, Path.GetFileName(dest)); } catch { }

            StatusText = string.Format(L10n.T("cb_installed_file"), project.Title, version.FileName);
            project.IsInstalled = true;
            project.InstalledVersion = version.VersionNumber;
            UpdateInstalledFlags();
            _refreshAll?.Invoke();
            _reportStatus?.Invoke(StatusText);
            FlashInstalledFeedback();
        }
        catch (OperationCanceledException)
        {
            StatusText = L10n.T("install_cancelled");
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Content quick-install failed for {project.Title}", ex);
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
        var cts = new CancellationTokenSource();
        _installCts[project.ProjectId] = cts;
        var token = cts.Token;
        try
        {
            var targetFolder = SelectedContentType.InstallFolder(_instancePath, SelectedWorld);
            var file = version.Files.FirstOrDefault(f => f.IsPrimary) ?? version.Files.FirstOrDefault();
            if (file == null || string.IsNullOrWhiteSpace(file.Url)) return;

            project.IsInstalling = true;
            OnPropertyChanged(nameof(ReinstallText));
            StatusText = string.Format(L10n.T("mi_installing"));

            var dest = Path.Combine(targetFolder, CatalogDownloadHelper.SanitizeFileName(file.Filename));
            Directory.CreateDirectory(targetFolder);
            var downloaded = await StreamDownloadAsync(new[] { file.Url }, dest, file.Filename, null, token);
            if (token.IsCancellationRequested) return;
            if (!downloaded)
            {
                StatusText = string.Format(L10n.T("cb_download_failed"), file.Filename);
                return;
            }

            if (SelectedContentType is ContentType.Shader or ContentType.DataPack)
            {
                await CatalogDownloadHelper.CacheProjectIconAsync(project.IconUrl, project.ProjectId, dest, includeFileNameKey: false, token);
            }

            try { MarkInstalled(project.ProjectId, Path.GetFileName(dest)); } catch { }

            StatusText = string.Format(L10n.T("cb_installed_file"), project.Title, file.Filename);
            project.IsInstalled = true;
            project.InstalledVersion = version.VersionNumber;
            UpdateInstalledFlags();
            _refreshAll?.Invoke();
            _reportStatus?.Invoke(StatusText);
            FlashInstalledFeedback();
        }
        catch (OperationCanceledException)
        {
            StatusText = L10n.T("install_cancelled");
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Content install failed for {project.Title}", ex);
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

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task InstallAsync(ModrinthProjectItemViewModel project)
    {
        if (project == null || project.IsInstalling) return;

        if (project.Source == ContentSource.CurseForge)
        {
            await InstallLatestAsync(project);
            return;
        }

        if (SelectedContentType == ContentType.DataPack && string.IsNullOrWhiteSpace(SelectedWorld))
        {
            StatusText = L10n.T("cb_select_world_first");
            return;
        }

        var cts = new CancellationTokenSource();
        _installCts[project.ProjectId] = cts;
        var token = cts.Token;
        project.IsInstalling = true;
        OnPropertyChanged(nameof(ReinstallText));
        DiscordPresenceService.SetInstallingContent(project.Title);
        StatusText = string.Format(L10n.T("cb_resolving_for"), project.Title);
        try
        {
            var loaders = SelectedContentType == ContentType.Mod ? CatalogMergeHelper.MapLoaders(_loaderType) : Array.Empty<string>();
            var version = await ModrinthApiService.GetLatestVersionAsync(project.ProjectId, _gameVersion, loaders, token);

            if (version == null)
            {
                StatusText = string.Format(L10n.T("cb_no_match"), project.Title, FilterLabel);
                return;
            }

            var targetFolder = SelectedContentType.InstallFolder(_instancePath, SelectedWorld);
            Directory.CreateDirectory(targetFolder);

            var dest = Path.Combine(targetFolder, CatalogDownloadHelper.SanitizeFileName(version.FileName));
            if (File.Exists(dest))
            {
                StatusText = string.Format(L10n.T("cb_already_installed"), version.FileName);
                project.IsInstalled = true;
                return;
            }

            StatusText = string.Format(L10n.T("mp_downloading"), version.FileName);
            var mrDownloaded = await StreamDownloadAsync(new[] { version.FileUrl }, dest, version.FileName, null, token);
            if (token.IsCancellationRequested) return;
            if (!mrDownloaded)
            {
                StatusText = string.Format(L10n.T("cb_download_failed"), version.FileName);
                return;
            }

            if (SelectedContentType is ContentType.Shader or ContentType.DataPack)
            {
                await CatalogDownloadHelper.CacheProjectIconAsync(project.IconUrl, project.ProjectId, dest, includeFileNameKey: false, token);
            }

            try { MarkInstalled(project.ProjectId, Path.GetFileName(dest)); } catch { }

            StatusText = string.Format(L10n.T("cb_installed_file"), project.Title, version.FileName);
            project.IsInstalled = true;
            project.InstalledVersion = version.VersionNumber;
            UpdateInstalledFlags();

            if (SelectedContentType == ContentType.Mod && version.Dependencies.Count > 0)
            {
                var required = version.Dependencies.Where(d => d.DependencyType.Equals("required", StringComparison.OrdinalIgnoreCase)).ToList();
                if (required.Count > 0)
                {
                    StatusText = string.Format(L10n.T("cb_installing_deps"), required.Count);
                    foreach (var dep in required)
                    {
                        token.ThrowIfCancellationRequested();
                        await InstallDependencyAsync(dep, targetFolder, token);
                    }
                    StatusText = string.Format(L10n.T("cb_installed_deps"), project.Title, required.Count);
                    UpdateInstalledFlags();
                }
            }

            _refreshAll?.Invoke();
            _reportStatus?.Invoke(StatusText);
            FlashInstalledFeedback();
        }
        catch (OperationCanceledException)
        {
            StatusText = L10n.T("install_cancelled");
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Content install failed for {project.Title}", ex);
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

    private async Task InstallDependencyAsync(ModrinthDependency dep, string targetFolder, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var loaders = CatalogMergeHelper.MapLoaders(_loaderType);
            var depVersion = await ModrinthApiService.GetLatestVersionAsync(dep.ProjectId, _gameVersion, loaders, token);
            if (depVersion == null || string.IsNullOrWhiteSpace(depVersion.FileUrl)) return;
            var depFileName = CatalogDownloadHelper.SanitizeFileName(depVersion.FileName);
            var depDest = Path.Combine(targetFolder, depFileName);
            if (File.Exists(depDest))
            {
                MarkInstalled(dep.ProjectId, depFileName);
                return;
            }

            if (await StreamDownloadAsync(new[] { depVersion.FileUrl }, depDest, depVersion.FileName, null, token))
            {
                MarkInstalled(dep.ProjectId, depFileName);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to install dependency {dep.ProjectId}", ex);
        }
    }

    [RelayCommand]
    private void CancelDelete() => PendingDelete = null;

    [RelayCommand]
    private void ConfirmDelete()
    {
        var project = PendingDelete;
        if (project == null) return;
        PendingDelete = null;
        _ = DeleteAsync(project);
    }

    private Task DeleteAsync(ModrinthProjectItemViewModel project)
    {
        if (project == null) return Task.CompletedTask;
        try
        {
            var deleted = ContentInstalledRegistry.DeleteInstalledProject(_instancePath, SelectedContentType, SelectedWorld, project);
            project.IsInstalled = deleted;
            if (deleted)
            {
                StatusText = string.Format(L10n.T("cb_deleted"), project.Title);
                UpdateInstalledFlags();
                _refreshAll?.Invoke();
                _reportStatus?.Invoke(StatusText);
            }
            else
            {
                StatusText = string.Format(L10n.T("cb_delete_not_found"), project.Title);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Content delete failed for {project.Title}", ex);
            StatusText = string.Format(L10n.T("mp_install_failed"), ex.Message);
        }
        return Task.CompletedTask;
    }

    private void MarkInstalled(string projectId, string fileName) =>
        ContentInstalledRegistry.MarkInstalled(_instancePath, projectId, fileName);

    private void UpdateInstalledFlags() =>
        ContentInstalledRegistry.UpdateInstalledFlags(_instancePath, SelectedContentType, SelectedWorld, Results);
}

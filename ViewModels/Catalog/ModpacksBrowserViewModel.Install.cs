using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using static ZenithLauncher.Services.CatalogFirstPageCache;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.ViewModels;

public partial class ModpacksBrowserViewModel
{
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task InstallAsync(ModrinthProjectItemViewModel project)
    {
        var effectiveType = string.IsNullOrWhiteSpace(project.ProjectType) ? SelectedProjectType : project.ProjectType;
        if (TargetInstance == null &&
            string.Equals(effectiveType, "modpack", StringComparison.OrdinalIgnoreCase) &&
            (BrowserVersionFilter.SelectedVersions.Count > 1 || EffectiveLoaderFacets.Length > 1))
        {
            OpenProjectVersionsForSelection(project);
            return;
        }
        await InstallLatestAsync(project);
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
                Author = FullProject.Author,
                ProjectType = FullProject.ProjectType,
                Source = FullProject.Source
            };
        }
        if (SelectedProject == null) return;
        _ = InstallSpecificVersionAsync(SelectedProject, version);
    }

    private async Task InstallSpecificVersionAsync(ModrinthProjectItemViewModel project, ModrinthProjectVersion version)
    {
        if (project == null || project.IsInstalling) return;
        if (TargetInstance != null)
        {
            await RunInstallAsync(project, TargetInstance, version);
            return;
        }
        var effectiveType = string.IsNullOrWhiteSpace(project.ProjectType) ? SelectedProjectType : project.ProjectType;
        if (string.Equals(effectiveType, "datapack", StringComparison.OrdinalIgnoreCase))
        {
            OpenAddToInstanceModalWithVersion(project, version);
            return;
        }
        await RunInstallAsync(project, null, version);
    }

    private Task InstallLatestAsync(ModrinthProjectItemViewModel project) => RunInstallAsync(project, null, null);

    private async Task RunInstallAsync(ModrinthProjectItemViewModel project, InstanceModel? target,
        ModrinthProjectVersion? version)
    {
        if (project == null || project.IsInstalling) return;
        var installKey = InstallKey(project);
        var cts = new CancellationTokenSource();
        if (!_installCts.TryAdd(installKey, cts))
        {
            cts.Dispose();
            return;
        }
        var token = cts.Token;
        CatalogInstallCoordinator? operation = null;
        try
        {
            var gameVersion = EffectiveVersion;
            var projectType = SelectedProjectType;
            var notifyTarget = CaptureTargetRefresh(target);
            var loaders = EffectiveLoaderFacets;
            operation = new CatalogInstallCoordinator(_instanceService, GetCurseForgeApiKey,
                () => gameVersion, () => projectType,
                msg => { if (!token.IsCancellationRequested && _installCts.TryGetValue(installKey, out var live) && live == cts) StatusText = msg; },
                () =>
                {
                    if (token.IsCancellationRequested) return;
                    project.IsInstalling = true;
                    OnPropertyChanged(nameof(ReinstallText));
                }, result =>
                {
                    if (!token.IsCancellationRequested)
                        ApplyInstallation(project, result, notifyTarget);
                }, Providers, DownloadService, selectedLoaders: loaders);
            var selectedHit = Snapshot(project);
            var pack = project.InterruptedPack;
            if (pack == null && target == null && version == null && selectedHit.ProjectType == "modpack" && selectedHit.Source != ContentSource.Plugin)
            {
                // A user can click before the background page batch has hydrated this card.
                pack = await Task.Run(() => PackResumeStore.Read(selectedHit), token);
                token.ThrowIfCancellationRequested();
            }
            if (target == null && version == null && pack != null)
            {
                project.IsInstalling = true;
                OnPropertyChanged(nameof(ReinstallText));
                await operation.ResumePackAsync(pack, token);
            }
            else if (target == null)
                await operation.InstallAsync(selectedHit, version, token);
            else
                await operation.InstallToTargetAsync(Snapshot(project), target, EffectiveVersion, SelectedTargetWorld, version, token);
        }
        catch (OperationCanceledException)
        {
            if (!_installCts.TryGetValue(installKey, out var active) || ReferenceEquals(active, cts))
                StatusText = L10n.T("install_cancelled");
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                var context = (target != null, version != null) switch
                {
                    (true, true) => "Target instance version install failed for",
                    (true, false) => "Target instance install failed for",
                    (false, true) => "Failed to install modpack",
                    _ => "Failed to quick-install modpack"
                };
                LauncherLog.Error($"{context} {project.Title}", ex);
                StatusText = string.Format(L10n.T("mp_install_failed"), ex.Message);
            }
        }
        finally
        {
            var removedCurrent = _installCts.TryRemove(new System.Collections.Generic.KeyValuePair<(string Source, string ProjectId), CancellationTokenSource>(installKey, cts));
            if (removedCurrent && target == null)
            {
                if (!token.IsCancellationRequested && operation?.Interrupted is { } pending)
                    _interruptedPacks[installKey] = pending;
                else
                    _interruptedPacks.TryRemove(installKey, out _);
                ApplyPackTransfer(project);
                foreach (var card in Results)
                    if (InstallKey(card) == installKey) ApplyPackTransfer(card);
                if (SelectedProject is { } selected && InstallKey(selected) == installKey)
                    ApplyPackTransfer(selected);
            }
            cts.Dispose();
            if (removedCurrent || !_installCts.ContainsKey(installKey))
                project.IsInstalling = false;
            OnPropertyChanged(nameof(ReinstallText));
        }
    }

    private void ApplyInstallation(ModrinthProjectItemViewModel project, CatalogInstallation result, Action? notifyTarget)
    {
        if (TargetInstance != null || result.Destination == CatalogDestination.Pack)
        {
            project.IsInstalled = true;
            if (result.Version != null) project.InstalledVersion = result.Version;
        }
        if (result.Destination == CatalogDestination.TargetWorld) RefreshTargetInstanceWorlds();
        if (result.Destination is CatalogDestination.TargetWorld or CatalogDestination.TargetContent)
        {
            UpdateInstalledFlags();
            StatusText = result.Message!;
            FlashInstalledFeedback();
            notifyTarget?.Invoke();
            return;
        }
        if (result.Message != null) StatusText = result.Message;
        UpdateInstalledFlags();
        if (result.Destination == CatalogDestination.Pack)
        {
            FlashInstalledFeedback();
            _onInstalled?.Invoke();
        }
        else
        {
            notifyTarget?.Invoke();
            if (TargetInstance != null)
                FlashInstalledFeedback();
        }
    }

    private Task InstallToTargetInstanceLatestAsync(ModrinthProjectItemViewModel project) =>
        TargetInstance is { } target ? RunInstallAsync(project, target, null) : Task.CompletedTask;

    private Task DeleteFromTargetInstanceAsync(ModrinthProjectItemViewModel project)
    {
        var target = TargetInstance;
        if (target == null || project == null) return Task.CompletedTask;

        try
        {
            var deleted = CatalogProfileSession.DeleteContent(target, Snapshot(project), SelectedProjectType, SelectedTargetWorld);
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

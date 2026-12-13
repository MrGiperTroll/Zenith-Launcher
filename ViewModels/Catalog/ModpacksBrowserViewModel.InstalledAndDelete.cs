using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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

public partial class ModpacksBrowserViewModel
{
    [ObservableProperty] private ModrinthProjectItemViewModel? _pendingDelete;
    [ObservableProperty] private bool _isReinstallConfirmOpen;
    [ObservableProperty] private bool _canConfirmReinstall;
    [ObservableProperty] private int _reinstallCountdownSeconds;
    [ObservableProperty] private string _reinstallConfirmTitle = "";
    [ObservableProperty] private string _reinstallConfirmMessage = "";
    [ObservableProperty] private bool _isDetailsInstallButtonHovered;

    private CancellationTokenSource? _reinstallCts;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _installCts = new();
    private int _installedFlagsGeneration;
    private string? _pendingPackInstanceId;

    public string ReinstallConfirmButtonText => ReinstallCountdownSeconds > 0
        ? $"{L10n.T("mi_reinstall")} ({ReinstallCountdownSeconds})"
        : L10n.T("mi_reinstall");

    public bool IsDeleteConfirmOpen => PendingDelete != null;
    public string DeleteItemName => PendingDelete?.Title ?? "";
    public string DeleteConfirmText =>
        PendingDelete == null ? "" : string.Format(L10n.T("cb_delete_confirm"), PendingDelete.Title);

    partial void OnPendingDeleteChanged(ModrinthProjectItemViewModel? value)
    {
        _pendingPackInstanceId = value != null && TargetInstance == null
            ? ResolveSinglePack(value)?.Id : null;
        OnPropertyChanged(nameof(IsDeleteConfirmOpen));
        OnPropertyChanged(nameof(DeleteItemName));
        OnPropertyChanged(nameof(DeleteConfirmText));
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

    /// <summary>Button text: "Install" for new content or different version, "Reinstall" only if the selected version is already installed.</summary>
    public string ReinstallText
    {
        get
        {
            if (_showInstallFeedback) return L10n.T("mi_installed");
            if (SelectedProject is { IsInstalling: true })
            {
                return IsDetailsInstallButtonHovered ? L10n.T("btn_cancel") : L10n.T("mi_installing");
            }
            if (SelectedProject == null || !SelectedProject.IsInstalled) return L10n.T("mi_install");

            if (TargetInstance != null)
            {
                return SelectedVersionForDetails == null ||
                       string.Equals(SelectedVersionForDetails.VersionNumber, SelectedProject.InstalledVersion, StringComparison.OrdinalIgnoreCase)
                    ? L10n.T("mi_reinstall")
                    : L10n.T("mi_install");
            }

            var instances = _instanceService.GetInstances();
            if (SelectedVersionForDetails != null)
            {
                var verNum = SelectedVersionForDetails.VersionNumber;
                var verId = SelectedVersionForDetails.Id;
                bool isVersionInstalled = instances.Any(i => IsModpackInstanceMatch(i, SelectedProject) &&
                    (!string.IsNullOrEmpty(i.ModpackVersion) &&
                     (string.Equals(i.ModpackVersion, verNum, StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(i.ModpackVersion, verId, StringComparison.OrdinalIgnoreCase))));

                return isVersionInstalled ? L10n.T("mi_reinstall") : L10n.T("mi_install");
            }

            if (!string.IsNullOrEmpty(SelectedProject.InstalledVersion))
            {
                return L10n.T("mi_reinstall");
            }

            return L10n.T("mi_reinstall");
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

    private static bool IsModpackInstanceMatch(InstanceModel instance, ModrinthProjectItemViewModel project)
    {
        if (project.ProjectType != "modpack" || string.IsNullOrWhiteSpace(project.ProjectId) ||
            !string.Equals(instance.ModpackId, project.ProjectId, StringComparison.Ordinal))
            return false;

        // Legacy profiles have no source. CurseForge IDs are numeric; an all-digit
        // legacy ID alone cannot prove which catalog owns the installation.
        return instance.ModpackSource is { } source
            ? source == project.Source
            : project.IsModrinth && !project.ProjectId.All(char.IsAsciiDigit);
    }

    private InstanceModel? ResolveSinglePack(ModrinthProjectItemViewModel project)
    {
        var matches = _instanceService.GetInstances()
            .Where(i => IsModpackInstanceMatch(i, project)).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    public void UpdateInstalledFlags()
    {
        _ = UpdateInstalledFlagsAsync();
    }

    public Task UpdateInstalledFlagsAsync()
    {
        var flagGen = Interlocked.Increment(ref _installedFlagsGeneration);
        var searchGen = _searchGeneration;
        var items = Results.ToList();

        if (items.Count == 0)
            return Task.CompletedTask;

        if (TargetInstance is { } target)
        {
            var instancePath = target.Path;
            var contentType = ResolveTargetContentType(SelectedProjectType);
            var selectedWorld = SelectedTargetWorld ?? "";

            return Task.Run(async () =>
            {
                var states = ContentInstalledRegistry.ResolveInstalledStates(instancePath, contentType, selectedWorld, items);
                if (flagGen != _installedFlagsGeneration || searchGen != _searchGeneration)
                    return;

                void ApplyStates()
                {
                    if (flagGen != _installedFlagsGeneration || searchGen != _searchGeneration)
                        return;
                    foreach (var (item, isInstalled) in states)
                        item.IsInstalled = isInstalled;
                }

                if (Avalonia.Application.Current != null)
                    await Dispatcher.UIThread.InvokeAsync(ApplyStates);
                else
                    ApplyStates();
            });
        }

        var instances = _instanceService.GetInstances().ToList();

        return Task.Run(async () =>
        {
            var updates = new List<(ModrinthProjectItemViewModel Item, bool IsInstalled, string GameVersion, string PackVersion)>(items.Count);

            foreach (var p in items)
            {
                if (flagGen != _installedFlagsGeneration || searchGen != _searchGeneration)
                    return;

                var matching = instances.FirstOrDefault(i => IsModpackInstanceMatch(i, p));
                updates.Add((p, matching != null, matching?.Version ?? "", matching?.ModpackVersion ?? ""));
            }

            void ApplyUpdates()
            {
                if (flagGen != _installedFlagsGeneration || searchGen != _searchGeneration)
                    return;

                foreach (var (item, isInstalled, gameVer, packVer) in updates)
                {
                    if (isInstalled)
                    {
                        item.InstalledGameVersion = gameVer;
                        item.InstalledVersion = packVer;
                    }
                    item.IsInstalled = isInstalled;
                }
            }

            if (Avalonia.Application.Current != null)
                await Dispatcher.UIThread.InvokeAsync(ApplyUpdates);
            else
                ApplyUpdates();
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
        if (TargetInstance != null)
        {
            _ = InstallToTargetInstanceLatestAsync(project);
            return;
        }
        if (project.ProjectType != "modpack" && SelectedProjectType != "modpack")
        {
            OpenAddToInstanceModal(project);
            return;
        }
        _ = InstallLatestAsync(project);
    }

    [RelayCommand]
    private void CancelDelete() => PendingDelete = null;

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

        if (TargetInstance != null)
        {
            if (SelectedVersionForDetails != null)
            {
                InstallSelectedVersion(SelectedVersionForDetails);
                return;
            }
            if (!SelectedProject.IsInstalled)
            {
                _ = InstallToTargetInstanceLatestAsync(SelectedProject);
                return;
            }
            OpenVersionSelector(SelectedProject);
            return;
        }

        if (IsDataPacksTab || string.Equals(SelectedProject.ProjectType, "datapack", StringComparison.OrdinalIgnoreCase))
        {
            OpenAddToInstanceModal(SelectedProject);
            return;
        }

        bool isReinstall = ReinstallText == L10n.T("mi_reinstall");
        if (isReinstall)
        {
            StartReinstallConfirmation();
            return;
        }

        if (SelectedVersionForDetails != null)
        {
            InstallSelectedVersion(SelectedVersionForDetails);
            return;
        }
        OpenVersionSelector(SelectedProject);
    }

    private void StartReinstallConfirmation()
    {
        _reinstallCts?.Cancel();
        _reinstallCts?.Dispose();
        _reinstallCts = new CancellationTokenSource();
        var token = _reinstallCts.Token;

        var projTitle = SelectedProject?.Title ?? "Modpack";
        var verStr = SelectedVersionForDetails?.VersionNumber ?? SelectedProject?.InstalledVersion ?? "";
        ReinstallConfirmTitle = $"{L10n.T("mi_reinstall")}: {projTitle}";
        ReinstallConfirmMessage = !string.IsNullOrWhiteSpace(verStr)
            ? $"Files for {projTitle} ({verStr}) will be overwritten. Are you sure you want to reinstall?"
            : $"Files for {projTitle} will be overwritten. Are you sure you want to reinstall?";

        CanConfirmReinstall = false;
        ReinstallCountdownSeconds = 3;
        OnPropertyChanged(nameof(ReinstallConfirmButtonText));
        IsReinstallConfirmOpen = true;

        _ = Task.Run(async () =>
        {
            try
            {
                for (int s = 3; s > 0; s--)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        ReinstallCountdownSeconds = s;
                        OnPropertyChanged(nameof(ReinstallConfirmButtonText));
                    });
                    await Task.Delay(1000, token);
                }

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    ReinstallCountdownSeconds = 0;
                    CanConfirmReinstall = true;
                    OnPropertyChanged(nameof(ReinstallConfirmButtonText));
                });
            }
            catch (OperationCanceledException)
            {
                // Cancelled by user
            }
        }, token);
    }

    [RelayCommand]
    private void CancelReinstall()
    {
        _reinstallCts?.Cancel();
        _reinstallCts?.Dispose();
        _reinstallCts = null;
        IsReinstallConfirmOpen = false;
        CanConfirmReinstall = false;
        ReinstallCountdownSeconds = 0;
    }

    [RelayCommand]
    private void ConfirmReinstall()
    {
        if (!CanConfirmReinstall || SelectedProject == null) return;
        CancelReinstall();

        if (SelectedVersionForDetails != null)
        {
            InstallSelectedVersion(SelectedVersionForDetails);
            return;
        }
        OpenVersionSelector(SelectedProject);
    }

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        var project = PendingDelete;
        if (project == null) return;
        var confirmedId = _pendingPackInstanceId;
        PendingDelete = null;
        if (TargetInstance != null)
        {
            await DeleteFromTargetInstanceAsync(project);
            return;
        }
        await DeleteModpackAsync(project, confirmedId);
    }

    private async Task DeleteModpackAsync(ModrinthProjectItemViewModel project, string? confirmedId)
    {
        if (project == null) return;
        try
        {
            var instance = ResolveSinglePack(project);
            if (instance == null || instance.Id != confirmedId)
            {
                StatusText = L10n.T("cb_delete_choose_profile");
                return;
            }

            await _instanceService.DeleteInstanceAsync(instance.Id);
            project.IsInstalled = false;
            StatusText = string.Format(L10n.T("cb_deleted"), project.Title);
            UpdateInstalledFlags();
            _onInstalled?.Invoke();
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Modpack delete failed for {project.Title}", ex);
            StatusText = string.Format(L10n.T("cs_delete_error"), ex.Message);
        }
    }
}

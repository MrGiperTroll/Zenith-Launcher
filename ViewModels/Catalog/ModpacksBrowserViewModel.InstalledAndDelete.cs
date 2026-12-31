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
using static ZenithLauncher.Services.CatalogFirstPageCache;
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
    private readonly ConcurrentDictionary<(string Source, string ProjectId), Services.Catalog.PackTransfer> _interruptedPacks = new();
    private readonly ConcurrentDictionary<(string Source, string ProjectId), CancellationTokenSource> _installCts = new();
    private int _installedFlagsGeneration;
    private string? _pendingPackInstanceId;

    private static (string Source, string ProjectId) InstallKey(ModrinthProjectItemViewModel project) =>
        ((project.Origin?.ProviderId ?? project.Source.ToString()).Trim().ToLowerInvariant(), project.ProjectId ?? string.Empty);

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
            ? _profiles.ResolveSinglePack(Snapshot(value), BrowserVersionFilter.SelectedVersions)?.Id : null;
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
        if (_installCts.TryRemove(InstallKey(project), out var cts))
        {
            try
            {
                _interruptedPacks.TryRemove(InstallKey(project), out _);
                project.InterruptedPack = null;
                cts.Cancel();
            }
            catch (ObjectDisposedException) { }
        }
        project.IsInstalling = false;
        StatusText = L10n.T("install_cancelled");
        OnPropertyChanged(nameof(ReinstallText));
    }

    // The header reflects project status at rest. Hover exposes the selected version's action.
    public string ReinstallText => SelectedProject is { InterruptedPack: not null, IsInstalling: false } && TargetInstance == null
        ? L10n.T("pack_manual_continue")
        : SelectedProject is { IsInstalled: true, IsInstalling: false } && !IsDetailsInstallButtonHovered
        ? L10n.T("mi_installed")
        : SelectedVersionActionText;

    private string SelectedVersionActionText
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

            return SelectedVersionForDetails == null || _profiles.HasPackVersion(Snapshot(SelectedProject), SelectedVersionForDetails)
                ? L10n.T("mi_reinstall") : L10n.T("mi_install");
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

    internal Func<IReadOnlyList<CatalogHit>, Func<bool>, Dictionary<int, PackTransfer>> ReadPackResumes { get; init; } = PackResumeStore.ReadBatch;

    private void ApplyPackTransfer(ModrinthProjectItemViewModel item, PackTransfer? persisted = null)
    {
        if (TargetInstance != null) { item.InterruptedPack = null; return; }
        if (!_interruptedPacks.IsEmpty && _interruptedPacks.TryGetValue(InstallKey(item), out var pending))
            persisted = pending;
        item.InterruptedPack = persisted?.Project.Origin == item.Origin ? persisted : null;
    }

    public void UpdateInstalledFlags()
    {
        _ = UpdateInstalledFlagsAsync();
    }

    public async Task UpdateInstalledFlagsAsync()
    {
        var flagGen = Interlocked.Increment(ref _installedFlagsGeneration);
        var searchGen = _searchGeneration;
        bool Stale() => flagGen != Volatile.Read(ref _installedFlagsGeneration) || searchGen != Volatile.Read(ref _searchGeneration);
        var collection = Results;
        var items = collection.ToList();
        // Author/deep-link details can be open without a matching search result.
        if (SelectedProject is { } selected && !items.Contains(selected))
            items.Add(selected);
        if (items.Count == 0) return;

        var hits = items.Select(Snapshot).ToList();
        var probe = TargetInstance == null && hits.Any(hit => hit.Source != ContentSource.Plugin && hit.ProjectType == "modpack");
        var revision = PackResumeStore.Revision;
        var states = await _profiles.StatesAsync(hits, TargetInstance?.Path,
            SelectedProjectType, SelectedTargetWorld ?? "", Stale,
            TargetInstance == null ? BrowserVersionFilter.SelectedVersions : null).ConfigureAwait(false);
        if (Stale()) return;
        var transfers = probe ? await Task.Run(() => ReadPackResumes(hits, Stale)).ConfigureAwait(false) : null;
        if (Stale()) return;

        void ApplyStates()
        {
            if (Stale()) return;
            if (!ReferenceEquals(collection, Results) || (probe && revision != PackResumeStore.Revision))
            {
                // A parked collection was adopted or an install changed the store during the read.
                UpdateInstalledFlags();
                return;
            }
            for (int index = 0; index < items.Count; index++)
            {
                var state = states[index];
                var item = items[index];
                if (state.Game != null || !state.Installed)
                    item.InstalledGameVersion = state.Game ?? "";
                if (state.Pack != null || !state.Installed)
                    item.InstalledVersion = state.Pack ?? "";
                item.IsInstalled = state.Installed;
                if (_installCts.IsEmpty || !_installCts.ContainsKey(InstallKey(item)))
                    ApplyPackTransfer(item, transfers?.GetValueOrDefault(index));
            }
        }

        if (Avalonia.Application.Current != null)
            await Dispatcher.UIThread.InvokeAsync(ApplyStates);
        else
            ApplyStates();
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
        if (project.InterruptedPack != null && TargetInstance == null)
        {
            _ = InstallLatestAsync(project);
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
        var effectiveType = string.IsNullOrWhiteSpace(project.ProjectType) ? SelectedProjectType : project.ProjectType;
        if (!string.Equals(effectiveType, "modpack", StringComparison.OrdinalIgnoreCase))
        {
            OpenAddToInstanceModal(project);
            return;
        }
        if (BrowserVersionFilter.SelectedVersions.Count > 1 || EffectiveLoaderFacets.Length > 1)
        {
            OpenProjectVersionsForSelection(project);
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

        if (SelectedProject.InterruptedPack != null && TargetInstance == null)
        {
            _ = InstallLatestAsync(SelectedProject);
            return;
        }
        if (FullProjectBusy) return;
        if (SelectedVersionForDetails is { } selected && !AllFilteredVersions.Contains(selected))
            SelectedVersionForDetails = ResolveFallbackDetailsVersion();
        if (_allVersions.Count > 0 && AllFilteredVersions.Count == 0)
        {
            SelectTab("versions");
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
            if (ResolveFallbackDetailsVersion(preferInstalled: true) is { } targetFallback)
            {
                SelectedVersionForDetails = targetFallback;
                InstallSelectedVersion(targetFallback);
                return;
            }
            if (_allVersions.Count > 0 && AllFilteredVersions.Count == 0)
            {
                SelectTab("versions");
                return;
            }
            _ = InstallToTargetInstanceLatestAsync(SelectedProject);
            return;
        }

        var effectiveType = string.IsNullOrWhiteSpace(SelectedProject.ProjectType) ? SelectedProjectType : SelectedProject.ProjectType;
        if (string.Equals(effectiveType, "datapack", StringComparison.OrdinalIgnoreCase))
        {
            OpenAddToInstanceModalWithVersion(SelectedProject, SelectedVersionForDetails ?? ResolveFallbackDetailsVersion());
            return;
        }

        bool isReinstall = SelectedVersionActionText == L10n.T("mi_reinstall");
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
        if (ResolveFallbackDetailsVersion() is { } fallbackVersion)
        {
            SelectedVersionForDetails = fallbackVersion;
            InstallSelectedVersion(fallbackVersion);
            return;
        }
        if (_allVersions.Count > 0 && AllFilteredVersions.Count == 0)
        {
            SelectTab("versions");
            return;
        }
        _ = InstallLatestAsync(SelectedProject);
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

        if (FullProjectBusy) return;
        if (SelectedVersionForDetails is { } selected && !AllFilteredVersions.Contains(selected))
            SelectedVersionForDetails = null;
        if (_allVersions.Count > 0 && AllFilteredVersions.Count == 0)
        {
            SelectTab("versions");
            return;
        }
        if (SelectedVersionForDetails != null)
        {
            InstallSelectedVersion(SelectedVersionForDetails);
            return;
        }
        if (ResolveFallbackDetailsVersion(preferInstalled: true) is { } fallbackVersion)
        {
            SelectedVersionForDetails = fallbackVersion;
            InstallSelectedVersion(fallbackVersion);
            return;
        }
        if (TargetInstance != null)
        {
            _ = InstallToTargetInstanceLatestAsync(SelectedProject);
            return;
        }
        _ = InstallLatestAsync(SelectedProject);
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
            if (!await _profiles.DeletePackAsync(Snapshot(project), confirmedId, BrowserVersionFilter.SelectedVersions))
            {
                StatusText = L10n.T("cb_delete_choose_profile");
                return;
            }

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

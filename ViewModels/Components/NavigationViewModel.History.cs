using System;
using System.IO;
using System.Linq;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels.Components;

public partial class NavigationViewModel
{
    [RelayCommand]
    public void GoBack()
    {
        if (CurrentPage == LauncherNavPage.Settings && IsSettingsTabTheme && HasUnsavedThemeChanges?.Invoke() == true)
        {
            RequestThemeDiscardConfirmation?.Invoke(() => GoBack());
            return;
        }

        if (CurrentPage == LauncherNavPage.ContentBrowser && CurrentContentBrowserVm?.SelectedProject != null)
        {
            if (CurrentContentBrowserVm.IsAuthorProfileOpen)
            {
                CurrentContentBrowserVm.CloseAuthorProfile();
                return;
            }
            CurrentContentBrowserVm.SelectedProject = null;
            return;
        }

        var modpacks = GetModpacksBrowser?.Invoke();
        if (CurrentPage == LauncherNavPage.Modpacks && modpacks?.SelectedProject != null)
        {
            if (modpacks.IsAuthorProfileOpen)
            {
                modpacks.CloseAuthorProfile();
                return;
            }
            modpacks.SelectedProject = null;
            return;
        }

        if (_historyIndex > 0)
        {
            if (_historyIndex >= 0 && _historyIndex < _navHistory.Count)
            {
                SyncActiveCatalogEntryState(_navHistory[_historyIndex]);
                DisposeHistoryEntry(_navHistory[_historyIndex]);
            }
            _historyIndex--;

            LastNavigationKind = NavTransitionKind.HistoryBack;
            LastNavigationOrderDelta = -1;
            ApplyHistoryEntry(_navHistory[_historyIndex]);
            UpdateHistoryButtons();
        }
    }

    [RelayCommand]
    public void GoForward()
    {
        if (CurrentPage == LauncherNavPage.Settings && IsSettingsTabTheme && HasUnsavedThemeChanges?.Invoke() == true)
        {
            RequestThemeDiscardConfirmation?.Invoke(() => GoForward());
            return;
        }

        if (_historyIndex >= 0 && _historyIndex < _navHistory.Count - 1)
        {
            if (_historyIndex >= 0 && _historyIndex < _navHistory.Count)
            {
                SyncActiveCatalogEntryState(_navHistory[_historyIndex]);
                DisposeHistoryEntry(_navHistory[_historyIndex]);
            }
            _historyIndex++;

            LastNavigationKind = NavTransitionKind.HistoryForward;
            LastNavigationOrderDelta = 1;
            ApplyHistoryEntry(_navHistory[_historyIndex]);
            UpdateHistoryButtons();
        }
    }

    private void UpdateHistoryButtons()
    {
        CanGoBack = _historyIndex > 0;
        CanGoForward = _historyIndex >= 0 && _historyIndex < _navHistory.Count - 1;
    }

    private void NavigateBackToInstance(HistoryEntry entry, string? tab = null)
    {
        int foundIndex = -1;
        for (int i = _historyIndex - 1; i >= 0; i--)
        {
            if (_navHistory[i].Page == LauncherNavPage.EditInstance && _navHistory[i].Instance == entry.Instance)
            {
                foundIndex = i;
                break;
            }
        }

        if (foundIndex >= 0)
        {
            if (_historyIndex >= 0 && _historyIndex < _navHistory.Count)
                SyncActiveCatalogEntryState(_navHistory[_historyIndex]);
            _historyIndex = foundIndex;
            var hist = _navHistory[_historyIndex];
            if (!string.IsNullOrEmpty(tab))
                hist.SubTitle = tab;
            if (!string.IsNullOrEmpty(tab) && hist.EditInstanceVm != null)
            {
                hist.EditInstanceVm.SelectTab(tab);
            }
            LastNavigationKind = NavTransitionKind.DrillOut;
            LastNavigationOrderDelta = -1;
            ApplyHistoryEntry(hist);
            UpdateHistoryButtons();
        }
        else if (entry.EditInstanceVm != null)
        {
            var targetTab = tab ?? entry.SubTitle ?? "Overview";
            PushHistory(new HistoryEntry
            {
                Page = LauncherNavPage.EditInstance,
                Title = entry.Instance?.Name ?? entry.Title,
                SubTitle = targetTab,
                Instance = entry.Instance,
                EditInstanceVm = entry.EditInstanceVm
            });
            entry.EditInstanceVm.SelectTab(targetTab);
            entry.EditInstanceVm.RefreshFileLists();
        }
        else if (entry.Instance != null)
        {
            NavigateToEditInstance(entry.Instance, tab ?? entry.SourceInstanceTab ?? "Overview");
        }
        else
        {
            GoBack();
        }
    }

    private static void DisposeHistoryEntry(HistoryEntry entry)
    {
        try { (entry.EditInstanceVm as IDisposable)?.Dispose(); } catch { }
        entry.EditInstanceVm = null;
        try { (entry.ContentBrowserVm as IDisposable)?.Dispose(); } catch { }
        entry.ContentBrowserVm = null;
        try { (entry.CreateServerVm as IDisposable)?.Dispose(); } catch { }
        entry.CreateServerVm = null;
        try { (entry.CreateProfileVm as IDisposable)?.Dispose(); } catch { }
        entry.CreateProfileVm = null;
        try { (entry.ServerManagerVm as IDisposable)?.Dispose(); } catch { }
        entry.ServerManagerVm = null;
    }

    public void PushHistory(HistoryEntry entry)
    {
        if (CurrentPage == LauncherNavPage.Settings && IsSettingsTabTheme && entry.Page != LauncherNavPage.Settings && HasUnsavedThemeChanges?.Invoke() == true)
        {
            RequestThemeDiscardConfirmation?.Invoke(() => PushHistory(entry));
            return;
        }

        if (_historyIndex >= 0 && _historyIndex < _navHistory.Count - 1)
        {
            var dropped = _navHistory.Skip(_historyIndex + 1).ToList();
            _navHistory.RemoveRange(_historyIndex + 1, _navHistory.Count - (_historyIndex + 1));
            foreach (var d in dropped) DisposeHistoryEntry(d);
        }

        HistoryEntry? prevActiveEntry = (_historyIndex >= 0 && _historyIndex < _navHistory.Count)
            ? _navHistory[_historyIndex]
            : null;

        _navHistory.Add(entry);

        while (_navHistory.Count > 10)
        {
            var evicted = _navHistory[0];
            _navHistory.RemoveAt(0);
            DisposeHistoryEntry(evicted);
        }

        if (prevActiveEntry != null)
            SyncActiveCatalogEntryState(prevActiveEntry);

        _historyIndex = _navHistory.Count - 1;
        UpdateTransitionKind(prevActiveEntry, entry);
        ApplyHistoryEntry(entry);
        if (prevActiveEntry != null)
        {
            Dispatcher.UIThread.Post(() => DisposeHistoryEntry(prevActiveEntry), DispatcherPriority.Background);
        }
        UpdateHistoryButtons();
    }

    private void SyncActiveCatalogEntryState(HistoryEntry entry)
    {
        if (entry.Page != LauncherNavPage.Modpacks || entry.Instance == null)
            return;

        var modpacks = GetModpacksBrowser?.Invoke();
        if (modpacks == null || !ReferenceEquals(modpacks.TargetInstance, entry.Instance))
            return;

        entry.TargetContentType = modpacks.SelectedProjectType;
        if (!string.IsNullOrWhiteSpace(modpacks.SelectedTargetWorld))
            entry.TargetWorld = modpacks.SelectedTargetWorld;
    }

    private void UpdateTransitionKind(HistoryEntry? fromEntry, HistoryEntry toEntry)
    {
        var from = fromEntry?.Page ?? CurrentPage;
        var to = toEntry.Page;
        bool toInstanceCatalog = to == LauncherNavPage.Modpacks && toEntry.Instance != null;
        bool fromInstanceCatalog = from == LauncherNavPage.Modpacks && fromEntry?.Instance != null;

        if (toInstanceCatalog
            || to is LauncherNavPage.EditInstance or LauncherNavPage.CreateProfile or LauncherNavPage.CreateServer
                or LauncherNavPage.ContentBrowser or LauncherNavPage.ServerManager)
        {
            LastNavigationKind = NavTransitionKind.DrillIn;
            LastNavigationOrderDelta = 1;
        }
        else if (fromInstanceCatalog
            || from is LauncherNavPage.EditInstance or LauncherNavPage.CreateProfile or LauncherNavPage.CreateServer
                or LauncherNavPage.ContentBrowser or LauncherNavPage.ServerManager)
        {
            LastNavigationKind = NavTransitionKind.DrillOut;
            LastNavigationOrderDelta = -1;
        }
        else
        {
            LastNavigationKind = NavTransitionKind.LateralTab;
            LastNavigationOrderDelta = GetSidebarOrder(to) - GetSidebarOrder(from);
        }
    }

    private static int GetSidebarOrder(LauncherNavPage page) => page switch
    {
        LauncherNavPage.Profiles => 0,
        LauncherNavPage.Modpacks => 1,
        LauncherNavPage.Accounts => 2,
        LauncherNavPage.Settings => 3,
        LauncherNavPage.PluginPage => 4,
        _ => 0
    };

    private void ApplyHistoryEntry(HistoryEntry entry)
    {
        var prevPage = CurrentPage;
        IDisposable? leavingServerVm = null;
        ModpacksBrowserViewModel? leavingModpacks = null;
        IDisposable? leavingContentVm = null;
        IDisposable? leavingEditVm = null;
        IDisposable? leavingCreateServerVm = null;
        IDisposable? leavingCreateProfileVm = null;

        if (prevPage != entry.Page)
        {
            if (prevPage == LauncherNavPage.Settings)
            {
                SaveLauncherConfigRequested?.Invoke();
            }
            else if (prevPage == LauncherNavPage.Accounts)
            {
                _getHost().AccountsVm.ResetAuthUiState();
            }
            else if (prevPage == LauncherNavPage.ServerManager)
            {
                CurrentEditInstanceVm?.RefreshServers();
                leavingServerVm = CurrentServerManagerVm as IDisposable;
                CurrentServerManagerVm = null;
            }
            else if (prevPage == LauncherNavPage.Modpacks)
            {
                leavingModpacks = GetModpacksBrowser?.Invoke();
            }
            else if (prevPage == LauncherNavPage.ContentBrowser)
            {
                leavingContentVm = CurrentContentBrowserVm;
                CurrentContentBrowserVm = null;
            }
            else if (prevPage == LauncherNavPage.EditInstance)
            {
                leavingEditVm = CurrentEditInstanceVm;
            }
            else if (prevPage == LauncherNavPage.CreateServer)
            {
                leavingCreateServerVm = CreateServerVm;
                CreateServerVm = null;
            }
            else if (prevPage == LauncherNavPage.CreateProfile)
            {
                leavingCreateProfileVm = CreateProfileVm;
                CreateProfileVm = null;
            }
        }
        else if (prevPage == LauncherNavPage.ContentBrowser && !ReferenceEquals(CurrentContentBrowserVm, entry.ContentBrowserVm))
        {
            leavingContentVm = CurrentContentBrowserVm;
            CurrentContentBrowserVm = null;
        }
        else if (prevPage == LauncherNavPage.EditInstance && !ReferenceEquals(CurrentEditInstanceVm, entry.EditInstanceVm))
        {
            leavingEditVm = CurrentEditInstanceVm;
        }

        if (entry.Page == LauncherNavPage.EditInstance)
        {
            if (entry.EditInstanceVm == null && entry.Instance != null)
            {
                entry.EditInstanceVm = new EditInstanceViewModel(entry.Instance, _getHost(), _instanceService);
                if (!string.IsNullOrEmpty(entry.SubTitle))
                    entry.EditInstanceVm.SelectTab(entry.SubTitle);
            }
            else if (entry.EditInstanceVm != null && prevPage == LauncherNavPage.Modpacks)
            {
                entry.EditInstanceVm.RefreshFileLists();
            }
        }
        else if (entry.Page == LauncherNavPage.Modpacks)
        {
            var modpacks = GetModpacksBrowser?.Invoke();
            if (modpacks != null)
            {
                if (AutoReloadCatalog)
                    _ = modpacks.EnsureVersionsLoadedAsync();
                if (entry.Instance != null)
                {
                    var targetType = entry.TargetContentType ?? "mod";
                    var onChanged = entry.OnInstanceContentChanged ?? (() => CurrentEditInstanceVm?.RefreshFileLists());
                    bool sameContext = ReferenceEquals(modpacks.TargetInstance, entry.Instance)
                        && string.Equals(modpacks.SelectedProjectType, ModpacksBrowserViewModel.NormalizeProjectTypeKey(targetType), StringComparison.OrdinalIgnoreCase)
                        && string.Equals(modpacks.SelectedTargetWorld, entry.TargetWorld ?? "", StringComparison.OrdinalIgnoreCase);

                    if (!sameContext || (AutoReloadCatalog && modpacks.Results.Count == 0))
                    {
                        modpacks.EnterInstanceContext(
                            entry.Instance,
                            targetType,
                            entry.TargetWorld,
                            onChanged,
                            reload: AutoReloadCatalog);
                    }
                }
                else if (modpacks.HasTargetInstance)
                {
                    modpacks.ClearInstanceContext(reload: AutoReloadCatalog);
                }
                else if (AutoReloadCatalog && modpacks.Results.Count == 0 && !modpacks.IsBusy)
                {
                    _ = modpacks.ReloadAsync();
                }
            }
        }
        else if (entry.Page == LauncherNavPage.ContentBrowser)
        {
            if (entry.ContentBrowserVm == null && entry.Instance != null)
            {
                var editVm = entry.EditInstanceVm ?? CurrentEditInstanceVm;
                var contentType = entry.SubTitle switch
                {
                    "Resource Packs" => ContentType.ResourcePack,
                    "Shader Packs" => ContentType.Shader,
                    "Data Packs" => ContentType.DataPack,
                    _ => ContentType.Mod
                };
                entry.ContentBrowserVm = new ContentBrowserViewModel(
                    entry.Instance.Version,
                    entry.Instance.LoaderType,
                    entry.Instance.Path,
                    msg => StatusMessageRequested?.Invoke(msg),
                    () => editVm?.RefreshFileLists(),
                    () => editVm?.HasModsSupport ?? true,
                    contentType)
                {
                    GetCurseForgeApiKey = () => GetCurseForgeApiKey?.Invoke() ?? string.Empty
                };
            }
        }
        else if (entry.Page == LauncherNavPage.ServerManager)
        {
            if (entry.ServerManagerVm == null && entry.Instance != null)
            {
                entry.ServerManagerVm = new ServerManagerViewModel(Path.Combine(entry.Instance.Path, "servers.dat"));
            }
        }
        else if (entry.Page == LauncherNavPage.CreateProfile)
        {
            var defaultRam = GetDefaultRamMb?.Invoke() ?? 4096;
            if (entry.CreateProfileVm == null)
            {
                var vm = new CreateProfileViewModel(
                    _instanceService,
                    _modLoaderService,
                    GetUseFlatVersionList?.Invoke() ?? false,
                    GetShowReleases?.Invoke() ?? true,
                    GetShowSnapshots?.Invoke() ?? false,
                    GetShowBetas?.Invoke() ?? false,
                    GetShowAlphas?.Invoke() ?? false,
                    GetDefaultRamMb);

                if (defaultRam > 0)
                {
                    vm.SelectedRamMb = defaultRam;
                }

                vm.ProfileCreated += inst =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        _instanceService.SetSelectedInstance(inst.Id);
                        SetSelectedInstanceId?.Invoke(inst.Id);
                        RefreshStateRequested?.Invoke();
                        var match = GetInstances?.Invoke()?.FirstOrDefault(x => x.Id == inst.Id);
                        SetSelectedInstance?.Invoke(match);
                        NavigateToProfiles();
                    });
                };
                vm.RequestClose += () =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (CanGoBack) GoBack();
                        else NavigateToProfiles();
                    });
                };
                entry.CreateProfileVm = vm;
            }
            else if (defaultRam > 0)
            {
                entry.CreateProfileVm.RefreshDefaultRam(defaultRam);
            }
        }

        CurrentPage = entry.Page;
        ActivePluginPageId = entry.Page == LauncherNavPage.PluginPage ? entry.PluginPageId : null;
        if (leavingEditVm is EditInstanceViewModel leavingEdit)
            leavingEdit.FlushSettings(syncToDisk: true);
        CurrentEditInstanceVm = entry.EditInstanceVm;
        CurrentContentBrowserVm = entry.ContentBrowserVm;
        CurrentServerManagerVm = entry.ServerManagerVm;
        CreateProfileVm = entry.CreateProfileVm;
        CreateServerVm = entry.CreateServerVm;

        if (CurrentContentBrowserVm != null)
        {
            CurrentContentBrowserVm.OnProjectSelectedChanged = _ =>
            {
                if (_historyIndex >= 0 && _historyIndex < _navHistory.Count)
                {
                    var cur = _navHistory[_historyIndex];
                    if (cur.Page == LauncherNavPage.ContentBrowser)
                        RebuildBreadcrumbs(cur);
                }
            };
            CurrentContentBrowserVm.OnAuthorProfileChanged = _ =>
            {
                if (_historyIndex >= 0 && _historyIndex < _navHistory.Count)
                {
                    var cur = _navHistory[_historyIndex];
                    if (cur.Page == LauncherNavPage.ContentBrowser)
                        RebuildBreadcrumbs(cur);
                }
            };
        }

        OnPropertyChanged(nameof(IsProfilesView));
        OnPropertyChanged(nameof(IsModpacksView));
        OnPropertyChanged(nameof(IsEditInstanceView));
        OnPropertyChanged(nameof(IsContentBrowserView));
        OnPropertyChanged(nameof(IsSettingsView));
        OnPropertyChanged(nameof(IsServerManagerView));
        OnPropertyChanged(nameof(IsAccountsView));
        OnPropertyChanged(nameof(IsCreateProfileView));
        OnPropertyChanged(nameof(IsCreateServerView));
        OnPropertyChanged(nameof(IsPluginPageView));
        OnPropertyChanged(nameof(IsLaunchBarVisible));

        RebuildBreadcrumbs(entry);

        switch (entry.Page)
        {
            case LauncherNavPage.Profiles:
                DiscordPresenceService.SetBrowsingProfiles();
                break;
            case LauncherNavPage.Modpacks:
                if (entry.Instance != null)
                    DiscordPresenceService.SetBrowsingMods();
                else
                    DiscordPresenceService.SetBrowsingModpacks();
                break;
            case LauncherNavPage.EditInstance:
                if (entry.EditInstanceVm != null)
                    DiscordPresenceService.SetEditingInstance(entry.EditInstanceVm.Instance.Name);
                break;
            case LauncherNavPage.ContentBrowser:
                DiscordPresenceService.SetBrowsingMods();
                break;
            case LauncherNavPage.Settings:
                DiscordPresenceService.SetInSettings();
                break;
            case LauncherNavPage.Accounts:
                DiscordPresenceService.SetCreatingAccount();
                break;
            case LauncherNavPage.CreateProfile:
                DiscordPresenceService.SetEditingInstance("Creating Profile");
                break;
            case LauncherNavPage.CreateServer:
                DiscordPresenceService.SetEditingInstance("Creating Server");
                break;
            case LauncherNavPage.ServerManager:
                if (entry.EditInstanceVm != null)
                    DiscordPresenceService.SetEditingInstance(entry.EditInstanceVm.Instance.Name);
                break;
        }

        if (leavingServerVm != null || leavingModpacks != null || leavingContentVm != null ||
            leavingEditVm != null || leavingCreateServerVm != null || leavingCreateProfileVm != null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                try { leavingServerVm?.Dispose(); } catch { }
                if (leavingModpacks != null && CurrentPage != LauncherNavPage.Modpacks)
                {
                    try { leavingModpacks.Dispose(); }
                    catch (Exception ex) { LauncherLog.Error($"Failed to dispose ModpacksBrowser: {ex.Message}"); }
                }
                try { leavingContentVm?.Dispose(); } catch { }
                try { leavingEditVm?.Dispose(); } catch { }
                try { leavingCreateServerVm?.Dispose(); } catch { }
                try { leavingCreateProfileVm?.Dispose(); } catch { }
                try { Converters.BytesToBitmapConverter.ClearCache(); } catch { }
                try { Converters.IconPathToBitmapConverter.ClearCache(); } catch { }
                try { ModrinthApiService.ClearMemoryCache(); } catch { }
            }, DispatcherPriority.Background);
        }
    }
}

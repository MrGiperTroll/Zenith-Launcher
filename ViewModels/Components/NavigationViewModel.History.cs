using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels.Components;

public partial class NavigationViewModel
{
    internal Action<Action>? AfterPageTransition { get; set; }

    [RelayCommand]
    public void GoBack()
    {
        if (CurrentPage == LauncherNavPage.Settings && IsSettingsTabTheme && HasUnsavedThemeChanges?.Invoke() == true)
        {
            RequestThemeDiscardConfirmation?.Invoke(() => GoBack());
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
            modpacks.CloseDetails();
            return;
        }

        if (_historyIndex > 0)
            NavigateCore(_navHistory[_historyIndex - 1], NavTransitionKind.HistoryBack);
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
            NavigateCore(_navHistory[_historyIndex + 1], NavTransitionKind.HistoryForward);
    }

    // History can outlive the editor which opened the catalog. Resolve the live
    // editor at completion without capturing a retired VM or refreshing another profile.
    private Action RefreshEditorFor(InstanceModel target) => () =>
    {
        if (CurrentEditInstanceVm is { IsDisposed: false } editor && ReferenceEquals(editor.Instance, target))
            editor.RefreshFileLists();
    };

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
            NavigateCore(_navHistory[foundIndex], NavTransitionKind.DrillOut, tab);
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

    internal void ReleasePages()
    {
        _instanceService.InstanceDeleted -= OnInstanceDeleted;
        var entries = _navHistory.ToArray();
        _navHistory.Clear();
        _historyIndex = -1;
        CurrentEditInstanceVm = null;
        CurrentServerManagerVm = null;
        CreateProfileVm = null;
        RouteContent = null;
        foreach (var entry in entries) DisposeHistoryEntry(entry);
    }

    private void OnInstanceDeleted(string instanceId)
    {
        if (Avalonia.Application.Current != null && !Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ReleaseInstancePages(instanceId));
            return;
        }
        ReleaseInstancePages(instanceId);
    }

    internal void ReleaseInstancePages(string instanceId, string? instancePath = null)
    {
        if (string.IsNullOrWhiteSpace(instanceId) && string.IsNullOrWhiteSpace(instancePath))
            return;

        bool activeRemoved = false;
        var removed = new System.Collections.Generic.List<HistoryEntry>();

        for (int i = _navHistory.Count - 1; i >= 0; i--)
        {
            var entry = _navHistory[i];
            if (!EntryMatchesInstance(entry, instanceId, instancePath))
                continue;

            if (i == _historyIndex)
                activeRemoved = true;
            else if (i < _historyIndex)
                _historyIndex--;

            _navHistory.RemoveAt(i);
            removed.Add(entry);
        }

        if (CurrentEditInstanceVm is { } currentEdit &&
            InstanceMatches(currentEdit.Instance, instanceId, instancePath))
        {
            currentEdit.PauseWatchers();
            CurrentEditInstanceVm = null;
            if (!IsEditInstanceVmInUse(currentEdit))
                try { currentEdit.Dispose(); } catch { }
        }

        foreach (var entry in removed)
            DisposeHistoryEntry(entry);

        try { Converters.IconPathToBitmapConverter.ClearCache(); } catch { }

        if (activeRemoved)
        {
            // Eviction cleanup must not be vetoed by navigation hooks or theme prompts.
            if (_navHistory.Count == 0)
            {
                _historyIndex = -1;
                var home = new HistoryEntry { Page = LauncherNavPage.Profiles, Title = L10n.T("nav_home") };
                _navHistory.Add(home);
                _historyIndex = 0;
                ForceApplyHistoryEntry(home);
            }
            else
            {
                _historyIndex = Math.Clamp(_historyIndex, 0, _navHistory.Count - 1);
                ForceApplyHistoryEntry(_navHistory[_historyIndex]);
            }
            UpdateHistoryButtons();
        }
        else
        {
            UpdateHistoryButtons();
        }
    }

    private static bool EntryMatchesInstance(HistoryEntry entry, string instanceId, string? instancePath)
    {
        if (InstanceMatches(entry.Instance, instanceId, instancePath))
            return true;
        if (entry.EditInstanceVm is { } editVm && InstanceMatches(editVm.Instance, instanceId, instancePath))
            return true;
        return false;
    }

    private static bool InstanceMatches(InstanceModel? instance, string instanceId, string? instancePath)
    {
        if (instance == null)
            return false;
        if (!string.IsNullOrWhiteSpace(instanceId) &&
            string.Equals(instance.Id, instanceId, StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.IsNullOrWhiteSpace(instancePath) && !string.IsNullOrWhiteSpace(instance.Path))
        {
            try
            {
                var normalizedTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(instancePath));
                var normalizedCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(instance.Path));
                if (string.Equals(normalizedCandidate, normalizedTarget, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { }
        }
        return false;
    }

    private bool IsEditInstanceVmInUse(object? vm, HistoryEntry? excludingEntry = null)
    {
        if (vm == null) return false;
        if (ReferenceEquals(vm, CurrentEditInstanceVm)) return true;
        return _navHistory.Any(e => !ReferenceEquals(e, excludingEntry) && ReferenceEquals(e.EditInstanceVm, vm));
    }

    private bool IsCreateProfileVmInUse(object? vm, HistoryEntry? excludingEntry = null)
    {
        if (vm == null) return false;
        if (ReferenceEquals(vm, CreateProfileVm)) return true;
        return _navHistory.Any(e => !ReferenceEquals(e, excludingEntry) && ReferenceEquals(e.CreateProfileVm, vm));
    }

    private bool IsServerManagerVmInUse(object? vm, HistoryEntry? excludingEntry = null)
    {
        if (vm == null) return false;
        if (ReferenceEquals(vm, CurrentServerManagerVm)) return true;
        return _navHistory.Any(e => !ReferenceEquals(e, excludingEntry) && ReferenceEquals(e.ServerManagerVm, vm));
    }

    private void DisposeHistoryEntry(HistoryEntry entry)
    {
        var editVm = entry.EditInstanceVm;
        entry.EditInstanceVm = null;
        if (!IsEditInstanceVmInUse(editVm, entry))
            try { (editVm as IDisposable)?.Dispose(); } catch { }

        var createVm = entry.CreateProfileVm;
        entry.CreateProfileVm = null;
        if (!IsCreateProfileVmInUse(createVm, entry))
            try { (createVm as IDisposable)?.Dispose(); } catch { }

        var serverVm = entry.ServerManagerVm;
        entry.ServerManagerVm = null;
        if (!IsServerManagerVmInUse(serverVm, entry))
            try { (serverVm as IDisposable)?.Dispose(); } catch { }
    }

    public void PushHistory(HistoryEntry entry) => NavigateCore(entry);

    private void CommitHistory(HistoryEntry entry, Control? content)
    {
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
        ApplyHistoryEntry(entry, content);
        if (prevActiveEntry != null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                // Back may have restored this entry before the dispatcher ran.
                if (_historyIndex < 0 || !ReferenceEquals(_navHistory[_historyIndex], prevActiveEntry))
                    DisposeHistoryEntry(prevActiveEntry);
            }, DispatcherPriority.Background);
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
            || to is LauncherNavPage.EditInstance or LauncherNavPage.CreateProfile
                or LauncherNavPage.ServerManager)
        {
            LastNavigationKind = NavTransitionKind.DrillIn;
            LastNavigationOrderDelta = 1;
        }
        else if (fromInstanceCatalog
            || from is LauncherNavPage.EditInstance or LauncherNavPage.CreateProfile
                or LauncherNavPage.ServerManager)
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

    private void ApplyHistoryEntry(HistoryEntry entry, Control? content)
    {
        var prevPage = CurrentPage;
        IDisposable? leavingServerVm = null;
        ModpacksBrowserViewModel? leavingModpacks = null;
        IDisposable? leavingEditVm = null;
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
            else if (prevPage == LauncherNavPage.EditInstance)
            {
                leavingEditVm = CurrentEditInstanceVm;
            }
            else if (prevPage == LauncherNavPage.CreateProfile)
            {
                leavingCreateProfileVm = CreateProfileVm;
                CreateProfileVm = null;
            }
        }
        else if (prevPage == LauncherNavPage.EditInstance && !ReferenceEquals(CurrentEditInstanceVm, entry.EditInstanceVm))
        {
            leavingEditVm = CurrentEditInstanceVm;
        }

        if (entry.Page == LauncherNavPage.EditInstance)
        {
            if ((entry.EditInstanceVm == null || entry.EditInstanceVm.IsDisposed) && entry.Instance != null)
            {
                entry.EditInstanceVm = new EditInstanceViewModel(entry.Instance, _getHost(), _instanceService);
            }
            else if (entry.EditInstanceVm != null && prevPage == LauncherNavPage.Modpacks)
            {
                entry.EditInstanceVm.RefreshFileLists();
            }
            if (entry.EditInstanceVm is { } editor && !string.IsNullOrEmpty(entry.SubTitle) && editor.SelectedTab != entry.SubTitle)
            {
                editor.SelectTab(entry.SubTitle);
                entry.SubTitle = editor.SelectedTab;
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
                    var onChanged = entry.OnInstanceContentChanged ?? RefreshEditorFor(entry.Instance);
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

        if (entry.Page == LauncherNavPage.Accounts) RefreshStateRequested?.Invoke();
        if (entry.Page == LauncherNavPage.Settings && entry.Route?.Parameters.TryGetValue("tab", out var settingsTab) == true)
            _getHost().LauncherSettingsVm.SwitchSettingsTab(settingsTab);
        RouteContent = content;
        CurrentPage = entry.Page;
        ActivePluginPageId = entry.Page == LauncherNavPage.PluginPage ? entry.PluginPageId : null;
        if (leavingEditVm is EditInstanceViewModel leavingEdit)
        {
            leavingEdit.PauseWatchers();
            leavingEdit.FlushSettings(syncToDisk: true);
        }
        CurrentEditInstanceVm = entry.EditInstanceVm;
        if (entry.Page == LauncherNavPage.EditInstance && entry.EditInstanceVm is { } activeEditor)
            activeEditor.ResumeWatchers();
        CurrentServerManagerVm = entry.ServerManagerVm;
        CreateProfileVm = entry.CreateProfileVm;

        OnPropertyChanged(nameof(IsProfilesView));
        OnPropertyChanged(nameof(IsModpacksView));
        OnPropertyChanged(nameof(IsEditInstanceView));
        OnPropertyChanged(nameof(IsSettingsView));
        OnPropertyChanged(nameof(IsServerManagerView));
        OnPropertyChanged(nameof(IsAccountsView));
        OnPropertyChanged(nameof(IsCreateProfileView));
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
            case LauncherNavPage.Settings:
                DiscordPresenceService.SetInSettings();
                break;
            case LauncherNavPage.Accounts:
                DiscordPresenceService.SetCreatingAccount();
                break;
            case LauncherNavPage.CreateProfile:
                DiscordPresenceService.SetEditingInstance("Creating Profile");
                break;
            case LauncherNavPage.ServerManager:
                if (entry.EditInstanceVm != null)
                    DiscordPresenceService.SetEditingInstance(entry.EditInstanceVm.Instance.Name);
                break;
        }

        if (leavingServerVm != null || leavingModpacks != null ||
            leavingEditVm != null || leavingCreateProfileVm != null)
        {
            void ScheduleCleanup() => Dispatcher.UIThread.Post(() =>
            {
                try { if (leavingServerVm != null && !IsServerManagerVmInUse(leavingServerVm)) leavingServerVm.Dispose(); } catch { }
                if (leavingModpacks != null && CurrentPage != LauncherNavPage.Modpacks)
                {
                    try { leavingModpacks.ReleasePage(); }
                    catch (Exception ex) { LauncherLog.Error($"Failed to release catalog page: {ex.Message}"); }
                }
                try { if (leavingEditVm != null && !IsEditInstanceVmInUse(leavingEditVm)) leavingEditVm.Dispose(); } catch { }
                try { if (leavingCreateProfileVm != null && !IsCreateProfileVmInUse(leavingCreateProfileVm)) leavingCreateProfileVm.Dispose(); } catch { }
                try { Converters.BytesToBitmapConverter.ClearCache(); } catch { }
                try { Converters.IconPathToBitmapConverter.ClearCache(); } catch { }
                try { ModrinthApiService.ClearMemoryCache(); } catch { }
            }, DispatcherPriority.Background);

            if (AfterPageTransition is { } defer) defer(ScheduleCleanup);
            else ScheduleCleanup();
        }
    }
}

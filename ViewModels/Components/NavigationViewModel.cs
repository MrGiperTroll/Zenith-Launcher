using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels.Common;

namespace ZenithLauncher.ViewModels.Components;

public partial class NavigationViewModel : ViewModelBase
{
    private readonly Func<MainWindowViewModel> _getHost;
    private readonly IInstanceService _instanceService;
    private readonly ModLoaderService _modLoaderService;

    public Func<bool>? HasUnsavedThemeChanges { get; set; }
    public Action<Action>? RequestThemeDiscardConfirmation { get; set; }
    public Action? SaveLauncherConfigRequested { get; set; }
    public Action? RefreshStateRequested { get; set; }
    public Action<string>? StatusMessageRequested { get; set; }
    public Func<ModpacksBrowserViewModel?>? GetModpacksBrowser { get; set; }
    internal bool AutoReloadCatalog { get; set; } = true;
    public Func<string>? GetCurseForgeApiKey { get; set; }
    public Func<bool>? GetUseFlatVersionList { get; set; }
    public Func<bool>? GetShowReleases { get; set; }
    public Func<bool>? GetShowSnapshots { get; set; }
    public Func<bool>? GetShowBetas { get; set; }
    public Func<bool>? GetShowAlphas { get; set; }
    public Func<int>? GetDefaultRamMb { get; set; }
    public Func<IEnumerable<InstanceModel>>? GetInstances { get; set; }
    public Action<InstanceModel?>? SetSelectedInstance { get; set; }
    public Action<string>? SetSelectedInstanceId { get; set; }

    [ObservableProperty]
    private string _currentSettingsTab = "Game";

    public bool IsSettingsTabGame => CurrentSettingsTab == "Game";
    public bool IsSettingsTabGeneral => CurrentSettingsTab == "General";
    public bool IsSettingsTabAppearance => CurrentSettingsTab is "Appearance" or "Launcher";
    public bool IsSettingsTabTheme => CurrentSettingsTab == "Theme";
    public bool IsSettingsTabLauncher => IsSettingsTabAppearance;

    [RelayCommand]
    public void SwitchSettingsTab(string tab)
    {
        if (IsSettingsTabTheme && tab != "Theme" && HasUnsavedThemeChanges?.Invoke() == true)
        {
            RequestThemeDiscardConfirmation?.Invoke(() => SwitchSettingsTab(tab));
            return;
        }

        CurrentSettingsTab = tab;
        OnPropertyChanged(nameof(IsSettingsTabGame));
        OnPropertyChanged(nameof(IsSettingsTabGeneral));
        OnPropertyChanged(nameof(IsSettingsTabAppearance));
        OnPropertyChanged(nameof(IsSettingsTabTheme));
        OnPropertyChanged(nameof(IsSettingsTabLauncher));
    }

    public NavTransitionKind LastNavigationKind { get; private set; } = NavTransitionKind.LateralTab;
    public int LastNavigationOrderDelta { get; private set; }

    [ObservableProperty]
    private LauncherNavPage _currentPage = LauncherNavPage.Profiles;

    [ObservableProperty]
    private EditInstanceViewModel? _currentEditInstanceVm;

    [ObservableProperty]
    private ContentBrowserViewModel? _currentContentBrowserVm;

    [ObservableProperty]
    private ServerManagerViewModel? _currentServerManagerVm;

    [ObservableProperty]
    private CreateProfileViewModel? _createProfileVm;

    [ObservableProperty]
    private CreateServerViewModel? _createServerVm;

    partial void OnCreateServerVmChanged(CreateServerViewModel? oldValue, CreateServerViewModel? newValue)
    {
        if (oldValue != null)
        {
            oldValue.StateChanged -= OnCreateServerStateChanged;
        }
        if (newValue != null)
        {
            newValue.StateChanged += OnCreateServerStateChanged;
        }
    }

    private void OnCreateServerStateChanged()
    {
        if (CurrentPage == LauncherNavPage.CreateServer)
        {
            if (_historyIndex >= 0 && _historyIndex < _navHistory.Count)
            {
                var cur = _navHistory[_historyIndex];
                if (cur.Page == LauncherNavPage.CreateServer)
                    RebuildBreadcrumbs(cur);
            }
        }
    }

    public bool IsProfilesView => CurrentPage == LauncherNavPage.Profiles;
    public bool IsModpacksView => CurrentPage == LauncherNavPage.Modpacks;
    public bool IsEditInstanceView => CurrentPage == LauncherNavPage.EditInstance;
    public bool IsContentBrowserView => CurrentPage == LauncherNavPage.ContentBrowser;
    public bool IsSettingsView => CurrentPage == LauncherNavPage.Settings;
    public bool IsServerManagerView => CurrentPage == LauncherNavPage.ServerManager;
    public bool IsAccountsView => CurrentPage == LauncherNavPage.Accounts;
    public bool IsCreateProfileView => CurrentPage == LauncherNavPage.CreateProfile;
    public bool IsCreateServerView => CurrentPage == LauncherNavPage.CreateServer;
    public bool IsPluginPageView => CurrentPage == LauncherNavPage.PluginPage;

    [ObservableProperty]
    private string? _activePluginPageId;

    [ObservableProperty]
    private bool _isSidebarExpanded;

    public double SidebarWidth => IsSidebarExpanded ? 188 : 54;

    partial void OnIsSidebarExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(SidebarWidth));
        SaveLauncherConfigRequested?.Invoke();
    }

    [RelayCommand]
    public void ToggleSidebar()
    {
        IsSidebarExpanded = !IsSidebarExpanded;
    }

    public bool IsLaunchBarVisible =>
        IsProfilesView || (IsModpacksView && !(GetModpacksBrowser?.Invoke()?.HasTargetInstance ?? false));

    public void NotifyLaunchBarVisibilityChanged() => OnPropertyChanged(nameof(IsLaunchBarVisible));

    public ObservableCollection<BreadcrumbItem> Breadcrumbs { get; } = new();

    private readonly List<HistoryEntry> _navHistory = new();
    private int _historyIndex = -1;

    [ObservableProperty]
    private bool _canGoBack;

    [ObservableProperty]
    private bool _canGoForward;

    [ObservableProperty]
    private bool _isServerUnderDevDialogOpen;

    public bool HasExistingServers
    {
        get
        {
            try
            {
                var dir = ServerCreatorService.DefaultServersDirectory;
                return Directory.Exists(dir) && Directory.GetDirectories(dir).Length > 0;
            }
            catch
            {
                return false;
            }
        }
    }

    public NavigationViewModel(
        Func<MainWindowViewModel> getHost,
        IInstanceService instanceService,
        ModLoaderService modLoaderService)
    {
        _getHost = getHost;
        _instanceService = instanceService;
        _modLoaderService = modLoaderService;
    }

    public void NavigateToProfiles()
    {
        PushHistory(new HistoryEntry
        {
            Page = LauncherNavPage.Profiles,
            Title = L10n.T("nav_home")
        });
    }

    public void NavigateToModpacks()
    {
        PushHistory(new HistoryEntry
        {
            Page = LauncherNavPage.Modpacks,
            Title = L10n.T("nav_catalog")
        });
    }

    public void NavigateToInstanceCatalog(
        InstanceModel instance,
        string contentType = "mod",
        string? selectedWorld = null,
        string? sourceInstanceTab = null,
        Action? onInstanceContentChanged = null)
    {
        ArgumentNullException.ThrowIfNull(instance);

        var normalizedType = ModpacksBrowserViewModel.NormalizeProjectTypeKey(contentType);
        var resolvedSourceTab = !string.IsNullOrWhiteSpace(sourceInstanceTab)
            ? sourceInstanceTab
            : normalizedType switch
            {
                "resourcepack" => "Resource Packs",
                "shader" => "Shader Packs",
                "datapack" => "Data Packs",
                "world" => "Worlds",
                _ => "Mods"
            };

        PushHistory(new HistoryEntry
        {
            Page = LauncherNavPage.Modpacks,
            Title = instance.Name,
            SubTitle = resolvedSourceTab,
            Instance = instance,
            TargetContentType = normalizedType,
            TargetWorld = selectedWorld,
            SourceInstanceTab = resolvedSourceTab,
            OnInstanceContentChanged = onInstanceContentChanged
        });
    }

    public void NavigateToSettings()
    {
        PushHistory(new HistoryEntry
        {
            Page = LauncherNavPage.Settings,
            Title = L10n.T("nav_settings")
        });
    }

    public void NavigateToAccounts()
    {
        RefreshStateRequested?.Invoke();
        PushHistory(new HistoryEntry
        {
            Page = LauncherNavPage.Accounts,
            Title = L10n.T("acc_manage")
        });
    }

    public void NavigateToCreateProfile()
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

        var defaultRam = GetDefaultRamMb?.Invoke() ?? 4096;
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

        PushHistory(new HistoryEntry
        {
            Page = LauncherNavPage.CreateProfile,
            Title = L10n.T("cp_title"),
            CreateProfileVm = vm
        });
    }

    [RelayCommand]
    public void NavigateToCreateServer()
    {
        IsServerUnderDevDialogOpen = true;
    }

    [RelayCommand]
    public void OpenServersDirectory()
    {
        try
        {
            FolderOpener.EnsureAndOpen(ServerCreatorService.DefaultServersDirectory);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to open servers directory", ex);
        }
    }

    public void NavigateToServerManager(ServerManagerViewModel vm, InstanceModel? instance, EditInstanceViewModel? editVm)
    {
        PushHistory(new HistoryEntry
        {
            Page = LauncherNavPage.ServerManager,
            Title = instance?.Name ?? L10n.T("sm_title"),
            SubTitle = L10n.T("tab_servers"),
            Instance = instance,
            EditInstanceVm = editVm,
            ServerManagerVm = vm
        });
    }

    public void NavigateToEditInstance(InstanceModel instance, string? tab = "Overview")
    {
        var vm = new EditInstanceViewModel(instance, _getHost(), _instanceService);
        if (!string.IsNullOrEmpty(tab))
            vm.SelectTab(tab);

        PushHistory(new HistoryEntry
        {
            Page = LauncherNavPage.EditInstance,
            Title = instance.Name,
            SubTitle = vm.SelectedTab,
            Instance = instance,
            EditInstanceVm = vm
        });
    }

    public void NavigateToContentBrowser(ContentBrowserViewModel vm, InstanceModel? instance, string parentTitle, string sectionTitle, EditInstanceViewModel? editVm)
    {
        vm.OnProjectSelectedChanged = _ =>
        {
            if (_historyIndex >= 0 && _historyIndex < _navHistory.Count)
            {
                var cur = _navHistory[_historyIndex];
                if (cur.Page == LauncherNavPage.ContentBrowser)
                    RebuildBreadcrumbs(cur);
            }
        };
        vm.OnAuthorProfileChanged = _ =>
        {
            if (_historyIndex >= 0 && _historyIndex < _navHistory.Count)
            {
                var cur = _navHistory[_historyIndex];
                if (cur.Page == LauncherNavPage.ContentBrowser)
                    RebuildBreadcrumbs(cur);
            }
        };

        PushHistory(new HistoryEntry
        {
            Page = LauncherNavPage.ContentBrowser,
            Title = parentTitle,
            SubTitle = sectionTitle,
            Instance = instance,
            EditInstanceVm = editVm,
            ContentBrowserVm = vm
        });
    }

    public void NavigateToPluginPage(string pluginPageId, string title)
    {
        if (string.IsNullOrWhiteSpace(pluginPageId))
            return;

        if (CurrentPage == LauncherNavPage.PluginPage &&
            string.Equals(ActivePluginPageId, pluginPageId, StringComparison.OrdinalIgnoreCase))
            return;

        PushHistory(new HistoryEntry
        {
            Page = LauncherNavPage.PluginPage,
            PluginPageId = pluginPageId,
            Title = string.IsNullOrWhiteSpace(title) ? pluginPageId : title
        });
    }

    [RelayCommand]
    public void ShowProfiles() => NavigateToProfiles();

    [RelayCommand]
    public void ShowModpacks() => NavigateToModpacks();
}

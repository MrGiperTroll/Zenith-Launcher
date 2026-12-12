using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.UI.Theming;
using ZenithLauncher.ViewModels.Common;
using ZenithLauncher.ViewModels.Components;
using ZenithLauncher.ViewModels.Pages;

namespace ZenithLauncher.ViewModels;

public partial class MainWindowViewModel : ViewModelBase
{
    public ConsoleViewModel Console { get; } = new();
    public LaunchViewModel Launch { get; }
    public NavigationViewModel Navigation { get; }
    public InstancesViewModel InstancesManager { get; }
    public ThemeSettingsViewModel ThemeSettingsVm { get; }
    public LauncherSettingsViewModel LauncherSettingsVm { get; }
    public AccountsViewModel AccountsVm { get; }
    public ModpacksBrowserViewModel ModpacksBrowser { get; private set; } = null!;

    private readonly IAccountService _accountService;
    private readonly IInstanceService _instanceService;
    private readonly ILaunchService _launchService;
    private readonly ModLoaderService _modLoaderService;

    private EditInstanceViewModel? _observedEditInstanceForContext;

    [ObservableProperty] private string _statusText = string.Empty;

    public string VersionLabel { get; } =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    public static string AppVersion =>
        typeof(MainWindowViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public Avalonia.Media.Imaging.Bitmap? PrismImportIcon { get; } = ImportIconService.GetPrismIcon();
    public Avalonia.Media.Imaging.Bitmap? MultiMCImportIcon { get; } = ImportIconService.GetMultiMCIcon();

    public string CurrentWeatherContextKey => Navigation.CurrentPage switch
    {
        LauncherNavPage.Settings => $"Settings:{NormalizeSettingsWeatherTab(LauncherSettingsVm?.CurrentSettingsTab)}",
        LauncherNavPage.Modpacks => ModpacksBrowser?.WeatherContextKey ?? "Catalog:Modpacks",
        LauncherNavPage.EditInstance => $"EditInstance:{CurrentEditInstanceVm?.SelectedTab ?? "Overview"}",
        _ => Navigation.CurrentPage.ToString()
    };

    private static string NormalizeSettingsWeatherTab(string? tab) => (tab ?? "").Trim() switch
    {
        "Java" => "Java",
        "General" or "Launcher" => "Launcher",
        "Appearance" => "Appearance",
        "Plugins" => "Plugins",
        _ => "Game"
    };

    public MainWindowViewModel() : this(null, null, null, initializeDiscordRpc: true, seedBundledPlugins: true)
    {
    }

    internal MainWindowViewModel(
        ILaunchService? launchService,
        IInstanceService? instanceService = null,
        IAccountService? accountService = null,
        bool initializeDiscordRpc = false,
        bool seedBundledPlugins = false)
    {
        _accountService = accountService ?? new AccountService();
        AccountsVm = CreateAccountsViewModel();

        _instanceService = instanceService ?? new InstanceService();
        _launchService = launchService ?? new LaunchService(_instanceService);

        WirePluginManagerEvents();

        Launch = CreateLaunchViewModel();
        Launch.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != null)
                OnPropertyChanged(e.PropertyName);
        };

        _modLoaderService = new ModLoaderService();
        InitializePluginHostBridge(seedBundledPlugins);

        InstancesManager = CreateInstancesViewModel();
        WireInstancesManagerEvents();

        ThemeSettingsVm = CreateThemeSettingsViewModel();
        LauncherSettingsVm = CreateLauncherSettingsViewModel();
        Navigation = CreateNavigationViewModel();
        WireNavigationEvents();

        LauncherSettingsVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LauncherSettingsViewModel.CurrentSettingsTab))
                OnPropertyChanged(nameof(CurrentWeatherContextKey));
        };

        Navigation.NavigateToProfiles();

        LoadLauncherConfig();

        // Force-apply the language even when the loaded value equals the
        // field default ("English") — CommunityToolkit skips the change
        // notification in that case, so OnSelectedLanguageChanged never
        // fires and the UI stays on DetectSystemCode() (the OS language).
        L10n.ApplyDisplay(SelectedLanguage);

        // Recompute language-dependent display strings AFTER the final language
        // is applied — LoadFromConfig above may have rendered them in the OS language.
        LauncherSettingsVm.UpdateJavaDisplay();

        WireRuntimeLifecycleAndStartup(initializeDiscordRpc);
    }

    private AccountsViewModel CreateAccountsViewModel()
    {
        var vm = new AccountsViewModel(_accountService);
        vm.AccountStateChanged += () =>
        {
            OnPropertyChanged(nameof(ActiveAccountName));
            OnPropertyChanged(nameof(ActiveAccountType));
            OnPropertyChanged(nameof(ActiveAccountRow));
            OnPropertyChanged(nameof(SelectedAccount));
            OnPropertyChanged(nameof(Accounts));
            OnPropertyChanged(nameof(AccountRows));
        };
        vm.OnStatusMessage += msg => StatusText = msg;
        return vm;
    }

    private LaunchViewModel CreateLaunchViewModel() => new(_launchService, _accountService, _instanceService, Console)
    {
        BeforeGameLaunchHook = (inst, ct) => PluginsManager.InvokeBeforeGameLaunchAsync(inst, ct),
        GetSelectedInstance = () => SelectedInstance ?? _instanceService.GetSelectedInstance(),
        GetSelectedAccount = () => SelectedAccount,
        GetActiveAccountName = () => ActiveAccountName,
        GetSelectedJavaMode = () => SelectedJavaMode,
        SetSelectedJavaMode = mode => SelectedJavaMode = mode,
        SetElyByErrorOpen = open => IsElyByErrorOpen = open,
        OnStatusChanged = text => StatusText = text,
        SaveLauncherConfigRequested = () => SaveLauncherConfig(),
        FlushConfigRequested = () => SaveLauncherConfig(flushSync: true),
        RefreshStateRequested = () => RefreshState(),
        OnJavaLocationDetected = (major, path) => LauncherSettingsVm?.SetJavaLocation(major, path),
        OnLauncherSettingsUpdateJavaDisplayRequested = () => LauncherSettingsVm?.UpdateJavaDisplay(),
        SelectInstanceRequested = inst => SelectInstance(inst),
        GetInstances = () => Instances
    };

    private InstancesViewModel CreateInstancesViewModel() => new(
        _instanceService,
        _modLoaderService,
        () => Launch,
        () => Navigation!,
        () => this)
    {
        OnStatusChanged = msg => StatusText = msg,
        SaveLauncherConfigRequested = () => SaveLauncherConfig(),
        RefreshStateRequested = () => RefreshState(),
        UpdateJavaDisplayRequested = () => UpdateJavaDisplay(),
        GetCurseForgeApiKey = () => LauncherSettingsVm?.CurseForgeApiKey ?? "",
        CloseDialogsRequested = () => CloseDialogs(),
        GetIsDeleteConfirmOpen = () => IsDeleteConfirmOpen,
        SetIsDeleteConfirmOpen = v => IsDeleteConfirmOpen = v,
        GetPendingDeleteInstance = () => PendingDeleteInstance,
        SetPendingDeleteInstance = v => PendingDeleteInstance = v
    };

    private ThemeSettingsViewModel CreateThemeSettingsViewModel()
    {
        var vm = new ThemeSettingsViewModel
        {
            GetConfigSnapshot = () => GetLauncherConfigSnapshot(),
            SaveConfigRequested = () =>
            {
                SyncSettingsToRuntimeModels();
                SaveLauncherConfig();
            },
            CloseRequested = () => SwitchSettingsTab("Appearance")
        };

        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != null)
                OnPropertyChanged(e.PropertyName);
        };
        return vm;
    }

    private LauncherSettingsViewModel CreateLauncherSettingsViewModel() => new(ThemeSettingsVm)
    {
        PluginsManager = PluginsManager,
        OpenPluginDetailsRequested = plugin => OpenPluginDetails(plugin),
        SaveConfigRequested = () =>
        {
            SyncSettingsToRuntimeModels();
            SaveLauncherConfig();
        },
        VersionFiltersChanged = () =>
        {
            if (LauncherSettingsVm != null)
            {
                InstancesManager.ShowReleases = LauncherSettingsVm.ShowReleases;
                InstancesManager.ShowSnapshots = LauncherSettingsVm.ShowSnapshots;
                InstancesManager.ShowBetas = LauncherSettingsVm.ShowBetas;
                InstancesManager.ShowAlphas = LauncherSettingsVm.ShowAlphas;
                InstancesManager.UseFlatVersionList = LauncherSettingsVm.UseFlatVersionList;
            }
            FilterVersions();
        },
        LanguageChanged = lang => SelectedLanguage = lang,
        DiscordRpcChanged = enabled => DiscordRpcEnabled = enabled,
        ScaleChanged = scale => LauncherScale = scale,
        HardwareAccelRestartRequested = enabled =>
        {
            _pendingHardwareAccelValue = enabled;
            IsHardwareAccelConfirmOpen = true;
        },
        OpenJavaInstallerRequested = () => OpenJavaInstaller(),
        DownloadJavaRequested = async (major, prog) => await DownloadJavaCoreAsync(major, force: true, progress: prog),
        GetRecommendedJavaDisplay = () =>
        {
            var inst = SelectedInstance ?? _instanceService?.GetSelectedInstance();
            return inst != null
                ? JavaVersionHelper.RecommendedDisplay(inst.Version)
                : L10n.T("java_display_auto");
        },
        GetWindowTitle = () => WindowTitle
    };

    private NavigationViewModel CreateNavigationViewModel() => new(
        () => this,
        _instanceService,
        _modLoaderService)
    {
        HasUnsavedThemeChanges = () => HasUnsavedThemeChanges(),
        RequestThemeDiscardConfirmation = action => ThemeSettingsVm.RequestDiscardConfirmation(action),
        SaveLauncherConfigRequested = () => SaveLauncherConfig(),
        RefreshStateRequested = () => RefreshState(),
        StatusMessageRequested = msg => StatusText = msg,
        GetModpacksBrowser = () => ModpacksBrowser,
        GetCurseForgeApiKey = () => LauncherSettingsVm?.CurseForgeApiKey ?? "",
        GetUseFlatVersionList = () => UseFlatVersionList,
        GetShowReleases = () => ShowReleases,
        GetShowSnapshots = () => ShowSnapshots,
        GetShowBetas = () => ShowBetas,
        GetShowAlphas = () => ShowAlphas,
        GetDefaultRamMb = () => LauncherSettingsVm?.RamMb > 0 ? LauncherSettingsVm.RamMb : (Launch?.RamMb > 0 ? Launch.RamMb : 4096),
        GetInstances = () => Instances,
        SetSelectedInstance = inst => SelectedInstance = inst,
        SetSelectedInstanceId = id => SelectedInstanceId = id
    };

    private void WireRuntimeLifecycleAndStartup(bool initializeDiscordRpc)
    {
        // Re-translate computed UI strings when the language changes.
        L10n.LanguageChanged += () => OnPropertyChanged(nameof(LaunchButtonText));
        L10n.LanguageChanged += () =>
        {
            Navigation.RebuildActiveBreadcrumbs();
            CreateServerVm?.UpdatePluginsTabTitle();
            foreach (var p in PluginsManager.Plugins)
                p.RefreshSettingsUiState();
        };

        // Console log lines are enqueued cheaply from any (reader) thread and flushed
        // to the UI in batches every 250 ms. Posting every single line to the UI thread
        // freezes the launcher for chatty modern versions (huge log floods) and lets the
        // game's stdout/stderr pipe buffer fill up. Batching keeps both the UI responsive
        // and the pipe drained so the game never blocks waiting on the launcher.
        Console.HasActiveProcesses = () => Instances.Any(i => i.IsRunning || i.IsLaunching || Launch.IsInstanceLaunching(i.Id));

        ModLoaderService.Diagnostic += msg => Console.AppendLog($"[ModLoader] {msg}");

        // Discord Rich Presence lifecycle - initialize in background to avoid UI thread pipe blocking
        if (initializeDiscordRpc)
        {
            Task.Run(() =>
            {
                try
                {
                    DiscordPresenceService.Initialize(DiscordRpcEnabled);
                    DiscordPresenceService.SetBrowsingProfiles();
                }
                catch (Exception ex)
                {
                    LauncherLog.Error("Discord RPC background init failed", ex);
                }
            });
        }

        _launchService.GameLaunched += (instance, accountType) =>
        {
            DiscordPresenceService.SetPlaying(instance.Name, instance.Version, accountType, DateTime.UtcNow);
            _ = PluginsManager.InvokeGameLaunchedAsync(instance);
        };

        _launchService.GameExited += (instance, exitCode) =>
        {
            DiscordPresenceService.SetBrowsingProfiles();
            _ = PluginsManager.InvokeGameExitedAsync(instance, exitCode);
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsConsoleDialogOpen)
                    Console.ClearLogs();
            });
        };

        _launchService.LogReceived += line => PluginsManager.InvokeLogReceived(line);
        _instanceService.InstanceCreated += inst => _ = PluginsManager.InvokeInstanceCreatedAsync(inst);
        _instanceService.InstanceDeleted += id => _ = PluginsManager.InvokeInstanceDeletedAsync(id);

        RefreshState();

        // Silent startup session maintenance: renew expired tokens in the
        // background so returning users never see a re-login prompt.
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(3000).ConfigureAwait(false);
                var renewed = await _accountService.RefreshAllSessionsAsync().ConfigureAwait(false);
                if (renewed > 0)
                    Dispatcher.UIThread.Post(RefreshState);
            }
            catch (Exception ex)
            {
                LauncherLog.Error("Startup session refresh crashed.", ex);
            }
        });

        _ = LoadMojangVersionsAsync();
        UpdateJavaDisplay();

        ModpacksBrowser = new ModpacksBrowserViewModel(_instanceService, _modLoaderService, () =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                RefreshState();
                ModpacksBrowser.UpdateInstalledFlags();
            });
        });

        ModpacksBrowser.GetCurseForgeApiKey = () => LauncherSettingsVm?.CurseForgeApiKey ?? "";
        ModpacksBrowser.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ModpacksBrowserViewModel.WeatherContextKey))
                OnPropertyChanged(nameof(CurrentWeatherContextKey));
            else if (e.PropertyName == nameof(ModpacksBrowserViewModel.HasTargetInstance))
                Navigation.NotifyLaunchBarVisibilityChanged();
        };
        ModpacksBrowser.OnProjectSelectedChanged = _ =>
        {
            if (Navigation.CurrentPage == LauncherNavPage.Modpacks)
                Navigation.RebuildActiveBreadcrumbs();
        };
        ModpacksBrowser.OnAuthorProfileChanged = _ =>
        {
            if (Navigation.CurrentPage == LauncherNavPage.Modpacks)
                Navigation.RebuildActiveBreadcrumbs();
        };

        NavigateToProfiles();
        _ = CheckForUpdatesBackgroundAsync();

        // Final guarantee: re-apply the saved theme after all startup loading,
        // so no intermediate default state can stick.
        try { ZenithTheme.Apply(GetLauncherConfigSnapshot()); } catch { }
    }

    private void HookActiveEditInstanceContext()
    {
        if (_observedEditInstanceForContext != null)
            _observedEditInstanceForContext.PropertyChanged -= OnObservedEditInstancePropChanged;
        _observedEditInstanceForContext = CurrentEditInstanceVm;
        if (_observedEditInstanceForContext != null)
            _observedEditInstanceForContext.PropertyChanged += OnObservedEditInstancePropChanged;
    }

    private void OnObservedEditInstancePropChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EditInstanceViewModel.SelectedTab))
            OnPropertyChanged(nameof(CurrentWeatherContextKey));
    }

    private async Task InitializeModLoadersAsync()
    {
        await Task.Delay(2000).ConfigureAwait(false);
        await _modLoaderService.InitializeDatabaseAsync().ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            await UpdateAvailableLoadersAsync(SelectedVersion);
        });
    }

    public void RefreshState()
    {
        AccountsVm.RefreshAccounts();

        var liveStates = Instances.ToDictionary(
            i => i.Id,
            i => (i.IsRunning, i.IsLaunching, i.HasLaunchedInCurrentSession),
            StringComparer.OrdinalIgnoreCase);

        Instances.Clear();
        foreach (var inst in _instanceService.GetInstances())
        {
            inst.IsSelected = (inst.Id == SelectedInstanceId);
            if (liveStates.TryGetValue(inst.Id, out var prev))
            {
                if (prev.IsRunning)
                    inst.IsRunning = true;
                if (prev.IsLaunching)
                    inst.IsLaunching = true;
                if (prev.HasLaunchedInCurrentSession)
                    inst.HasLaunchedInCurrentSession = true;
            }
            Instances.Add(inst);
        }

        HasInstances = Instances.Count > 0;
        InstancesManager.RefreshGroupsAndFilter();

        var selected = _instanceService.GetSelectedInstance();
        if (selected != null)
        {
            SelectedInstance = selected;
            SelectedInstanceId = selected.Id;
            SelectedInstanceName = selected.Name;
            SelectedInstanceDetails = selected.DisplayVersion;
        }
        else
        {
            SelectedInstance = null;
            SelectedInstanceId = "";
            SelectedInstanceName = L10n.T("mw_no_profile");
            SelectedInstanceDetails = L10n.T("ei_click_create");
            IsRightSidebarOpen = false;
        }
    }

    [RelayCommand]
    private void OpenSettingsDialog() => NavigateToSettings();

    [RelayCommand]
    private void OpenAccountsDialog() => NavigateToAccounts();
}

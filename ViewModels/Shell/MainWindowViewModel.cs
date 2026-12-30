using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.Services.Shell;
using ZenithLauncher.UI.Theming;
using ZenithLauncher.ViewModels.Common;
using ZenithLauncher.ViewModels.Components;
using ZenithLauncher.ViewModels.Pages;

namespace ZenithLauncher.ViewModels;

public partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    public ConsoleViewModel Console { get; } = new();
    public ViewModels.Dialogs.PackInstallPromptCoordinator PackPrompts { get; } = new();
    public LaunchViewModel Launch { get; }
    public NavigationViewModel Navigation { get; }
    public InstancesViewModel InstancesManager { get; }
    public ThemeSettingsViewModel ThemeSettingsVm { get; }
    public LauncherSettingsViewModel LauncherSettingsVm { get; }
    public AccountsViewModel AccountsVm { get; }
    public ModpacksBrowserViewModel ModpacksBrowser { get; private set; } = null!;

    private readonly Func<string, Task<bool>> _copyText;
    private readonly IAccountService _accountService;
    private readonly IInstanceService _instanceService;
    private readonly bool _ownsInstanceService;
    private readonly ILaunchService _launchService;
    private readonly IUpdateService _updates;
    private readonly ILauncherThemeService _theme;
    private readonly ModLoaderService _modLoaderService;
    internal ModLoaderService ModLoaderService => _modLoaderService;
    private readonly ProfileSyncCoordinator _profiles;
    private volatile bool _isDisposed;

    private EditInstanceViewModel? _observedEditInstanceForContext;

    public string LaunchBarStatus
    {
        get
        {
            if (Navigation?.IsModpacksView == true && !string.IsNullOrWhiteSpace(ModpacksBrowser?.StatusText))
                return ModpacksBrowser.StatusText;
            if (Launch?.IsLaunching == true && !string.IsNullOrEmpty(Launch.CurrentDownloadFile))
                return $"{Launch.CurrentDownloadFile}   {Launch.TransferSummary}";
            return StatusText;
        }
    }

    [NotifyPropertyChangedFor(nameof(LaunchBarStatus))]
    [ObservableProperty] private string _statusText = string.Empty;

    [ObservableProperty] private bool _isToastVisible;
    [ObservableProperty] private string _toastMessage = string.Empty;
    [ObservableProperty] private bool _isSuccessToast = true;
    [ObservableProperty] private bool _isErrorToast;
    [ObservableProperty] private bool _isWarningToast;
    private CancellationTokenSource? _toastCts;

    public void ShowToast(string message, string? kind = null)
    {
        _toastCts?.Cancel();
        _toastCts?.Dispose();
        _toastCts = new CancellationTokenSource();
        var token = _toastCts.Token;

        var normalizedKind = (kind ?? "success").Trim().ToLowerInvariant();
        IsErrorToast = normalizedKind is "error" or "danger" or "fail" or "failed";
        IsWarningToast = normalizedKind is "warning" or "warn";
        IsSuccessToast = !IsErrorToast && !IsWarningToast;

        ToastMessage = message;
        IsToastVisible = true;
        int durationMs = IsErrorToast ? 3500 : 2500;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(durationMs, token);
                if (!token.IsCancellationRequested)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!token.IsCancellationRequested)
                            IsToastVisible = false;
                    });
                }
            }
            catch (TaskCanceledException)
            {
                // Ignored - superseded by subsequent toast
            }
        });
    }

    public string VersionLabel { get; } =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    public static string AppVersion =>
        typeof(MainWindowViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public Avalonia.Media.Imaging.Bitmap? PrismImportIcon => ImportIconService.GetPrismIcon();
    public Avalonia.Media.Imaging.Bitmap? MultiMCImportIcon => ImportIconService.GetMultiMCIcon();

    public ViewModels.Dialogs.AddLanguageViewModel AddLanguageVm { get; } = new();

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

    internal sealed record StartupServices(PluginManager Plugins, PluginServiceRegistry Registry,
        IAccountService Accounts, IInstanceService Profiles, ILaunchService Launch, bool OfferSetup)
    {
        internal static StartupServices Prepare()
        {
            var offerSetup = IsNewProfile();
            var plugins = new PluginManager();
            plugins.PrepareStartup();
            var registry = new PluginServiceRegistry();
            var accounts = registry.RegisterPipeline<IAccountService>(new AccountService());
            var profiles = registry.RegisterPipeline<IInstanceService>(new InstanceService());
            var launch = registry.RegisterPipeline<ILaunchService>(new LaunchService(profiles));
            return new(plugins, registry, accounts, profiles, launch, offerSetup);
        }
    }

    public MainWindowViewModel() : this(null, null, null, initializeDiscordRpc: true, seedBundledPlugins: true)
    {
    }

    internal MainWindowViewModel(
        ILaunchService? launchService,
        IInstanceService? instanceService = null,
        IAccountService? accountService = null,
        bool initializeDiscordRpc = false,
        bool seedBundledPlugins = false,
        StartupServices? startup = null,
        Func<string, Task<bool>>? copyText = null)
    {
        _offerSetup = startup?.OfferSetup ?? (seedBundledPlugins && IsNewProfile());
        _copyText = copyText ?? UI.DesktopClipboard.TryWriteTextAsync;
        PluginsManager = startup?.Plugins ?? new();
        PluginServices = startup?.Registry ?? new();
        _configQueue = new LauncherConfigQueue(() => CaptureConfig(syncRam: true), () => !_isLoadingConfig,
            action => Dispatcher.UIThread.Post(action), () => Dispatcher.UIThread.CheckAccess(), ReportConfigFailure, PluginServices.Operations);
        _updates = PluginServices.RegisterPipeline<IUpdateService>(new GitHubUpdateService());
        _theme = PluginServices.RegisterPipeline<ILauncherThemeService>(new LauncherThemeService());
        _accountService = startup?.Accounts ?? PluginServices.RegisterPipeline(accountService ?? new AccountService());
        AccountsVm = CreateAccountsViewModel();

        _ownsInstanceService = instanceService == null;
        _instanceService = startup?.Profiles ?? PluginServices.RegisterPipeline(instanceService ?? new InstanceService());
        _profiles = new ProfileSyncCoordinator(_instanceService, () => _isDisposed);
        _launchService = startup?.Launch ?? PluginServices.RegisterPipeline(launchService ?? new LaunchService(_instanceService));

        _runtime = new ShellRuntime((ILaunchService)PluginServiceRegistry.Original(_launchService), PluginsManager, OnGameStopped,
            _instanceService, OnInstanceServiceChanged);
        WirePluginManagerEvents();

        Launch = CreateLaunchViewModel();
        Launch.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Launch.TransferSummary) or nameof(Launch.IsLaunching) or nameof(Launch.CurrentDownloadFile))
                OnPropertyChanged(nameof(LaunchBarStatus));
            if (e.PropertyName != null)
                OnPropertyChanged(e.PropertyName);
        };

        _modLoaderService = new ModLoaderService();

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

        LoadLauncherConfig();

        AddLanguageVm.LanguageSelected = lang =>
        {
            SelectedLanguage = lang;
            LauncherSettingsVm.SyncLanguageFromStartup(lang);
            LauncherSettingsVm.RefreshLanguageOptions();
            OnPropertyChanged(nameof(LanguageOptions));
            SaveLauncherConfig();
        };
        AddLanguageVm.LanguagesListChanged = () =>
        {
            LauncherSettingsVm.RefreshLanguageOptions();
            OnPropertyChanged(nameof(LanguageOptions));
            SaveLauncherConfig();
        };
        AddLanguageVm.ShowToast = msg => ShowToast(msg, "Success");
        AddLanguageVm.FontStyleChangeRequested = style =>
        {
            LauncherSettingsVm.SelectedFontStyle = style;
            LauncherSettingsVm.RefreshLanguageOptions();
            SaveLauncherConfig();
        };
        AddLanguageVm.BrowseCustomFontRequested = () => _ = LauncherSettingsVm.BrowseCustomFontAsync();

        // Force-apply the language even when the loaded value equals the
        // field default ("English") — CommunityToolkit skips the change
        // notification in that case, so OnSelectedLanguageChanged never
        // fires and the UI stays on DetectSystemCode() (the OS language).
        L10n.ApplyDisplay(SelectedLanguage);

        // Recompute language-dependent display strings AFTER the final language
        // is applied — LoadFromConfig above may have rendered them in the OS language.
        LauncherSettingsVm.UpdateJavaDisplay();
        LauncherSettingsVm.RefreshLanguageOptions();

        WireRuntimeLifecycleAndStartup(initializeDiscordRpc, seedBundledPlugins);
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
        OpenAccountsRequested = () => NavigateToAccounts(),
        IsStartupRefreshCompleted = () => _runtime.IsStartupRefreshCompleted,
        WakeStartupRefreshRequested = () => _runtime.TriggerImmediateSessionRefresh(),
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
            ApplyTheme = _theme.Apply,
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
        OpenAddLanguageModalRequested = () => AddLanguageVm.Open(),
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
        GetWindowTitle = () => WindowTitle,
        FlushConfigBeforeDataDirCopy = () =>
        {
            SyncSettingsToRuntimeModels();
            FlushPendingConfigSave(syncToDisk: true);
        },
        HasActiveGame = () => Instances.Any(i => i.IsRunning || i.IsLaunching || Launch.IsInstanceLaunching(i.Id)),
        GetActiveInstanceIds = () => Instances
            .Where(i => i.IsRunning || i.IsLaunching || Launch.IsInstanceLaunching(i.Id))
            .Select(i => i.Id)
            .ToArray()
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

    private void WireRuntimeLifecycleAndStartup(bool initializeDiscordRpc, bool seedBundledPlugins)
    {
        // Re-translate computed UI strings when the language changes.
        L10n.LanguageChanged += RefreshLanguage;

        // Console log lines are enqueued cheaply from any (reader) thread and flushed
        // to the UI in batches every 250 ms. Posting every single line to the UI thread
        // freezes the launcher for chatty modern versions (huge log floods) and lets the
        // game's stdout/stderr pipe buffer fill up. Batching keeps both the UI responsive
        // and the pipe drained so the game never blocks waiting on the launcher.
        Console.HasActiveProcesses = () => Instances.Any(i => i.IsRunning || i.IsLaunching || Launch.IsInstanceLaunching(i.Id));
        UI.Theming.ZenithTheme.BeforeRestart = OnBeforeRestart;

        ModLoaderService.Diagnostic += OnLoaderDiagnostic;

        // Discord Rich Presence lifecycle - initialize in background to avoid UI thread pipe blocking
        if (initializeDiscordRpc)
        {
            ShellRuntime.InitializePresence(() => DiscordRpcEnabled);
        }

        _runtime.Attach();

        RefreshState();

        // Silent startup session maintenance: renew expired tokens in the
        // background so returning users never see a re-login prompt.
        _ = _runtime.RefreshSessions(_accountService, () => Dispatcher.UIThread.Post(RefreshState));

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
        PluginServices.Register(ModpacksBrowser.Providers);
        ModpacksBrowser.SearchService = PluginServices.RegisterPipeline<ICatalogSearchService>(
            new CatalogSearchService(ModpacksBrowser.Providers, ModpacksBrowser.GetCurseForgeApiKey));
        ModpacksBrowser.DownloadService = PluginServices.RegisterPipeline<ICatalogDownloadService>(new CatalogDownloadService());
        ModpacksBrowser.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ModpacksBrowserViewModel.StatusText))
                OnPropertyChanged(nameof(LaunchBarStatus));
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
        InitializePluginHostBridge(seedBundledPlugins);
        if (IsSetupOpen) InitializeSetup();
        _ = ShellUpdates.CheckInBackgroundAsync(_updates, release => Dispatcher.UIThread.Post(() => OpenUpdate(release)));

        // Final guarantee: re-apply the saved theme after all startup loading,
        // so no intermediate default state can stick.
        try { _theme.Apply(GetLauncherConfigSnapshot()); }
        catch (Exception ex) { LauncherLog.Error("Failed to apply startup theme", ex); }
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

    private void OnInstanceServiceChanged()
    {
        if (_isDisposed)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (!_isDisposed)
                SyncInstancesFromService();
        });
    }

    public void TriggerThrottledDiskSync(int cooldownMs = 2500)
    {
        if (_isDisposed)
            return;

        _profiles.RequestDiskSync(cooldownMs, RefreshActiveEditor);
    }

    private void RefreshActiveEditor()
    {
        if (Navigation.CurrentPage == LauncherNavPage.EditInstance && CurrentEditInstanceVm != null)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                CurrentEditInstanceVm.RefreshActiveContentTabIfNeeded();
            }
            else
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_isDisposed && Navigation.CurrentPage == LauncherNavPage.EditInstance)
                        CurrentEditInstanceVm?.RefreshActiveContentTabIfNeeded();
                });
            }
        }
    }

    public void RefreshState()
    {
        AccountsVm.RefreshAccounts();
        SyncInstancesFromService();
    }

    /// <summary>
    /// Reconciles the UI <see cref="Instances"/> collection with <see cref="IInstanceService"/>
    /// via in-place diff by Id, preserving object references, scroll position, selection, and runtime flags.
    /// </summary>
    public void SyncInstancesFromService()
    {
        var resolvedSelected = _profiles.Reconcile(Instances, () => SelectedInstanceId, () =>
        {
            HasInstances = Instances.Count > 0;
            InstancesManager.RefreshGroupsAndFilter();
        });

        if (resolvedSelected != null)
        {
            SelectedInstance = resolvedSelected;
            SelectedInstanceId = resolvedSelected.Id;
            SelectedInstanceName = resolvedSelected.Name;
            SelectedInstanceDetails = resolvedSelected.DisplayVersion;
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

    private void RefreshLanguage()
    {
        LauncherSettingsVm.RefreshLanguage();
        OnPropertyChanged(nameof(LaunchButtonText));
        Navigation.RebuildActiveBreadcrumbs();
        foreach (var plugin in PluginsManager.Plugins)
            plugin.RefreshSettingsUiState();
    }

    private void OnLoaderDiagnostic(string message) => Console.AppendLog($"[ModLoader] {message}");

    private void OnBeforeRestart()
    {
        try { LauncherSettingsVm?.FlushPendingThemeSave(); } catch (Exception ex) { LauncherLog.Warn($"[Restart] Theme flush failed: {ex.Message}"); }
        try { SyncSettingsToRuntimeModels(); FlushPendingConfigSave(syncToDisk: true); } catch (Exception ex) { LauncherLog.Warn($"[Restart] Config flush failed: {ex.Message}"); }
        try { RequestSnowFlush(); } catch (Exception ex) { LauncherLog.Warn($"[Restart] Snow flush failed: {ex.Message}"); }
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;
        if (UI.Theming.ZenithTheme.BeforeRestart == OnBeforeRestart)
            UI.Theming.ZenithTheme.BeforeRestart = null;
        try { LauncherSettingsVm?.FlushPendingThemeSave(); } catch (Exception ex) { LauncherLog.Warn($"[Dispose] Theme flush failed: {ex.Message}"); }
        FlushPendingConfigSave();
        _configQueue.CancelPendingConfigDebounce();
        L10n.LanguageChanged -= RefreshLanguage;
        ModLoaderService.Diagnostic -= OnLoaderDiagnostic;
        _runtime.Detach();
        Launch.DetachServiceEvents();
        Console.ClearLogs();
        Navigation.ReleasePages();
        InstancesManager.DetachSelectedInstance();
        InstancesManager.ClearImportIcon();
        AccountsVm.Dispose();
        PluginsManager.Dispose();
        PluginThemeService.Dispose();
        if (Services.Instances.PackInstallPrompts.SelectOptionalFilesAsync == PackPrompts.PromptOptionalFilesAsync)
            Services.Instances.PackInstallPrompts.SelectOptionalFilesAsync = null;
        if (Services.Instances.PackInstallPrompts.ResolveManualDownloadsAsync == PackPrompts.PromptManualDownloadsAsync)
            Services.Instances.PackInstallPrompts.ResolveManualDownloadsAsync = null;
        VisualPatchService.ClearMountedScreens();
        ModpacksBrowser?.Dispose();
        AddLanguageVm.Dispose();
        if (_ownsInstanceService && PluginServiceRegistry.Original(_instanceService) is IDisposable disposable)
            disposable.Dispose();
        GC.SuppressFinalize(this);
    }

    [RelayCommand]
    private void OpenSettingsDialog() => NavigateToSettings();

    [RelayCommand]
    private void OpenAccountsDialog() => NavigateToAccounts();
}

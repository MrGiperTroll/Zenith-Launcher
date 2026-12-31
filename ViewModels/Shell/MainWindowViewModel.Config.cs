using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Shell;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.UI.Theming;

namespace ZenithLauncher.ViewModels;

public partial class MainWindowViewModel
{
    [ObservableProperty] private double _launcherScale = 1.0;
    partial void OnLauncherScaleChanged(double value) => SaveLauncherConfig();

    [ObservableProperty] private string _launcherName = "Zenith Launcher";

    partial void OnLauncherNameChanged(string value)
    {
        OnPropertyChanged(nameof(WindowTitle));
        SaveLauncherConfig();
    }

    public string WindowTitle => $"{LauncherName} v{VersionLabel}";

    [RelayCommand]
    public void ResetLauncherName() => LauncherName = "Zenith Launcher";

    [ObservableProperty] private string _settingsSearchQuery = string.Empty;

    partial void OnSettingsSearchQueryChanged(string value) => UpdateSearchVisibility();

    [ObservableProperty] private bool _isSearchMemoryVisible = true;
    [ObservableProperty] private bool _isSearchResolutionVisible = true;
    [ObservableProperty] private bool _isSearchFullscreenVisible = true;
    [ObservableProperty] private bool _isSearchJavaVisible = true;
    [ObservableProperty] private bool _isSearchDirectoryVisible = true;
    [ObservableProperty] private bool _isSearchVersionFiltersVisible = true;
    [ObservableProperty] private bool _isSearchJvmArgsVisible = true;
    [ObservableProperty] private bool _isSearchLanguageVisible = true;
    [ObservableProperty] private bool _isSearchDiscordVisible = true;
    [ObservableProperty] private bool _discordRpcEnabled;

    partial void OnDiscordRpcEnabledChanged(bool value)
    {
        if (!_isLoadingConfig) ShellRuntime.SetPresenceEnabled(value);
    }

    [ObservableProperty] private bool _isSearchAppearanceVisible = true;

    private void UpdateSearchVisibility()
    {
        var q = SettingsSearchQuery?.Trim().ToLowerInvariant() ?? "";
        if (string.IsNullOrEmpty(q))
        {
            IsSearchMemoryVisible = IsSearchResolutionVisible = IsSearchFullscreenVisible = IsSearchJavaVisible = true;
            IsSearchDirectoryVisible = IsSearchVersionFiltersVisible = IsSearchJvmArgsVisible = true;
            IsSearchLanguageVisible = IsSearchDiscordVisible = IsSearchAppearanceVisible = true;
            return;
        }

        IsSearchMemoryVisible = "memory ram allocated память озу".Contains(q);
        IsSearchResolutionVisible = "resolution window size разрешение экран".Contains(q);
        IsSearchFullscreenVisible = "fullscreen mode полноэкранный".Contains(q);
        IsSearchJavaVisible = "java runtime manage automatic download джава".Contains(q);
        IsSearchDirectoryVisible = "directory strategy isolation директория папка".Contains(q);
        IsSearchVersionFiltersVisible = "version filters releases snapshots версии фильтры".Contains(q);
        IsSearchJvmArgsVisible = "jvm arguments flags аргументы jvm".Contains(q);
        IsSearchLanguageVisible = "language localization english russian ukrainian turkish german french spanish portuguese polish español português polski klingon язык".Contains(q);
        IsSearchDiscordVisible = "discord rpc rich presence application id дискорд".Contains(q);
        IsSearchAppearanceVisible = "appearance theme color accent name branding внешний вид тема цвет акцент оформление launcher лаунчер настройки".Contains(q);
    }

    [ObservableProperty] private bool _autoManageJava = true;

    partial void OnAutoManageJavaChanged(bool value) =>
        LauncherLog.Info($"Automatic Java management {(value ? "enabled" : "disabled")}.");

    [ObservableProperty] private string _selectedLanguage = "English";

    public string[] LanguageOptions => L10n.LanguageDisplayNames;

    partial void OnSelectedLanguageChanged(string value)
    {
        L10n.ApplyDisplay(value);

        // The Discord status is rendered from the current language - push the
        // same logical activity again so it switches language instantly.
        DiscordPresenceService.RefreshForLanguageChange();

        // Rebuild converter-driven collections so ComboBox items re-evaluate
        // their display converters with the new language.
        JavaModes = new ObservableCollection<string>(new[] { "Recommended", "System", "Custom" });
        DirectoryModes = new ObservableCollection<string>(new[] { "Separate directory for each instance", "Family", "Do not use separate directories" });
        ModpacksBrowser?.RefreshTranslations();
    }

    private bool _isLoadingConfig;

    [ObservableProperty] private bool _isHardwareAccelConfirmOpen;
    private bool _pendingHardwareAccelValue;

    [RelayCommand]
    public void CancelHardwareAccelRestart()
    {
        IsHardwareAccelConfirmOpen = false;
        LauncherSettingsVm?.RevertHardwareAcceleration();
    }

    [RelayCommand]
    public void ConfirmHardwareAccelRestart()
    {
        IsHardwareAccelConfirmOpen = false;
        LauncherSettingsVm?.CommitHardwareAcceleration(_pendingHardwareAccelValue);
        SyncSettingsToRuntimeModels();
        SaveLauncherConfig(flushSync: true);
        ZenithTheme.RestartLauncher();
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is "JvmArgs" or "MinRamMb" or "RamMb" or "SelectedLaunchBehavior" or "GameWidth" or "GameHeight" or "IsFullscreen" or "CustomJavaPath" or "SelectedJavaMode"
            or "AutoManageJava" or "DiscordRpcEnabled" or "SelectedLanguage" or "LauncherScale")
        {
            SaveLauncherConfig();
        }
    }

    private void SyncSettingsToRuntimeModels()
    {
        if (LauncherSettingsVm == null) return;

        if (Launch != null)
        {
            Launch.RamMb = LauncherSettingsVm.RamMb;
            Launch.MinRamMb = LauncherSettingsVm.MinRamMb;
            Launch.GameWidth = LauncherSettingsVm.GameWidth;
            Launch.GameHeight = LauncherSettingsVm.GameHeight;
            Launch.IsLockAspectRatio = LauncherSettingsVm.IsLockAspectRatio;
            Launch.IsFullscreen = LauncherSettingsVm.IsFullscreen;
            Launch.JvmArgs = LauncherSettingsVm.JvmArgs;
            Launch.SelectedLaunchBehavior = LauncherSettingsVm.SelectedLaunchBehavior;
            Launch.CustomJavaPath = LauncherSettingsVm.CustomJavaPath;
        }

        SelectedJavaMode = LauncherSettingsVm.SelectedJavaMode;
        InstancesManager.SelectedDirectoryMode = LauncherSettingsVm.SelectedDirectoryMode;
        InstancesManager.UseFlatVersionList = LauncherSettingsVm.UseFlatVersionList;
        InstancesManager.ShowReleases = LauncherSettingsVm.ShowReleases;
        InstancesManager.ShowSnapshots = LauncherSettingsVm.ShowSnapshots;
        InstancesManager.ShowBetas = LauncherSettingsVm.ShowBetas;
        InstancesManager.ShowAlphas = LauncherSettingsVm.ShowAlphas;
    }

    private readonly LauncherConfigQueue _configQueue;

    public void SaveLauncherConfig(bool flushSync = false)
    {
        if (!_isDisposed) _configQueue.SaveLauncherConfig(flushSync);
    }

    public void FlushPendingConfigSave(bool syncToDisk = true) =>
        _configQueue.FlushPendingConfigSave(syncToDisk);

    private void ReportConfigFailure(Exception error)
    {
        LauncherLog.Error("Failed to save launcher configuration", error);
        void ShowFailure() => StatusText = string.Format(L10n.T("cs_save_error"), error.Message);
        if (Dispatcher.UIThread.CheckAccess()) ShowFailure();
        else Dispatcher.UIThread.Post(ShowFailure);
    }

    public LauncherConfigData GetLauncherConfigSnapshot()
    {
        SyncSettingsToRuntimeModels();
        return CaptureConfig();
    }

    private LauncherConfigData CaptureConfig(bool syncRam = false)
    {
        var snapshot = new LauncherConfigData
        {
            IsSetupCompleted = !IsSetupOpen || IsSetupBusy,
            LauncherName = LauncherName,
            SelectedDirectoryMode = SelectedDirectoryMode,
            JavaMode = SelectedJavaMode,
            UseFlatVersionList = UseFlatVersionList,
            AutoManageJava = AutoManageJava,
            DiscordRpcEnabled = DiscordRpcEnabled,
            LauncherScale = LauncherScale,
            Language = SelectedLanguage,
            AddedLanguages = L10n.SerializeAddedExtraCodes(),
            RemovedCoreLanguages = L10n.SerializeRemovedCoreCodes(),
            IsSidebarExpanded = IsSidebarExpanded
        };

        if (syncRam && Launch != null && LauncherSettingsVm != null)
        {
            Launch.RamMb = LauncherSettingsVm.RamMb;
            Launch.MinRamMb = LauncherSettingsVm.MinRamMb;
        }

        Launch?.ApplyToConfig(snapshot);
        LauncherSettingsVm?.ApplyToConfig(snapshot);
        // Simple mode already generated the selected light/dark and Material You surfaces.
        // Only the advanced editor or a separately saved legacy seed should override them.
        if (ThemeSettingsVm != null && (!ThemeSettingsVm.IsThemeSubTabSimple ||
            !string.Equals(snapshot.AccentColor, ThemeSettingsVm.CurrentAccentHex, StringComparison.OrdinalIgnoreCase)))
            ThemeSettingsVm.ApplyToConfig(snapshot);

        return snapshot;
    }

    public void LoadLauncherConfig()
    {
        _isLoadingConfig = true;
        bool shouldSaveConfig = false;
        try
        {
            if (_configQueue.Load() is { } cfg)
            {
                // A missing simple seed must not override a saved accent with a different preset.
                if (string.IsNullOrWhiteSpace(cfg.SimpleAccentColor) && string.IsNullOrWhiteSpace(cfg.AccentColor)
                    && cfg.ThemeSubTab == "Simple")
                    Services.Settings.ThemePreferences.ApplyPalette(cfg, cfg.SelectedThemeCardId, cfg.CustomAccentColor, cfg.MaterialYouEnabled);

                if (!string.IsNullOrWhiteSpace(cfg.LauncherName))
                    LauncherName = cfg.LauncherName;

                L10n.SetAddedExtraLanguages(cfg.AddedLanguages);
                L10n.SetRemovedCoreLanguages(cfg.RemovedCoreLanguages);

                if (string.IsNullOrWhiteSpace(cfg.Language))
                {
                    SelectedLanguage = L10n.CurrentDisplay;
                    shouldSaveConfig = true;
                    LauncherLog.Info($"First run: system language '{L10n.CurrentDisplay}' stored as default.");
                }
                else
                {
                    SelectedLanguage = LauncherConfigQueue.NormalizeStoredLanguage(cfg.Language);
                }

                if (!string.IsNullOrWhiteSpace(cfg.SelectedDirectoryMode))
                    SelectedDirectoryMode = cfg.SelectedDirectoryMode;

                if (!string.IsNullOrWhiteSpace(cfg.JavaMode))
                    SelectedJavaMode = cfg.JavaMode;

                UseFlatVersionList = cfg.UseFlatVersionList;
                InstancesManager.ShowReleases = cfg.ShowReleases;
                InstancesManager.ShowSnapshots = cfg.ShowSnapshots;
                InstancesManager.ShowBetas = cfg.ShowBetas;
                InstancesManager.ShowAlphas = cfg.ShowAlphas;
                if (Launch != null) Launch.IsLockAspectRatio = cfg.IsLockAspectRatio;
                AutoManageJava = cfg.AutoManageJava;
                DiscordRpcEnabled = cfg.DiscordRpcEnabled;
                if (cfg.LauncherScale > 0.4 && cfg.LauncherScale < 3.0) LauncherScale = cfg.LauncherScale;
                IsSidebarExpanded = cfg.IsSidebarExpanded;

                Launch?.LoadFromConfig(cfg);
                LauncherSettingsVm?.LoadFromConfig(cfg);
                ThemeSettingsVm?.LoadFromConfig(cfg);
                ZenithMotion.Configure(
                    cfg.UiAnimationsEnabled,
                    cfg.UiAnimPageTransitionsEnabled,
                    cfg.UiAnimTabsEnabled,
                    cfg.UiAnimModalsEnabled,
                    cfg.UiAnimSidebarsEnabled,
                    cfg.UiAnimPopupsEnabled,
                    cfg.SmoothScrollEnabled,
                    cfg.UiAnimStartupEnabled,
                    cfg.UiAnimCatalogEnabled ?? cfg.UiAnimPageTransitionsEnabled,
                    cfg.UiAnimDetailEffectsEnabled ?? false,
                    cfg.MotionTuning,
                    cfg.UiAnimDropdownsEnabled ?? true);
                LauncherSettingsVm?.SyncLanguageFromStartup(SelectedLanguage);
            }
            else
            {
                SelectedLanguage = L10n.CurrentDisplay;
                LauncherSettingsVm?.SyncLanguageFromStartup(SelectedLanguage);
                if (!_configQueue.HasLoadFailure)
                {
                    ZenithMotion.Configure(true, true, true, true, true, false, true, true, true, false, MotionTuning.Default, true);
                    if (LauncherSettingsVm != null) LauncherSettingsVm.MaterialYouEnabled = true;
                    IsSetupOpen = _offerSetup;
                    if (System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, "discord-first-run.opt-in")))
                    {
                        DiscordRpcEnabled = true;
                        if (LauncherSettingsVm != null) LauncherSettingsVm.DiscordRpcEnabled = true;
                    }
                    shouldSaveConfig = true;
                    LauncherLog.Info($"First run: system language '{L10n.CurrentDisplay}' stored as default.");
                }
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to load launcher config - keeping current settings.", ex);
        }
        finally
        {
            _isLoadingConfig = false;
        }

        if (shouldSaveConfig)
            SaveLauncherConfig();
    }
}

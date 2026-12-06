using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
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
    [ObservableProperty] private bool _discordRpcEnabled = true;

    partial void OnDiscordRpcEnabledChanged(bool value)
    {
        if (!value)
        {
            DiscordPresenceService.Shutdown();
            LauncherLog.Info("Discord RPC: disabled via settings toggle.");
        }
        else
        {
            DiscordPresenceService.Initialize(true);
            DiscordPresenceService.SetBrowsingProfiles();
            LauncherLog.Info("Discord RPC: enabled via settings toggle.");
        }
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
        IsSearchLanguageVisible = "language localization english russian ukrainian turkish german french язык".Contains(q);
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
    private bool _isSavingConfig;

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

    private readonly object _configDiskGate = new();
    private readonly object _configDebounceGate = new();
    private CancellationTokenSource? _configDebounceCts;
    private bool _hasPendingDebouncedConfigSave;
    private string? _pendingConfigPath;
    private string? _pendingConfigJson;
    private LauncherConfigData? _pendingConfigSnapshot;
    private int _configWriteInFlight;

    public void SaveLauncherConfig(bool flushSync = false)
    {
        if (_isLoadingConfig || _isSavingConfig) return;

        if (!flushSync)
        {
            CancellationTokenSource cts;
            CancellationToken token;
            lock (_configDebounceGate)
            {
                try { _configDebounceCts?.Cancel(); _configDebounceCts?.Dispose(); } catch { }
                cts = new CancellationTokenSource();
                token = cts.Token;
                _configDebounceCts = cts;
                _hasPendingDebouncedConfigSave = true;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(280, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested) return;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (token.IsCancellationRequested) return;
                        lock (_configDebounceGate)
                        {
                            if (!ReferenceEquals(_configDebounceCts, cts) || !_hasPendingDebouncedConfigSave)
                                return;
                            _hasPendingDebouncedConfigSave = false;
                            try { _configDebounceCts.Dispose(); } catch { }
                            _configDebounceCts = null;
                        }
                        if (CaptureAndQueueConfigSnapshot() &&
                            Interlocked.CompareExchange(ref _configWriteInFlight, 1, 0) == 0)
                        {
                            RunBackgroundConfigFlush();
                        }
                    });
                }
                catch (OperationCanceledException) { }
            }, token);
            return;
        }

        CancelPendingConfigDebounce();
        CaptureAndQueueConfigSnapshot();
        FlushPendingConfigSave(syncToDisk: true);
    }

    private void CancelPendingConfigDebounce()
    {
        lock (_configDebounceGate)
        {
            _hasPendingDebouncedConfigSave = false;
            if (_configDebounceCts != null)
            {
                try { _configDebounceCts.Cancel(); _configDebounceCts.Dispose(); } catch { }
                _configDebounceCts = null;
            }
        }
    }

    private bool CaptureAndQueueConfigSnapshot()
    {
        if (_isLoadingConfig || _isSavingConfig) return false;

        _isSavingConfig = true;
        try
        {
            ZenithPaths.EnsureAppDataExists();
            var configPath = ZenithPaths.ConfigFilePath;

            var configData = new LauncherConfigData
            {
                LauncherName = LauncherName,
                SelectedDirectoryMode = SelectedDirectoryMode,
                JavaMode = SelectedJavaMode,
                UseFlatVersionList = UseFlatVersionList,
                AutoManageJava = AutoManageJava,
                DiscordRpcEnabled = DiscordRpcEnabled,
                LauncherScale = LauncherScale,
                Language = SelectedLanguage,
                IsSidebarExpanded = IsSidebarExpanded
            };

            if (Launch != null && LauncherSettingsVm != null)
            {
                Launch.RamMb = LauncherSettingsVm.RamMb;
                Launch.MinRamMb = LauncherSettingsVm.MinRamMb;
            }

            Launch?.ApplyToConfig(configData);
            LauncherSettingsVm?.ApplyToConfig(configData);
            ThemeSettingsVm?.ApplyToConfig(configData);

            var json = JsonSerializer.Serialize(configData, LauncherJsonContext.Default.LauncherConfigData);
            lock (_configDiskGate)
            {
                _pendingConfigPath = configPath;
                _pendingConfigJson = json;
                _pendingConfigSnapshot = configData;
            }
            LauncherConfigData.UpdateCache(configData);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            _isSavingConfig = false;
        }
    }

    private void RunBackgroundConfigFlush()
    {
        _ = Task.Run(() =>
        {
            try
            {
                FlushPendingConfigSave(syncToDisk: false);
            }
            finally
            {
                Interlocked.Exchange(ref _configWriteInFlight, 0);
                bool hasMore;
                lock (_configDiskGate)
                {
                    hasMore = _pendingConfigJson != null;
                }
                if (hasMore && Interlocked.CompareExchange(ref _configWriteInFlight, 1, 0) == 0)
                {
                    RunBackgroundConfigFlush();
                }
            }
        });
    }

    public void FlushPendingConfigSave(bool syncToDisk = true)
    {
        bool hadDebounced;
        lock (_configDebounceGate)
        {
            hadDebounced = _hasPendingDebouncedConfigSave;
            _hasPendingDebouncedConfigSave = false;
            if (_configDebounceCts != null)
            {
                try { _configDebounceCts.Cancel(); _configDebounceCts.Dispose(); } catch { }
                _configDebounceCts = null;
            }
        }

        if (hadDebounced && Dispatcher.UIThread.CheckAccess())
        {
            CaptureAndQueueConfigSnapshot();
        }

        lock (_configDiskGate)
        {
            while (_pendingConfigJson != null && _pendingConfigPath != null)
            {
                var path = _pendingConfigPath;
                var json = _pendingConfigJson;
                var snapshot = _pendingConfigSnapshot;
                _pendingConfigPath = null;
                _pendingConfigJson = null;
                _pendingConfigSnapshot = null;

                try
                {
                    AtomicFileWriter.WriteAllText(path, json, flushToDisk: syncToDisk);
                    if (snapshot != null)
                        LauncherConfigData.UpdateCache(snapshot);
                }
                catch { }
            }
        }
    }

    public LauncherConfigData GetLauncherConfigSnapshot()
    {
        SyncSettingsToRuntimeModels();
        var snapshot = new LauncherConfigData
        {
            LauncherName = LauncherName,
            SelectedDirectoryMode = SelectedDirectoryMode,
            JavaMode = SelectedJavaMode,
            UseFlatVersionList = UseFlatVersionList,
            AutoManageJava = AutoManageJava,
            DiscordRpcEnabled = DiscordRpcEnabled,
            LauncherScale = LauncherScale,
            Language = SelectedLanguage,
            IsSidebarExpanded = IsSidebarExpanded
        };

        Launch?.ApplyToConfig(snapshot);
        LauncherSettingsVm?.ApplyToConfig(snapshot);
        ThemeSettingsVm?.ApplyToConfig(snapshot);

        return snapshot;
    }

    public void LoadLauncherConfig()
    {
        _isLoadingConfig = true;
        try
        {
            var configPath = ZenithPaths.ConfigFilePath;
            if (File.Exists(configPath))
            {
                var cfg = LauncherConfigData.Load();
                if (cfg != null)
                {
                    if (!string.IsNullOrWhiteSpace(cfg.LauncherName))
                        LauncherName = cfg.LauncherName;

                    if (string.IsNullOrWhiteSpace(cfg.Language))
                    {
                        SelectedLanguage = L10n.CurrentDisplay;
                        SaveLauncherConfig();
                        LauncherLog.Info($"First run: system language '{L10n.CurrentDisplay}' stored as default.");
                    }
                    else
                    {
                        SelectedLanguage = NormalizeStoredLanguage(cfg.Language);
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
                        cfg.SmoothScrollEnabled);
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
    }

    /// <summary>
    /// Normalizes a stored language value (display name or legacy 2-letter code)
    /// into a display name that ApplyDisplay and the config file both understand.
    /// Returns "Auto" for "auto", empty, or completely unknown values.
    /// </summary>
    private static string NormalizeStoredLanguage(string stored) => (stored ?? "").Trim() switch
    {
        "English" or "en" => "English",
        "Українська" or "uk" => "Українська",
        "Русский" or "ru" => "Русский",
        "Türkçe" or "tr" => "Türkçe",
        "Deutsch" or "de" => "Deutsch",
        "Français" or "fr" => "Français",
        "Auto" or "auto" => "Auto",
        _ => "Auto"
    };
}

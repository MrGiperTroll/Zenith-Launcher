using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Settings;
using ZenithLauncher.UI.Theming;
using ZenithLauncher.ViewModels.Common;

namespace ZenithLauncher.ViewModels.Pages;

public partial class LauncherSettingsViewModel : ViewModelBase
{
    private bool _isLoadingConfig;
    private bool _isSyncingHardwareAccel;

    public ThemeSettingsViewModel ThemeSettingsVm { get; }

    public Action? SaveConfigRequested { get; set; }
    public Action? FlushConfigBeforeDataDirCopy { get; set; }
    public Func<bool>? HasActiveGame { get; set; }
    public Func<System.Collections.Generic.IReadOnlyCollection<string>>? GetActiveInstanceIds { get; set; }
    public Action? VersionFiltersChanged { get; set; }
    public Action<string>? LanguageChanged { get; set; }
    public Action? OpenAddLanguageModalRequested { get; set; }
    public Action<bool>? DiscordRpcChanged { get; set; }
    public Action<double>? ScaleChanged { get; set; }
    public Action<bool>? HardwareAccelRestartRequested { get; set; }
    public Action? OpenJavaInstallerRequested { get; set; }
    public Action<Services.Plugins.PluginEntryViewModel>? OpenPluginDetailsRequested { get; set; }
    public Func<int, IProgress<double>?, Task<bool>>? DownloadJavaRequested { get; set; }
    public Func<string>? GetRecommendedJavaDisplay { get; set; }
    public Func<string>? GetWindowTitle { get; set; }

    public string WindowTitle => GetWindowTitle?.Invoke() ?? "Zenith Launcher";

    public string LauncherVersionDisplay { get; } = BuildLauncherVersionDisplay();

    private const string GitHubRepoUrl = "https://github.com/MrGiperTroll/Zenith-Launcher";
    private const string GitHubAuthorUrl = "https://github.com/MrGiperTroll";
    private const string GitHubAuthorAvatarUrl = "https://github.com/MrGiperTroll.png?size=64";

    private static Avalonia.Media.Imaging.Bitmap? _cachedAuthorAvatar;
    private static int _authorAvatarLoadStarted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAuthorAvatar))]
    private Avalonia.Media.Imaging.Bitmap? _authorAvatarImage;

    public bool HasAuthorAvatar => AuthorAvatarImage != null;

    private static string BuildLauncherVersionDisplay()
    {
        var v = typeof(LauncherSettingsViewModel).Assembly.GetName().Version;
        return v is null ? "Zenith Launcher" : $"Zenith Launcher v{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    internal void EnsureAuthorAvatarLoaded()
    {
        if (_cachedAuthorAvatar != null)
        {
            AuthorAvatarImage = _cachedAuthorAvatar;
            return;
        }
        if (System.Threading.Interlocked.CompareExchange(ref _authorAvatarLoadStarted, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(8) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("ZenithLauncher");
                var bytes = await http.GetByteArrayAsync(GitHubAuthorAvatarUrl).ConfigureAwait(false);
                using var ms = new MemoryStream(bytes);
                var bmp = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(ms, 32);
                _cachedAuthorAvatar = bmp;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => AuthorAvatarImage = bmp);
            }
            catch
            {
                System.Threading.Interlocked.Exchange(ref _authorAvatarLoadStarted, 0);
            }
        });
    }

    [RelayCommand]
    private void OpenGitHubRepo() => OpenExternalUrl(GitHubRepoUrl);

    [RelayCommand]
    private void OpenAuthorProfile() => OpenExternalUrl(GitHubAuthorUrl);

    private static void OpenExternalUrl(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Failed to open URL '{url}': {ex.Message}");
        }
    }

    // --- Search & Category Filtering ---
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
    [ObservableProperty] private bool _isSearchIntegrationsVisible = true;
    [ObservableProperty] private bool _isSearchAppearanceVisible = true;
    [ObservableProperty] private bool _isSearchPluginsVisible = true;

    private void UpdateSearchVisibility()
    {
        var q = SettingsSearchQuery?.Trim().ToLowerInvariant() ?? "";
        if (string.IsNullOrEmpty(q))
        {
            IsSearchMemoryVisible = IsSearchResolutionVisible = IsSearchFullscreenVisible = IsSearchJavaVisible = true;
            IsSearchDirectoryVisible = IsSearchVersionFiltersVisible = IsSearchJvmArgsVisible = true;
            IsSearchLanguageVisible = IsSearchDiscordVisible = IsSearchIntegrationsVisible = IsSearchAppearanceVisible = IsSearchPluginsVisible = IsSearchMotionVisible = true;
            return;
        }

        bool Matches(string aliases, params string[] keys) =>
            aliases.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            keys.Any(key => L10n.T(key).Contains(q, StringComparison.OrdinalIgnoreCase));

        IsSearchMemoryVisible = Matches("memory ram allocated память выделить", "set_memory", "set_min_memory", "set_max_memory");
        IsSearchResolutionVisible = Matches("resolution window size разрешение экран", "set_window_resolution", "set_resolution", "set_lock_aspect_ratio");
        IsSearchFullscreenVisible = Matches("fullscreen mode полноэкранный", "set_fullscreen");
        IsSearchJavaVisible = Matches("java runtime manage automatic download джава", "set_java", "set_autojava");
        IsSearchDirectoryVisible = Matches("directory strategy isolation директория папка", "set_storage", "set_dirstrategy", "set_data_dir");
        IsSearchVersionFiltersVisible = Matches("version filters releases snapshots версии фильтры", "set_versionfilters", "set_flat_version_list");
        IsSearchJvmArgsVisible = Matches("jvm arguments flags аргументы jvm", "set_jvmargs");
        IsSearchLanguageVisible = Matches("language localization english russian язык", "set_language");
        IsSearchDiscordVisible = Matches("discord rich presence rpc дискорд статус", "set_discord");
        IsSearchIntegrationsVisible = Matches("curseforge api key proxy direct ключ прокси интеграции", "set_cf_and_privacy", "set_cf_direct", "set_cf_api_key");
        IsSearchAppearanceVisible = Matches("appearance theme color accent name branding внешний вид тема цвет акцент оформление launcher лаунчер настройки scale масштаб интерфейс animations animation motion плавность анимации анимация анімації переходы particles snow leaves sakura image custom скролл прокрутка частицы снег листья сакура weather dynamic погода динамическая physics accumulation сугробы физика сніг material you materialu tonal материал", "set_font_style", "set_ui_scale", "set_ui_animations", "set_ui_anim_pages", "set_ui_anim_tabs", "set_ui_anim_modals", "set_ui_anim_sidebars", "set_ui_anim_popups", "set_ui_anim_scroll");
        IsSearchPluginsVisible = Matches("plugins plugin beta script js dll dotnet .net extension плагины плагин скрипт скрипты расширения плагіни", "set_plugins", "plugins_subtitle", "plugins_install_short", "plugins_reload_btn");

        IsSearchMotionVisible = Matches(
            "animation animations motion speed inertia rebound scroll scrolling анимации скорость инерция отскок прокрутка анімації швидкість інерція",
            "set_ui_animations", "set_ui_anim_startup", "set_ui_anim_pages", "set_ui_anim_tabs",
            "set_ui_anim_catalog", "set_ui_anim_catalog_switch", "set_ui_anim_modals", "set_ui_anim_sidebars",
            "set_ui_anim_popups", "set_ui_anim_dropdowns", "set_ui_anim_detail_effects", "set_ui_anim_scroll", "set_ui_anim_scroll_switch",
            "set_ui_motion_speed", "set_ui_motion_rebound", "set_ui_motion_preset", "set_ui_motion_restrained",
            "set_ui_motion_balanced", "set_ui_motion_expressive", "set_ui_motion_reduced", "set_ui_motion_custom",
            "set_ui_motion_navigation", "set_ui_motion_feedback", "set_ui_motion_customize",
            "set_ui_motion_navigation_speed", "set_ui_motion_navigation_rebound",
            "set_ui_motion_catalog_speed", "set_ui_motion_catalog_rebound", "set_ui_motion_feedback_speed",
            "set_ui_motion_scroll_speed");
        if (IsSearchMotionVisible) IsAnimationDetailsExpanded = true;

        // A matching child must not disappear behind its filtered parent.
        IsSearchResolutionVisible |= IsSearchFullscreenVisible;
        IsSearchAppearanceVisible |= IsSearchLanguageVisible || IsSearchMotionVisible;
    }

    // --- Tabs ---
    [ObservableProperty] private string _currentSettingsTab = "Game";
    public bool IsSettingsTabGame => CurrentSettingsTab == "Game";
    public bool IsSettingsTabJava => CurrentSettingsTab == "Java";
    public bool IsSettingsTabGeneral => CurrentSettingsTab is "General" or "Launcher";
    public bool IsSettingsTabAppearance => CurrentSettingsTab == "Appearance";
    public bool IsSettingsTabPlugins => CurrentSettingsTab == "Plugins";
    public bool IsSettingsTabTheme => false;
    public bool IsSettingsTabLauncher => IsSettingsTabGeneral;

    [RelayCommand]
    public void SwitchSettingsTab(string tab)
    {
        CurrentSettingsTab = tab;
        OnPropertyChanged(nameof(IsSettingsTabGame));
        OnPropertyChanged(nameof(IsSettingsTabJava));
        OnPropertyChanged(nameof(IsSettingsTabGeneral));
        OnPropertyChanged(nameof(IsSettingsTabAppearance));
        OnPropertyChanged(nameof(IsSettingsTabPlugins));
        OnPropertyChanged(nameof(IsSettingsTabTheme));
        OnPropertyChanged(nameof(IsSettingsTabLauncher));
    }

    internal void RefreshLanguage() { }

    public LauncherSettingsViewModel(ThemeSettingsViewModel themeSettingsVm)
    {
        ThemeSettingsVm = themeSettingsVm;
        ThemeSettingsVm.ThemeApplied = hex =>
        {
            var matched = ThemeCards.FirstOrDefault(c => c.AccentHex.Equals(hex, StringComparison.OrdinalIgnoreCase));
            if (matched != null)
            {
                SelectedThemeCardId = matched.Id;
                foreach (var c in ThemeCards) c.IsSelected = (c.Id == matched.Id);
            }
            else
            {
                SelectedThemeCardId = "custom";
                foreach (var c in ThemeCards) c.IsSelected = false;
            }
            foreach (var c in ThemeCards) c.NotifyBrushesChanged();
        };
        InitAppearanceModels();
    }

    public void LoadFromConfig(LauncherConfigData cfg)
    {
        _isLoadingConfig = true;
        try
        {
            if (cfg.MinRamMb > 0) MinRamMb = cfg.MinRamMb;
            if (cfg.RamMb > 0) RamMb = cfg.RamMb;
            if (cfg.GameWidth > 0) GameWidth = cfg.GameWidth;
            if (cfg.GameHeight > 0) GameHeight = cfg.GameHeight;
            IsLockAspectRatio = cfg.IsLockAspectRatio;
            IsFullscreen = cfg.IsFullscreen;
            if (!string.IsNullOrWhiteSpace(cfg.JvmArgs)) JvmArgs = cfg.JvmArgs;
            if (!string.IsNullOrWhiteSpace(cfg.LaunchBehavior)) SelectedLaunchBehavior = cfg.LaunchBehavior;
            if (!string.IsNullOrWhiteSpace(cfg.SelectedDirectoryMode)) SelectedDirectoryMode = cfg.SelectedDirectoryMode;
            if (!string.IsNullOrWhiteSpace(cfg.JavaMode)) SelectedJavaMode = cfg.JavaMode;
            if (!string.IsNullOrWhiteSpace(cfg.CustomJavaPath)) CustomJavaPath = cfg.CustomJavaPath;
            ShowReleases = cfg.ShowReleases;
            ShowSnapshots = cfg.ShowSnapshots;
            ShowBetas = cfg.ShowBetas;
            ShowAlphas = cfg.ShowAlphas;
            UseFlatVersionList = cfg.UseFlatVersionList;
            AutoManageJava = cfg.AutoManageJava;
            DiscordRpcEnabled = cfg.DiscordRpcEnabled;
            MinimizeToTrayOnClose = cfg.MinimizeToTrayOnClose;
            LoadMotionSettings(cfg);
            _isSyncingHardwareAccel = true;
            try
            {
                HardwareAcceleration = cfg.HardwareAcceleration;
            }
            finally
            {
                _isSyncingHardwareAccel = false;
            }
            if (cfg.LauncherScale > 0.4 && cfg.LauncherScale < 3.0)
            {
                LauncherScale = cfg.LauncherScale;
                PendingLauncherScale = cfg.LauncherScale;
                ScalePercentText = Math.Round(cfg.LauncherScale * 100).ToString("0");
            }

            JavaSettings.RestoreSlots(cfg, (major, path) => ApplyJavaSlot(major, path),
                action => Avalonia.Threading.Dispatcher.UIThread.Post(action),
                (major, path) => ApplyJavaSlot(major, path, onlyEmpty: true));

            if (!string.IsNullOrWhiteSpace(cfg.Language))
                SelectedLanguage = cfg.Language;
            RefreshLanguageOptions();
            if (!string.IsNullOrWhiteSpace(cfg.CurseForgeApiKey))
                CurseForgeApiKey = LauncherConfigData.UnprotectSecret(cfg.CurseForgeApiKey);
            UseDirectCurseForgeApi = cfg.UseDirectCurseForgeApi;
            CurseForgeApiService.UseDirectApi = cfg.UseDirectCurseForgeApi;
            CustomDataDir = ZenithPaths.IsDataDirOverridden
                ? string.Empty
                : (ZenithPaths.ReadConfiguredDataRoot() ?? string.Empty);
            OnPropertyChanged(nameof(IsDataDirOverridden));
            OnPropertyChanged(nameof(HasCustomDataDir));
            OnPropertyChanged(nameof(EffectiveDataDirDisplay));
            DataDirStatusText = string.Empty;

            SelectedThemeMode = string.Equals(cfg.ThemeMode, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
            MaterialYouEnabled = cfg.MaterialYouEnabled;
            ThemeSettingsVm.MaterialYouEnabled = cfg.MaterialYouEnabled;
            SelectedFontStyle = string.IsNullOrWhiteSpace(cfg.FontStyle) ? "Sans" : cfg.FontStyle;
            CustomFontPath = cfg.CustomFontPath ?? string.Empty;
            CustomFontDisplayName = !string.IsNullOrWhiteSpace(CustomFontPath) ? Path.GetFileName(CustomFontPath) : string.Empty;

            var savedCustomHex = ThemePreferences.CustomAccent(cfg);

            var customCard = ThemeCards.FirstOrDefault(c => c.IsCustom);
            if (customCard != null)
                customCard.Name = L10n.T("theme_custom_card");

            if (!string.IsNullOrWhiteSpace(savedCustomHex) && Color.TryParse(savedCustomHex, out var customColor))
            {
                var canonical = ZenithTheme.ColorToHex(customColor);
                _isSyncingCustomColor = true;
                try
                {
                    CustomAccentHex = canonical;
                    CustomColorHexInput = canonical;
                    CustomHsvColor = new HsvColor(customColor);
                }
                finally
                {
                    _isSyncingCustomColor = false;
                }
                customCard?.UpdateColor(canonical);
            }
            else
            {
                _isSyncingCustomColor = true;
                try
                {
                    CustomAccentHex = string.Empty;
                    CustomColorHexInput = "#FFFFFF";
                    CustomHsvColor = new HsvColor(1.0, 262.0, 0.0, 1.0);
                }
                finally
                {
                    _isSyncingCustomColor = false;
                }
                customCard?.UpdateColor("#FFFFFF");
            }

            OnPropertyChanged(nameof(CustomColorPreviewBrush));
            OnPropertyChanged(nameof(CustomColorDisplayHex));
            OnPropertyChanged(nameof(HasCustomColorSaved));

            var matchedId = ThemePreferences.CardId(cfg);
            if (!ThemeCards.Any(x => x.Id == matchedId))
            {
                matchedId = "zenith";
            }

            SelectedThemeCardId = matchedId;
            foreach (var card in ThemeCards)
                card.IsSelected = (card.Id == matchedId);

            UpdateJavaDisplay();
        }
        finally
        {
            _isLoadingConfig = false;
        }
    }

    internal void SyncLanguageFromStartup(string displayLanguage)
    {
        bool wasLoading = _isLoadingConfig;
        _isLoadingConfig = true;
        try
        {
            SelectedLanguage = displayLanguage;
            RefreshLanguageOptions();
        }
        finally
        {
            _isLoadingConfig = wasLoading;
        }
    }

    public void ApplyToConfig(LauncherConfigData cfg)
    {
        cfg.MinRamMb = MinRamMb;
        cfg.RamMb = RamMb;
        cfg.GameWidth = GameWidth;
        cfg.GameHeight = GameHeight;
        cfg.IsLockAspectRatio = IsLockAspectRatio;
        cfg.IsFullscreen = IsFullscreen;
        cfg.JvmArgs = JvmArgs;
        cfg.LaunchBehavior = SelectedLaunchBehavior;
        cfg.SelectedDirectoryMode = SelectedDirectoryMode;
        cfg.JavaMode = SelectedJavaMode;
        cfg.CustomJavaPath = CustomJavaPath;
        cfg.ShowReleases = ShowReleases;
        cfg.ShowSnapshots = ShowSnapshots;
        cfg.ShowBetas = ShowBetas;
        cfg.ShowAlphas = ShowAlphas;
        cfg.UseFlatVersionList = UseFlatVersionList;
        cfg.AutoManageJava = AutoManageJava;
        cfg.DiscordRpcEnabled = DiscordRpcEnabled;
        cfg.MinimizeToTrayOnClose = MinimizeToTrayOnClose;
        ApplyMotionSettings(cfg);
        cfg.HardwareAcceleration = HardwareAcceleration;
        cfg.CurseForgeApiKey = CurseForgeApiKey;
        cfg.UseDirectCurseForgeApi = UseDirectCurseForgeApi;
        cfg.LauncherScale = LauncherScale;

        cfg.Java25Path = Java25Location;
        cfg.Java21Path = Java21Location;
        cfg.Java17Path = Java17Location;
        cfg.Java16Path = Java16Location;
        cfg.Java11Path = Java11Location;
        cfg.Java8Path = Java8Location;

        cfg.Language = SelectedLanguage;

        cfg.ThemeMode = string.Equals(SelectedThemeMode, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
        cfg.MaterialYouEnabled = MaterialYouEnabled;
        cfg.FontStyle = SelectedFontStyle;
        cfg.CustomFontPath = CustomFontPath;

        cfg.SelectedThemeCardId = SelectedThemeCardId;
        cfg.CustomAccentColor = CustomAccentHex;
        cfg.IsCustomTheme = SelectedThemeCardId == "custom";

        ThemePreferences.ApplyPalette(cfg, SelectedThemeCardId, CustomAccentHex, MaterialYouEnabled);
    }

    public void FlushPendingThemeSave() => _themePreferences.FlushPending();
}

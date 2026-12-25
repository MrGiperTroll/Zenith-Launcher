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
    public Action? ClearSnowAccumulationRequested { get; set; }
    public Action? VersionFiltersChanged { get; set; }
    public Action<string>? LanguageChanged { get; set; }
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
    [ObservableProperty] private bool _isSearchAppearanceVisible = true;
    [ObservableProperty] private bool _isSearchPluginsVisible = true;

    private void UpdateSearchVisibility()
    {
        var q = SettingsSearchQuery?.Trim().ToLowerInvariant() ?? "";
        if (string.IsNullOrEmpty(q))
        {
            IsSearchMemoryVisible = IsSearchResolutionVisible = IsSearchFullscreenVisible = IsSearchJavaVisible = true;
            IsSearchDirectoryVisible = IsSearchVersionFiltersVisible = IsSearchJvmArgsVisible = true;
            IsSearchLanguageVisible = IsSearchDiscordVisible = IsSearchAppearanceVisible = IsSearchPluginsVisible = true;
            return;
        }

        IsSearchMemoryVisible = "memory ram allocated память выделить".Contains(q);
        IsSearchResolutionVisible = "resolution window size разрешение экран".Contains(q);
        IsSearchFullscreenVisible = "fullscreen mode полноэкранный".Contains(q);
        IsSearchJavaVisible = "java runtime manage automatic download джава".Contains(q);
        IsSearchDirectoryVisible = "directory strategy isolation директория папка".Contains(q);
        IsSearchVersionFiltersVisible = "version filters releases snapshots версии фильтры".Contains(q);
        IsSearchJvmArgsVisible = "jvm arguments flags аргументы jvm".Contains(q);
        IsSearchLanguageVisible = "language localization english russian язык".Contains(q);
        IsSearchDiscordVisible = "discord rich presence rpc дискорд статус".Contains(q);
        IsSearchAppearanceVisible = "appearance theme color accent name branding внешний вид тема цвет акцент оформление launcher лаунчер настройки scale масштаб интерфейс animations animation motion плавность анимации анимация анімації переходы particles snow leaves sakura image custom скролл прокрутка частицы снег листья сакура weather dynamic погода динамическая physics accumulation сугробы физика сніг material you materialu tonal материал".Contains(q);
        IsSearchPluginsVisible = "plugins plugin beta script js dll dotnet .net extension плагины плагин скрипт скрипты расширения плагіни".Contains(q);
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

    internal void RefreshLanguage() => OnPropertyChanged(nameof(ParticleCustomImageDisplayName));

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
            UiAnimationsEnabled = cfg.UiAnimationsEnabled;
            UiAnimPageTransitionsEnabled = cfg.UiAnimPageTransitionsEnabled;
            UiAnimTabsEnabled = cfg.UiAnimTabsEnabled;
            UiAnimModalsEnabled = cfg.UiAnimModalsEnabled;
            UiAnimSidebarsEnabled = cfg.UiAnimSidebarsEnabled;
            UiAnimPopupsEnabled = cfg.UiAnimPopupsEnabled;
            SmoothScrollEnabled = cfg.SmoothScrollEnabled;
            SyncMotionConfiguration();

            ParticleType = string.IsNullOrWhiteSpace(cfg.ParticleType) ? "Off" : cfg.ParticleType;
            ParticleLeafPalette = string.IsNullOrWhiteSpace(cfg.ParticleLeafPalette) ? "Autumn" : cfg.ParticleLeafPalette;
            ParticleCustomImagePath = cfg.ParticleCustomImagePath ?? string.Empty;
            ParticleCount = Math.Clamp(cfg.ParticleCount > 0 ? cfg.ParticleCount : 45, 10, 160);
            ParticleSpeed = Math.Clamp(cfg.ParticleSpeed > 0 ? cfg.ParticleSpeed : 1.0, 0.2, 2.5);
            ParticleWind = Math.Clamp(cfg.ParticleWind, -1.5, 1.5);
            ParticleSize = Math.Clamp(cfg.ParticleSize > 0 ? cfg.ParticleSize : 1.0, 0.4, 2.2);
            ParticleOpacity = Math.Clamp(cfg.ParticleOpacity > 0 ? cfg.ParticleOpacity : 0.65, 0.15, 1.0);
            SnowPhysicsEnabled = cfg.SnowPhysicsEnabled;
            WeatherSnowEnabled = cfg.WeatherSnowEnabled;
            WeatherLeavesEnabled = cfg.WeatherLeavesEnabled;
            WeatherSakuraEnabled = cfg.WeatherSakuraEnabled;
            SnowBottomAccumulationEnabled = cfg.SnowBottomAccumulationEnabled;
            SnowCursorInteractionEnabled = cfg.SnowCursorInteractionEnabled;
            SnowCursorWakeEnabled = cfg.SnowCursorWakeEnabled;
            SnowHoverPopEnabled = cfg.SnowHoverPopEnabled;
            SnowPersistenceEnabled = cfg.SnowPersistenceEnabled;
            SnowAccumulationRate = Math.Clamp(cfg.SnowAccumulationRate > 0 ? cfg.SnowAccumulationRate : 1.0, 0.3, 3.0);
            SnowMaxHeight = Math.Clamp(cfg.SnowMaxHeight > 0 ? cfg.SnowMaxHeight : 24.0, 6.0, 48.0);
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
            if (!string.IsNullOrWhiteSpace(cfg.CurseForgeApiKey))
                CurseForgeApiKey = cfg.CurseForgeApiKey;

            SelectedThemeMode = "Dark";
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
        cfg.UiAnimationsEnabled = UiAnimationsEnabled;
        cfg.UiAnimPageTransitionsEnabled = UiAnimPageTransitionsEnabled;
        cfg.UiAnimTabsEnabled = UiAnimTabsEnabled;
        cfg.UiAnimModalsEnabled = UiAnimModalsEnabled;
        cfg.UiAnimSidebarsEnabled = UiAnimSidebarsEnabled;
        cfg.UiAnimPopupsEnabled = UiAnimPopupsEnabled;
        cfg.SmoothScrollEnabled = SmoothScrollEnabled;
        cfg.ParticleType = ParticleType;
        cfg.ParticleLeafPalette = ParticleLeafPalette;
        cfg.ParticleCustomImagePath = ParticleCustomImagePath;
        cfg.ParticleCount = ParticleCount;
        cfg.ParticleSpeed = ParticleSpeed;
        cfg.ParticleWind = ParticleWind;
        cfg.ParticleSize = ParticleSize;
        cfg.ParticleOpacity = ParticleOpacity;
        cfg.SnowPhysicsEnabled = SnowPhysicsEnabled;
        cfg.WeatherSnowEnabled = WeatherSnowEnabled;
        cfg.WeatherLeavesEnabled = WeatherLeavesEnabled;
        cfg.WeatherSakuraEnabled = WeatherSakuraEnabled;
        cfg.SnowBottomAccumulationEnabled = SnowBottomAccumulationEnabled;
        cfg.SnowCursorInteractionEnabled = SnowCursorInteractionEnabled;
        cfg.SnowCursorWakeEnabled = SnowCursorWakeEnabled;
        cfg.SnowHoverPopEnabled = SnowHoverPopEnabled;
        cfg.SnowPersistenceEnabled = SnowPersistenceEnabled;
        cfg.SnowAccumulationRate = SnowAccumulationRate;
        cfg.SnowMaxHeight = SnowMaxHeight;
        cfg.HardwareAcceleration = HardwareAcceleration;
        cfg.CurseForgeApiKey = CurseForgeApiKey;
        cfg.LauncherScale = LauncherScale;

        cfg.Java25Path = Java25Location;
        cfg.Java21Path = Java21Location;
        cfg.Java17Path = Java17Location;
        cfg.Java16Path = Java16Location;
        cfg.Java11Path = Java11Location;
        cfg.Java8Path = Java8Location;

        cfg.Language = SelectedLanguage;

        cfg.ThemeMode = "Dark";
        cfg.MaterialYouEnabled = MaterialYouEnabled;
        cfg.FontStyle = SelectedFontStyle;
        cfg.CustomFontPath = CustomFontPath;

        cfg.SelectedThemeCardId = SelectedThemeCardId;
        cfg.CustomAccentColor = CustomAccentHex;
        cfg.IsCustomTheme = SelectedThemeCardId == "custom";

        ThemePreferences.ApplyPalette(cfg, SelectedThemeCardId, CustomAccentHex, MaterialYouEnabled);
    }
}

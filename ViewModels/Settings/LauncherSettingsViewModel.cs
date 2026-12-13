using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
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
        IsSearchAppearanceVisible = "appearance theme color accent name branding внешний вид тема цвет акцент оформление launcher лаунчер настройки scale масштаб интерфейс animations animation motion плавность анимации анимация анімації переходы particles snow leaves sakura image custom скролл прокрутка частицы снег листья сакура weather dynamic погода динамическая physics accumulation сугробы физика сніг".Contains(q);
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

            // Apply persisted Java paths immediately; verify/auto-discover missing slots off UI thread
            // so cold startup is never blocked by FileVersionInfo/Registry/Program Files scans.
            bool has25 = !string.IsNullOrWhiteSpace(cfg.Java25Path) && File.Exists(cfg.Java25Path);
            bool has21 = !string.IsNullOrWhiteSpace(cfg.Java21Path) && File.Exists(cfg.Java21Path);
            bool has17 = !string.IsNullOrWhiteSpace(cfg.Java17Path) && File.Exists(cfg.Java17Path);
            bool has16 = !string.IsNullOrWhiteSpace(cfg.Java16Path) && File.Exists(cfg.Java16Path);
            bool has11 = !string.IsNullOrWhiteSpace(cfg.Java11Path) && File.Exists(cfg.Java11Path);
            bool has8 = !string.IsNullOrWhiteSpace(cfg.Java8Path) && File.Exists(cfg.Java8Path);

            if (has25) Java25Location = cfg.Java25Path;
            if (has21) Java21Location = cfg.Java21Path;
            if (has17) Java17Location = cfg.Java17Path;
            if (has16) Java16Location = cfg.Java16Path;
            if (has11) Java11Location = cfg.Java11Path;
            if (has8) Java8Location = cfg.Java8Path;

            var snap25 = cfg.Java25Path;
            var snap21 = cfg.Java21Path;
            var snap17 = cfg.Java17Path;
            var snap16 = cfg.Java16Path;
            var snap11 = cfg.Java11Path;
            var snap8 = cfg.Java8Path;
            _ = Task.Run(() =>
            {
                static string? ResolveValidOrFind(string saved, int major)
                {
                    if (!string.IsNullOrWhiteSpace(saved) && File.Exists(saved))
                    {
                        var detectedMajor = JavaVersionHelper.GetJavaMajor(saved);
                        if (detectedMajor == major || detectedMajor == 0)
                            return null; // persisted path is already valid
                    }
                    return JavaVersionHelper.FindJavaForVersion(major);
                }

                var d25 = ResolveValidOrFind(snap25, 25);
                var d21 = ResolveValidOrFind(snap21, 21);
                var d17 = ResolveValidOrFind(snap17, 17);
                var d16 = ResolveValidOrFind(snap16, 16);
                var d11 = ResolveValidOrFind(snap11, 11);
                var d8 = ResolveValidOrFind(snap8, 8);

                if (d25 != null || d21 != null || d17 != null || d16 != null || d11 != null || d8 != null)
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        if (!string.IsNullOrWhiteSpace(d25) && string.IsNullOrWhiteSpace(Java25Location)) Java25Location = d25;
                        if (!string.IsNullOrWhiteSpace(d21) && string.IsNullOrWhiteSpace(Java21Location)) Java21Location = d21;
                        if (!string.IsNullOrWhiteSpace(d17) && string.IsNullOrWhiteSpace(Java17Location)) Java17Location = d17;
                        if (!string.IsNullOrWhiteSpace(d16) && string.IsNullOrWhiteSpace(Java16Location)) Java16Location = d16;
                        if (!string.IsNullOrWhiteSpace(d11) && string.IsNullOrWhiteSpace(Java11Location)) Java11Location = d11;
                        if (!string.IsNullOrWhiteSpace(d8) && string.IsNullOrWhiteSpace(Java8Location)) Java8Location = d8;
                    });
                }
            });

            if (!string.IsNullOrWhiteSpace(cfg.Language))
                SelectedLanguage = cfg.Language;
            if (!string.IsNullOrWhiteSpace(cfg.CurseForgeApiKey))
                CurseForgeApiKey = cfg.CurseForgeApiKey;

            SelectedThemeMode = "Dark";
            SelectedFontStyle = string.IsNullOrWhiteSpace(cfg.FontStyle) ? "Sans" : cfg.FontStyle;
            CustomFontPath = cfg.CustomFontPath ?? string.Empty;
            CustomFontDisplayName = !string.IsNullOrWhiteSpace(CustomFontPath) ? Path.GetFileName(CustomFontPath) : string.Empty;

            var savedCustomHex = !string.IsNullOrWhiteSpace(cfg.CustomAccentColor)
                ? cfg.CustomAccentColor.Trim()
                : (cfg.SelectedThemeCardId == "custom" && !string.IsNullOrWhiteSpace(cfg.AccentColor) ? cfg.AccentColor.Trim() : string.Empty);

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

            var currentAccent = !string.IsNullOrWhiteSpace(cfg.AccentColor)
                ? cfg.AccentColor
                : (!string.IsNullOrWhiteSpace(cfg.SimpleAccentColor) ? cfg.SimpleAccentColor : "#8B5CF6");

            string matchedId = !string.IsNullOrWhiteSpace(cfg.SelectedThemeCardId)
                ? cfg.SelectedThemeCardId
                : (currentAccent.ToUpperInvariant() switch
                {
                    "#06B6D4" or "#0891B2" => "mint",
                    "#EAB308" or "#D97706" => "bee",
                    "#FB923C" or "#EA580C" or "#F97316" => "parchment",
                    "#3B82F6" or "#2563EB" => "cobalt",
                    "#E11D48" or "#EF4444" => "crimson",
                    "#EC4899" or "#F43F5E" => "rose",
                    _ => "zenith"
                });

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
        cfg.FontStyle = SelectedFontStyle;
        cfg.CustomFontPath = CustomFontPath;

        cfg.SelectedThemeCardId = SelectedThemeCardId;
        cfg.CustomAccentColor = CustomAccentHex;
        cfg.IsCustomTheme = SelectedThemeCardId == "custom";

        cfg.AccentColor = SelectedThemeCardId switch
        {
            "mint" => "#06B6D4",
            "bee" => "#EAB308",
            "parchment" => "#FB923C",
            "cobalt" => "#3B82F6",
            "crimson" => "#E11D48",
            "rose" => "#EC4899",
            "custom" => !string.IsNullOrWhiteSpace(CustomAccentHex) ? CustomAccentHex : "#8B5CF6",
            _ => "#8B5CF6"
        };
        cfg.SimpleAccentColor = cfg.AccentColor;
        var harmonized = ZenithTheme.GenerateHarmonizedPalette(cfg.AccentColor, "Dark");
        cfg.BgColor = harmonized.BgColor;
        cfg.SidebarBgColor = harmonized.SidebarBgColor;
        cfg.SurfaceColor = harmonized.SurfaceColor;
        cfg.CardColor = harmonized.CardColor;
        cfg.PanelColor = harmonized.PanelColor;
        cfg.FieldColor = harmonized.FieldColor;
    }
}

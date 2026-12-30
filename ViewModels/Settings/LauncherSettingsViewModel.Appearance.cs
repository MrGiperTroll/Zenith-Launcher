using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Settings;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.UI.Theming;

namespace ZenithLauncher.ViewModels.Pages;

public partial class LauncherSettingsViewModel
{
    // --- UI Animations & Motion ---
    [ObservableProperty] private bool _uiAnimationsEnabled = true;
    [ObservableProperty] private bool _uiAnimStartupEnabled = true;
    [ObservableProperty] private bool _uiAnimPageTransitionsEnabled = true;
    [ObservableProperty] private bool _uiAnimTabsEnabled = true;
    [ObservableProperty] private bool _uiAnimModalsEnabled = true;
    [ObservableProperty] private bool _uiAnimSidebarsEnabled = true;
    [ObservableProperty] private bool _uiAnimPopupsEnabled = true;
    [ObservableProperty] private bool _smoothScrollEnabled = true;
    [ObservableProperty] private bool _isAnimationDetailsExpanded;

    private void SyncMotionConfiguration()
    {
        ZenithMotion.Configure(
            UiAnimationsEnabled,
            UiAnimPageTransitionsEnabled,
            UiAnimTabsEnabled,
            UiAnimModalsEnabled,
            UiAnimSidebarsEnabled,
            UiAnimPopupsEnabled,
            SmoothScrollEnabled,
            UiAnimStartupEnabled);
    }

    partial void OnUiAnimationsEnabledChanged(bool value)
    {
        SyncMotionConfiguration();
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnUiAnimStartupEnabledChanged(bool value)
    {
        SyncMotionConfiguration();
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnUiAnimPageTransitionsEnabledChanged(bool value)
    {
        SyncMotionConfiguration();
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnUiAnimTabsEnabledChanged(bool value)
    {
        SyncMotionConfiguration();
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnUiAnimModalsEnabledChanged(bool value)
    {
        SyncMotionConfiguration();
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnUiAnimSidebarsEnabledChanged(bool value)
    {
        SyncMotionConfiguration();
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnUiAnimPopupsEnabledChanged(bool value)
    {
        SyncMotionConfiguration();
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnSmoothScrollEnabledChanged(bool value)
    {
        SyncMotionConfiguration();
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    [RelayCommand]
    private void ToggleAnimationDetails() => IsAnimationDetailsExpanded = !IsAnimationDetailsExpanded;

    // --- Appearance & Theming ---
    [ObservableProperty] private string _selectedThemeCardId = "zenith";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDarkThemeMode))]
    [NotifyPropertyChangedFor(nameof(IsLightThemeMode))]
    private string _selectedThemeMode = "Dark";
    [ObservableProperty] private bool _materialYouEnabled;
    [ObservableProperty] private string _selectedFontStyle = "Sans";

    public bool IsDarkThemeMode => !IsLightThemeMode;
    public bool IsLightThemeMode => string.Equals(SelectedThemeMode, "Light", StringComparison.OrdinalIgnoreCase);

    partial void OnSelectedThemeModeChanged(string value)
    {
        if (_isLoadingConfig) return;
        ApplyCurrentThemeLive();
        SaveConfigRequested?.Invoke();
    }

    [RelayCommand]
    private void SelectThemeMode(string? mode)
    {
        var normalized = string.Equals(mode, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
        if (string.Equals(SelectedThemeMode, normalized, StringComparison.OrdinalIgnoreCase))
            return;
        SelectedThemeMode = normalized;
    }

    partial void OnMaterialYouEnabledChanged(bool value)
    {
        ThemeSettingsVm.MaterialYouEnabled = value;
        if (_isLoadingConfig) return;
        ApplyCurrentThemeLive();
        SaveConfigRequested?.Invoke();
    }
    [ObservableProperty] private string _customFontPath = string.Empty;
    [ObservableProperty] private string _customFontDisplayName = string.Empty;

    private bool _isSyncingCustomColor;
    private readonly ThemePreferences _themePreferences = new();

    [ObservableProperty] private string _customAccentHex = string.Empty;
    [ObservableProperty] private HsvColor _customHsvColor = new(1.0, 262.0, 0.0, 1.0);
    [ObservableProperty] private string _customColorHexInput = "#FFFFFF";

    public IBrush CustomColorPreviewBrush
    {
        get
        {
            var hex = string.IsNullOrWhiteSpace(CustomAccentHex) ? "#FFFFFF" : CustomAccentHex;
            return Color.TryParse(hex, out var c) ? new SolidColorBrush(c) : Brushes.White;
        }
    }

    public string CustomColorDisplayHex => string.IsNullOrWhiteSpace(CustomAccentHex) ? "#FFFFFF" : CustomAccentHex;
    public bool HasCustomColorSaved => !string.IsNullOrWhiteSpace(CustomAccentHex);

    public ObservableCollection<ThemeSwatchModel> CustomColorSwatches { get; } = new()
    {
        new("#EF4444"),
        new("#F97316"),
        new("#EAB308"),
        new("#22C55E"),
        new("#10B981"),
        new("#06B6D4"),
        new("#3B82F6"),
        new("#6366F1"),
        new("#8B5CF6"),
        new("#EC4899")
    };

    public bool IsCustomFontOption => SelectedFontStyle == "Custom...";

    private static readonly string[] BaseFontStyleOptions = { "Sans", "Minecraft", "Serif", "Monospace", "System Default", "Custom..." };

    public ObservableCollection<ThemeCardModel> ThemeCards { get; } = new();
    public string[] FontStyleOptions =>
        !string.IsNullOrWhiteSpace(SelectedFontStyle) &&
        !BaseFontStyleOptions.Contains(SelectedFontStyle, StringComparer.OrdinalIgnoreCase)
            ? [SelectedFontStyle, .. BaseFontStyleOptions]
            : BaseFontStyleOptions;

    public void InitAppearanceModels()
    {
        ThemeCards.Clear();
        ThemeCards.Add(new ThemeCardModel
        {
            Id = "zenith",
            Name = "Zenith",
            AccentHex = "#8B5CF6",
            AccentBrush = new SolidColorBrush(Color.Parse("#8B5CF6")),
            SoftBrush = new SolidColorBrush(Color.FromArgb(0x40, 139, 92, 246)),
            IsSelected = true
        });
        ThemeCards.Add(new ThemeCardModel
        {
            Id = "cobalt",
            Name = "Cobalt",
            AccentHex = "#3B82F6",
            AccentBrush = new SolidColorBrush(Color.Parse("#3B82F6")),
            SoftBrush = new SolidColorBrush(Color.FromArgb(0x40, 59, 130, 246))
        });
        ThemeCards.Add(new ThemeCardModel
        {
            Id = "mint",
            Name = "Mint",
            AccentHex = "#06B6D4",
            AccentBrush = new SolidColorBrush(Color.Parse("#06B6D4")),
            SoftBrush = new SolidColorBrush(Color.FromArgb(0x40, 6, 182, 212))
        });
        ThemeCards.Add(new ThemeCardModel
        {
            Id = "bee",
            Name = "Bee",
            AccentHex = "#EAB308",
            AccentBrush = new SolidColorBrush(Color.Parse("#EAB308")),
            SoftBrush = new SolidColorBrush(Color.FromArgb(0x40, 234, 179, 8))
        });
        ThemeCards.Add(new ThemeCardModel
        {
            Id = "parchment",
            Name = "Parchment",
            AccentHex = "#FB923C",
            AccentBrush = new SolidColorBrush(Color.Parse("#FB923C")),
            SoftBrush = new SolidColorBrush(Color.FromArgb(0x40, 251, 146, 60))
        });
        ThemeCards.Add(new ThemeCardModel
        {
            Id = "crimson",
            Name = "Crimson",
            AccentHex = "#E11D48",
            AccentBrush = new SolidColorBrush(Color.Parse("#E11D48")),
            SoftBrush = new SolidColorBrush(Color.FromArgb(0x40, 225, 29, 72))
        });
        ThemeCards.Add(new ThemeCardModel
        {
            Id = "rose",
            Name = "Rose",
            AccentHex = "#EC4899",
            AccentBrush = new SolidColorBrush(Color.Parse("#EC4899")),
            SoftBrush = new SolidColorBrush(Color.FromArgb(0x40, 236, 72, 153))
        });
        ThemeCards.Add(new ThemeCardModel
        {
            Id = "custom",
            Name = L10n.T("theme_custom_card"),
            AccentHex = "#FFFFFF",
            AccentBrush = new SolidColorBrush(Colors.White),
            SoftBrush = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)),
            IsCustom = true
        });
    }

    partial void OnCustomHsvColorChanged(HsvColor value)
    {
        if (_isLoadingConfig || _isSyncingCustomColor) return;

        var hex = ZenithTheme.ColorToHex(value.ToRgb());
        _isSyncingCustomColor = true;
        try
        {
            if (!string.Equals(CustomColorHexInput, hex, StringComparison.OrdinalIgnoreCase))
                CustomColorHexInput = hex;
        }
        finally
        {
            _isSyncingCustomColor = false;
        }

        ApplyCustomColorUpdate(hex, immediateSave: false);
    }

    partial void OnCustomColorHexInputChanged(string value)
    {
        if (_isLoadingConfig || _isSyncingCustomColor || string.IsNullOrWhiteSpace(value)) return;

        var normalized = value.Trim();
        if (!normalized.StartsWith('#'))
            normalized = "#" + normalized;

        if (normalized.Length != 7 || !Color.TryParse(normalized, out var parsed))
            return;

        var canonical = ZenithTheme.ColorToHex(parsed);
        _isSyncingCustomColor = true;
        try
        {
            CustomHsvColor = new HsvColor(parsed);
        }
        finally
        {
            _isSyncingCustomColor = false;
        }

        ApplyCustomColorUpdate(canonical, immediateSave: false);
    }

    private void ApplyCustomColorUpdate(string hex, bool immediateSave)
    {
        CustomAccentHex = hex;
        OnPropertyChanged(nameof(CustomColorPreviewBrush));
        OnPropertyChanged(nameof(CustomColorDisplayHex));
        OnPropertyChanged(nameof(HasCustomColorSaved));

        var customCard = ThemeCards.FirstOrDefault(c => c.IsCustom);
        customCard?.UpdateColor(hex);

        if (immediateSave)
            SaveCustomThemeImmediately();
        else
            ScheduleAutoSaveCustomTheme();
    }

    private void ScheduleAutoSaveCustomTheme()
    {
        _themePreferences.ScheduleSave(() =>
        {
            if (Dispatcher.UIThread.CheckAccess())
                SaveConfigRequested?.Invoke();
            else
                Dispatcher.UIThread.Post(() => SaveConfigRequested?.Invoke());
        });
    }

    public void SaveCustomThemeImmediately()
    {
        _themePreferences.CancelSave();
        if (!_isLoadingConfig)
            SaveConfigRequested?.Invoke();
    }

    [RelayCommand]
    public void PickCustomSwatch(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || !Color.TryParse(hex, out var parsed)) return;

        var canonical = ZenithTheme.ColorToHex(parsed);
        _isSyncingCustomColor = true;
        try
        {
            CustomHsvColor = new HsvColor(parsed);
            CustomColorHexInput = canonical;
        }
        finally
        {
            _isSyncingCustomColor = false;
        }

        ApplyCustomColorUpdate(canonical, immediateSave: true);
    }

    [RelayCommand]
    public void ResetCustomThemeColor()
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

        OnPropertyChanged(nameof(CustomColorPreviewBrush));
        OnPropertyChanged(nameof(CustomColorDisplayHex));
        OnPropertyChanged(nameof(HasCustomColorSaved));

        var customCard = ThemeCards.FirstOrDefault(c => c.IsCustom);
        customCard?.UpdateColor("#FFFFFF");

        SaveCustomThemeImmediately();
    }

    [RelayCommand]
    public void ApplyCustomThemeCard()
    {
        var hex = !string.IsNullOrWhiteSpace(CustomAccentHex) ? CustomAccentHex : "#FFFFFF";
        SelectedThemeCardId = "custom";
        foreach (var c in ThemeCards) c.IsSelected = false;
        ThemeSettingsVm.SelectTheme(hex);
        ApplyCurrentThemeLive();
        SaveConfigRequested?.Invoke();
    }

    public void ApplyCurrentThemeLive()
    {
        var cfg = new LauncherConfigData();
        ApplyToConfig(cfg);
        ThemeSettingsVm.ApplyTheme(cfg);
        foreach (var card in ThemeCards)
        {
            card.NotifyBrushesChanged();
        }
    }

    [RelayCommand]
    public void SelectThemeCard(string cardId)
    {
        if (cardId == "custom")
            return;

        var card = ThemeCards.FirstOrDefault(c => c.Id == cardId);
        if (card == null) return;

        SelectedThemeCardId = cardId;
        foreach (var c in ThemeCards) c.IsSelected = (c.Id == cardId);
        ThemeSettingsVm.SelectTheme(card.AccentHex);
        ApplyCurrentThemeLive();
        SaveConfigRequested?.Invoke();
    }

    partial void OnSelectedFontStyleChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        OnPropertyChanged(nameof(IsCustomFontOption));
        OnPropertyChanged(nameof(FontStyleOptions));
        if (value == "Custom...")
        {
            if (ThemePreferences.HasFont(CustomFontPath))
            {
                ZenithTheme.ApplyFont(value, CustomFontPath);
            }
            else if (!_isLoadingConfig)
            {
                _ = BrowseCustomFontAsync();
            }
        }
        else
        {
            ZenithTheme.ApplyFont(value);
        }

        RefreshLanguageOptions();

        if (!_isLoadingConfig)
        {
            SaveConfigRequested?.Invoke();
        }
    }

    [RelayCommand]
    internal async Task BrowseCustomFontAsync()
    {
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;

        if (topLevel?.StorageProvider != null)
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L10n.T("dlg_select_font"),
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType(L10n.T("ft_font_files")) { Patterns = new[] { "*.ttf", "*.otf", "*.woff2" } },
                    FilePickerFileTypes.All
                }
            });

            if (files.Count > 0)
            {
                var chosen = files[0].Path.LocalPath;
                CustomFontPath = chosen;
                CustomFontDisplayName = Path.GetFileName(chosen);
                SelectedFontStyle = "Custom...";
                ZenithTheme.ApplyFont(SelectedFontStyle, CustomFontPath);
                RefreshLanguageOptions();
                SaveConfigRequested?.Invoke();
            }
        }
    }
}

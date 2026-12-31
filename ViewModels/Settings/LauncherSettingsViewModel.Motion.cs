using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.UI.Animations;

namespace ZenithLauncher.ViewModels.Pages;

public sealed class MotionPresetOption : ObservableObject
{
    private bool _isSelectable;

    public MotionPresetOption(string id, bool isSelectable = true)
    {
        Id = id;
        _isSelectable = isSelectable;
    }

    public string Id { get; }
    public bool IsSelectable
    {
        get => _isSelectable;
        internal set => SetProperty(ref _isSelectable, value);
    }
    public string Label => L10n.T("set_ui_motion_" + Id);
    internal void RefreshLabel() => OnPropertyChanged(nameof(Label));
}

public partial class LauncherSettingsViewModel
{
    [ObservableProperty] private bool _uiAnimationsEnabled = true;
    [ObservableProperty] private bool _uiAnimStartupEnabled = true;
    [ObservableProperty] private bool _uiAnimPageTransitionsEnabled = true;
    [ObservableProperty] private bool _uiAnimCatalogEnabled = true;
    [ObservableProperty] private bool _uiAnimTabsEnabled = true;
    [ObservableProperty] private bool _uiAnimModalsEnabled = true;
    [ObservableProperty] private bool _uiAnimSidebarsEnabled = true;
    [ObservableProperty] private bool _uiAnimPopupsEnabled;
    [ObservableProperty] private bool _uiAnimDropdownsEnabled = true;
    [ObservableProperty] private bool _uiAnimDetailEffectsEnabled;
    [ObservableProperty] private bool _smoothScrollEnabled = true;
    [ObservableProperty] private bool _isAnimationDetailsExpanded;
    [ObservableProperty] private bool _isSearchMotionVisible = true;

    private bool _applyingMotionPreset;
    private string _notifiedMotionPresetId = "restrained";

    // Keep the selection model's item indices stable for the entire lifetime of
    // the view. Mutating ItemsSource during a SelectedItem binding callback can
    // invalidate Avalonia's in-progress selection transaction.
    public IReadOnlyList<MotionPresetOption> MotionPresetOptions { get; } =
        [new("restrained"), new("balanced"), new("expressive"), new("reduced"), new("custom", isSelectable: false)];

    private string CurrentMotionPresetId => IsMotionPresetReduced ? "reduced" :
        IsMotionPresetRestrained ? "restrained" : IsMotionPresetBalanced ? "balanced" :
        IsMotionPresetExpressive ? "expressive" : "custom";

    public MotionPresetOption SelectedMotionPreset
    {
        get => MotionPresetOptions.First(p => p.Id == CurrentMotionPresetId);
        set
        {
            if (value == null || !value.IsSelectable || value.Id == CurrentMotionPresetId) return;
            ApplyMotionPreset(value.Id);
        }
    }

    internal void RefreshMotionPresetLanguage()
    {
        foreach (var option in MotionPresetOptions) option.RefreshLabel();
    }

    private void NotifyMotionPresetSelection()
    {
        var id = CurrentMotionPresetId;
        var custom = MotionPresetOptions[^1];
        if (id == "custom") custom.IsSelectable = true;
        if (_notifiedMotionPresetId != id)
        {
            _notifiedMotionPresetId = id;
            OnPropertyChanged(nameof(SelectedMotionPreset));
        }
        // Disable/collapse the row only after a different profile is selected;
        // keep it in ItemsSource so selection indices cannot shift.
        if (id != "custom") custom.IsSelectable = false;
    }

    private int _navigationSpeed = 100, _navigationInertia = 100;
    private int _catalogSpeed = 100, _catalogInertia = 100;
    private int _feedbackSpeed = 100, _scrollSpeed = 100;

    public int NavigationSpeed { get => _navigationSpeed; set => SetMotionValue(ref _navigationSpeed, value, 70, nameof(NavigationSpeed)); }
    public int NavigationInertia { get => _navigationInertia; set => SetMotionValue(ref _navigationInertia, value, 0, nameof(NavigationInertia)); }
    public int CatalogSpeed { get => _catalogSpeed; set => SetMotionValue(ref _catalogSpeed, value, 70, nameof(CatalogSpeed)); }
    public int CatalogInertia { get => _catalogInertia; set => SetMotionValue(ref _catalogInertia, value, 0, nameof(CatalogInertia)); }
    public int FeedbackSpeed { get => _feedbackSpeed; set => SetMotionValue(ref _feedbackSpeed, value, 70, nameof(FeedbackSpeed)); }
    public int ScrollSpeed { get => _scrollSpeed; set => SetMotionValue(ref _scrollSpeed, value, 70, nameof(ScrollSpeed)); }

    public bool MotionControlsEnabled => UiAnimationsEnabled && ZenithMotion.IsSystemMotionAllowed;
    public bool IsMotionSystemRestricted => !ZenithMotion.IsSystemMotionAllowed;
    public bool IsScrollTuningEnabled => MotionControlsEnabled && SmoothScrollEnabled;
    public bool IsNavigationTuningEnabled => MotionControlsEnabled && (UiAnimPageTransitionsEnabled || UiAnimTabsEnabled);
    public bool IsCatalogTuningEnabled => MotionControlsEnabled && UiAnimCatalogEnabled;
    public bool IsFeedbackTuningEnabled => MotionControlsEnabled &&
        (UiAnimModalsEnabled || UiAnimSidebarsEnabled || UiAnimPopupsEnabled || UiAnimDropdownsEnabled || UiAnimDetailEffectsEnabled);

    private MotionTuning CurrentMotionTuning => new()
    {
        NavigationSpeed = NavigationSpeed,
        NavigationInertia = NavigationInertia,
        CatalogSpeed = CatalogSpeed,
        CatalogInertia = CatalogInertia,
        FeedbackSpeed = FeedbackSpeed,
        ScrollSpeed = ScrollSpeed
    };

    private static MotionTuning PresetTuning(string preset) => preset switch
    {
        "balanced" => new() { NavigationSpeed = 95, CatalogSpeed = 95, NavigationInertia = 125, CatalogInertia = 125 },
        "expressive" => new() { NavigationSpeed = 85, CatalogSpeed = 85, FeedbackSpeed = 90, NavigationInertia = 150, CatalogInertia = 150 },
        _ => new()
    };

    // A preset is derived from the actual preferences, never stored as a second,
    // potentially contradictory source of truth. Master off preserves hidden choices.
    public bool IsMotionPresetReduced => !UiAnimationsEnabled;
    private bool CanMatchEnabledPreset => UiAnimationsEnabled && UiAnimStartupEnabled &&
        UiAnimPageTransitionsEnabled && UiAnimCatalogEnabled && UiAnimTabsEnabled &&
        UiAnimModalsEnabled && UiAnimSidebarsEnabled && UiAnimDropdownsEnabled && SmoothScrollEnabled;
    public bool IsMotionPresetRestrained => CanMatchEnabledPreset && !UiAnimPopupsEnabled &&
        !UiAnimDetailEffectsEnabled && CurrentMotionTuning == PresetTuning("restrained");
    public bool IsMotionPresetBalanced => CanMatchEnabledPreset && !UiAnimPopupsEnabled &&
        UiAnimDetailEffectsEnabled && CurrentMotionTuning == PresetTuning("balanced");
    public bool IsMotionPresetExpressive => CanMatchEnabledPreset && UiAnimPopupsEnabled &&
        UiAnimDetailEffectsEnabled && CurrentMotionTuning == PresetTuning("expressive");
    public bool IsMotionPresetCustom => !IsMotionPresetReduced && !IsMotionPresetRestrained &&
        !IsMotionPresetBalanced && !IsMotionPresetExpressive;

    private void SetMotionValue(ref int field, int value, int min, string property)
    {
        if (SetProperty(ref field, Math.Clamp(value, min, 150), property))
            MotionPreferenceChanged();
    }

    internal void NotifyMotionState()
    {
        OnPropertyChanged(nameof(MotionControlsEnabled));
        OnPropertyChanged(nameof(IsMotionSystemRestricted));
        OnPropertyChanged(nameof(IsScrollTuningEnabled));
        OnPropertyChanged(nameof(IsNavigationTuningEnabled));
        OnPropertyChanged(nameof(IsCatalogTuningEnabled));
        OnPropertyChanged(nameof(IsFeedbackTuningEnabled));
        OnPropertyChanged(nameof(IsMotionPresetRestrained));
        OnPropertyChanged(nameof(IsMotionPresetBalanced));
        OnPropertyChanged(nameof(IsMotionPresetExpressive));
        OnPropertyChanged(nameof(IsMotionPresetReduced));
        OnPropertyChanged(nameof(IsMotionPresetCustom));
        NotifyMotionPresetSelection();
    }

    private void SyncMotionConfiguration()
    {
        ZenithMotion.Configure(UiAnimationsEnabled, UiAnimPageTransitionsEnabled,
            UiAnimTabsEnabled, UiAnimModalsEnabled, UiAnimSidebarsEnabled,
            UiAnimPopupsEnabled, SmoothScrollEnabled, UiAnimStartupEnabled,
            catalog: UiAnimCatalogEnabled, detailEffects: UiAnimDetailEffectsEnabled, tuning: CurrentMotionTuning, dropdowns: UiAnimDropdownsEnabled);
        NotifyMotionState();
    }

    private void MotionPreferenceChanged()
    {
        if (_isLoadingConfig || _applyingMotionPreset) return;
        SyncMotionConfiguration();
        SaveConfigRequested?.Invoke();
    }

    partial void OnUiAnimationsEnabledChanged(bool value) => MotionPreferenceChanged();
    partial void OnUiAnimStartupEnabledChanged(bool value) => MotionPreferenceChanged();
    partial void OnUiAnimPageTransitionsEnabledChanged(bool value) => MotionPreferenceChanged();
    partial void OnUiAnimCatalogEnabledChanged(bool value) => MotionPreferenceChanged();
    partial void OnUiAnimTabsEnabledChanged(bool value) => MotionPreferenceChanged();
    partial void OnUiAnimModalsEnabledChanged(bool value) => MotionPreferenceChanged();
    partial void OnUiAnimSidebarsEnabledChanged(bool value) => MotionPreferenceChanged();
    partial void OnUiAnimPopupsEnabledChanged(bool value) => MotionPreferenceChanged();
    partial void OnUiAnimDropdownsEnabledChanged(bool value) => MotionPreferenceChanged();
    partial void OnUiAnimDetailEffectsEnabledChanged(bool value) => MotionPreferenceChanged();
    partial void OnSmoothScrollEnabledChanged(bool value) => MotionPreferenceChanged();

    private void LoadMotionSettings(LauncherConfigData cfg)
    {
        UiAnimationsEnabled = cfg.UiAnimationsEnabled;
        UiAnimStartupEnabled = cfg.UiAnimStartupEnabled;
        UiAnimPageTransitionsEnabled = cfg.UiAnimPageTransitionsEnabled;
        UiAnimCatalogEnabled = cfg.UiAnimCatalogEnabled ?? cfg.UiAnimPageTransitionsEnabled;
        UiAnimTabsEnabled = cfg.UiAnimTabsEnabled;
        UiAnimModalsEnabled = cfg.UiAnimModalsEnabled;
        UiAnimSidebarsEnabled = cfg.UiAnimSidebarsEnabled;
        UiAnimPopupsEnabled = cfg.UiAnimPopupsEnabled;
        UiAnimDropdownsEnabled = cfg.UiAnimDropdownsEnabled ?? true;
        UiAnimDetailEffectsEnabled = cfg.UiAnimDetailEffectsEnabled ?? false;
        SmoothScrollEnabled = cfg.SmoothScrollEnabled;
        SetMotionTuning(MotionTuning.Normalize(cfg.MotionTuning));
        SyncMotionConfiguration();
    }

    private void ApplyMotionSettings(LauncherConfigData cfg)
    {
        cfg.UiAnimationsEnabled = UiAnimationsEnabled;
        cfg.UiAnimStartupEnabled = UiAnimStartupEnabled;
        cfg.UiAnimPageTransitionsEnabled = UiAnimPageTransitionsEnabled;
        cfg.UiAnimCatalogEnabled = UiAnimCatalogEnabled;
        cfg.UiAnimTabsEnabled = UiAnimTabsEnabled;
        cfg.UiAnimModalsEnabled = UiAnimModalsEnabled;
        cfg.UiAnimSidebarsEnabled = UiAnimSidebarsEnabled;
        cfg.UiAnimPopupsEnabled = UiAnimPopupsEnabled;
        cfg.UiAnimDropdownsEnabled = UiAnimDropdownsEnabled;
        cfg.UiAnimDetailEffectsEnabled = UiAnimDetailEffectsEnabled;
        cfg.SmoothScrollEnabled = SmoothScrollEnabled;
        cfg.MotionTuning = CurrentMotionTuning;
    }

    private void SetMotionTuning(MotionTuning tuning)
    {
        NavigationSpeed = tuning.NavigationSpeed;
        NavigationInertia = tuning.NavigationInertia;
        CatalogSpeed = tuning.CatalogSpeed;
        CatalogInertia = tuning.CatalogInertia;
        FeedbackSpeed = tuning.FeedbackSpeed;
        ScrollSpeed = tuning.ScrollSpeed;
    }

    [RelayCommand]
    private void ApplyMotionPreset(string? preset)
    {
        if (preset is not ("restrained" or "balanced" or "expressive" or "reduced"))
            return;
        _applyingMotionPreset = true;
        try
        {
            if (preset == "reduced")
            {
                UiAnimationsEnabled = false;
                // The master disables scrolling too; retain the saved preference.
            }
            else
            {
                SetMotionTuning(PresetTuning(preset));
                UiAnimStartupEnabled = UiAnimPageTransitionsEnabled = UiAnimCatalogEnabled =
                    UiAnimTabsEnabled = UiAnimModalsEnabled = UiAnimSidebarsEnabled = SmoothScrollEnabled = true;
                UiAnimPopupsEnabled = preset == "expressive";
                UiAnimDropdownsEnabled = true;
                UiAnimDetailEffectsEnabled = preset != "restrained";
                UiAnimationsEnabled = true;
            }
        }
        finally { _applyingMotionPreset = false; }
        MotionPreferenceChanged();
    }

    [RelayCommand]
    private void ResetMotionSettings() => ApplyMotionPreset("restrained");

    [RelayCommand]
    private void ToggleAnimationDetails() => IsAnimationDetailsExpanded = !IsAnimationDetailsExpanded;
}

using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Settings;

namespace ZenithLauncher.ViewModels.Pages;

public partial class LauncherSettingsViewModel
{
    // --- Launch Behavior ---
    public ObservableCollection<string> LaunchBehaviors { get; } =
        new(new[] { "KeepOpen", "Hide", "Close" });

    [ObservableProperty] private string _selectedLaunchBehavior = "KeepOpen";

    partial void OnSelectedLaunchBehaviorChanged(string value)
    {
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    // --- System & Tray & Hardware Accel ---
    [ObservableProperty] private bool _minimizeToTrayOnClose;
    [ObservableProperty] private bool _hardwareAcceleration = true;
    [ObservableProperty] private string _cacheStatusText = string.Empty;
    [ObservableProperty] private bool _isClearingCache;

    partial void OnMinimizeToTrayOnCloseChanged(bool value)
    {
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnHardwareAccelerationChanged(bool value)
    {
        if (_isLoadingConfig || _isSyncingHardwareAccel) return;
        HardwareAccelRestartRequested?.Invoke(value);
    }

    public void RevertHardwareAcceleration()
    {
        _isSyncingHardwareAccel = true;
        try
        {
            HardwareAcceleration = Program.StartupHardwareAcceleration;
        }
        finally
        {
            _isSyncingHardwareAccel = false;
        }
    }

    public void CommitHardwareAcceleration(bool enabled)
    {
        _isSyncingHardwareAccel = true;
        try
        {
            HardwareAcceleration = enabled;
        }
        finally
        {
            _isSyncingHardwareAccel = false;
        }
        SaveConfigRequested?.Invoke();
    }

    [RelayCommand]
    public async Task ClearCacheAsync()
    {
        if (IsClearingCache) return;
        IsClearingCache = true;
        CacheStatusText = string.Empty;
        long bytesFreed;
        try
        {
            bytesFreed = await SettingsMaintenance.ClearCacheAsync(GetActiveInstanceIds?.Invoke());
        }
        finally
        {
            IsClearingCache = false;
        }
        var mb = Math.Max(0.1, Math.Round(bytesFreed / (1024.0 * 1024.0), 1));
        CacheStatusText = bytesFreed > 0
            ? $"{L10n.T("cache_cleared")} ({mb:0.#} MB)"
            : L10n.T("cache_cleared");
    }

    // --- Language ---
    [ObservableProperty] private string _selectedLanguage = "English";

    public string[] LanguageOptions => L10n.LanguageDisplayNames;
    public ObservableCollection<LanguageDropdownItem> LanguageDropdownItems { get; } = new();

    [RelayCommand]
    private void OpenAddLanguageModal() => OpenAddLanguageModalRequested?.Invoke();

    [RelayCommand]
    private void SelectLanguageOption(LanguageDropdownItem? item)
    {
        if (item == null || (!item.IsSupportedByFont && string.IsNullOrEmpty(item.SuggestedFontStyle)))
            return;

        if (!item.IsSupportedByFont && !string.IsNullOrEmpty(item.SuggestedFontStyle))
            SelectedFontStyle = item.SuggestedFontStyle;

        SelectedLanguage = item.DisplayName;
        RefreshLanguageOptions();
    }

    public void RefreshLanguageOptions()
    {
        OnPropertyChanged(nameof(LanguageOptions));
        LanguageDropdownItems.Clear();
        foreach (var name in L10n.LanguageDisplayNames)
        {
            var extra = Services.Localization.ExtraLanguages.FindByDisplayName(name);
            bool supported = extra == null ||
                             (Services.Localization.FontSupportChecker.IsSupportedByActiveFont(extra.SampleChars) &&
                              Services.Localization.FontSupportChecker.IsSupportedByActiveFont(extra.NativeName));
            var autoFont = extra != null && !supported
                ? Services.Localization.FontSupportChecker.FindSupportedFont(extra.SampleChars, extra.NativeName)
                : null;
            var label = extra != null && !supported ? extra.EnglishName : name;
            var canEnable = supported || autoFont != null;
            LanguageDropdownItems.Add(new LanguageDropdownItem
            {
                DisplayName = name,
                Label = label,
                SuggestedFontStyle = autoFont?.FontStyle,
                IsSelected = string.Equals(SelectedLanguage, name, StringComparison.Ordinal),
                IsSupportedByFont = supported,
                IsEnabled = canEnable,
                UnsupportedText = supported
                    ? string.Empty
                    : (autoFont is { } match ? match.DisplayName : L10n.T("lang_font_unsupported")),
            });
        }
    }

    partial void OnSelectedLanguageChanged(string value)
    {
        if (!_isLoadingConfig)
        {
            LanguageChanged?.Invoke(value);
            UpdateSearchVisibility();
            JavaModes = new ObservableCollection<string>(new[] { "Recommended", "System", "Custom" });
            DirectoryModes = new ObservableCollection<string>(new[] { "Separate directory for each instance", "Family", "Do not use separate directories" });
            OnPropertyChanged(nameof(FontStyleOptions));
            OnPropertyChanged(nameof(CurseForgeKeyToggleText));
            UpdateJavaDisplay();
            RefreshLanguageOptions();
            var customCard = ThemeCards.FirstOrDefault(c => c.IsCustom);
            if (customCard != null)
                customCard.Name = L10n.T("theme_custom_card");
            SaveConfigRequested?.Invoke();
        }
    }

    // --- Discord RPC & Scale ---
    [ObservableProperty] private bool _discordRpcEnabled;
    [ObservableProperty] private double _launcherScale = 1.0;
    [ObservableProperty] private double _pendingLauncherScale = 1.0;
    [ObservableProperty] private string _scalePercentText = "100";
    [ObservableProperty] private string _curseForgeApiKey = string.Empty;
    [ObservableProperty] private bool _useDirectCurseForgeApi;
    [ObservableProperty] private bool _aiCrashDoctorEnabled;
    [ObservableProperty] private bool _aiCrashDoctorConsentAsked;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveDataDirDisplay))]
    [NotifyPropertyChangedFor(nameof(HasCustomDataDir))]
    [NotifyPropertyChangedFor(nameof(CanResetDataDir))]
    private string _customDataDir = string.Empty;

    [ObservableProperty] private bool _copyDataWhenChangingFolder = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeDataDir))]
    [NotifyPropertyChangedFor(nameof(CanResetDataDir))]
    private bool _isChangingDataDir;
    [ObservableProperty] private string _dataDirStatusText = string.Empty;

    public bool IsDataDirOverridden => ZenithPaths.IsDataDirOverridden;
    public bool HasCustomDataDir => !IsDataDirOverridden && !string.IsNullOrWhiteSpace(CustomDataDir);
    public bool CanChangeDataDir => !IsChangingDataDir && !IsDataDirOverridden;
    public bool CanResetDataDir => !IsChangingDataDir && HasCustomDataDir;
    public string EffectiveDataDirDisplay =>
        IsDataDirOverridden
            ? ZenithPaths.AppDataDir
            : (!string.IsNullOrWhiteSpace(CustomDataDir)
                ? CustomDataDir
                : ZenithPaths.DefaultAppDataDir);

    [RelayCommand]
    private async Task BrowseDataDirAsync()
    {
        if (IsChangingDataDir) return;
        if (IsDataDirOverridden)
        {
            DataDirStatusText = L10n.T("set_data_dir_overridden");
            return;
        }
        if (HasActiveGame?.Invoke() == true)
        {
            DataDirStatusText = L10n.T("set_data_dir_game_running");
            return;
        }

        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (topLevel?.StorageProvider == null) return;

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions
        {
            Title = L10n.T("set_data_dir"),
            AllowMultiple = false
        });
        if (folders.Count == 0) return;
        var chosen = folders[0].TryGetLocalPath();
        var currentDir = ZenithPaths.AppDataDir;
        var (valid, normalized) = ZenithPaths.ValidateDataRootCandidate(currentDir, chosen);
        if (!valid || normalized == null)
        {
            DataDirStatusText = L10n.T("set_data_dir_invalid");
            return;
        }

        if (HasActiveGame?.Invoke() == true)
        {
            DataDirStatusText = L10n.T("set_data_dir_game_running");
            return;
        }

        IsChangingDataDir = true;
        DataDirStatusText = string.Empty;
        try
        {
            FlushConfigBeforeDataDirCopy?.Invoke();

            if (CopyDataWhenChangingFolder)
            {
                DataDirStatusText = L10n.T("set_data_dir_copying");
                var (ok, err, copied) = await Task.Run(() => ZenithPaths.CopyDataRootSafely(currentDir, normalized));
                if (!ok)
                {
                    DataDirStatusText = string.Format(L10n.T("set_data_dir_error"), err ?? "IO error");
                    return;
                }
                ZenithPaths.SaveConfiguredDataRoot(normalized);
                CustomDataDir = normalized;
                DataDirStatusText = string.Format(L10n.T("set_data_dir_copied"), copied);
            }
            else
            {
                System.IO.Directory.CreateDirectory(normalized);
                var srcCfg = System.IO.Path.Combine(currentDir, "launcher_config.json");
                var dstCfg = System.IO.Path.Combine(normalized, "launcher_config.json");
                if (System.IO.File.Exists(srcCfg) && !System.IO.File.Exists(dstCfg))
                    ZenithPaths.CopyFileNoOverwriteAtomic(srcCfg, dstCfg);

                ZenithPaths.SaveConfiguredDataRoot(normalized);
                CustomDataDir = normalized;
                DataDirStatusText = L10n.T("set_data_dir_switched");
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[Settings] Failed changing data folder to '{normalized}'", ex);
            DataDirStatusText = string.Format(L10n.T("set_data_dir_error"), ex.Message);
        }
        finally
        {
            IsChangingDataDir = false;
        }
    }

    [RelayCommand]
    private void ResetDataDir()
    {
        if (IsChangingDataDir) return;
        if (IsDataDirOverridden)
        {
            DataDirStatusText = L10n.T("set_data_dir_overridden");
            return;
        }
        try
        {
            ZenithPaths.SaveConfiguredDataRoot(null);
            CustomDataDir = string.Empty;
            DataDirStatusText = L10n.T("set_data_dir_switched");
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Cannot reset data folder: {ex.Message}");
            DataDirStatusText = string.Format(L10n.T("set_data_dir_error"), ex.Message);
        }
    }

    [RelayCommand]
    private void OpenDataDir()
    {
        var target = EffectiveDataDirDisplay;
        try { FolderOpener.EnsureAndOpen(target); }
        catch (Exception ex) { LauncherLog.Warn($"Cannot open data folder '{target}': {ex.Message}"); }
    }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurseForgeKeyPasswordChar))]
    [NotifyPropertyChangedFor(nameof(CurseForgeKeyToggleText))]
    private bool _isCurseForgeKeyVisible;

    public char CurseForgeKeyPasswordChar => IsCurseForgeKeyVisible ? '\0' : '•';
    public string CurseForgeKeyToggleText => L10n.T(IsCurseForgeKeyVisible ? "set_hide" : "set_show");

    [RelayCommand]
    public void ToggleCurseForgeKeyVisibility() => IsCurseForgeKeyVisible = !IsCurseForgeKeyVisible;

    partial void OnUseDirectCurseForgeApiChanged(bool value)
    {
        CurseForgeApiService.UseDirectApi = value;
        if (!_isLoadingConfig)
            SaveConfigRequested?.Invoke();
    }

    private bool _isApplyingAiConsent;

    partial void OnAiCrashDoctorEnabledChanged(bool value)
    {
        if (!_isLoadingConfig && !_isApplyingAiConsent)
        {
            AiCrashDoctorConsentAsked = true;
            AiCrashDoctorChanged?.Invoke(value);
            SaveConfigRequested?.Invoke();
        }
    }

    public void ApplyAiCrashDoctorConsent(bool enabled)
    {
        _isApplyingAiConsent = true;
        try
        {
            AiCrashDoctorConsentAsked = true;
            AiCrashDoctorEnabled = enabled;
        }
        finally
        {
            _isApplyingAiConsent = false;
        }
        SaveConfigRequested?.Invoke();
    }

    partial void OnPendingLauncherScaleChanged(double value)
    {
        var percent = (int)Math.Round(value * 100);
        var text = percent.ToString();
        if (_scalePercentText != text)
        {
            _scalePercentText = text;
            OnPropertyChanged(nameof(ScalePercentText));
        }
    }

    public void ApplyScalePercentInput(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            ScalePercentText = Math.Round(PendingLauncherScale * 100).ToString("0");
            return;
        }

        var digits = new string(input.Where(char.IsDigit).ToArray());
        if (int.TryParse(digits, out var percent))
        {
            percent = Math.Clamp(percent, 80, 150);
            PendingLauncherScale = percent / 100.0;
            CommitLauncherScale();
            ScalePercentText = percent.ToString();
        }
        else
        {
            ScalePercentText = Math.Round(PendingLauncherScale * 100).ToString("0");
        }
    }

    partial void OnCurseForgeApiKeyChanged(string value)
    {
        if (!_isLoadingConfig)
        {
            SaveConfigRequested?.Invoke();
        }
    }

    public void CommitLauncherScale()
    {
        var finalScale = Math.Round(PendingLauncherScale, 2);
        PendingLauncherScale = finalScale;

        if (Math.Abs(LauncherScale - PendingLauncherScale) > 0.001)
        {
            LauncherScale = PendingLauncherScale;
        }
    }

    [RelayCommand]
    public void ResetLauncherScale()
    {
        PendingLauncherScale = 1.0;
        CommitLauncherScale();
    }

    partial void OnDiscordRpcEnabledChanged(bool value)
    {
        if (!_isLoadingConfig)
        {
            DiscordRpcChanged?.Invoke(value);
            SaveConfigRequested?.Invoke();
        }
    }

    partial void OnLauncherScaleChanged(double value)
    {
        if (!_isLoadingConfig)
        {
            ScaleChanged?.Invoke(value);
            SaveConfigRequested?.Invoke();
        }
    }
}

public sealed class LanguageDropdownItem
{
    public string DisplayName { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string? SuggestedFontStyle { get; init; }
    public bool IsSelected { get; init; }
    public bool IsSupportedByFont { get; init; } = true;
    public bool IsEnabled { get; init; } = true;
    public string UnsupportedText { get; init; } = string.Empty;
    public bool HasUnsupportedText => !string.IsNullOrEmpty(UnsupportedText);
}

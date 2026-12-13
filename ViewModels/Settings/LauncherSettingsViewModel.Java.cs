using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Settings;

namespace ZenithLauncher.ViewModels.Pages;

public partial class LauncherSettingsViewModel
{
    // --- Java Runtime ---
    [ObservableProperty]
    private ObservableCollection<string> _javaModes = new() { "Recommended", "System", "Custom" };

    [ObservableProperty] private string _selectedJavaMode = "Recommended";
    [ObservableProperty] private string _currentJavaDisplay = "Recommended (Adoptium)";
    [ObservableProperty] private string _effectiveJavaPath = "";
    [ObservableProperty] private string _customJavaPath = string.Empty;
    [ObservableProperty] private string _resolvedJavaPath = string.Empty;
    [ObservableProperty] private bool _autoManageJava = true;
    [ObservableProperty] private bool _isEffectiveJavaPathInvalid = false;
    [ObservableProperty] private bool _isCustomJavaMode = false;

    partial void OnSelectedJavaModeChanged(string value)
    {
        UpdateJavaDisplay();
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnCustomJavaPathChanged(string value)
    {
        UpdateJavaDisplay();
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnAutoManageJavaChanged(bool value)
    {
        LauncherLog.Info($"Automatic Java management {(value ? "enabled" : "disabled")}.");
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    private bool _isSyncingEffectiveJavaPath;

    private void SyncEffectiveJavaPath(string? path)
    {
        var normalized = path ?? "";
        _isSyncingEffectiveJavaPath = true;
        try
        {
            EffectiveJavaPath = normalized;
        }
        finally
        {
            _isSyncingEffectiveJavaPath = false;
        }
        IsEffectiveJavaPathInvalid = JavaSettings.IsInvalid(normalized);
    }

    partial void OnEffectiveJavaPathChanged(string value)
    {
        IsEffectiveJavaPathInvalid = JavaSettings.IsInvalid(value);
        if (_isLoadingConfig || _isSyncingEffectiveJavaPath) return;

        if (!string.Equals(CustomJavaPath, value, StringComparison.Ordinal))
            CustomJavaPath = value;
        if (SelectedJavaMode != "Custom")
            SelectedJavaMode = "Custom";
        SaveConfigRequested?.Invoke();
    }

    // --- Java Installations (Versions 25, 21, 17, 16, 11, 8) ---
    [ObservableProperty] private int _downloadingMajor;
    [ObservableProperty] private double _downloadProgress;
    [ObservableProperty] private string _downloadStatusText = string.Empty;

    public bool IsJava25Downloading => DownloadingMajor == 25;
    public bool IsJava21Downloading => DownloadingMajor == 21;
    public bool IsJava17Downloading => DownloadingMajor == 17;
    public bool IsJava16Downloading => DownloadingMajor == 16;
    public bool IsJava11Downloading => DownloadingMajor == 11;
    public bool IsJava8Downloading => DownloadingMajor == 8;

    [ObservableProperty] private string _java25Location = string.Empty;
    [ObservableProperty] private bool _isJava25Valid;
    public string Java25DownloadButtonText => IsJava25Downloading
        ? (DownloadProgress > 0 ? $"Downloading {DownloadProgress:P0}..." : "Downloading...")
        : (IsJava25Valid ? "Redownload" : "Download");
    partial void OnJava25LocationChanged(string value)
    {
        IsJava25Valid = JavaSettings.Exists(value);
        OnPropertyChanged(nameof(Java25DownloadButtonText));
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }
    partial void OnIsJava25ValidChanged(bool value) => OnPropertyChanged(nameof(Java25DownloadButtonText));

    [ObservableProperty] private string _java21Location = string.Empty;
    [ObservableProperty] private bool _isJava21Valid;
    public string Java21DownloadButtonText => IsJava21Downloading
        ? (DownloadProgress > 0 ? $"Downloading {DownloadProgress:P0}..." : "Downloading...")
        : (IsJava21Valid ? "Redownload" : "Download");
    partial void OnJava21LocationChanged(string value)
    {
        IsJava21Valid = JavaSettings.Exists(value);
        OnPropertyChanged(nameof(Java21DownloadButtonText));
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }
    partial void OnIsJava21ValidChanged(bool value) => OnPropertyChanged(nameof(Java21DownloadButtonText));

    [ObservableProperty] private string _java17Location = string.Empty;
    [ObservableProperty] private bool _isJava17Valid;
    public string Java17DownloadButtonText => IsJava17Downloading
        ? (DownloadProgress > 0 ? $"Downloading {DownloadProgress:P0}..." : "Downloading...")
        : (IsJava17Valid ? "Redownload" : "Download");
    partial void OnJava17LocationChanged(string value)
    {
        IsJava17Valid = JavaSettings.Exists(value);
        OnPropertyChanged(nameof(Java17DownloadButtonText));
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }
    partial void OnIsJava17ValidChanged(bool value) => OnPropertyChanged(nameof(Java17DownloadButtonText));

    [ObservableProperty] private string _java16Location = string.Empty;
    partial void OnJava16LocationChanged(string value)
    {
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    [ObservableProperty] private string _java11Location = string.Empty;
    partial void OnJava11LocationChanged(string value)
    {
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    [ObservableProperty] private string _java8Location = string.Empty;
    [ObservableProperty] private bool _isJava8Valid;
    public string Java8DownloadButtonText => IsJava8Downloading
        ? (DownloadProgress > 0 ? $"Downloading {DownloadProgress:P0}..." : "Downloading...")
        : (IsJava8Valid ? "Redownload" : "Download");
    partial void OnJava8LocationChanged(string value)
    {
        IsJava8Valid = JavaSettings.Exists(value);
        OnPropertyChanged(nameof(Java8DownloadButtonText));
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }
    partial void OnIsJava8ValidChanged(bool value) => OnPropertyChanged(nameof(Java8DownloadButtonText));

    private void NotifyDownloadState()
    {
        OnPropertyChanged(nameof(IsJava25Downloading));
        OnPropertyChanged(nameof(IsJava21Downloading));
        OnPropertyChanged(nameof(IsJava17Downloading));
        OnPropertyChanged(nameof(IsJava16Downloading));
        OnPropertyChanged(nameof(IsJava11Downloading));
        OnPropertyChanged(nameof(IsJava8Downloading));
        OnPropertyChanged(nameof(Java25DownloadButtonText));
        OnPropertyChanged(nameof(Java21DownloadButtonText));
        OnPropertyChanged(nameof(Java17DownloadButtonText));
        OnPropertyChanged(nameof(Java8DownloadButtonText));
    }

    [RelayCommand]
    public void DetectJava(string versionStr)
    {
        if (int.TryParse(versionStr, out int major))
        {
            var detected = JavaSettings.Discover(major);
            if (!string.IsNullOrWhiteSpace(detected))
            {
                SetJavaLocation(major, detected);
            }
        }
    }

    [RelayCommand]
    public async Task InstallJavaAsync(string versionStr)
    {
        if (!int.TryParse(versionStr, out int major)) return;
        if (DownloadingMajor != 0) return;

        DownloadingMajor = major;
        DownloadProgress = 0;
        DownloadStatusText = string.Format(L10n.T("java_downloading"), major);
        NotifyDownloadState();

        var progress = new Progress<double>(p =>
        {
            DownloadProgress = p;
            DownloadStatusText = string.Format(L10n.T("java_downloading_pct"), major, $"{p:P0}");
            NotifyDownloadState();
        });

        try
        {
            await JavaSettings.InstallAsync(major, progress, DownloadJavaRequested);
        }
        finally
        {
            DownloadingMajor = 0;
            DownloadProgress = 0;
            DownloadStatusText = string.Empty;
            NotifyDownloadState();
        }
    }

    [RelayCommand]
    public async Task BrowseJavaAsync(string versionStr)
    {
        if (!int.TryParse(versionStr, out int major)) return;
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;

        if (topLevel?.StorageProvider != null)
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = string.Format(L10n.T("dlg_select_java_ver"), major),
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType(L10n.T("ft_java_exe")) { Patterns = new[] { "javaw.exe", "java.exe", "java" } },
                    FilePickerFileTypes.All
                }
            });

            if (files.Count > 0)
            {
                SetJavaLocation(major, files[0].Path.LocalPath);
            }
        }
    }

    public void SetJavaLocation(int major, string path)
    {
        ApplyJavaSlot(major, path);
        UpdateJavaDisplay();
    }

    private void ApplyJavaSlot(int major, string path, bool onlyEmpty = false)
    {
        switch (major)
        {
            case 25 when !onlyEmpty || string.IsNullOrWhiteSpace(Java25Location): Java25Location = path; break;
            case 21 when !onlyEmpty || string.IsNullOrWhiteSpace(Java21Location): Java21Location = path; break;
            case 17 when !onlyEmpty || string.IsNullOrWhiteSpace(Java17Location): Java17Location = path; break;
            case 16 when !onlyEmpty || string.IsNullOrWhiteSpace(Java16Location): Java16Location = path; break;
            case 11 when !onlyEmpty || string.IsNullOrWhiteSpace(Java11Location): Java11Location = path; break;
            case 8 when !onlyEmpty || string.IsNullOrWhiteSpace(Java8Location): Java8Location = path; break;
        }
    }

    public void UpdateJavaDisplay()
    {
        IsCustomJavaMode = SelectedJavaMode == "Custom";

        switch (SelectedJavaMode)
        {
            case "Custom":
                CurrentJavaDisplay = JavaVersionHelper.CustomDisplay(CustomJavaPath);
                ResolvedJavaPath = CustomJavaPath;
                SyncEffectiveJavaPath(CustomJavaPath);
                break;

            case "System":
                CurrentJavaDisplay = L10n.T("java_display_system_path");
                ResolvedJavaPath = JavaVersionHelper.FindSystemJavaPath() ?? "";
                SyncEffectiveJavaPath(ResolvedJavaPath);
                break;

            default: // Recommended
                var display = GetRecommendedJavaDisplay?.Invoke();
                CurrentJavaDisplay = display ?? L10n.T("java_recommended_auto");
                var recPath = JavaSettings.RecommendedPath(Java25Location, Java21Location,
                    Java17Location, Java16Location, Java11Location, Java8Location);
                ResolvedJavaPath = recPath;
                SyncEffectiveJavaPath(recPath);
                break;
        }
    }

    [RelayCommand]
    private async Task BrowseJavaPathAsync()
    {
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;

        if (topLevel?.StorageProvider != null)
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L10n.T("dlg_select_java"),
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType(L10n.T("ft_java_exe")) { Patterns = new[] { "javaw.exe", "java.exe", "java" } },
                    FilePickerFileTypes.All
                }
            });

            if (files.Count > 0)
            {
                var chosen = files[0].Path.LocalPath;
                SelectedJavaMode = "Custom";
                CustomJavaPath = chosen;
                EffectiveJavaPath = chosen;
                SaveConfigRequested?.Invoke();
            }
        }
    }

    [RelayCommand]
    private void OpenJavaInstaller()
    {
        OpenJavaInstallerRequested?.Invoke();
    }
}

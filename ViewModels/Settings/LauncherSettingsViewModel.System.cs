using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;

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
        long bytesFreed = 0;

        await Task.Run(() =>
        {
            var targetDirs = new[]
            {
                Path.Combine(ZenithPaths.AppDataDir, "cache"),
                Path.Combine(ZenithPaths.AppDataDir, "temp"),
                Path.Combine(ZenithPaths.AppDataDir, "logs")
            };

            foreach (var dir in targetDirs)
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    var di = new DirectoryInfo(dir);
                    foreach (var file in di.GetFiles("*", SearchOption.AllDirectories))
                    {
                        try
                        {
                            if (file.Name.Equals("launcher.log", StringComparison.OrdinalIgnoreCase)) continue;
                            bytesFreed += file.Length;
                            file.Delete();
                        }
                        catch { }
                    }
                }
                catch { }
            }
        });

        CatalogFirstPageCache.Clear();
        ModrinthApiService.ClearMemoryCache();

        IsClearingCache = false;
        var mb = Math.Max(0.1, Math.Round(bytesFreed / (1024.0 * 1024.0), 1));
        CacheStatusText = bytesFreed > 0
            ? $"{L10n.T("cache_cleared")} ({mb:0.#} MB)"
            : L10n.T("cache_cleared");
    }

    // --- Language ---
    [ObservableProperty] private string _selectedLanguage = "English";

    public string[] LanguageOptions => L10n.LanguageDisplayNames;

    partial void OnSelectedLanguageChanged(string value)
    {
        if (!_isLoadingConfig)
        {
            LanguageChanged?.Invoke(value);
            JavaModes = new ObservableCollection<string>(new[] { "Recommended", "System", "Custom" });
            DirectoryModes = new ObservableCollection<string>(new[] { "Separate directory for each instance", "Family", "Do not use separate directories" });
            OnPropertyChanged(nameof(FontStyleOptions));
            UpdateJavaDisplay();
            var customCard = ThemeCards.FirstOrDefault(c => c.IsCustom);
            if (customCard != null)
                customCard.Name = L10n.T("theme_custom_card");
            SaveConfigRequested?.Invoke();
        }
    }

    // --- Discord RPC & Scale ---
    [ObservableProperty] private bool _discordRpcEnabled = true;
    [ObservableProperty] private double _launcherScale = 1.0;
    [ObservableProperty] private double _pendingLauncherScale = 1.0;
    [ObservableProperty] private string _scalePercentText = "100";
    [ObservableProperty] private string _curseForgeApiKey = string.Empty;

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

using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// Per-instance Java resolution, JVM flags validation, RAM/Window overrides,
/// dirty/inheritance tracking, and settings persistence.
/// </summary>
public partial class EditInstanceViewModel
{
    // ----- Settings -----
    public ObservableCollection<string> JavaModes { get; } = new() { "Recommended", "System", "Custom" };

    private bool _javaDirty;
    private bool _jvmArgsDirty;
    private bool _memoryDirty;
    private bool _windowDirty;
    private bool _isInitializing;
    private bool _hasPendingSettingsSave;
    private readonly object _settingsSaveGate = new();
    private CancellationTokenSource? _settingsSaveCts;

    public bool CanResetJava => _javaDirty;
    public bool IsJavaInherited => !_javaDirty;
    public bool CanResetJvmArgs => _jvmArgsDirty;
    public bool IsJvmArgsInherited => !_jvmArgsDirty;
    public bool CanResetMemory => _memoryDirty;
    public bool IsMemoryInherited => !_memoryDirty;
    public bool CanResetWindow => _windowDirty;
    public bool IsWindowInherited => !_windowDirty;

    private void MarkJavaDirty() { _javaDirty = true; NotifyResetState(nameof(CanResetJava), nameof(IsJavaInherited)); ScheduleSettingsSave(); }
    private void MarkJvmArgsDirty() { _jvmArgsDirty = true; NotifyResetState(nameof(CanResetJvmArgs), nameof(IsJvmArgsInherited)); ScheduleSettingsSave(); }
    private void MarkMemoryDirty() { _memoryDirty = true; NotifyResetState(nameof(CanResetMemory), nameof(IsMemoryInherited)); ScheduleSettingsSave(); }
    private void MarkWindowDirty() { _windowDirty = true; NotifyResetState(nameof(CanResetWindow), nameof(IsWindowInherited)); ScheduleSettingsSave(); }

    private void NotifyResetState(params string[] names)
    {
        foreach (var n in names) OnPropertyChanged(n);
    }

    [RelayCommand]
    private void ResetJava()
    {
        SelectedJavaMode = _globalConfig.JavaMode ?? "Recommended";
        CustomJavaPath = _globalConfig.CustomJavaPath ?? "";
        _javaDirty = false;
        UpdateJavaDisplay();
        NotifyResetState(nameof(CanResetJava), nameof(IsJavaInherited));
        ScheduleSettingsSave();
    }

    [RelayCommand]
    private void ResetJvmArgs()
    {
        _jvmArgsDirty = false;
        JvmArgs = _globalConfig.JvmArgs ?? "";
        ValidateJvmArgs();
        NotifyResetState(nameof(CanResetJvmArgs), nameof(IsJvmArgsInherited));
        ScheduleSettingsSave();
    }

    [RelayCommand]
    private void ResetMemory()
    {
        _memoryDirty = false;
        RamMb = EffectiveGlobalRamMb(_globalConfig);
        NotifyResetState(nameof(CanResetMemory), nameof(IsMemoryInherited));
        ScheduleSettingsSave();
    }

    [RelayCommand]
    private void ResetWindow()
    {
        _windowDirty = false;
        GameWidth = _globalConfig.GameWidth > 0 ? _globalConfig.GameWidth : 1280;
        GameHeight = _globalConfig.GameHeight > 0 ? _globalConfig.GameHeight : 720;
        IsFullscreen = _globalConfig.IsFullscreen;
        NotifyResetState(nameof(CanResetWindow), nameof(IsWindowInherited));
        ScheduleSettingsSave();
    }

    [ObservableProperty]
    private string _selectedJavaMode = "Recommended";

    [ObservableProperty]
    private string _customJavaPath = "";

    [ObservableProperty]
    private string _jvmArgs = "";

    [ObservableProperty]
    private bool _hasJvmArgsWarning;

    [ObservableProperty]
    private string _jvmArgsWarningMessage = "";

    [ObservableProperty]
    private string _cleanedJvmArgs = "";

    public void ValidateJvmArgs()
    {
        var targetMajor = JavaVersionHelper.InferRequiredJavaMajor(Instance.Version);
        var res = JvmArgsValidator.Validate(JvmArgs, targetMajor);
        HasJvmArgsWarning = res.HasIncompatibleFlags;
        JvmArgsWarningMessage = res.WarningMessage;
        CleanedJvmArgs = res.CleanedArgs;
    }

    [RelayCommand]
    private void CleanIncompatibleJvmArgs()
    {
        if (HasJvmArgsWarning)
        {
            JvmArgs = CleanedJvmArgs;
            ValidateJvmArgs();
        }
    }

    [ObservableProperty]
    private int _ramMb = 4096;

    [ObservableProperty]
    private int _gameWidth = 1280;

    [ObservableProperty]
    private int _gameHeight = 720;

    [ObservableProperty]
    private bool _isFullscreen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JavaPlaceholderPath))]
    private string _javaDisplayPath = "Recommended";

    [ObservableProperty]
    private string _effectiveJavaPath = "";

    private bool _isSyncingEffectiveJavaPath;

    public int RequiredJavaMajor => JavaVersionHelper.InferRequiredJavaMajor(Instance.Version);
    public string JavaCardTitle => $"Java {RequiredJavaMajor}";
    public string JavaPlaceholderPath => L10n.T("java_path_placeholder");

    private void SyncEffectiveJavaPath(string? path)
    {
        _isSyncingEffectiveJavaPath = true;
        try
        {
            EffectiveJavaPath = path ?? "";
        }
        finally
        {
            _isSyncingEffectiveJavaPath = false;
        }
    }

    partial void OnEffectiveJavaPathChanged(string value)
    {
        if (_isSyncingEffectiveJavaPath) return;

        if (!string.Equals(CustomJavaPath, value, StringComparison.Ordinal))
            CustomJavaPath = value;
        if (!string.Equals(SelectedJavaMode, "Custom", StringComparison.Ordinal))
            SelectedJavaMode = "Custom";
        MarkJavaDirty();
    }

    partial void OnSelectedJavaModeChanged(string value)
    {
        UpdateJavaDisplay();
        MarkJavaDirty();
    }

    partial void OnCustomJavaPathChanged(string value)
    {
        UpdateJavaDisplay();
        MarkJavaDirty();
    }

    partial void OnJvmArgsChanged(string value)
    {
        MarkJvmArgsDirty();
        ValidateJvmArgs();
    }

    partial void OnRamMbChanged(int value) => MarkMemoryDirty();

    partial void OnGameWidthChanged(int value) => MarkWindowDirty();

    partial void OnGameHeightChanged(int value) => MarkWindowDirty();

    partial void OnIsFullscreenChanged(bool value) => MarkWindowDirty();

    private void UpdateJavaDisplay()
    {
        switch (SelectedJavaMode)
        {
            case "Custom":
                JavaDisplayPath = JavaVersionHelper.CustomDisplay(CustomJavaPath);
                SyncEffectiveJavaPath(CustomJavaPath);
                break;

            case "System":
                var sys = JavaVersionHelper.FindSystemJavaPath();
                JavaDisplayPath = string.IsNullOrEmpty(sys) ? "(system PATH)" : sys;
                SyncEffectiveJavaPath(sys);
                break;

            default: // Recommended - resolve synchronously from config/disk first, then refine asynchronously
                JavaDisplayPath = JavaVersionHelper.RecommendedDisplay(Instance.Version);
                var immediate = ResolveLocalJavaSync();
                if (!string.IsNullOrEmpty(immediate))
                    JavaDisplayPath = immediate;
                SyncEffectiveJavaPath(immediate);
                _ = ResolveJavaPathAsync();
                break;
        }
    }

    private string? ResolveLocalJavaSync()
    {
        var configured = RequiredJavaMajor switch
        {
            >= 25 => _globalConfig.Java25Path,
            21 => _globalConfig.Java21Path,
            >= 17 => _globalConfig.Java17Path,
            <= 8 => _globalConfig.Java8Path,
            _ => null
        };
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            return configured;

        return JavaVersionHelper.FindJavaForVersion(RequiredJavaMajor)
            ?? JavaVersionHelper.FindSystemJavaPath();
    }

    /// <summary>
    /// Replaces the version hint with the concrete javaw.exe path once the
    /// read-only lookup completes. A stale result after a mode switch (or an
    /// empty one when nothing is installed) keeps the current hint text.
    /// </summary>
    private async Task ResolveJavaPathAsync()
    {
        try
        {
            var resolved = await _host.ResolveJavaForEditorAsync(Instance.Version);
            if (SelectedJavaMode == "Recommended" && !string.IsNullOrEmpty(resolved))
            {
                JavaDisplayPath = resolved;
                SyncEffectiveJavaPath(resolved);
            }
        }
        catch { /* display-only lookup - keep the hint on failure */ }
    }

    private int EffectiveGlobalRamMb(LauncherConfigData config)
    {
        // The only RAM setting the launcher UI exposes is the global slider (RamMb),
        // so an instance without an override must inherit exactly that number.
        if (config.RamMb > 0) return config.RamMb;
        return Instance.Version.StartsWith("1.7") || Instance.Version.StartsWith("1.8") ? 2048 : 4096;
    }

    [ObservableProperty]
    private int _maxRamMb = 16384;

    [RelayCommand]
    private async Task PickCustomJavaAsync()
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
                CustomJavaPath = files[0].Path.LocalPath;
                SelectedJavaMode = "Custom";
            }
        }
    }

    private void ScheduleSettingsSave()
    {
        if (_isInitializing || _disposed) return;

        CancellationToken token;
        lock (_settingsSaveGate)
        {
            _hasPendingSettingsSave = true;
            if (_settingsSaveCts != null)
            {
                try { _settingsSaveCts.Cancel(); _settingsSaveCts.Dispose(); } catch { }
            }
            _settingsSaveCts = new CancellationTokenSource();
            token = _settingsSaveCts.Token;
        }

        _ = DebouncedSaveSettingsAsync(token);
    }

    private async Task DebouncedSaveSettingsAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(250, token);
            if (token.IsCancellationRequested || _disposed) return;
            await SaveSettingsAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed during debounced instance settings save", ex);
        }
    }

    public void FlushSettings(bool syncToDisk = true)
    {
        bool hadPending;
        lock (_settingsSaveGate)
        {
            hadPending = _hasPendingSettingsSave;
            _hasPendingSettingsSave = false;
            if (_settingsSaveCts != null)
            {
                try { _settingsSaveCts.Cancel(); _settingsSaveCts.Dispose(); } catch { }
                _settingsSaveCts = null;
            }
        }

        if (!hadPending) return;

        ApplySettingsToInstance();
        if (syncToDisk)
        {
            try { _instanceService.SaveInstance(Instance); }
            catch (Exception ex) { LauncherLog.Error("Failed to save instance settings", ex); }
        }
        else
        {
            _ = SaveSettingsAsync();
        }
    }

    private void ApplySettingsToInstance()
    {
        // Only store an override if the user explicitly enabled it for that block;
        // otherwise keep null so the launcher inherits the global setting.
        if (_javaDirty)
        {
            if (string.Equals(SelectedJavaMode, "Custom", StringComparison.Ordinal))
            {
                Instance.CustomJavaPath = !string.IsNullOrWhiteSpace(CustomJavaPath)
                    ? CustomJavaPath.Trim()
                    : null;
                Instance.JavaMode = "Custom";
            }
            else
            {
                Instance.CustomJavaPath = null;
                Instance.JavaMode = SelectedJavaMode;
            }
        }
        else
        {
            Instance.CustomJavaPath = null;
            Instance.JavaMode = null;
        }

        Instance.JvmArgs = _jvmArgsDirty ? (string.IsNullOrWhiteSpace(JvmArgs) ? null : JvmArgs) : null;
        Instance.RamMb = _memoryDirty ? RamMb : null;
        Instance.GameWidth = _windowDirty ? GameWidth : null;
        Instance.GameHeight = _windowDirty ? GameHeight : null;
        Instance.IsFullscreen = _windowDirty ? IsFullscreen : null;

        Instance.LogsFollowOutput = LogsFollowOutput;
        Instance.LogsWrapLines = LogsWrapLines;
        Instance.LogsShowSystemMessages = LogsShowSystemMessages;
        Instance.LogsFullJava = LogsFullJava;
    }

    private void SaveSettings()
    {
        lock (_settingsSaveGate)
        {
            _hasPendingSettingsSave = true;
        }
        FlushSettings(syncToDisk: true);
    }

    private async Task SaveSettingsAsync()
    {
        try
        {
            lock (_settingsSaveGate)
            {
                _hasPendingSettingsSave = false;
            }
            ApplySettingsToInstance();
            await _instanceService.SaveInstanceAsync(Instance);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to save instance settings", ex);
        }
    }
}

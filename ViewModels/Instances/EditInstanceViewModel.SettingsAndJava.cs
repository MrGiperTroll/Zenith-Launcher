using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Instances;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// Editor inputs, inheritance indicators and Java lookup feedback.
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
    private readonly InstanceSettingsSession _settings;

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
        JvmArgs = _globalConfig.JvmArgs ?? "";
        _jvmArgsDirty = false;
        ValidateJvmArgs();
        NotifyResetState(nameof(CanResetJvmArgs), nameof(IsJvmArgsInherited));
        ScheduleSettingsSave();
    }

    [RelayCommand]
    private void ResetMemory()
    {
        RamMb = _settings.EffectiveGlobalRamMb(_globalConfig);
        _memoryDirty = false;
        NotifyResetState(nameof(CanResetMemory), nameof(IsMemoryInherited));
        ScheduleSettingsSave();
    }

    [RelayCommand]
    private void ResetWindow()
    {
        GameWidth = _globalConfig.GameWidth > 0 ? _globalConfig.GameWidth : 1280;
        GameHeight = _globalConfig.GameHeight > 0 ? _globalConfig.GameHeight : 720;
        IsFullscreen = _globalConfig.IsFullscreen;
        _windowDirty = false;
        NotifyResetState(nameof(CanResetWindow), nameof(IsWindowInherited));
        ScheduleSettingsSave();
    }

    [ObservableProperty]
    private string _selectedJavaMode = "Recommended";

    [ObservableProperty]
    private string _customJavaPath = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDefaultJvmArgs))]
    private string _jvmArgs = "";

    public bool ShowDefaultJvmArgs => string.IsNullOrWhiteSpace(JvmArgs);

    public string DefaultJvmArgs
    {
        get
        {
            var actualMajor = JavaVersionHelper.GetJavaMajor(EffectiveJavaPath);
            return LaunchService.GetDefaultJvmArguments(actualMajor > 0 ? actualMajor : RequiredJavaMajor);
        }
    }

    [ObservableProperty]
    private bool _hasJvmArgsWarning;

    [ObservableProperty]
    private string _jvmArgsWarningMessage = "";

    [ObservableProperty]
    private string _cleanedJvmArgs = "";

    public void ValidateJvmArgs()
    {
        var res = JvmArgsValidator.Validate(JvmArgs, RequiredJavaMajor);
        HasJvmArgsWarning = res.HasIncompatibleFlags;
        JvmArgsWarningMessage = res.WarningMessage;
        CleanedJvmArgs = res.CleanedArgs;
        OnPropertyChanged(nameof(DefaultJvmArgs));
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
    [NotifyPropertyChangedFor(nameof(DefaultJvmArgs))]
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
                var immediate = _settings.ResolveLocalJava(_globalConfig, RequiredJavaMajor);
                if (!string.IsNullOrEmpty(immediate))
                    JavaDisplayPath = immediate;
                SyncEffectiveJavaPath(immediate);
                _ = ResolveJavaPathAsync();
                break;
        }
    }

    /// <summary>
    /// Replaces the version hint with the concrete javaw.exe path once the
    /// read-only lookup completes. A stale result after a mode switch (or an
    /// empty one when nothing is installed) keeps the current hint text.
    /// </summary>
    private async Task ResolveJavaPathAsync()
    {
        var expectedVersion = Instance.Version;
        try
        {
            var resolved = await _host.ResolveJavaForEditorAsync(expectedVersion);
            if (!_disposed &&
                string.Equals(Instance.Version, expectedVersion, StringComparison.Ordinal) &&
                SelectedJavaMode == "Recommended" &&
                !string.IsNullOrEmpty(resolved))
            {
                JavaDisplayPath = resolved;
                SyncEffectiveJavaPath(resolved);
            }
        }
        catch { /* display-only lookup - keep the hint on failure */ }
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

    private InstanceSettingsSnapshot CaptureSettings() => new(
        _javaDirty, SelectedJavaMode, CustomJavaPath, _jvmArgsDirty, JvmArgs, _memoryDirty, RamMb,
        _windowDirty, GameWidth, GameHeight, IsFullscreen,
        LogsFollowOutput, LogsWrapLines, LogsShowSystemMessages, LogsFullJava);

    private void ScheduleSettingsSave()
    {
        if (!_isInitializing && !_disposed) _settings.Schedule();
    }

    public void FlushSettings(bool syncToDisk = true) => _settings.FlushSettings(syncToDisk);
    private void SaveSettings() => _settings.SaveSettings();
}

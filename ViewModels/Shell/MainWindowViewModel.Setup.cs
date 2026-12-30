using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.Services.Settings;

namespace ZenithLauncher.ViewModels;

public partial class MainWindowViewModel
{
    private readonly bool _offerSetup;

    // Check before seeding writes plugins_state.json. Older versions saved
    // IsSetupCompleted=false even for long-standing installations.
    private static bool IsNewProfile() =>
        !File.Exists(ZenithPaths.ConfigFilePath) && !File.Exists(ZenithPaths.AccountsFilePath) &&
        !File.Exists(ZenithPaths.PluginsStateFilePath) && !Directory.Exists(ZenithPaths.InstancesDir);

    [ObservableProperty] private bool _isSetupOpen;
    [ObservableProperty] private bool _isSetupVisible;
    [ObservableProperty] private bool _isSetupBusy;
    [ObservableProperty] private string _setupDirectory = string.Empty;
    [ObservableProperty] private string _setupError = string.Empty;
    private bool _initialDiscord;
    public string CurrentDataRoot => ZenithPaths.AppDataDir;

    [RelayCommand]
    private async Task ChooseSetupFolderAsync()
    {
        if (IsSetupBusy || !IsSetupOpen || ZenithPaths.IsDataDirOverridden) return;
        if (Avalonia.Application.Current?.ApplicationLifetime is not
            Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime { MainWindow: { } window }) return;
        var folders = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = L10n.T("set_data_dir"), AllowMultiple = false
        });
        if (IsSetupOpen && !IsSetupBusy && folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            SetupDirectory = path;
    }

    [RelayCommand]
    private void ResetSetupFolder()
    {
        SetupDirectory = CurrentDataRoot;
        SetupError = string.Empty;
    }

    [ObservableProperty] private bool _setupFailed;
    [ObservableProperty] private bool _setupParticles;
    [ObservableProperty] private bool _setupDoctor;
    public PluginEntryViewModel? ParticlesPlugin => SetupPlugin("background-particles");
    public PluginEntryViewModel? DoctorPlugin => SetupPlugin("crash-doctor");
    public bool HasSetupParticles => ParticlesPlugin != null;
    public bool HasSetupDoctor => DoctorPlugin != null;

    private PluginEntryViewModel? SetupPlugin(string id) =>
        PluginsManager.Plugins.FirstOrDefault(p => p.Id == id);

    private void InitializeSetup()
    {
        ResetSetupFolder();
        _initialDiscord = LauncherSettingsVm.DiscordRpcEnabled;
        SetupParticles = SetupPlugin("background-particles")?.IsEnabled == true;
        SetupDoctor = SetupPlugin("crash-doctor")?.IsEnabled == true;
    }

    [RelayCommand]
    private void SkipSetup()
    {
        if (!IsSetupOpen || IsSetupBusy) return;
        LauncherSettingsVm.MinimizeToTrayOnClose = false;
        LauncherSettingsVm.DiscordRpcEnabled = _initialDiscord;
        LauncherSettingsVm.SmoothScrollEnabled = true;
        LauncherSettingsVm.UiAnimationsEnabled = true;
        LauncherSettingsVm.SelectedThemeMode = "Dark";
        LauncherSettingsVm.MaterialYouEnabled = true;
        LauncherSettingsVm.UiAnimStartupEnabled = true;
        LauncherSettingsVm.SelectThemeCard("zenith");
        CompleteSetup();
    }

    [RelayCommand]
    private async Task FinishSetupAsync()
    {
        if (!IsSetupOpen || IsSetupBusy) return;
        IsSetupBusy = true;
        SetupFailed = false;
        SetupError = string.Empty;
        var destination = SetupDirectory.Trim();
        if (string.Equals(Path.TrimEndingDirectorySeparator(destination), Path.TrimEndingDirectorySeparator(CurrentDataRoot),
            StringComparison.OrdinalIgnoreCase))
            destination = string.Empty;
        var doctor = SetupDoctor;
        var particles = SetupParticles;
        try
        {
            if (destination.Length > 0)
            {
                var validated = await Task.Run(() => FirstRunDataRoot.Validate(destination));
                if (validated == null)
                {
                    SetupError = L10n.T("setup_invalid_folder");
                    return;
                }
                destination = validated;
            }
            if (_isDisposed) return;
            if (!await ApplySetupPluginAsync("crash-doctor", doctor) ||
                _isDisposed || !await ApplySetupPluginAsync("background-particles", particles))
            {
                SetupParticles = SetupPlugin("background-particles")?.IsEnabled == true;
                SetupDoctor = SetupPlugin("crash-doctor")?.IsEnabled == true;
                SetupFailed = true;
                return;
            }
            if (destination.Length > 0 && !_isDisposed)
            {
                LauncherSettingsVm.FlushPendingThemeSave();
                if (LauncherSettingsVm.HasActiveGame?.Invoke() == true)
                {
                    SetupError = L10n.T("set_data_dir_game_running");
                    return;
                }
                if (!await _configQueue.SaveBeforeRelocationAsync() || _isDisposed)
                {
                    SetupError = StatusText;
                    return;
                }
                var result = await Task.Run(() => FirstRunDataRoot.Copy(destination));
                if (result != null)
                {
                    SetupError = string.Format(L10n.T("set_data_dir_error"), result);
                    return;
                }
                if (_isDisposed) return;
                LauncherSettingsVm.CustomDataDir = destination;
                LauncherSettingsVm.DataDirStatusText = L10n.T("set_data_dir_hint");
            }
            if (!_isDisposed) CompleteSetup();
        }
        catch (Exception ex) when (destination.Length > 0 && ex is IOException or UnauthorizedAccessException)
        {
            LauncherLog.Error("Could not move the first-run profile", ex);
            SetupError = string.Format(L10n.T("set_data_dir_error"), ex.Message);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Could not apply first-run plugin choices", ex);
            SetupFailed = true;
        }
        finally { IsSetupBusy = false; }
    }

    private async Task<bool> ApplySetupPluginAsync(string id, bool enabled)
    {
        var plugin = SetupPlugin(id);
        if (plugin == null || plugin.IsEnabled == enabled) return true;
        return await PluginsManager.SetPluginEnabledAsync(id, enabled) && SetupPlugin(id)?.IsEnabled == enabled;
    }

    private void CompleteSetup()
    {
        IsSetupVisible = false;
        IsSetupOpen = false;
        SaveLauncherConfig();
    }
}

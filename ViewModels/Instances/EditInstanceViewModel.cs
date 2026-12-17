using System;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Instances;
using ZenithLauncher.ViewModels.Common;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// Core coordinator ViewModel for the Edit Instance view: tab navigation,
/// lifecycle/disposal, content list wiring, overview actions, and host launch state.
/// </summary>
public partial class EditInstanceViewModel : ViewModelBase, IDisposable
{
    private readonly MainWindowViewModel _host;
    private readonly IInstanceService _instanceService;
    private readonly ContentUpdateService _contentUpdateService;
    private readonly DispatcherTimer _logTimer;
    private readonly LauncherConfigData _globalConfig;
    private readonly InstanceEditorFiles _files;

    public InstanceModel Instance { get; }

    [ObservableProperty]
    private string _editableInstanceName = string.Empty;

    private bool _isSavingName;

    public FileListViewModel ModList { get; }
    public FileListViewModel ResourcePackList { get; }
    public FileListViewModel ShaderList { get; }
    public FileListViewModel WorldList { get; }
    public FileListViewModel ScreenshotList { get; }

    public EditInstanceViewModel(InstanceModel instance, MainWindowViewModel host, IInstanceService instanceService)
    {
        Instance = instance;
        EditableInstanceName = instance.Name;
        _host = host;
        _instanceService = instanceService;
        _globalConfig = host.GetLauncherConfigSnapshot() ?? new LauncherConfigData();
        _files = new InstanceEditorFiles(instance, instanceService);
        _settings = new InstanceSettingsSession(instance, instanceService, CaptureSettings);
        _versions = new InstanceVersionSession(instance, instanceService);
        _packWatcher = new DataPackWatcher(() => IsDataPacksTab, OnPacksChanged);
        _logs = new InstanceLogSession(instance, FilteredLogLines, value => LogHasContent = value);
        _logs.LinesAppended += () => LogLinesAppended?.Invoke();

        _isInitializing = true;
        try
        {
            MaxRamMb = _host.MaxRamMb > 0 ? _host.MaxRamMb : 16384;

            (SelectedJavaMode, CustomJavaPath, JvmArgs, RamMb) = _settings.Resolve(_globalConfig);
            GameWidth = instance.GameWidth ?? (_globalConfig.GameWidth > 0 ? _globalConfig.GameWidth : 1280);
            GameHeight = instance.GameHeight ?? (_globalConfig.GameHeight > 0 ? _globalConfig.GameHeight : 720);
            IsFullscreen = instance.IsFullscreen ?? _globalConfig.IsFullscreen;

            LogsFollowOutput = instance.LogsFollowOutput;
            LogsWrapLines = instance.LogsWrapLines;
            LogsShowSystemMessages = instance.LogsShowSystemMessages;
            LogsFullJava = instance.LogsFullJava;

            UpdateJavaDisplay();
            ValidateJvmArgs();

            // Per-instance override tracking. Flags are recomputed AFTER the initial value
            // assignments: assigning an inherited (global) value must not mark the block as
            // customized, otherwise opening the editor would persist overrides for everything.
            _javaDirty = !string.IsNullOrEmpty(instance.JavaMode) || !string.IsNullOrEmpty(instance.CustomJavaPath);
            _jvmArgsDirty = !string.IsNullOrEmpty(instance.JvmArgs);
            _memoryDirty = instance.RamMb.HasValue;
            _windowDirty = instance.GameWidth.HasValue || instance.GameHeight.HasValue || instance.IsFullscreen.HasValue;
        }
        finally
        {
            _isInitializing = false;
        }

        ModList = new FileListViewModel("Mods", _files.Mods, true,
            L10n.T("fl_empty_mods"), ReportError, new[] { ".jar" }, kind: InstanceFileKind.Mod, instancePath: instance.Path);
        ResourcePackList = new FileListViewModel("Resource Packs", _files.Resources, true,
            L10n.T("fl_empty_resourcepacks"), ReportError, new[] { ".zip", ".rar", ".7z" }, kind: InstanceFileKind.ResourcePack, instancePath: instance.Path);
        ShaderList = new FileListViewModel("Shader Packs", _files.Shaders, true,
            L10n.T("fl_empty_shaders"), ReportError, new[] { ".zip", ".rar", ".7z" }, kind: InstanceFileKind.ShaderPack, instancePath: instance.Path);
        WorldList = new FileListViewModel("Worlds", _files.Worlds, false,
            L10n.T("fl_empty_worlds"), ReportError, new[] { ".zip" }, worldTarget: true, kind: InstanceFileKind.World, instancePath: instance.Path);
        ScreenshotList = new FileListViewModel("Screenshots", _files.Screenshots, false,
            L10n.T("fl_empty_screenshots"), ReportError, new[] { ".png", ".jpg", ".jpeg" }, kind: InstanceFileKind.Screenshot, instancePath: instance.Path);

        ModList.PrimaryActionText = L10n.T("btn_browse_mods");
        ModList.PrimaryActionCommand = OpenContentBrowserCommand;
        ModList.PrimaryActionCommandParameter = "Mods";

        ResourcePackList.PrimaryActionText = L10n.T("btn_browse_packs");
        ResourcePackList.PrimaryActionCommand = OpenContentBrowserCommand;
        ResourcePackList.PrimaryActionCommandParameter = "Resource Packs";

        ShaderList.PrimaryActionText = L10n.T("btn_browse_shaders");
        ShaderList.PrimaryActionCommand = OpenContentBrowserCommand;
        ShaderList.PrimaryActionCommandParameter = "Shader Packs";

        ModList.OpenProjectDetails = OnOpenProjectDetails;
        ResourcePackList.OpenProjectDetails = OnOpenProjectDetails;
        ShaderList.OpenProjectDetails = OnOpenProjectDetails;

        _contentUpdateService = new ContentUpdateService();
        ModList.ConfigureContentUpdates(instance, "mod", _contentUpdateService, _host.ShowToast);
        ResourcePackList.ConfigureContentUpdates(instance, "resourcepack", _contentUpdateService, _host.ShowToast);
        ShaderList.ConfigureContentUpdates(instance, "shader", _contentUpdateService, _host.ShowToast);

        _logTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2000) };
        _logTimer.Tick += OnLogTimerTick;
        if (SelectedTab == "Logs")
        {
            _logTimer.Start();
            RefreshLogs();
        }

        // Mirror launch/download progress from the host (the actual launch runs on MainWindow's service)
        _host.PropertyChanged += OnHostPropertyChanged;

        // Notify IsRunning / CanLaunch when the underlying Instance model changes.
        Instance.PropertyChanged += OnInstancePropertyChanged;
        if (_host.PluginsManager != null)
            _host.PluginsManager.UiSlotsChanged += OnPluginUiSlotsChanged;

        RefreshPluginUiSlots();
        Instance.RefreshTimeDisplays();
    }

    private void OnHostPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainWindowViewModel.LaunchProgress):
                OnPropertyChanged(nameof(LaunchProgress));
                OnPropertyChanged(nameof(IsDownloading));
                OnPropertyChanged(nameof(IsLaunchProgressIndeterminate));
                break;
            case nameof(MainWindowViewModel.CurrentDownloadFile):
                OnPropertyChanged(nameof(CurrentDownloadFile));
                OnPropertyChanged(nameof(DownloadStatus));
                break;
            case nameof(MainWindowViewModel.IsLaunching):
                OnPropertyChanged(nameof(IsLaunching));
                OnPropertyChanged(nameof(IsDownloading));
                OnPropertyChanged(nameof(IsLaunchProgressIndeterminate));
                break;
        }
    }

    private void OnInstancePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InstanceModel.IsRunning) || e.PropertyName == nameof(InstanceModel.IsLaunching))
        {
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(CanLaunch));
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanOpenChangeVersionDialog));
            ApplyVersionChangeCommand.NotifyCanExecuteChanged();
        }
        else if (e.PropertyName == nameof(InstanceModel.Name) && !_isSavingName)
        {
            EditableInstanceName = Instance.Name;
        }
    }

    private bool _disposed;
    internal bool IsDisposed => _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _settings.Dispose();
        _disposed = true;
        _logTimer.Tick -= OnLogTimerTick;
        _logTimer.Stop();
        _host.PropertyChanged -= OnHostPropertyChanged;
        Instance.PropertyChanged -= OnInstancePropertyChanged;
        if (_host.PluginsManager != null)
            _host.PluginsManager.UiSlotsChanged -= OnPluginUiSlotsChanged;

        _packWatcher.Dispose();
        _versions.Dispose();
        try { ModList?.Dispose(); } catch (Exception ex) { LauncherLog.Warn($"ModList dispose warning: {ex.Message}"); }
        try { ResourcePackList?.Dispose(); } catch (Exception ex) { LauncherLog.Warn($"ResourcePackList dispose warning: {ex.Message}"); }
        try { ShaderList?.Dispose(); } catch (Exception ex) { LauncherLog.Warn($"ShaderList dispose warning: {ex.Message}"); }
        try { WorldList?.Dispose(); } catch (Exception ex) { LauncherLog.Warn($"WorldList dispose warning: {ex.Message}"); }
        try { ScreenshotList?.Dispose(); } catch (Exception ex) { LauncherLog.Warn($"ScreenshotList dispose warning: {ex.Message}"); }

        _logs.Stop();
        _logs.ResetLogState();
        GC.SuppressFinalize(this);
    }

    public void RefreshAllContent() => RefreshFileLists();

    public bool IsRunning => Instance.IsRunning || Instance.IsLaunching;
    public bool CanLaunch => !IsRunning;
    public bool CanEdit => !IsRunning;

    // ----- Launch / download progress (mirrored from MainWindow host) -----
    public double LaunchProgress => _host.LaunchProgress;
    public string CurrentDownloadFile => _host.CurrentDownloadFile;
    public bool IsLaunching => _host.IsLaunching;
    public bool IsDownloading => _host.IsDownloading;
    public bool IsLaunchProgressIndeterminate => _host.IsLaunchProgressIndeterminate;
    public string DownloadStatus =>
        string.IsNullOrEmpty(CurrentDownloadFile) ? "Launching..." : $"Downloading: {CurrentDownloadFile}";

    private void ReportError(string message) => _host.StatusText = message;

    // ----- Tabs -----
    [ObservableProperty]
    private string _selectedTab = "Overview";

    partial void OnSelectedTabChanged(string value)
    {
        OnPropertyChanged(nameof(IsOverviewTab));
        OnPropertyChanged(nameof(IsLogsTab));
        OnPropertyChanged(nameof(IsModsTab));
        OnPropertyChanged(nameof(IsDataPacksTab));
        OnPropertyChanged(nameof(IsResourcePacksTab));
        OnPropertyChanged(nameof(IsShaderPacksTab));
        OnPropertyChanged(nameof(IsWorldsTab));
        OnPropertyChanged(nameof(IsServersTab));
        OnPropertyChanged(nameof(IsScreenshotsTab));
        OnPropertyChanged(nameof(IsSettingsTab));

        if (value == "Logs")
        {
            if (!_logTimer.IsEnabled) _logTimer.Start();
            RefreshLogs();
        }
        else
        {
            if (_logTimer.IsEnabled) _logTimer.Stop();
        }

        // Only refresh what the newly visible tab shows — rescanning every folder
        // on each switch was the source of the noticeable tab-switch lag.
        RefreshTabContent(value);
        UpdateActiveContentWatchers();
        _host?.UpdateActiveInstanceTab(Instance.Name, value);
    }

    internal void SyncExternalInstanceChanges()
    {
        var globalCfg = _host.GetLauncherConfigSnapshot() ?? _globalConfig;
        _isInitializing = true;
        try
        {
            (SelectedJavaMode, CustomJavaPath, JvmArgs, RamMb) = _settings.Resolve(globalCfg);

            _javaDirty = !string.IsNullOrEmpty(Instance.JavaMode) || !string.IsNullOrEmpty(Instance.CustomJavaPath);
            _jvmArgsDirty = !string.IsNullOrEmpty(Instance.JvmArgs);
            _memoryDirty = Instance.RamMb.HasValue;
        }
        finally
        {
            _isInitializing = false;
        }

        NotifyResetState(
            nameof(CanResetJava), nameof(IsJavaInherited),
            nameof(CanResetJvmArgs), nameof(IsJvmArgsInherited),
            nameof(CanResetMemory), nameof(IsMemoryInherited));

        OnPropertyChanged(nameof(HasModsSupport));
        OnPropertyChanged(nameof(HasShaderSupport));
        OnPropertyChanged(nameof(IsModsTab));
        OnPropertyChanged(nameof(IsShaderPacksTab));
        OnPropertyChanged(nameof(RequiredJavaMajor));
        OnPropertyChanged(nameof(JavaCardTitle));

        UpdateJavaDisplay();
        ValidateJvmArgs();
        RefreshTabContent(SelectedTab);
        if (HasModsSupport && SelectedTab != "Mods")
            _ = ModList.RefreshAsync();
    }

    private void RefreshTabContent(string? tab, bool activation = false)
    {
        switch (tab)
        {
            case "Overview" when !activation:
                Instance.RefreshTimeDisplays();
                break;
            case "Mods":
                if (HasModsSupport)
                {
                    _ = ModList.RefreshAsync();
                    if (!activation) _ = CheckDuplicatesAsync(showModalIfFound: false);
                }
                break;
            case "Resource Packs":
                _ = ResourcePackList.RefreshAsync();
                break;
            case "Shader Packs" when !activation || HasShaderSupport:
                _ = ShaderList.RefreshAsync();
                break;
            case "Worlds":
                _ = WorldList.RefreshAsync();
                break;
            case "Screenshots":
                _ = ScreenshotList.RefreshAsync();
                break;
            case "Data Packs":
                RefreshAvailableWorlds();
                RefreshDataPacks();
                if (activation) UpdateActiveContentWatchers();
                break;
            case "Servers" when !activation:
                RefreshServers();
                break;
        }
    }

    public bool HasModsSupport => InstanceContentPolicy.SupportsMods(Instance.LoaderType);
    public bool HasShaderSupport => InstanceContentPolicy.SupportsShaders(Instance.LoaderType);

    public bool IsOverviewTab => SelectedTab == "Overview";
    public bool IsLogsTab => SelectedTab == "Logs";
    public bool IsModsTab => SelectedTab == "Mods" && HasModsSupport;
    public bool IsDataPacksTab => SelectedTab == "Data Packs";
    public bool IsResourcePacksTab => SelectedTab == "Resource Packs";
    public bool IsShaderPacksTab => SelectedTab == "Shader Packs" && HasShaderSupport;
    public bool IsWorldsTab => SelectedTab == "Worlds";
    public bool IsServersTab => SelectedTab == "Servers";
    public bool IsScreenshotsTab => SelectedTab == "Screenshots";
    public bool IsSettingsTab => SelectedTab == "Settings";

    [RelayCommand]
    private void ManageMods() => SelectTab("Mods");

    [RelayCommand]
    private void OpenSettings() => SelectTab("Settings");

    [RelayCommand]
    private void OpenLogs() => SelectTab("Logs");

    [RelayCommand]
    private void ExportCurseForge() => _host.ExportCurseForgeCommand.Execute(Instance);

    [RelayCommand]
    private void ExportModrinth() => _host.ExportModrinthCommand.Execute(Instance);

    [RelayCommand]
    private void ExportPrism() => _host.ExportPrismCommand.Execute(Instance);

    [RelayCommand]
    public async Task ChangeIconAsync()
    {
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;

        if (topLevel?.StorageProvider != null)
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L10n.T("imp_pick_icon_title"),
                AllowMultiple = false,
                FileTypeFilter = new[] { FilePickerFileTypes.ImageAll }
            });

            if (files.Count > 0)
            {
                try { await _files.ChangeIconAsync(files[0].Path.LocalPath); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    [RelayCommand]
    public void SelectTab(string tab)
    {
        if (tab == "Mods" && !HasModsSupport) return;
        if (tab == "Shader Packs" && !HasShaderSupport) return;
        ActivePluginTabId = null;
        ActivePluginTabContent = null;
        foreach (var t in PluginTabs)
            t.IsActive = false;
        SelectedTab = tab;
        _host.UpdateActiveInstanceTab(Instance.Name, tab);
    }

    [RelayCommand]
    private void OpenContentBrowser(string? contentType)
    {
        try
        {
            NavigateToCatalog(contentType, string.IsNullOrWhiteSpace(contentType) ? SelectedTab : contentType);
        }
        catch (Exception ex)
        {
            ReportError($"Failed to open browser: {ex.Message}");
        }
    }

    private void OnOpenProjectDetails(InstanceFileEntry entry, InstanceFileKind kind)
    {
        try
        {
            var sourceTab = kind switch
            {
                InstanceFileKind.ResourcePack => "Resource Packs",
                InstanceFileKind.ShaderPack => "Shader Packs",
                InstanceFileKind.DataPack => "Data Packs",
                _ => "Mods"
            };
            NavigateToCatalog(sourceTab, sourceTab);

            var browser = _host.ModpacksBrowser;
            if (!string.IsNullOrWhiteSpace(entry.ModrinthProjectId))
            {
                _ = browser.OpenProjectByIdAsync(entry.ModrinthProjectId);
            }
            else if (!string.IsNullOrWhiteSpace(entry.Title))
            {
                _ = SearchProjectAndOpenAsync(browser, entry.Title);
            }
        }
        catch (Exception ex)
        {
            ReportError($"Failed to open project details: {ex.Message}");
        }
    }

    private void NavigateToCatalog(string? contentType, string sourceTab)
    {
        var projectType = InstanceContentPolicy.ProjectType(contentType, Instance.LoaderType);
        var world = string.IsNullOrWhiteSpace(SelectedWorld) ? null : SelectedWorld;
        _host.NavigateToInstanceCatalog(Instance, projectType, world, sourceTab, RefreshFileLists);
    }

    private async Task SearchProjectAndOpenAsync(ModpacksBrowserViewModel browser, string query)
    {
        try
        {
            var id = await InstanceContentPolicy.FindProjectAsync(query, Instance.Version);
            if (id != null) await browser.OpenProjectByIdAsync(id);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to search for project: {ex.Message}", ex);
        }
    }

    public void RefreshFileLists()
    {
        // All folder scans run off the UI thread (see FileListViewModel.RefreshAsync).
        if (HasModsSupport) _ = ModList.RefreshAsync();
        _ = ResourcePackList.RefreshAsync();
        _ = ShaderList.RefreshAsync();
        _ = WorldList.RefreshAsync();
        _ = ScreenshotList.RefreshAsync();
        RefreshAvailableWorlds();
        RefreshDataPacks();
        RefreshServers();
    }

    [RelayCommand]
    private void OpenInstanceFolder()
    {
        try
        {
            if (!_files.OpenFolder()) ReportError("Instance folder path is not set.");
        }
        catch (Exception ex)
        {
            ReportError($"Failed to open instance folder: {ex.Message}");
        }
    }

    // ----- Bottom bar -----
    [RelayCommand]
    private async Task LaunchAsync()
    {
        SaveSettings();
        _host.LaunchSpecificInstanceCommand.Execute(Instance);
        await Task.CompletedTask;
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanLaunch));
        OnPropertyChanged(nameof(CanEdit));
    }

    [RelayCommand]
    private void Kill()
    {
        SaveSettings();
        _host.KillInstanceCommand.Execute(Instance);
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanLaunch));
        OnPropertyChanged(nameof(CanEdit));
    }

    [RelayCommand]
    private async Task CloseAsync()
    {
        await SaveInstanceNameAsync();
        SaveSettings();
        _host.CloseEditInstanceWindow(this);
    }

    public async void SaveInstanceName() => await SaveInstanceNameAsync();

    public async Task SaveInstanceNameAsync()
    {
        if (_disposed || _isSavingName)
            return;

        var candidate = EditableInstanceName ?? string.Empty;
        if (string.Equals(candidate, Instance.Name, StringComparison.Ordinal))
            return;

        if (string.Equals(candidate.Trim(), Instance.Name, StringComparison.Ordinal))
        {
            EditableInstanceName = Instance.Name;
            return;
        }

        _isSavingName = true;
        try
        {
            ModList.SetWatcherActive(false);
            ResourcePackList.SetWatcherActive(false);
            ShaderList.SetWatcherActive(false);
            _packWatcher.Watch(Instance.Path, null);

            var previousPath = Instance.Path;
            var (ok, error) = await _instanceService.RenameInstanceAsync(Instance, candidate);
            if (!ok)
            {
                EditableInstanceName = Instance.Name;
                ReportError(error ?? L10n.T("rename_error"));
                return;
            }

            EditableInstanceName = Instance.Name;
            if (!string.Equals(previousPath, Instance.Path, StringComparison.OrdinalIgnoreCase))
            {
                ModList.UpdateInstancePaths(_files.Mods, Instance.Path);
                ResourcePackList.UpdateInstancePaths(_files.Resources, Instance.Path);
                ShaderList.UpdateInstancePaths(_files.Shaders, Instance.Path);
                WorldList.UpdateInstancePaths(_files.Worlds, Instance.Path);
                ScreenshotList.UpdateInstancePaths(_files.Screenshots, Instance.Path);
            }

            _host?.RefreshState();
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to save instance name", ex);
            EditableInstanceName = Instance.Name;
            ReportError(L10n.T("rename_error"));
        }
        finally
        {
            _isSavingName = false;
            if (!_disposed)
                UpdateActiveContentWatchers();
        }
    }
}

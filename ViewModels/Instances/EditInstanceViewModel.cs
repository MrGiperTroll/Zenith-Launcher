using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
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

    public InstanceModel Instance { get; }

    public FileListViewModel ModList { get; }
    public FileListViewModel ResourcePackList { get; }
    public FileListViewModel ShaderList { get; }
    public FileListViewModel WorldList { get; }
    public FileListViewModel ScreenshotList { get; }

    public EditInstanceViewModel(InstanceModel instance, MainWindowViewModel host, IInstanceService instanceService)
    {
        Instance = instance;
        _host = host;
        _instanceService = instanceService;
        _globalConfig = host.GetLauncherConfigSnapshot() ?? new LauncherConfigData();

        _isInitializing = true;
        try
        {
            MaxRamMb = _host.MaxRamMb > 0 ? _host.MaxRamMb : 16384;

            SelectedJavaMode = instance.JavaMode ?? _globalConfig.JavaMode ?? "Recommended";
            CustomJavaPath = instance.CustomJavaPath ?? "";
            JvmArgs = instance.JvmArgs ?? _globalConfig.JvmArgs ?? "";
            RamMb = instance.RamMb ?? EffectiveGlobalRamMb(_globalConfig);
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

        ModList = new FileListViewModel("Mods", Path.Combine(instance.Path, "mods"), true,
            L10n.T("fl_empty_mods"), ReportError, new[] { ".jar" }, kind: InstanceFileKind.Mod, instancePath: instance.Path);
        ResourcePackList = new FileListViewModel("Resource Packs", Path.Combine(instance.Path, "resourcepacks"), true,
            L10n.T("fl_empty_resourcepacks"), ReportError, new[] { ".zip", ".rar", ".7z" }, kind: InstanceFileKind.ResourcePack, instancePath: instance.Path);
        ShaderList = new FileListViewModel("Shader Packs", Path.Combine(instance.Path, "shaderpacks"), true,
            L10n.T("fl_empty_shaders"), ReportError, new[] { ".zip", ".rar", ".7z" }, kind: InstanceFileKind.ShaderPack, instancePath: instance.Path);
        WorldList = new FileListViewModel("Worlds", Path.Combine(instance.Path, "saves"), false,
            L10n.T("fl_empty_worlds"), ReportError, new[] { ".zip" }, worldTarget: true, kind: InstanceFileKind.World, instancePath: instance.Path);
        ScreenshotList = new FileListViewModel("Screenshots", Path.Combine(instance.Path, "screenshots"), false,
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
    }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        FlushSettings(syncToDisk: true);
        _disposed = true;
        _logTimer.Tick -= OnLogTimerTick;
        _logTimer.Stop();
        _host.PropertyChanged -= OnHostPropertyChanged;
        Instance.PropertyChanged -= OnInstancePropertyChanged;
        if (_host.PluginsManager != null)
            _host.PluginsManager.UiSlotsChanged -= OnPluginUiSlotsChanged;

        DisposeContentWatchers();
        DisposeVersionChange();
        try { ModList?.Dispose(); } catch (Exception ex) { LauncherLog.Warn($"ModList dispose warning: {ex.Message}"); }
        try { ResourcePackList?.Dispose(); } catch (Exception ex) { LauncherLog.Warn($"ResourcePackList dispose warning: {ex.Message}"); }
        try { ShaderList?.Dispose(); } catch (Exception ex) { LauncherLog.Warn($"ShaderList dispose warning: {ex.Message}"); }
        try { WorldList?.Dispose(); } catch (Exception ex) { LauncherLog.Warn($"WorldList dispose warning: {ex.Message}"); }
        try { ScreenshotList?.Dispose(); } catch (Exception ex) { LauncherLog.Warn($"ScreenshotList dispose warning: {ex.Message}"); }

        ResetLogState();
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
            SelectedJavaMode = Instance.JavaMode ?? globalCfg.JavaMode ?? "Recommended";
            CustomJavaPath = Instance.CustomJavaPath ?? string.Empty;
            JvmArgs = Instance.JvmArgs ?? globalCfg.JvmArgs ?? string.Empty;
            RamMb = Instance.RamMb ?? EffectiveGlobalRamMb(globalCfg);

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

    private void RefreshTabContent(string? tab)
    {
        switch (tab)
        {
            case "Overview":
                Instance.RefreshTimeDisplays();
                break;
            case "Mods":
                if (HasModsSupport)
                {
                    _ = ModList.RefreshAsync();
                    _ = CheckDuplicatesAsync(showModalIfFound: false);
                }
                break;
            case "Resource Packs":
                _ = ResourcePackList.RefreshAsync();
                break;
            case "Shader Packs":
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
                break;
            case "Servers":
                RefreshServers();
                break;
        }
    }

    public bool HasModsSupport => IsLoaderWithModsSupport(Instance.LoaderType);
    public bool HasShaderSupport => HasShaderSupportFor(Instance.LoaderType);

    private static bool IsLoaderWithModsSupport(string loader)
    {
        var l = loader?.Trim().ToLowerInvariant() ?? "";
        return l is "fabric" or "forge" or "neoforge" or "quilt";
    }

    private static bool HasShaderSupportFor(string loader)
    {
        var l = loader?.Trim() ?? "";
        if (l.Equals("Vanilla", StringComparison.OrdinalIgnoreCase)) return false;
        // OptiFine, Fabric, Forge, NeoForge, Quilt all support shaders via Iris/OptiFine
        return true;
    }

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
                var srcFile = files[0].Path.LocalPath;
                var targetExt = Path.GetExtension(srcFile);
                var destIcon = Path.Combine(Instance.Path, $"icon{targetExt}");
                Directory.CreateDirectory(Instance.Path);
                File.Copy(srcFile, destIcon, true);
                Instance.IconPath = destIcon;
                await _instanceService.SaveInstanceAsync(Instance);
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
            var projectType = contentType switch
            {
                "Mods" => "mod",
                "Resource Packs" => "resourcepack",
                "Shader Packs" => "shader",
                "Data Packs" => "datapack",
                _ => "mod"
            };
            if (projectType == "mod" && !HasModsSupport)
                projectType = "resourcepack";

            var sourceTab = string.IsNullOrWhiteSpace(contentType) ? SelectedTab : contentType;
            var world = string.IsNullOrWhiteSpace(SelectedWorld) ? null : SelectedWorld;

            _host.NavigateToInstanceCatalog(
                Instance,
                projectType,
                world,
                sourceTab,
                () => RefreshFileLists());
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
            var (projectType, sourceTab) = kind switch
            {
                InstanceFileKind.Mod => ("mod", "Mods"),
                InstanceFileKind.ResourcePack => ("resourcepack", "Resource Packs"),
                InstanceFileKind.ShaderPack => ("shader", "Shader Packs"),
                InstanceFileKind.DataPack => ("datapack", "Data Packs"),
                _ => ("mod", "Mods")
            };
            if (projectType == "mod" && !HasModsSupport)
                projectType = "resourcepack";

            var world = string.IsNullOrWhiteSpace(SelectedWorld) ? null : SelectedWorld;
            _host.NavigateToInstanceCatalog(
                Instance,
                projectType,
                world,
                sourceTab,
                () => RefreshFileLists());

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

    private async Task SearchProjectAndOpenAsync(ModpacksBrowserViewModel browser, string query)
    {
        try
        {
            var searchResult = await ModrinthApiService.SearchAsync(query, Instance.Version, Array.Empty<string>(), 0, 1);
            if (searchResult?.Hits.Count > 0)
            {
                var hit = searchResult.Hits[0];
                await browser.OpenProjectByIdAsync(hit.ProjectId);
            }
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
            var targetDir = FolderOpener.ResolveInstanceFolderPath(Instance);
            if (!FolderOpener.EnsureAndOpen(targetDir))
            {
                ReportError("Instance folder path is not set.");
                return;
            }
            if (string.IsNullOrWhiteSpace(Instance.Path) && !string.IsNullOrWhiteSpace(targetDir))
                Instance.Path = targetDir;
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
        SaveSettings();
        Dispose();
        _host.CloseEditInstanceWindow(this);
        await Task.CompletedTask;
    }

    public async void SaveInstanceName()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(Instance.Name))
                Instance.Name = "Profile";
            await _instanceService.SaveInstanceAsync(Instance);
            _host?.RefreshState();
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to save instance name", ex);
        }
    }
}

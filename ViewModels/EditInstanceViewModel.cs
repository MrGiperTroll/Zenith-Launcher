using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.ViewModels.Common;

namespace ZenithLauncher.ViewModels;

public sealed partial class DuplicateModFileItem : ObservableObject
{
    private readonly Action<DuplicateModFileItem> _onDelete;
    public string FileName { get; }
    public string FullPath { get; }
    public string FileSizeDisplay { get; }
    public string ModifiedDisplay { get; }

    public DuplicateModFileItem(string fullPath, Action<DuplicateModFileItem> onDelete)
    {
        FullPath = fullPath;
        _onDelete = onDelete;
        FileName = Path.GetFileName(fullPath);
        try
        {
            var fi = new FileInfo(fullPath);
            FileSizeDisplay = $"{fi.Length / 1024.0 / 1024.0:F2} MB";
            ModifiedDisplay = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm");
        }
        catch
        {
            FileSizeDisplay = "";
            ModifiedDisplay = "";
        }
    }

    [RelayCommand]
    private void Delete() => _onDelete(this);
}

public sealed class DuplicateConflictGroup
{
    public string ModId { get; }
    public string Description { get; }
    public ObservableCollection<DuplicateModFileItem> Files { get; }

    public DuplicateConflictGroup(string modId, string description, IEnumerable<DuplicateModFileItem> files)
    {
        ModId = modId;
        Description = description;
        Files = new ObservableCollection<DuplicateModFileItem>(files);
    }
}

public partial class EditInstanceViewModel : ViewModelBase, IDisposable
{
    private readonly MainWindowViewModel _host;
    private readonly IInstanceService _instanceService;
    private readonly DispatcherTimer _logTimer;
    private readonly LauncherConfigData _globalConfig;

    public InstanceModel Instance { get; }

    public EditInstanceViewModel(InstanceModel instance, MainWindowViewModel host, IInstanceService instanceService)
    {
        Instance = instance;
        _host = host;
        _instanceService = instanceService;
        _globalConfig = host.GetLauncherConfigSnapshot() ?? new LauncherConfigData();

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

        ModList.OpenProjectDetails = null;
        ResourcePackList.OpenProjectDetails = null;
        ShaderList.OpenProjectDetails = null;

        HasModsSupport = IsLoaderWithModsSupport(instance.LoaderType);
        HasShaderSupport = HasShaderSupportFor(instance.LoaderType);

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

    public ObservableCollection<PluginInstanceTabItem> PluginTabs { get; } = new();
    public ObservableCollection<PluginInstanceActionItem> PluginOverviewActions { get; } = new();
    public bool HasPluginTabs => PluginTabs.Count > 0;
    public bool HasPluginOverviewActions => PluginOverviewActions.Count > 0;

    [ObservableProperty] private string? _activePluginTabId;
    [ObservableProperty] private Control? _activePluginTabContent;
    public bool IsPluginTabActive => !string.IsNullOrEmpty(ActivePluginTabId);

    partial void OnActivePluginTabIdChanged(string? value)
    {
        OnPropertyChanged(nameof(IsPluginTabActive));
    }

    private void OnPluginUiSlotsChanged() => RefreshPluginUiSlots();

    private void RefreshPluginUiSlots()
    {
        var pm = _host.PluginsManager;
        if (pm == null)
            return;

        PluginTabs.Clear();
        foreach (var tab in pm.GetInstanceTabs())
        {
            tab.IsActive = string.Equals(tab.FullId, ActivePluginTabId, StringComparison.OrdinalIgnoreCase);
            PluginTabs.Add(tab);
        }

        PluginOverviewActions.Clear();
        foreach (var act in pm.GetInstanceActions(Instance, InstanceActionPlacement.OverviewToolbar))
            PluginOverviewActions.Add(act);

        ModList.RefreshPluginToolbarActions(pm.GetInstanceActions(Instance, InstanceActionPlacement.ModsToolbar));

        OnPropertyChanged(nameof(HasPluginTabs));
        OnPropertyChanged(nameof(HasPluginOverviewActions));

        if (!string.IsNullOrEmpty(ActivePluginTabId))
        {
            var match = PluginTabs.FirstOrDefault(t => string.Equals(t.FullId, ActivePluginTabId, StringComparison.OrdinalIgnoreCase));
            if (match == null)
            {
                ActivePluginTabId = null;
                ActivePluginTabContent = null;
                SelectTab("Overview");
            }
            else
            {
                ActivePluginTabContent = ResolvePluginTabContentSafe(match);
            }
        }
    }

    private Control? ResolvePluginTabContentSafe(PluginInstanceTabItem tab)
    {
        try
        {
            return tab.Factory(PluginInstanceMapper.FromModel(Instance));
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[Plugin:{tab.PluginId}] Failed creating instance tab '{tab.SlotId}': {ex}");
            return null;
        }
    }

    [RelayCommand]
    private void SelectPluginTab(PluginInstanceTabItem? tab)
    {
        if (tab == null)
            return;

        foreach (var t in PluginTabs)
            t.IsActive = ReferenceEquals(t, tab);

        ActivePluginTabId = tab.FullId;
        ActivePluginTabContent = ResolvePluginTabContentSafe(tab);
        SelectedTab = $"plugin:{tab.FullId}";
        _host.UpdateActiveInstanceTab(Instance.Name, tab.Title);
    }

    private void OnLogTimerTick(object? sender, EventArgs e) => RefreshLogs();

    private void OnHostPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainWindowViewModel.LaunchProgress):
                OnPropertyChanged(nameof(LaunchProgress));
                OnPropertyChanged(nameof(IsDownloading));
                break;
            case nameof(MainWindowViewModel.CurrentDownloadFile):
                OnPropertyChanged(nameof(CurrentDownloadFile));
                OnPropertyChanged(nameof(DownloadStatus));
                break;
            case nameof(MainWindowViewModel.IsLaunching):
                OnPropertyChanged(nameof(IsLaunching));
                OnPropertyChanged(nameof(IsDownloading));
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
        }
    }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _logTimer.Tick -= OnLogTimerTick;
        _logTimer.Stop();
        _host.PropertyChanged -= OnHostPropertyChanged;
        Instance.PropertyChanged -= OnInstancePropertyChanged;
        if (_host.PluginsManager != null)
            _host.PluginsManager.UiSlotsChanged -= OnPluginUiSlotsChanged;

        try { ModList?.Dispose(); } catch { }
        try { ResourcePackList?.Dispose(); } catch { }
        try { ShaderList?.Dispose(); } catch { }
        try { WorldList?.Dispose(); } catch { }
        try { ScreenshotList?.Dispose(); } catch { }

        LogText = string.Empty;
        _cachedFilteredLogText = string.Empty;
        LogHasContent = false;
        GC.SuppressFinalize(this);
    }

    public void RefreshAllContent() => RefreshFileLists();

    public bool IsRunning => Instance.IsRunning || Instance.IsLaunching;

    public bool CanLaunch => !IsRunning;

    public bool CanEdit => !IsRunning;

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
            // Free log string buffers and layout objects immediately when leaving the tab
            LogText = string.Empty;
            _cachedFilteredLogText = string.Empty;
            LogHasContent = false;
            _lastLogModifiedUtc = default;
            _lastLogLength = 0;
        }

        // Only refresh what the newly visible tab shows — rescanning every folder
        // on each switch was the source of the noticeable tab-switch lag.
        RefreshTabContent(value);
        _host?.UpdateActiveInstanceTab(Instance.Name, value);
    }

    internal void SyncExternalInstanceChanges()
    {
        var globalCfg = _host.GetLauncherConfigSnapshot() ?? _globalConfig;
        SelectedJavaMode = Instance.JavaMode ?? globalCfg.JavaMode ?? "Recommended";
        CustomJavaPath = Instance.CustomJavaPath ?? string.Empty;
        JvmArgs = Instance.JvmArgs ?? globalCfg.JvmArgs ?? string.Empty;
        RamMb = Instance.RamMb ?? EffectiveGlobalRamMb(globalCfg);

        _javaDirty = !string.IsNullOrEmpty(Instance.JavaMode) || !string.IsNullOrEmpty(Instance.CustomJavaPath);
        _jvmArgsDirty = !string.IsNullOrEmpty(Instance.JvmArgs);
        _memoryDirty = Instance.RamMb.HasValue;

        UpdateJavaDisplay();
        ValidateJvmArgs();
        RefreshTabContent(SelectedTab);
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

    public bool HasModsSupport { get; }
    public bool HasShaderSupport { get; }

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
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;

        if (topLevel?.StorageProvider != null)
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = L10n.T("imp_pick_icon_title"),
                AllowMultiple = false,
                FileTypeFilter = new[] { Avalonia.Platform.Storage.FilePickerFileTypes.ImageAll }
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
            var type = contentType switch
            {
                "Mods" => ContentType.Mod,
                "Resource Packs" => ContentType.ResourcePack,
                "Shader Packs" => ContentType.Shader,
                "Data Packs" => ContentType.DataPack,
                _ => ContentType.Mod
            };
            if (type == ContentType.Mod && !HasModsSupport)
                type = ContentType.ResourcePack;

            var vm = new ContentBrowserViewModel(
                Instance.Version,
                Instance.LoaderType,
                Instance.Path,
                msg => ReportError(msg),
                () => RefreshFileLists(),
                () => HasModsSupport,
                type)
            {
                GetCurseForgeApiKey = () => _host?.LauncherSettingsVm?.CurseForgeApiKey ?? ""
            };

            // Pass selected world for datapacks
            if (!string.IsNullOrWhiteSpace(SelectedWorld))
                vm.SelectedWorld = SelectedWorld;

            _host.NavigateToContentBrowser(vm, Instance, Instance.Name, contentType ?? "Mods", this);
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
            var type = kind switch
            {
                InstanceFileKind.Mod => ContentType.Mod,
                InstanceFileKind.ResourcePack => ContentType.ResourcePack,
                InstanceFileKind.ShaderPack => ContentType.Shader,
                InstanceFileKind.DataPack => ContentType.DataPack,
                _ => ContentType.Mod
            };
            if (type == ContentType.Mod && !HasModsSupport)
                type = ContentType.ResourcePack;

            var vm = new ContentBrowserViewModel(
                Instance.Version,
                Instance.LoaderType,
                Instance.Path,
                msg => ReportError(msg),
                () => RefreshFileLists(),
                () => HasModsSupport,
                type)
            {
                GetCurseForgeApiKey = () => _host?.LauncherSettingsVm?.CurseForgeApiKey ?? ""
            };

            if (!string.IsNullOrWhiteSpace(entry.ModrinthProjectId))
            {
                _ = vm.OpenProjectByIdAsync(entry.ModrinthProjectId);
            }
            else if (!string.IsNullOrWhiteSpace(entry.Title))
            {
                _ = SearchProjectAndOpenAsync(vm, entry.Title);
            }

            _host.NavigateToContentBrowser(vm, Instance, Instance.Name, entry.Title, this);
        }
        catch (Exception ex)
        {
            ReportError($"Failed to open project details: {ex.Message}");
        }
    }

    private async Task SearchProjectAndOpenAsync(ContentBrowserViewModel vm, string query)
    {
        try
        {
            var searchResult = await Services.ModrinthApiService.SearchAsync(query, Instance.Version, Array.Empty<string>(), 0, 1);
            if (searchResult?.Hits.Count > 0)
            {
                var hit = searchResult.Hits[0];
                await vm.OpenProjectByIdAsync(hit.ProjectId);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to search for project: {ex.Message}", ex);
        }
    }

    // ----- Logs -----
    [ObservableProperty]
    private string _logText = L10n.T("logs_empty_hint");

    [ObservableProperty]
    private bool _logHasContent;

    [ObservableProperty]
    private bool _logsFollowOutput = true;

    [ObservableProperty]
    private bool _logsWrapLines;

    [ObservableProperty]
    private bool _logsShowSystemMessages = true;

    [ObservableProperty]
    private bool _logsFullJava;

    partial void OnLogsFollowOutputChanged(bool value) => RefreshLogs();
    partial void OnLogsWrapLinesChanged(bool value) => OnPropertyChanged(nameof(LogTextWrapping));
    partial void OnLogsShowSystemMessagesChanged(bool value) => RefreshLogs();
    partial void OnLogsFullJavaChanged(bool value) => RefreshLogs();

    [ObservableProperty]
    private string _logSearchQuery = "";

    partial void OnLogSearchQueryChanged(string value) => UpdateFilteredLogText();

    [ObservableProperty]
    private string _logFilterLevel = "All";

    partial void OnLogFilterLevelChanged(string value)
    {
        UpdateFilteredLogText();
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterError));
        OnPropertyChanged(nameof(IsFilterWarn));
        OnPropertyChanged(nameof(IsFilterInfo));
    }

    public bool IsFilterAll => LogFilterLevel == "All";
    public bool IsFilterError => LogFilterLevel == "Error";
    public bool IsFilterWarn => LogFilterLevel == "Warn";
    public bool IsFilterInfo => LogFilterLevel == "Info";

    [RelayCommand]
    public void SelectLogFilter(string level)
    {
        LogFilterLevel = level;
    }

    public ObservableCollection<string> LogSources { get; } = new() { "Live Log", "latest.log" };

    [ObservableProperty]
    private string _selectedLogSource = "Live Log";

    partial void OnSelectedLogSourceChanged(string value) => RefreshLogs();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogExpandText))]
    private bool _isLogExpanded;

    public string LogExpandText => IsLogExpanded ? "Collapse" : "Expand";

    [RelayCommand]
    public void ToggleLogExpand()
    {
        IsLogExpanded = !IsLogExpanded;
    }

    private string _cachedFilteredLogText = "";
    public string FilteredLogText => _cachedFilteredLogText;

    private void UpdateFilteredLogText()
    {
        if (string.IsNullOrEmpty(LogText))
        {
            _cachedFilteredLogText = "";
        }
        else if (LogFilterLevel == "All" && string.IsNullOrWhiteSpace(LogSearchQuery))
        {
            _cachedFilteredLogText = LogText;
        }
        else
        {
            var lines = LogText.Split('\n');
            var query = LogSearchQuery?.Trim();
            var filtered = lines.Where(line =>
            {
                if (!string.IsNullOrEmpty(query) && !line.Contains(query, StringComparison.OrdinalIgnoreCase))
                    return false;

                if (LogFilterLevel == "Error")
                    return line.Contains("[ERROR]", StringComparison.OrdinalIgnoreCase) ||
                           line.Contains("FATAL", StringComparison.OrdinalIgnoreCase) ||
                           line.Contains("Exception", StringComparison.OrdinalIgnoreCase);

                if (LogFilterLevel == "Warn")
                    return line.Contains("[WARN", StringComparison.OrdinalIgnoreCase) ||
                           line.Contains("Warning", StringComparison.OrdinalIgnoreCase);

                if (LogFilterLevel == "Info")
                    return line.Contains("[INFO", StringComparison.OrdinalIgnoreCase);

                return true;
            });

            _cachedFilteredLogText = string.Join('\n', filtered);
        }
        OnPropertyChanged(nameof(FilteredLogText));
    }

    public Avalonia.Media.TextWrapping LogTextWrapping =>
        LogsWrapLines ? Avalonia.Media.TextWrapping.Wrap : Avalonia.Media.TextWrapping.NoWrap;

    private string LogFilePath =>
        Path.Combine(ZenithPaths.AppDataDir, "logs", $"instance_{Instance.Id}.log");

    private DateTime _lastLogModifiedUtc;
    private long _lastLogLength;
    private bool _isRefreshingLogs;

    private async void RefreshLogs()
    {
        if (SelectedTab != "Logs" || _isRefreshingLogs) return;

        var isLive = SelectedLogSource == "Live Log";
        if (isLive && !Instance.HasLaunchedInCurrentSession && !Instance.IsRunning)
        {
            LogText = string.Empty;
            LogHasContent = false;
            _lastLogLength = 0;
            _lastLogModifiedUtc = default;
            UpdateFilteredLogText();
            return;
        }

        var path = isLive
            ? LogFilePath
            : Path.Combine(Instance.Path, "logs", "latest.log");

        if (!File.Exists(path))
        {
            LogText = string.Empty;
            LogHasContent = false;
            _lastLogLength = 0;
            _lastLogModifiedUtc = default;
            UpdateFilteredLogText();
            return;
        }

        try
        {
            var info = new FileInfo(path);
            var modUtc = info.LastWriteTimeUtc;
            var len = info.Length;
            if (modUtc == _lastLogModifiedUtc && len == _lastLogLength && LogHasContent)
            {
                return;
            }

            _isRefreshingLogs = true;
            _lastLogModifiedUtc = modUtc;
            _lastLogLength = len;

            bool showSys = LogsShowSystemMessages;
            bool fullJava = LogsFullJava && isLive;
            string instPath = Instance.Path;

            var (text, hasContent) = await Task.Run(() =>
            {
                var sb = new StringBuilder();
                try
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (fs.Length > 96 * 1024)
                    {
                        fs.Seek(fs.Length - 96 * 1024, SeekOrigin.Begin);
                    }
                    using var reader = new StreamReader(fs, Encoding.UTF8);
                    if (fs.Position > 0)
                    {
                        reader.ReadLine(); // discard partial line
                    }
                    var lines = new List<string>();
                    string? l;
                    while ((l = reader.ReadLine()) != null)
                    {
                        if (!showSys && IsSystemMessage(l)) continue;
                        lines.Add(l);
                    }

                    if (lines.Count > 0)
                    {
                        const int maxDisplayLines = 300;
                        var tail = lines.Skip(Math.Max(0, lines.Count - maxDisplayLines));
                        foreach (var line in tail) sb.AppendLine(line);
                    }
                }
                catch { }

                if (fullJava)
                {
                    AppendGameJavaLogs(sb, instPath);
                }

                var res = sb.ToString().TrimEnd('\r', '\n');
                return (res, res.Length > 0);
            });

            LogText = text;
            LogHasContent = hasContent;
            UpdateFilteredLogText();
        }
        catch { }
        finally
        {
            _isRefreshingLogs = false;
        }
    }

    [RelayCommand]
    private void OpenLogFile()
    {
        try
        {
            var latestLog = Path.Combine(Instance.Path, "logs", "latest.log");
            var liveLog = LogFilePath;
            var target = File.Exists(latestLog) ? latestLog : (File.Exists(liveLog) ? liveLog : null);
            if (target != null)
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            else
            {
                var baseDir = FolderOpener.ResolveInstanceFolderPath(Instance);
                if (!string.IsNullOrWhiteSpace(baseDir))
                    FolderOpener.EnsureAndOpen(Path.Combine(baseDir, "logs"));
            }
        }
        catch { }
    }

    private static bool IsSystemMessage(string line)
    {
        if (string.IsNullOrEmpty(line)) return false;
        return line.StartsWith("--- ", StringComparison.Ordinal) ||
               line.StartsWith("[DEBUG]", StringComparison.Ordinal) ||
               line.StartsWith("[ERROR]", StringComparison.Ordinal) ||
               line.StartsWith("[FATAL]", StringComparison.Ordinal) ||
               line.StartsWith("[CRITICAL", StringComparison.Ordinal);
    }

    private static void AppendGameJavaLogs(StringBuilder sb, string instancePath)
    {
        var logFiles = new[] { Path.Combine(instancePath, "logs", "latest.log"), Path.Combine(instancePath, "logs", "debug.log") };
        foreach (var path in logFiles)
        {
            if (!File.Exists(path)) continue;
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length > 64 * 1024)
                {
                    fs.Seek(fs.Length - 64 * 1024, SeekOrigin.Begin);
                }
                using var reader = new StreamReader(fs, Encoding.UTF8);
                if (fs.Position > 0)
                {
                    reader.ReadLine(); // discard partial line
                }
                var allLines = new List<string>();
                string? line;
                while ((line = reader.ReadLine()) != null)
                    allLines.Add(line);

                if (allLines.Count == 0) continue;

                var fileName = Path.GetFileName(path);
                sb.AppendLine();
                sb.AppendLine($"----- {fileName} (latest {Math.Min(150, allLines.Count)} lines) -----");
                var tail = allLines.Skip(Math.Max(0, allLines.Count - 150));
                foreach (var l in tail)
                    sb.AppendLine(l);
                break;
            }
            catch { }
        }
    }

    [RelayCommand]
    private async Task CopyLogsAsync()
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } window })
        {
            var clipboard = Avalonia.Controls.TopLevel.GetTopLevel(window)?.Clipboard;
            if (clipboard != null)
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.CreateText(LogText));
                await clipboard.SetDataAsync(transfer);
            }
        }
    }

    // ----- File lists (unified content management) -----
    public FileListViewModel ModList { get; }
    public FileListViewModel ResourcePackList { get; }
    public FileListViewModel ShaderList { get; }
    public FileListViewModel WorldList { get; }
    public FileListViewModel ScreenshotList { get; }
    public ObservableCollection<InstanceFileEntry> Servers { get; } = new();

    [ObservableProperty]
    private string _modAuditMessage = "";

    /// <summary>Scans mods/ for duplicate mod ids (the classic no-start cause).</summary>
    public ObservableCollection<DuplicateConflictGroup> DuplicateConflicts { get; } = new();

    [ObservableProperty]
    private bool _isConflictDialogOpen;

    [RelayCommand]
    public void CloseConflictDialog() => IsConflictDialogOpen = false;

    /// <summary>Scans mods/ for duplicate mod ids (the classic no-start cause).</summary>
    [RelayCommand]
    public async Task AuditModsAsync()
    {
        ModAuditMessage = "";
        await CheckDuplicatesAsync(showModalIfFound: true);
        if (DuplicateConflicts.Count == 0)
        {
            ModAuditMessage = Services.L10n.T("mods_audit_ok");
        }
        else
        {
            ModAuditMessage = string.Format(Services.L10n.T("mods_audit_found"), DuplicateConflicts.Count);
        }
    }

    public async Task CheckDuplicatesAsync(bool showModalIfFound = true)
    {
        var dir = Path.Combine(Instance.Path, "mods");
        var conflicts = await Task.Run(() => Services.ModConflictAudit.AnalyzeDirectory(dir));
        DuplicateConflicts.Clear();
        if (conflicts.Count == 0)
        {
            IsConflictDialogOpen = false;
            return;
        }

        foreach (var c in conflicts)
        {
            var fileItems = c.Files.Select(f =>
            {
                var full = Path.Combine(dir, f);
                return new DuplicateModFileItem(full, OnDeleteDuplicateFile);
            }).ToList();
            DuplicateConflicts.Add(new DuplicateConflictGroup(c.ModId, c.Hint, fileItems));
        }

        if (showModalIfFound && DuplicateConflicts.Count > 0)
        {
            IsConflictDialogOpen = true;
        }
    }

    private void OnDeleteDuplicateFile(DuplicateModFileItem item)
    {
        try
        {
            if (File.Exists(item.FullPath))
                File.Delete(item.FullPath);

            foreach (var grp in DuplicateConflicts.ToList())
            {
                grp.Files.Remove(item);
                if (grp.Files.Count <= 1)
                    DuplicateConflicts.Remove(grp);
            }

            if (DuplicateConflicts.Count == 0)
                IsConflictDialogOpen = false;

            _ = ModList.RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportError("Failed to delete file: " + ex.Message);
        }
    }

    // Data Packs (per-world)
    public ObservableCollection<string> AvailableWorlds { get; } = new();
    public ObservableCollection<InstanceFileEntry> AvailableWorldEntries { get; } = new();
    public ObservableCollection<InstanceFileEntry> DataPacks { get; } = new();

    public bool HasNoWorlds => AvailableWorldEntries.Count == 0;
    public bool HasNoSelectedWorld => AvailableWorldEntries.Count > 0 && string.IsNullOrWhiteSpace(SelectedWorld);
    public bool HasEmptyDataPacks => !string.IsNullOrWhiteSpace(SelectedWorld) && DataPacks.Count == 0;
    public bool HasDataPacks => !string.IsNullOrWhiteSpace(SelectedWorld) && DataPacks.Count > 0;

    private void NotifyDataPackStates()
    {
        OnPropertyChanged(nameof(HasNoWorlds));
        OnPropertyChanged(nameof(HasNoSelectedWorld));
        OnPropertyChanged(nameof(HasEmptyDataPacks));
        OnPropertyChanged(nameof(HasDataPacks));
    }

    [ObservableProperty]
    private string _selectedWorld = "";

    [ObservableProperty]
    private InstanceFileEntry? _selectedWorldEntry;

    partial void OnSelectedWorldChanged(string value)
    {
        var matching = AvailableWorldEntries.FirstOrDefault(w => string.Equals(w.Name, value, StringComparison.OrdinalIgnoreCase));
        if (!ReferenceEquals(SelectedWorldEntry, matching))
            SelectedWorldEntry = matching;
        RefreshDataPacks();
        NotifyDataPackStates();
    }

    partial void OnSelectedWorldEntryChanged(InstanceFileEntry? value)
    {
        var nextFolder = value?.Name ?? "";
        if (!string.Equals(SelectedWorld, nextFolder, StringComparison.Ordinal))
            SelectedWorld = nextFolder;
    }

    [RelayCommand]
    private void SelectWorld(string? world)
    {
        if (!string.IsNullOrWhiteSpace(world))
            SelectedWorld = world;
    }

    [RelayCommand]
    private void SelectWorldEntry(InstanceFileEntry? entry)
    {
        if (entry != null)
            SelectedWorld = entry.Name;
    }

    [RelayCommand]
    private void SelectLogSource(string? source)
    {
        if (!string.IsNullOrWhiteSpace(source))
            SelectedLogSource = source;
    }

    [RelayCommand]
    private void ClearLogSearch() => LogSearchQuery = string.Empty;

    // ----- Launch / download progress (mirrored from MainWindow host) -----
    public double LaunchProgress => _host.LaunchProgress;
    public string CurrentDownloadFile => _host.CurrentDownloadFile;
    public bool IsLaunching => _host.IsLaunching;
    public bool IsDownloading => _host.IsDownloading;
    public string DownloadStatus =>
        string.IsNullOrEmpty(CurrentDownloadFile) ? "Launching..." : $"Downloading: {CurrentDownloadFile}";

    private void ReportError(string message) => _host.StatusText = message;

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

    private void RefreshAvailableWorlds()
    {
        var saves = Path.Combine(Instance.Path, "saves");
        var worldEntries = new List<InstanceFileEntry>();
        if (Directory.Exists(saves))
        {
            foreach (var dir in Directory.GetDirectories(saves))
            {
                var levelDat = Path.Combine(dir, "level.dat");
                var dpDir = Path.Combine(dir, "datapacks");
                if (!File.Exists(levelDat) && !Directory.Exists(dpDir))
                    continue;

                var entry = new InstanceFileEntry
                {
                    Name = Path.GetFileName(dir),
                    FullPath = dir,
                    IsDirectory = true,
                    IsEnabled = true,
                    Kind = InstanceFileKind.World,
                    Title = Path.GetFileName(dir),
                    ModifiedAt = SafeGetWriteTime(levelDat, dir)
                };
                try { ContentMetadataReader.Enrich(entry); } catch { }
                worldEntries.Add(entry);
            }
        }

        worldEntries = worldEntries
            .OrderByDescending(w => w.ModifiedAt)
            .ThenBy(w => w.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var prev = SelectedWorld;
        AvailableWorlds.Clear();
        AvailableWorldEntries.Clear();
        foreach (var w in worldEntries)
        {
            AvailableWorlds.Add(w.Name);
            AvailableWorldEntries.Add(w);
        }

        if (!string.IsNullOrWhiteSpace(prev) && AvailableWorlds.Contains(prev))
            SelectedWorld = prev;
        else if (AvailableWorldEntries.Count > 0)
            SelectedWorld = AvailableWorldEntries[0].Name;
        else
            SelectedWorld = "";

        SelectedWorldEntry = AvailableWorldEntries.FirstOrDefault(w => string.Equals(w.Name, SelectedWorld, StringComparison.OrdinalIgnoreCase));
        NotifyDataPackStates();
    }

    private static DateTime SafeGetWriteTime(string primaryFile, string fallbackDir)
    {
        try
        {
            if (File.Exists(primaryFile)) return File.GetLastWriteTime(primaryFile);
            if (Directory.Exists(fallbackDir)) return Directory.GetLastWriteTime(fallbackDir);
        }
        catch { }
        return DateTime.MinValue;
    }

    private void RefreshDataPacks()
    {
        DataPacks.Clear();
        if (string.IsNullOrWhiteSpace(SelectedWorld)) return;
        var dpFolder = Path.Combine(Instance.Path, "saves", SelectedWorld, "datapacks");
        if (!Directory.Exists(dpFolder)) return;
        try
        {
            foreach (var f in Directory.GetFiles(dpFolder))
            {
                var ext = Path.GetExtension(f);
                var isDisabled = ext.Equals(".disabled", StringComparison.OrdinalIgnoreCase);
                var effectiveExt = Path.GetExtension(isDisabled ? f[..^9] : f);
                if (!effectiveExt.Equals(".zip", StringComparison.OrdinalIgnoreCase))
                    continue;
                var entry = new InstanceFileEntry
                {
                    Name = Path.GetFileName(f),
                    FullPath = f,
                    IsDirectory = false,
                    IsEnabled = !isDisabled,
                    Kind = InstanceFileKind.DataPack,
                    Title = Path.GetFileNameWithoutExtension(isDisabled ? f[..^9] : f),
                    ModifiedAt = File.GetLastWriteTime(f)
                };
                try { ContentMetadataReader.Enrich(entry); } catch { }
                DataPacks.Add(entry);
            }
            foreach (var d in Directory.GetDirectories(dpFolder))
            {
                var entry = new InstanceFileEntry
                {
                    Name = Path.GetFileName(d),
                    FullPath = d,
                    IsDirectory = true,
                    IsEnabled = true,
                    Kind = InstanceFileKind.DataPack,
                    Title = Path.GetFileName(d),
                    ModifiedAt = Directory.GetLastWriteTime(d)
                };
                try { ContentMetadataReader.Enrich(entry); } catch { }
                DataPacks.Add(entry);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to read datapacks", ex);
        }
        finally
        {
            NotifyDataPackStates();
        }
    }

    public void RefreshServers()
    {
        Servers.Clear();
        var file = Path.Combine(Instance.Path, "servers.dat");
        if (!File.Exists(file)) return;

        try
        {
            foreach (var s in ServersDatService.Read(file))
            {
                var entry = new InstanceFileEntry
                {
                    Name = string.IsNullOrWhiteSpace(s.Name) ? s.Ip : s.Name,
                    FullPath = file,
                    IsDirectory = false,
                    IsEnabled = true,
                    Kind = InstanceFileKind.Server,
                    Title = string.IsNullOrWhiteSpace(s.Name) ? s.Ip : s.Name,
                    Subtitle = s.Ip,
                    Meta = s.HideAddress ? "hidden address" : (s.AcceptTextures ? "accepts resource packs" : ""),
                    Description = s.Motd
                };
                if (!string.IsNullOrWhiteSpace(s.Ip)) entry.Subtitle = s.Ip;
                entry.SetPreview(s.IconBytes, 64);
                Servers.Add(entry);
                PingServerEntry(entry, s.Ip);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to read servers.dat", ex);
        }
    }

    /// <summary>Queries the server for its real name / MOTD / player count and patches the card asynchronously.</summary>
    private void PingServerEntry(InstanceFileEntry entry, string host)
    {
        _ = Task.Run(async () =>
        {
            var result = await MinecraftServerPinger.PingAsync(host);
            if (result == null) return;

            var lines = (result.Motd ?? "")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var title = lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));

            void Apply()
            {
                if (!string.IsNullOrWhiteSpace(title)) entry.Title = title;
                if (lines.Length > 1) entry.Description = string.Join('\n', lines.Skip(1));
                if (result.Online > 0 || result.Max > 0)
                    entry.Meta = result.LatencyMs > 0
                        ? $"{result.Online}/{result.Max} online • {result.LatencyMs} ms"
                        : $"{result.Online}/{result.Max} online";
                if (!entry.HasPreview && result.IconBytes is { Length: > 0 })
                    entry.SetPreview(result.IconBytes, 64);
            }

            try { Dispatcher.UIThread.Post(Apply); }
            catch { Apply(); }
        });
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

    [RelayCommand]
    private void OpenServerManager()
    {
        var path = Path.Combine(Instance.Path, "servers.dat");
        var vm = new ServerManagerViewModel(path);
        _host.NavigateToServerManager(vm, Instance, this);
    }

    [RelayCommand]
    private void OpenDataPackFolder()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(SelectedWorld))
            {
                ReportError("Select a world first.");
                return;
            }
            var baseDir = FolderOpener.ResolveInstanceFolderPath(Instance);
            if (string.IsNullOrWhiteSpace(baseDir))
            {
                ReportError("Instance folder path is not set.");
                return;
            }
            var folder = Path.Combine(baseDir, "saves", SelectedWorld, "datapacks");
            FolderOpener.EnsureAndOpen(folder);
        }
        catch (Exception ex)
        {
            ReportError($"Failed to open datapacks folder: {ex.Message}");
        }
    }

    [RelayCommand]
    private void DeleteDataPack(InstanceFileEntry entry)
    {
        if (entry == null) return;
        try
        {
            if (Directory.Exists(entry.FullPath)) Directory.Delete(entry.FullPath, true);
            else if (File.Exists(entry.FullPath)) File.Delete(entry.FullPath);
        }
        catch (Exception ex)
        {
            ReportError($"Failed to delete {entry.Name}: {ex.Message}");
        }
        RefreshDataPacks();
    }

    [RelayCommand]
    private void OpenDataPack(InstanceFileEntry entry)
    {
        if (entry == null || string.IsNullOrEmpty(entry.FullPath)) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = entry.FullPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ReportError($"Failed to open {entry.Name}: {ex.Message}");
        }
    }

    public void ShowDataPackDetails(InstanceFileEntry entry)
    {
        if (entry == null) return;
        OnOpenProjectDetails(entry, InstanceFileKind.DataPack);
    }

    // ===== Worlds Management =====
    [ObservableProperty]
    private bool _isDeleteWorldConfirmOpen;

    [ObservableProperty]
    private InstanceFileEntry? _pendingDeleteWorld;

    public string DeleteWorldName => PendingDeleteWorld?.Title ?? PendingDeleteWorld?.Name ?? "";

    public string DeleteWorldPrompt => string.Format(ZenithLauncher.Services.L10n.T("w_delete_prompt"), DeleteWorldName);

    [ObservableProperty]
    private bool _isEditWorldOpen;

    [ObservableProperty]
    private InstanceFileEntry? _editingWorld;

    [ObservableProperty]
    private string _editingWorldName = "";

    [RelayCommand]
    public void RequestDeleteWorld(InstanceFileEntry? world)
    {
        if (world == null) return;
        PendingDeleteWorld = world;
        OnPropertyChanged(nameof(DeleteWorldName));
        OnPropertyChanged(nameof(DeleteWorldPrompt));
        IsDeleteWorldConfirmOpen = true;
    }

    [RelayCommand]
    public void CancelDeleteWorld()
    {
        PendingDeleteWorld = null;
        IsDeleteWorldConfirmOpen = false;
    }

    [RelayCommand]
    public async Task ConfirmDeleteWorldAsync()
    {
        var world = PendingDeleteWorld;
        IsDeleteWorldConfirmOpen = false;
        PendingDeleteWorld = null;
        if (world == null) return;

        await Task.Run(() =>
        {
            try
            {
                if (Directory.Exists(world.FullPath))
                    Directory.Delete(world.FullPath, true);
            }
            catch (Exception ex)
            {
                LauncherLog.Error($"Failed to delete world '{world.Name}'", ex);
            }
        });

        _ = WorldList.RefreshAsync();
        RefreshAvailableWorlds();
    }

    [RelayCommand]
    public void OpenEditWorldDialog(InstanceFileEntry? world)
    {
        if (world == null) return;
        EditingWorld = world;
        EditingWorldName = world.Title;
        IsEditWorldOpen = true;
    }

    [RelayCommand]
    public void CancelEditWorld()
    {
        EditingWorld = null;
        EditingWorldName = "";
        IsEditWorldOpen = false;
    }

    [RelayCommand]
    public void SaveEditWorld()
    {
        if (EditingWorld == null || string.IsNullOrWhiteSpace(EditingWorldName)) return;
        var newName = EditingWorldName.Trim();
        try
        {
            EditingWorld.Title = newName;
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to rename world '{EditingWorld.Name}'", ex);
        }
        IsEditWorldOpen = false;
        EditingWorld = null;
    }

    [RelayCommand]
    public void OpenWorldFolder(InstanceFileEntry? world)
    {
        if (world == null || string.IsNullOrWhiteSpace(world.FullPath)) return;
        try
        {
            FolderOpener.EnsureAndOpen(world.FullPath);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to open world folder", ex);
        }
    }

    [RelayCommand]
    public async Task CreateWorldShortcutAsync(InstanceFileEntry? world)
    {
        if (world == null) return;
        await _host.CreateDesktopShortcutCommand.ExecuteAsync(Instance);
    }

    private static bool IsModernQuickPlaySupported(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return true;
        var parts = version.Split('.');
        if (int.TryParse(parts[0], out var major))
        {
            if (major >= 2) return true;
            if (major == 1 && parts.Length > 1 && int.TryParse(parts[1], out var minor))
            {
                return minor >= 20;
            }
        }
        return false;
    }

    [RelayCommand]
    public async Task LaunchWorldAsync(InstanceFileEntry? world)
    {
        if (world == null) return;
        SaveSettings();
        var worldFolder = !string.IsNullOrWhiteSpace(world.Name) ? world.Name : world.Title;
        string? quickPlayArg = null;
        if (IsModernQuickPlaySupported(Instance.Version))
        {
            quickPlayArg = $"--quickPlaySingleplayer \"{worldFolder}\"";
        }
        await _host.LaunchSpecificInstanceWithArgsAsync(Instance, quickPlayArg);
    }

    // ===== Servers Management =====
    [ObservableProperty]
    private bool _isDeleteServerConfirmOpen;

    [ObservableProperty]
    private InstanceFileEntry? _pendingDeleteServer;

    public string DeleteServerName => PendingDeleteServer?.Title ?? PendingDeleteServer?.Subtitle ?? "";

    public string DeleteServerPrompt => string.Format(ZenithLauncher.Services.L10n.T("sv_delete_prompt"), DeleteServerName);

    [ObservableProperty]
    private bool _isAddServerOpen;

    [ObservableProperty]
    private string _newServerName = "";

    [ObservableProperty]
    private string _newServerIp = "";

    [RelayCommand]
    public void RequestDeleteServer(InstanceFileEntry? server)
    {
        if (server == null) return;
        PendingDeleteServer = server;
        OnPropertyChanged(nameof(DeleteServerName));
        OnPropertyChanged(nameof(DeleteServerPrompt));
        IsDeleteServerConfirmOpen = true;
    }

    [RelayCommand]
    public void CancelDeleteServer()
    {
        PendingDeleteServer = null;
        IsDeleteServerConfirmOpen = false;
    }

    [RelayCommand]
    public void ConfirmDeleteServer()
    {
        var server = PendingDeleteServer;
        IsDeleteServerConfirmOpen = false;
        PendingDeleteServer = null;
        if (server == null) return;

        var file = Path.Combine(Instance.Path, "servers.dat");
        if (File.Exists(file))
        {
            try
            {
                var existing = ServersDatService.Read(file);
                var toRemove = existing.FirstOrDefault(s => s.Ip == server.Subtitle || s.Name == server.Title);
                if (toRemove != null)
                {
                    existing.Remove(toRemove);
                    ServersDatService.Write(file, existing);
                }
            }
            catch (Exception ex)
            {
                LauncherLog.Error("Failed to delete server from servers.dat", ex);
            }
        }

        RefreshServers();
    }

    [RelayCommand]
    public void OpenAddServerDialog()
    {
        NewServerName = "";
        NewServerIp = "";
        IsAddServerOpen = true;
    }

    [RelayCommand]
    public void CancelAddServer()
    {
        NewServerName = "";
        NewServerIp = "";
        IsAddServerOpen = false;
    }

    [RelayCommand]
    public void SaveAddServer()
    {
        if (string.IsNullOrWhiteSpace(NewServerIp)) return;
        var name = string.IsNullOrWhiteSpace(NewServerName) ? NewServerIp.Trim() : NewServerName.Trim();
        var ip = NewServerIp.Trim();

        var file = Path.Combine(Instance.Path, "servers.dat");
        try
        {
            var list = File.Exists(file) ? ServersDatService.Read(file) : new List<ServerEntry>();
            list.Add(new ServerEntry { Name = name, Ip = ip });
            ServersDatService.Write(file, list);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to add server to servers.dat", ex);
        }

        IsAddServerOpen = false;
        NewServerName = "";
        NewServerIp = "";
        RefreshServers();
    }

    [RelayCommand]
    public async Task LaunchServerAsync(InstanceFileEntry? server)
    {
        if (server == null) return;
        SaveSettings();
        var serverAddress = server.Subtitle ?? server.Title;
        var quickPlayArg = Components.LaunchViewModel.BuildQuickPlayMultiplayerArg(Instance.Version, serverAddress);
        await _host.LaunchSpecificInstanceWithArgsAsync(Instance, quickPlayArg);
    }

    // ----- Settings -----
    public ObservableCollection<string> JavaModes { get; } = new() { "Recommended", "System", "Custom" };

    private bool _javaDirty;
    private bool _jvmArgsDirty;
    private bool _memoryDirty;
    private bool _windowDirty;

    public bool CanResetJava => _javaDirty;
    public bool IsJavaInherited => !_javaDirty;
    public bool CanResetJvmArgs => _jvmArgsDirty;
    public bool IsJvmArgsInherited => !_jvmArgsDirty;
    public bool CanResetMemory => _memoryDirty;
    public bool IsMemoryInherited => !_memoryDirty;
    public bool CanResetWindow => _windowDirty;
    public bool IsWindowInherited => !_windowDirty;

    private void MarkJavaDirty() { _javaDirty = true; NotifyResetState(nameof(CanResetJava), nameof(IsJavaInherited)); }
    private void MarkJvmArgsDirty() { _jvmArgsDirty = true; NotifyResetState(nameof(CanResetJvmArgs), nameof(IsJvmArgsInherited)); }
    private void MarkMemoryDirty() { _memoryDirty = true; NotifyResetState(nameof(CanResetMemory), nameof(IsMemoryInherited)); }
    private void MarkWindowDirty() { _windowDirty = true; NotifyResetState(nameof(CanResetWindow), nameof(IsWindowInherited)); }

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
    }

    [RelayCommand]
    private void ResetJvmArgs()
    {
        _jvmArgsDirty = false;
        JvmArgs = _globalConfig.JvmArgs ?? "";
        ValidateJvmArgs();
        NotifyResetState(nameof(CanResetJvmArgs), nameof(IsJvmArgsInherited));
    }

    [RelayCommand]
    private void ResetMemory()
    {
        _memoryDirty = false;
        RamMb = EffectiveGlobalRamMb(_globalConfig);
        NotifyResetState(nameof(CanResetMemory), nameof(IsMemoryInherited));
    }

    [RelayCommand]
    private void ResetWindow()
    {
        _windowDirty = false;
        GameWidth = _globalConfig.GameWidth > 0 ? _globalConfig.GameWidth : 1280;
        GameHeight = _globalConfig.GameHeight > 0 ? _globalConfig.GameHeight : 720;
        IsFullscreen = _globalConfig.IsFullscreen;
        NotifyResetState(nameof(CanResetWindow), nameof(IsWindowInherited));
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

    private async void SaveSettings()
    {
        try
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

            await _instanceService.SaveInstanceAsync(Instance);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to save instance settings", ex);
        }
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
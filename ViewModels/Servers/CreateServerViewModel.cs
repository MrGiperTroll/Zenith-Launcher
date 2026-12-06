using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

public partial class ServerItemEntry : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private Bitmap? _iconBitmap;
    [ObservableProperty] private bool _hasIcon;
    [ObservableProperty] private string _subtitle = "Local Server";
}

/// <summary>
/// Core coordinator ViewModel for local server creation and management dashboard:
/// lifecycle, server selection, master-detail navigation, rename and delete flows.
/// </summary>
public partial class CreateServerViewModel : ObservableObject, IDisposable
{
    private readonly ServerCreatorService _serverService = new();
    private readonly MainWindowViewModel _host;
    private CancellationTokenSource? _cts;
    private DateTime _serverStartTime;
    private readonly DispatcherTimer _uptimeTimer;

    // Dashboard Mode & Master-Detail State
    [ObservableProperty] private bool _isDashboardMode;
    [ObservableProperty] private bool _isCreatingNewServer;
    [ObservableProperty] private bool _hasExistingServers;
    [ObservableProperty] private string? _selectedServerName;
    [ObservableProperty] private string _propsServerName = "";
    [ObservableProperty] private string _activeServerDirectory = "";
    [ObservableProperty] private int _selectedTab; // 0=Overview, 1=Properties, 2=Plugins, 3=Settings, 4=Players, 5=Files
    [ObservableProperty] private bool _showDeleteServerConfirm;

    // Server Icon state
    [ObservableProperty] private bool _hasServerIcon;
    [ObservableProperty] private Bitmap? _serverIconBitmap;

    public event Action? StateChanged;

    public ObservableCollection<string> ExistingServers { get; } = new();
    public ObservableCollection<ServerItemEntry> ExistingServersList { get; } = new();
    [ObservableProperty] private ServerItemEntry? _selectedServerItem;

    public bool IsOverviewTab => SelectedTab == 0;
    public bool IsPropertiesTab => SelectedTab == 1;
    public bool IsPluginsTab => SelectedTab == 2;
    public bool IsSettingsTab => SelectedTab == 3;
    public bool IsPlayersTab => SelectedTab == 4;
    public bool IsFilesTab => SelectedTab == 5;
    public bool IsConsoleTab => SelectedTab == 6;
    public bool IsWorldTab => SelectedTab == 7;

    partial void OnSelectedTabChanged(int value)
    {
        OnPropertyChanged(nameof(IsOverviewTab));
        OnPropertyChanged(nameof(IsPropertiesTab));
        OnPropertyChanged(nameof(IsPluginsTab));
        OnPropertyChanged(nameof(IsPluginsPanelVisible));
        OnPropertyChanged(nameof(IsSettingsTab));
        OnPropertyChanged(nameof(IsConsoleTab));
        OnPropertyChanged(nameof(IsWorldTab));
        OnPropertyChanged(nameof(IsPlayersTab));
        OnPropertyChanged(nameof(IsFilesTab));
        if (value == 5)
        {
            _ = RefreshFilesAsync();
        }
        else if (value == 6)
        {
            if (string.IsNullOrEmpty(ConsoleLogText))
                _ = LoadLatestLogAsync();
            else
                ConsoleUpdated?.Invoke();
        }
        else if (value == 7)
        {
            _ = RefreshWorldInfoAsync();
        }
        StateChanged?.Invoke();
    }

    partial void OnIsDashboardModeChanged(bool value) => StateChanged?.Invoke();
    partial void OnIsCreatingNewServerChanged(bool value) => StateChanged?.Invoke();

    public CreateServerViewModel(IInstanceService instanceService, MainWindowViewModel host)
    {
        _host = host;
        UpdateAvailableSoftware();
        _selectedSoftware = AvailableSoftware.FirstOrDefault() ?? ServerCreatorService.AvailableSoftware[0];
        _uptimeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _uptimeTimer.Tick += OnUptimeTick;
        _ = InitializeAsync();
    }

    private void OnUptimeTick(object? sender, EventArgs e)
    {
        if (IsServerRunning)
        {
            var span = DateTime.Now - _serverStartTime;
            UptimeText = span.ToString(@"hh\:mm\:ss");
        }
    }

    /// <summary>
    /// Async startup: heavy disk/network work runs off the UI thread so opening
    /// the Servers tab never freezes the interface.
    /// </summary>
    private async Task InitializeAsync()
    {
        PluginsTabTitle = L10n.T("cs_tab_plugins_simple");
        await RefreshExistingServersAsync();
        if (ExistingServers.Count > 0)
        {
            if (string.IsNullOrWhiteSpace(SelectedServerName))
                SelectedServerName = ExistingServers[0];
            IsDashboardMode = true;
            IsCreatingNewServer = false;
        }
        else
        {
            IsDashboardMode = false;
            IsCreatingNewServer = true;
        }
        await LoadVersionsAsync();
    }

    /// <summary>Stops timers and releases bitmaps/process handles held by this VM.</summary>
    public void Dispose() => Teardown();

    public void Teardown()
    {
        try { _uptimeTimer.Stop(); } catch { }
        _uptimeTimer.Tick -= OnUptimeTick;
        try
        {
            _resetCountdownTimer?.Stop();
            if (_resetCountdownTimer != null)
                _resetCountdownTimer.Tick -= OnResetCountdownTick;
        }
        catch { }
        try { _stopTimeoutCts?.Cancel(); _stopTimeoutCts?.Dispose(); } catch { }
        try { _filesCts?.Cancel(); _filesCts?.Dispose(); } catch { }
        try
        {
            foreach (var entry in ExistingServersList)
                entry.IconBitmap?.Dispose();
            ServerIconBitmap?.Dispose();
            ServerIconBitmap = null;
            WorldIconBitmap?.Dispose();
            WorldIconBitmap = null;
        }
        catch { }
    }

    public async Task RefreshExistingServersAsync()
    {
        List<(string Name, byte[]? IconBytes, string Subtitle)> snapshot;
        try
        {
            snapshot = await Task.Run(() =>
            {
                var result = new List<(string, byte[]?, string)>();
                foreach (var s in ServerCreatorService.GetExistingServers())
                {
                    byte[]? bytes = null;
                    var dir = Path.Combine(ServerCreatorService.DefaultServersDirectory, s);
                    try
                    {
                        var iconPath = Path.Combine(dir, "server-icon.png");
                        if (File.Exists(iconPath))
                            bytes = File.ReadAllBytes(iconPath);
                    }
                    catch { }
                    var subtitle = L10n.T("cs_local_server");
                    try
                    {
                        var (version, software) = ServerCreatorService.GetServerIdentity(dir);
                        var soft = ServerCreatorService.NormalizeSoftwareName(software);
                        subtitle = string.IsNullOrWhiteSpace(version) ? soft : $"{soft} {version}";
                    }
                    catch { }
                    result.Add((s, bytes, subtitle));
                }
                return result;
            });
        }
        catch { return; }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            foreach (var entry in ExistingServersList)
                entry.IconBitmap?.Dispose();
            ExistingServers.Clear();
            ExistingServersList.Clear();

            foreach (var (name, bytes, subtitle) in snapshot)
            {
                ExistingServers.Add(name);
                Bitmap? bmp = null;
                if (bytes != null)
                {
                    try
                    {
                        using var ms = new MemoryStream(bytes);
                        bmp = Bitmap.DecodeToWidth(ms, 96, BitmapInterpolationMode.MediumQuality);
                    }
                    catch { }
                }
                ExistingServersList.Add(new ServerItemEntry
                {
                    Name = name,
                    IconBitmap = bmp,
                    HasIcon = bmp != null,
                    Subtitle = subtitle
                });
            }
            HasExistingServers = ExistingServersList.Count > 0;
            if (SelectedServerName != null)
            {
                SelectedServerItem = ExistingServersList.FirstOrDefault(x => x.Name == SelectedServerName);
            }
        });
    }

    [RelayCommand]
    public void RequestDeleteServer()
    {
        ShowDeleteServerConfirm = true;
    }

    [RelayCommand]
    public void CancelDeleteServer()
    {
        ShowDeleteServerConfirm = false;
    }

    [RelayCommand]
    public async Task ConfirmDeleteServer()
    {
        if (string.IsNullOrWhiteSpace(ActiveServerDirectory)) return;
        if (IsServerRunning)
        {
            ShowDeleteServerConfirm = false;
            WorldResetStatusMessage = L10n.T("cs_delete_running");
            return;
        }

        try
        {
            var deletedName = SelectedServerName;
            if (deletedName != null)
            {
                _consoleBuffers.Remove(deletedName);
                if (string.Equals(_consoleOwner, deletedName, StringComparison.OrdinalIgnoreCase))
                    _consoleOwner = null;
            }
            await Task.Run(() => ServerCreatorService.DeleteServer(ActiveServerDirectory));
            ShowDeleteServerConfirm = false;
            await RefreshExistingServersAsync();
            if (ExistingServers.Count > 0)
            {
                SelectedServerName = ExistingServers[0];
                IsCreatingNewServer = false;
                IsDashboardMode = true;
            }
            else
            {
                SelectedServerName = null;
                ActiveServerDirectory = "";
                IsCreatingNewServer = true;
                IsDashboardMode = false;
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to delete server", ex);
        }
    }

    partial void OnSelectedServerNameChanged(string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            ActiveServerDirectory = Path.Combine(ServerCreatorService.DefaultServersDirectory, value);
            _ = LoadServerDetailsAsync();
            SelectedServerItem = ExistingServersList.FirstOrDefault(x => x.Name == value);
        }
        StateChanged?.Invoke();
    }

    partial void OnSelectedServerItemChanged(ServerItemEntry? value)
    {
        if (value != null && value.Name != SelectedServerName)
        {
            SelectedServerName = value.Name;
        }
        // Clicking another server while the creation form is open leaves the
        // form: without this the click only changes the name behind the form
        // and navigation looks blocked.
        if (value != null && IsCreatingNewServer)
        {
            IsCreatingNewServer = false;
            IsDashboardMode = true;
            StateChanged?.Invoke();
        }
    }

    public async Task LoadServerDetailsAsync()
    {
        var dir = ActiveServerDirectory;
        var name = SelectedServerName;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return;

        // Switch isolated console: stash the outgoing buffer, restore the incoming one.
        FlushConsoleBuffer();
        _consoleOwner = name;
        if (!string.IsNullOrWhiteSpace(name) && _consoleBuffers.TryGetValue(name, out var buffered))
            ConsoleLogText = buffered;
        else
            ConsoleLogText = "";

        PropsServerName = name ?? "";

        // server.properties (world-name / world-type / world-seed are intentionally
        // not part of this editor).
        var props = await Task.Run(() => ServerCreatorService.LoadProperties(dir));
        ApplyLoadedProperties(props);

        // Plugins / mods (zip inspection is slow -> background).
        var plugins = await Task.Run(() => ServerCreatorService.GetInstalledPluginsOrMods(dir));
        InstalledPlugins.Clear();
        foreach (var p in plugins)
        {
            InstalledPlugins.Add(p);
        }

        // Load player lists
        OpsList.Clear();
        foreach (var op in ServerCreatorService.LoadPlayerList(dir, "ops.json"))
        {
            OpsList.Add(op);
        }

        WhitelistList.Clear();
        foreach (var w in ServerCreatorService.LoadPlayerList(dir, "whitelist.json"))
        {
            WhitelistList.Add(w);
        }

        BansList.Clear();
        foreach (var b in ServerCreatorService.LoadPlayerList(dir, "banned-players.json"))
        {
            BansList.Add(b);
        }

        var meta = await Task.Run(() =>
        {
            ServerCreatorService.GetServerMetadata(dir, out var soft, out var ramDisplay, out var ramMb, out var javaPath, out var jvmArgs);
            return (soft, ramDisplay, ramMb, javaPath, jvmArgs, version: ServerCreatorService.GetServerVersion(dir));
        });
        ServerSoftwareDisplay = meta.soft;
        ServerAllocatedRamDisplay = meta.ramDisplay;
        ServerMinecraftVersion = meta.version;
        UpdateVersionGatedVisibility();
        UpdatePluginsTabTitle();
        // Set RAM before JVM args: the RAM-changed hook rewrites -Xmx inside the
        // args, and the loaded args assignment right after wins regardless.
        ServerRamMb = meta.ramMb;
        ServerJavaPath = meta.javaPath;
        ServerJvmArgs = ServerPropertiesRules.StripRamFlags(meta.jvmArgs);
        ServerJvmArgs = ServerPropertiesRules.WithRamFlags(ServerJvmArgs, ServerRamMb);
        ServerSettingsStatusMessage = "";
        await RefreshNetworkEndpointsAsync();

        _ = RefreshOnlinePlayersAsync();

        if (IsPathInsideRoot(dir, CurrentBrowsePath) && Directory.Exists(CurrentBrowsePath))
        {
            // stay where the user was inside this server
        }
        else
        {
            CurrentBrowsePath = dir;
        }
        _ = LoadServerIconAsync();
        _ = RefreshWorldInfoAsync();
        if (SelectedTab == 5)
        {
            _ = RefreshFilesAsync();
        }

        ConfigStatusMessage = "";
        ResetWorldConfirmationState();
    }

    [RelayCommand]
    public void SelectTab(string tabIndex)
    {
        if (int.TryParse(tabIndex, out var idx))
        {
            SelectedTab = idx;
        }
    }

    public async Task CommitRenameDirectAsync(string newName)
    {
        if (IsServerRunning) return;
        newName = newName?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(newName) || newName == SelectedServerName)
            return;

        if (ServerCreatorService.RenameServer(SelectedServerName!, newName, out var err))
        {
            FlushConsoleBuffer();
            if (!string.IsNullOrWhiteSpace(SelectedServerName) && _consoleBuffers.TryGetValue(SelectedServerName, out var movedBuf))
            {
                _consoleBuffers.Remove(SelectedServerName);
                _consoleBuffers[newName] = movedBuf;
            }
            _consoleOwner = newName;
            SelectedServerName = newName;
            ActiveServerDirectory = Path.Combine(ServerCreatorService.DefaultServersDirectory, newName);
            await RefreshExistingServersAsync();
            ConfigStatusMessage = L10n.T("cs_renamed_ok");
        }
        else
        {
            ConfigStatusMessage = err ?? L10n.T("cs_rename_failed");
        }
    }

    public bool CommitRenameDirect(string newName)
    {
        // Sync wrapper for code-behind (header textbox): renames now, refreshes async.
        if (IsServerRunning) return false;
        newName = newName?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(newName) || newName == SelectedServerName)
            return false;

        if (ServerCreatorService.RenameServer(SelectedServerName!, newName, out var err))
        {
            FlushConsoleBuffer();
            if (!string.IsNullOrWhiteSpace(SelectedServerName) && _consoleBuffers.TryGetValue(SelectedServerName, out var movedBuf))
            {
                _consoleBuffers.Remove(SelectedServerName);
                _consoleBuffers[newName] = movedBuf;
            }
            _consoleOwner = newName;
            SelectedServerName = newName;
            ActiveServerDirectory = Path.Combine(ServerCreatorService.DefaultServersDirectory, newName);
            _ = RefreshExistingServersAsync();
            ConfigStatusMessage = L10n.T("cs_renamed_ok");
            return true;
        }
        else
        {
            ConfigStatusMessage = err ?? L10n.T("cs_rename_failed");
            return false;
        }
    }

    [RelayCommand]
    public void OpenServerFolder()
    {
        var dir = IsDashboardMode && !string.IsNullOrWhiteSpace(ActiveServerDirectory)
            ? ActiveServerDirectory
            : string.IsNullOrWhiteSpace(CreatedServerDirectory)
                ? ServerCreatorService.DefaultServersDirectory
                : CreatedServerDirectory;

        try
        {
            FolderOpener.EnsureAndOpen(dir);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to open server folder", ex);
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        _cts?.Cancel();
        _host.GoBack();
    }

    // --- Server Icon ---
    [RelayCommand]
    public async Task ChangeServerIconAsync()
    {
        if (string.IsNullOrWhiteSpace(ActiveServerDirectory) || !Directory.Exists(ActiveServerDirectory)) return;
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop ? desktop.MainWindow : null;
        if (topLevel?.StorageProvider == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L10n.T("cs_select_server_icon"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(L10n.T("ft_images"))
                {
                    Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp" }
                }
            }
        });

        if (files.Count > 0)
        {
            try
            {
                var srcPath = files[0].Path.LocalPath;
                var destPath = Path.Combine(ActiveServerDirectory, "server-icon.png");

                // Guard against huge images stalling the UI decoder.
                try
                {
                    if (new FileInfo(srcPath).Length > 8 * 1024 * 1024)
                    {
                        LauncherLog.Warn("Server icon too large, skipped.");
                        return;
                    }
                }
                catch { }

                // Minecraft server strictly requires 64x64 PNG format (avoids Bad PNG Signature error)
                using (var srcFs = File.OpenRead(srcPath))
                using (var srcBmp = Bitmap.DecodeToWidth(srcFs, 128, BitmapInterpolationMode.HighQuality))
                using (var scaled = srcBmp.CreateScaledBitmap(new Avalonia.PixelSize(64, 64), BitmapInterpolationMode.HighQuality))
                {
#pragma warning disable CS0618
                    scaled.Save(destPath);
#pragma warning restore CS0618
                }

                LoadServerIcon();

                var item = ExistingServersList.FirstOrDefault(s => s.Name.Equals(SelectedServerName, StringComparison.OrdinalIgnoreCase));
                if (item != null)
                {
                    var oldIcon = item.IconBitmap;
                    using var stream = File.OpenRead(destPath);
                    item.IconBitmap = Bitmap.DecodeToWidth(stream, 96, BitmapInterpolationMode.MediumQuality);
                    oldIcon?.Dispose();
                    item.HasIcon = true;
                }
            }
            catch (Exception ex)
            {
                LauncherLog.Error("Failed to update server icon", ex);
            }
        }
    }

    public async Task LoadServerIconAsync()
    {
        var dir = ActiveServerDirectory;
        if (string.IsNullOrWhiteSpace(dir)) return;
        byte[]? bytes = null;
        try
        {
            var iconPath = Path.Combine(dir, "server-icon.png");
            if (File.Exists(iconPath))
                bytes = await Task.Run(() => File.ReadAllBytes(iconPath));
        }
        catch { }
        ServerIconBitmap?.Dispose();
        ServerIconBitmap = null;
        HasServerIcon = false;
        if (bytes != null)
        {
            try
            {
                using var ms = new MemoryStream(bytes);
                ServerIconBitmap = Bitmap.DecodeToWidth(ms, 96, BitmapInterpolationMode.MediumQuality);
                HasServerIcon = true;
            }
            catch { }
        }
    }

    public void LoadServerIcon() => _ = LoadServerIconAsync();
}

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// Server creation wizard state, core/version compatibility filtering,
/// loader build loading, and server provisioning command.
/// </summary>
public partial class CreateServerViewModel
{
    // Creation Wizard Fields
    [ObservableProperty] private string _serverName = "My Local Server";
    [ObservableProperty] private string _selectedVersion = "";
    [ObservableProperty] private ServerSoftwareOption _selectedSoftware;
    [ObservableProperty] private string _selectedLoaderBuild = "Latest (Auto)";
    public ObservableCollection<string> AvailableLoaderBuilds { get; } = new();
    public bool IsLoaderBuildVisible => SelectedSoftware != null && (SelectedSoftware.Id == "forge" || SelectedSoftware.Id == "neoforge" || SelectedSoftware.Id == "fabric");

    [ObservableProperty] private int _ramMb = 4096;
    [ObservableProperty] private int _serverPort = 25565;
    [ObservableProperty] private bool _agreeEula;
    [ObservableProperty] private bool _onlineMode = false; // Default: unchecked

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isCreated;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _createdServerDirectory = "";

    // Master versions list for software compatibility filtering
    private readonly List<string> _allMinecraftVersions = new();

    public ObservableCollection<string> AvailableVersions { get; } = new();
    public ObservableCollection<ServerSoftwareOption> AvailableSoftware { get; } = new();

    public bool CanCreate => !IsBusy && !string.IsNullOrWhiteSpace(ServerName) && !string.IsNullOrWhiteSpace(SelectedVersion);

    public void UpdateAvailableSoftware()
    {
        if (AvailableSoftware.Count == 0)
        {
            foreach (var opt in ServerCreatorService.AvailableSoftware)
            {
                AvailableSoftware.Add(opt);
            }
        }

        if (SelectedSoftware == null)
        {
            SelectedSoftware = AvailableSoftware.FirstOrDefault() ?? ServerCreatorService.AvailableSoftware[0];
        }
    }

    private string GenerateUniqueServerName()
    {
        const string baseName = "Server";
        var existing = ExistingServers.ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; ; i++)
        {
            var candidate = $"{baseName} {i}";
            if (!existing.Contains(candidate) && !Directory.Exists(Path.Combine(ServerCreatorService.DefaultServersDirectory, candidate)))
                return candidate;
        }
    }

    [RelayCommand]
    public void StartCreateNewServer()
    {
        IsCreatingNewServer = true;
        ServerName = GenerateUniqueServerName();
        IsCreated = false;
        StatusText = "";
        StateChanged?.Invoke();
    }

    [RelayCommand]
    public void CancelCreateNewServer()
    {
        if (ExistingServers.Count > 0)
        {
            IsCreatingNewServer = false;
            if (string.IsNullOrWhiteSpace(SelectedServerName))
                SelectedServerName = ExistingServers[0];
            IsDashboardMode = true;
            StateChanged?.Invoke();
        }
    }

    private async Task LoadVersionsAsync()
    {
        IsBusy = true;
        StatusText = L10n.T("cs_loading_versions");
        try
        {
            var versions = await _serverService.GetServerVersionsAsync(
                _host.ShowReleases,
                _host.ShowSnapshots,
                _host.ShowBetas,
                _host.ShowAlphas);

            _allMinecraftVersions.Clear();
            _allMinecraftVersions.AddRange(versions);

            PopulateInitialSoftware();
            await UpdateAvailableVersionsForSelectedSoftwareAsync();
            await UpdateLoaderBuildsAsync();
            StatusText = "";
        }
        catch (Exception ex)
        {
            StatusText = string.Format(L10n.T("cs_load_versions_failed"), ex.Message);
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(CanCreate));
        }
    }

    partial void OnServerNameChanged(string value) => OnPropertyChanged(nameof(CanCreate));
    partial void OnSelectedVersionChanged(string value)
    {
        _ = UpdateLoaderBuildsAsync();
        OnPropertyChanged(nameof(CanCreate));
    }
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanCreate));

    [RelayCommand]
    public async Task CreateServerAsync()
    {
        if (!CanCreate) return;
        if (ServerPort < 1 || ServerPort > 65535)
        {
            StatusText = L10n.T("cs_invalid_port");
            return;
        }
        IsBusy = true;
        IsCreated = false;
        ProgressPercent = 0;
        StatusText = L10n.T("cs_creating");
        _cts = new CancellationTokenSource();

        try
        {
            var progress = new Progress<(string Status, double Percent)>(p =>
            {
                StatusText = p.Status;
                ProgressPercent = p.Percent;
            });

            var targetDir = await _serverService.CreateServerAsync(
                ServerName,
                SelectedVersion,
                SelectedSoftware.Id,
                RamMb,
                ServerPort,
                AgreeEula,
                OnlineMode,
                progress,
                _cts.Token,
                SelectedLoaderBuild);

            CreatedServerDirectory = targetDir;
            IsCreated = true;
            StatusText = L10n.T("cs_created_success");

            await RefreshExistingServersAsync();
            SelectedServerName = Path.GetFileName(targetDir);
            IsCreatingNewServer = false;
            IsDashboardMode = true;
        }
        catch (OperationCanceledException)
        {
            StatusText = L10n.T("cs_cancelled");
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to create server", ex);
            StatusText = string.Format(L10n.T("cs_error_fmt"), ex.Message);
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void PopulateInitialSoftware()
    {
        AvailableSoftware.Clear();
        foreach (var opt in ServerCreatorService.AvailableSoftware)
            AvailableSoftware.Add(opt);

        if (SelectedSoftware == null)
            SelectedSoftware = AvailableSoftware.FirstOrDefault() ?? ServerCreatorService.AvailableSoftware[0];
    }

    partial void OnSelectedSoftwareChanged(ServerSoftwareOption value)
    {
        _ = UpdateAvailableVersionsForSelectedSoftwareAsync();
        _ = UpdateLoaderBuildsAsync();
        OnPropertyChanged(nameof(IsLoaderBuildVisible));
        OnPropertyChanged(nameof(CanCreate));
    }

    public async Task UpdateAvailableVersionsForSelectedSoftwareAsync()
    {
        if (SelectedSoftware == null) return;

        // 1. Fast instant display using compatibility heuristic so UI doesn't stutter
        var compat = _allMinecraftVersions.Where(v => ServerCreatorService.IsSoftwareCompatibleWithVersion(SelectedSoftware.Id, v)).ToList();
        if (AvailableVersions.Count == 0 || !AvailableVersions.SequenceEqual(compat))
        {
            AvailableVersions.Clear();
            foreach (var v in compat)
                AvailableVersions.Add(v);

            if (AvailableVersions.Count > 0 && (string.IsNullOrEmpty(SelectedVersion) || !AvailableVersions.Contains(SelectedVersion)))
            {
                SelectedVersion = AvailableVersions[0];
            }
        }

        // 2. Query real official API/manifest for this core (Paper v3, Purpur, Fabric Meta, NeoForge, Forge, etc.)
        try
        {
            var realVersions = await _serverService.GetVersionsForSoftwareAsync(
                SelectedSoftware.Id,
                _host.ShowReleases,
                _host.ShowSnapshots,
                _host.ShowBetas,
                _host.ShowAlphas);

            if (realVersions.Count > 0 && !AvailableVersions.SequenceEqual(realVersions))
            {
                AvailableVersions.Clear();
                foreach (var v in realVersions)
                    AvailableVersions.Add(v);

                if (AvailableVersions.Count > 0 && (string.IsNullOrEmpty(SelectedVersion) || !AvailableVersions.Contains(SelectedVersion)))
                {
                    SelectedVersion = AvailableVersions[0];
                }
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Failed to fetch exact versions for {SelectedSoftware.Id}: {ex.Message}");
        }
        finally
        {
            OnPropertyChanged(nameof(CanCreate));
        }
    }

    public async Task UpdateLoaderBuildsAsync()
    {
        AvailableLoaderBuilds.Clear();
        if (!IsLoaderBuildVisible || string.IsNullOrWhiteSpace(SelectedVersion))
        {
            SelectedLoaderBuild = "Latest (Auto)";
            return;
        }

        AvailableLoaderBuilds.Add("Latest (Auto)");
        try
        {
            var modLoaderService = new ModLoaderService();
            var loaderType = SelectedSoftware.Id switch
            {
                "forge" => "Forge",
                "neoforge" => "NeoForge",
                "fabric" => "Fabric",
                _ => ""
            };
            if (!string.IsNullOrEmpty(loaderType))
            {
                var builds = await modLoaderService.GetLoaderBuildsAsync(SelectedVersion, loaderType);
                foreach (var b in builds.Where(b => !string.IsNullOrWhiteSpace(b) && b != "Latest (Auto)"))
                {
                    AvailableLoaderBuilds.Add(b);
                }
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Failed to load loader builds: {ex.Message}");
        }
        SelectedLoaderBuild = AvailableLoaderBuilds.FirstOrDefault() ?? "Latest (Auto)";
    }
}

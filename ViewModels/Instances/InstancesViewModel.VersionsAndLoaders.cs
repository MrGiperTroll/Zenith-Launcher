using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using CmlLib.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels.Components;

/// <summary>
/// Mojang version catalog loading, version filtering, modloader/build queries,
/// and quick profile creation flow.
/// </summary>
public partial class InstancesViewModel
{
    private readonly List<CachedVersionEntry> _cachedVersions = new();
    private int _loaderBuildsRequestId;

    [ObservableProperty] private string _newInstanceName = string.Empty;
    partial void OnNewInstanceNameChanged(string value)
    {
        IsNewInstanceNameDuplicate = !string.IsNullOrWhiteSpace(value) &&
            _instanceService.GetInstances().Any(i => i.Name.Equals(value.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public ObservableCollection<string> AvailableVersions { get; } = new();

    [ObservableProperty] private string _selectedVersion = "";
    partial void OnSelectedVersionChanged(string value)
    {
        OnPropertyChanged(nameof(CanCreateInstance));
        _ = UpdateAvailableLoadersAsync(value);
    }

    [ObservableProperty] private bool _isNewInstanceNameDuplicate;

    public bool CanCreateInstance => !string.IsNullOrWhiteSpace(SelectedVersion) &&
        (SelectedLoader == "Vanilla" || !string.IsNullOrWhiteSpace(SelectedLoaderBuild));

    public ObservableCollection<string> AvailableLoaders { get; } = new();

    [ObservableProperty] private string _selectedLoader = "Vanilla";
    partial void OnSelectedLoaderChanged(string value)
    {
        _ = UpdateLoaderBuildsAsync();
        OnPropertyChanged(nameof(CanSwapLoader));
    }

    [ObservableProperty] private bool _isLoadingLoaders;

    public ObservableCollection<string> AvailableLoaderBuilds { get; } = new();

    [ObservableProperty] private string _selectedLoaderBuild = string.Empty;
    partial void OnSelectedLoaderBuildChanged(string value)
    {
        OnPropertyChanged(nameof(CanCreateInstance));
    }

    [ObservableProperty] private bool _showLoaderBuilds;
    partial void OnShowLoaderBuildsChanged(bool value)
    {
        OnPropertyChanged(nameof(IsLoaderTypesVisible));
        OnPropertyChanged(nameof(IsLoaderBuildsVisible));
    }

    [ObservableProperty] private string _loaderError = string.Empty;
    [ObservableProperty] private bool _loaderErrorVisible;
    [ObservableProperty] private bool _isVersionPickerOpen;

    public bool IsLoaderTypesVisible => !ShowLoaderBuilds;
    public bool IsLoaderBuildsVisible => ShowLoaderBuilds;
    public bool CanSwapLoader => SelectedLoader != "Vanilla";

    [RelayCommand]
    public void ToggleLoaderBuilds()
    {
        if (!ShowLoaderBuilds)
        {
            if (AvailableLoaderBuilds.Count == 0 && SelectedLoader != "Vanilla")
                _ = UpdateLoaderBuildsAsync();
        }
        ShowLoaderBuilds = !ShowLoaderBuilds;
    }

    public async Task UpdateAvailableLoadersAsync(string version)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var loaders = _modLoaderService.GetSupportedLoaders(version);
            if (!AvailableLoaders.SequenceEqual(loaders))
            {
                AvailableLoaders.Clear();
                foreach (var loader in loaders)
                    AvailableLoaders.Add(loader);
            }

            if (!AvailableLoaders.Contains(SelectedLoader))
                SelectedLoader = AvailableLoaders.FirstOrDefault() ?? "Vanilla";

            OnPropertyChanged(nameof(SelectedLoader));
        });
        await UpdateLoaderBuildsAsync();
    }

    public async Task UpdateLoaderBuildsAsync()
    {
        var requestId = ++_loaderBuildsRequestId;
        var loader = SelectedLoader;
        var version = SelectedVersion;
        AvailableLoaderBuilds.Clear();

        if (string.IsNullOrWhiteSpace(loader) || loader == "Vanilla")
        {
            SelectedLoaderBuild = "";
            OnPropertyChanged(nameof(SelectedLoaderBuild));
            LoaderErrorVisible = false;
            LoaderError = string.Empty;
            return;
        }

        List<string> builds;
        try
        {
            builds = await _modLoaderService.GetLoaderBuildsAsync(version, loader);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to load loader builds", ex);
            builds = new List<string> { "Latest (Auto)" };
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (requestId != _loaderBuildsRequestId) return;
            AvailableLoaderBuilds.Clear();
            foreach (var b in builds)
                AvailableLoaderBuilds.Add(b);

            SelectedLoaderBuild = AvailableLoaderBuilds.FirstOrDefault() ?? "";
            OnPropertyChanged(nameof(SelectedLoaderBuild));
            LoaderErrorVisible = false;
            LoaderError = string.Empty;
        });
    }

    public async Task LoadMojangVersionsAsync()
    {
        var cachePath = Path.Combine(ZenithPaths.AppDataDir, "versions_cache.json");
        if (_cachedVersions.Count == 0 && File.Exists(cachePath))
        {
            try
            {
                var cached = await Task.Run(() =>
                {
                    var json = File.ReadAllText(cachePath);
                    return JsonSerializer.Deserialize(json, LauncherJsonContext.Default.ListCachedVersionEntry);
                }).ConfigureAwait(true);
                if (cached != null)
                {
                    var valid = cached.Where(v => !string.IsNullOrWhiteSpace(v.Name)).ToList();
                    if (valid.Count > 0)
                    {
                        _cachedVersions.AddRange(valid);
                        FilterVersions();
                    }
                }
            }
            catch (Exception ex) { LauncherLog.Error("Failed to read the version cache", ex); }
        }

        try
        {
            var path = new MinecraftPath(ZenithPaths.AppDataDir);
            var launcher = new MinecraftLauncher(path);
            var versions = await LaunchService.WithManifestRetryAsync(() => launcher.GetAllVersionsAsync().AsTask()).ConfigureAwait(false);

            var fresh = new List<CachedVersionEntry>();
            foreach (var v in versions)
            {
                if (ModLoaderService.IsLoaderProfileId(v.Name)) continue;
                fresh.Add(new CachedVersionEntry { Name = v.Name, Type = v.Type ?? "" });
            }

            if (fresh.Count > 0)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    _cachedVersions.Clear();
                    _cachedVersions.AddRange(fresh);
                    FilterVersions();
                    if (!AvailableVersions.Contains(SelectedVersion) && AvailableVersions.Count > 0)
                        SelectedVersion = AvailableVersions.First();
                });
                try
                {
                    var jsonOut = JsonSerializer.Serialize(fresh, LauncherJsonContext.Compact.ListCachedVersionEntry);
                    await File.WriteAllTextAsync(cachePath, jsonOut).ConfigureAwait(false);
                }
                catch (Exception ex) { LauncherLog.Error("Failed to save the version cache", ex); }
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to fetch Mojang version list in background", ex);
            if (_cachedVersions.Count == 0)
            {
                _cachedVersions.Add(new CachedVersionEntry { Name = "1.21.1", Type = "release" });
                _cachedVersions.Add(new CachedVersionEntry { Name = "1.20.4", Type = "release" });
                _cachedVersions.Add(new CachedVersionEntry { Name = "1.20.1", Type = "release" });
                _cachedVersions.Add(new CachedVersionEntry { Name = "1.16.5", Type = "release" });
                _cachedVersions.Add(new CachedVersionEntry { Name = "1.8.9", Type = "release" });
                _cachedVersions.Add(new CachedVersionEntry { Name = "1.7.10", Type = "release" });
                _cachedVersions.Add(new CachedVersionEntry { Name = "1.0", Type = "release" });
                FilterVersions();
            }
        }
        finally
        {
            if (!AvailableVersions.Contains(SelectedVersion) && AvailableVersions.Count > 0)
                SelectedVersion = AvailableVersions.First();
        }
    }

    public void FilterVersions()
    {
        AvailableVersions.Clear();
        foreach (var v in _cachedVersions)
        {
            if (ModLoaderService.IsLoaderProfileId(v.Name)) continue;
            if (v.Type == "release" && ShowReleases)
                AvailableVersions.Add(v.Name);
            else if (v.Type == "snapshot" && ShowSnapshots)
                AvailableVersions.Add(v.Name);
            else if (v.Type == "old_beta" && ShowBetas)
                AvailableVersions.Add(v.Name);
            else if (v.Type == "old_alpha" && ShowAlphas)
                AvailableVersions.Add(v.Name);
        }

        if (AvailableVersions.Count == 0 && _cachedVersions.Count > 0)
        {
            foreach (var v in _cachedVersions)
            {
                if (ModLoaderService.IsLoaderProfileId(v.Name)) continue;
                AvailableVersions.Add(v.Name);
            }
        }
    }

    [RelayCommand]
    public void ToggleVersionPicker() => IsVersionPickerOpen = !IsVersionPickerOpen;

    [RelayCommand]
    public void SelectVersion(string version)
    {
        SelectedVersion = version;
        IsVersionPickerOpen = false;
        _getHost().IsElyByErrorOpen = false;
    }

    [RelayCommand]
    public void ClearVersion()
    {
        SelectedVersion = "";
    }

    [RelayCommand]
    public void OpenNewInstanceDialog()
    {
        _getNavigation().NavigateToCreateProfile();
    }

    [RelayCommand]
    public async Task ConfirmCreateInstanceAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedVersion))
        {
            OnStatusChanged?.Invoke(L10n.T("mw_status_need_version"));
            return;
        }

        var name = NewInstanceName?.Trim();
        if (string.IsNullOrWhiteSpace(name))
            name = L10n.T("ph_default_profile");

        var allNames = _instanceService.GetInstances().Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var finalName = name;
        if (allNames.Contains(finalName))
        {
            int idx = 1;
            while (allNames.Contains($"{finalName}_{idx}"))
                idx++;
            finalName = $"{finalName}_{idx}";
        }

        var inst = await _instanceService.CreateInstanceAsync(finalName, SelectedVersion, SelectedLoader, SelectedLoaderBuild);
        if (inst == null)
        {
            OnStatusChanged?.Invoke(string.Format(L10n.T("mw_status_name_exists"), finalName));
            return;
        }

        _instanceService.SetSelectedInstance(inst.Id);
        CloseDialogsRequested?.Invoke();
        RefreshStateRequested?.Invoke();

        NewInstanceName = "";
        SelectedVersion = "";
        SelectedLoader = "Vanilla";
        SelectedLoaderBuild = "";
        ShowLoaderBuilds = false;
    }
}

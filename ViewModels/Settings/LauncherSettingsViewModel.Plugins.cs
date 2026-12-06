using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels.Pages;

public partial class LauncherSettingsViewModel
{
    [ObservableProperty] private string _pluginSearchQuery = string.Empty;
    [ObservableProperty] private string _selectedPluginFilter = "All";

    private Services.Plugins.PluginManager? _pluginsManager;
    public Services.Plugins.PluginManager? PluginsManager
    {
        get => _pluginsManager;
        set
        {
            if (_pluginsManager == value)
                return;

            if (_pluginsManager != null)
            {
                _pluginsManager.PropertyChanged -= OnPluginsManagerPropertyChanged;
                _pluginsManager.Plugins.CollectionChanged -= OnPluginsCollectionChanged;
                _pluginsManager.PluginFilterStateInvalidated -= OnPluginFilterStateInvalidated;
            }

            if (SetProperty(ref _pluginsManager, value))
            {
                if (_pluginsManager != null)
                {
                    _pluginsManager.PropertyChanged += OnPluginsManagerPropertyChanged;
                    _pluginsManager.Plugins.CollectionChanged += OnPluginsCollectionChanged;
                    _pluginsManager.PluginFilterStateInvalidated += OnPluginFilterStateInvalidated;
                }

                RefreshFilteredPlugins();
                OnPropertyChanged(nameof(Plugins));
                OnPropertyChanged(nameof(HasPlugins));
                OnPropertyChanged(nameof(TotalPluginsCount));
                OnPropertyChanged(nameof(ShowPluginSearchBar));
                OnPropertyChanged(nameof(LoadedPluginsCount));
                OnPropertyChanged(nameof(ShowNoFilteredPlugins));
            }
        }
    }

    public ObservableCollection<Services.Plugins.PluginEntryViewModel>? Plugins => PluginsManager?.Plugins;
    public ObservableCollection<Services.Plugins.PluginEntryViewModel> FilteredPlugins { get; } = new();
    public bool HasPlugins => PluginsManager?.HasPlugins == true;
    public int TotalPluginsCount => PluginsManager?.Plugins.Count ?? 0;
    public bool ShowPluginSearchBar => TotalPluginsCount >= 5;
    public bool HasFilteredPlugins => FilteredPlugins.Count > 0;
    public bool ShowNoFilteredPlugins => HasPlugins && !HasFilteredPlugins;
    public int LoadedPluginsCount => PluginsManager?.LoadedPluginsCount ?? 0;

    public bool IsPluginFilterAll => SelectedPluginFilter == "All";
    public bool IsPluginFilterEnabled => SelectedPluginFilter == "Enabled";

    partial void OnPluginSearchQueryChanged(string value) => RefreshFilteredPlugins();

    partial void OnSelectedPluginFilterChanged(string value)
    {
        OnPropertyChanged(nameof(IsPluginFilterAll));
        OnPropertyChanged(nameof(IsPluginFilterEnabled));
        RefreshFilteredPlugins();
    }

    private void OnPluginsManagerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Services.Plugins.PluginManager.HasPlugins))
        {
            OnPropertyChanged(nameof(HasPlugins));
            OnPropertyChanged(nameof(TotalPluginsCount));
            OnPropertyChanged(nameof(ShowPluginSearchBar));
            OnPropertyChanged(nameof(ShowNoFilteredPlugins));
        }
        else if (e.PropertyName == nameof(Services.Plugins.PluginManager.LoadedPluginsCount))
        {
            OnPropertyChanged(nameof(LoadedPluginsCount));
        }
    }

    private void OnPluginsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        => RefreshFilteredPlugins();

    private void OnPluginFilterStateInvalidated()
        => RefreshFilteredPlugins();

    private void RefreshFilteredPlugins()
    {
        var source = _pluginsManager?.Plugins;
        if ((source?.Count ?? 0) < 5)
        {
            if (!string.IsNullOrEmpty(PluginSearchQuery))
                PluginSearchQuery = string.Empty;
            if (SelectedPluginFilter != "All")
                SelectedPluginFilter = "All";
        }

        if (source == null || source.Count == 0)
        {
            if (FilteredPlugins.Count > 0)
                FilteredPlugins.Clear();
        }
        else
        {
            var desired = source.Where(p => p.MatchesFilter(PluginSearchQuery, SelectedPluginFilter)).ToList();
            // Avoid full reset when identical sequence already matches to preserve UI state and transitions.
            bool same = desired.Count == FilteredPlugins.Count;
            if (same)
            {
                for (int i = 0; i < desired.Count; i++)
                {
                    if (!ReferenceEquals(desired[i], FilteredPlugins[i]))
                    {
                        same = false;
                        break;
                    }
                }
            }

            if (!same)
            {
                FilteredPlugins.Clear();
                foreach (var entry in desired)
                    FilteredPlugins.Add(entry);
            }
        }

        OnPropertyChanged(nameof(TotalPluginsCount));
        OnPropertyChanged(nameof(ShowPluginSearchBar));
        OnPropertyChanged(nameof(HasFilteredPlugins));
        OnPropertyChanged(nameof(ShowNoFilteredPlugins));
    }

    [RelayCommand]
    private void SelectPluginFilter(string? filter)
    {
        SelectedPluginFilter = string.Equals(filter, "Enabled", StringComparison.OrdinalIgnoreCase)
            ? "Enabled"
            : "All";
    }

    [RelayCommand]
    private void ResetPluginFilters()
    {
        PluginSearchQuery = string.Empty;
        SelectedPluginFilter = "All";
    }

    [RelayCommand]
    private void OpenPluginDetails(Services.Plugins.PluginEntryViewModel? plugin)
    {
        if (plugin != null)
            OpenPluginDetailsRequested?.Invoke(plugin);
    }

    [RelayCommand]
    private async Task InstallPluginFromFileAsync()
    {
        if (PluginsManager == null)
            return;

        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (topLevel?.StorageProvider == null)
            return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L10n.T("plugins_pick_file_title"),
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Zenith Plugins (*.js, *.dll)")
                {
                    Patterns = ["*.js", "*.dll"]
                },
                new FilePickerFileType("JavaScript Plugin (*.js)")
                {
                    Patterns = ["*.js"]
                },
                new FilePickerFileType("Managed .NET Plugin (*.dll)")
                {
                    Patterns = ["*.dll"]
                }
            ]
        });

        if (files.Count == 0)
            return;

        var localPaths = files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .ToList();

        if (localPaths.Count > 0)
            await PluginsManager.InstallMultipleFromFilesAsync(localPaths);
    }

    [RelayCommand]
    private void OpenPluginsFolder()
    {
        Services.Plugins.PluginManager.SyncPluginsGuideFile();
        FolderOpener.EnsureAndOpen(ZenithPaths.PluginsDir);
    }

    [RelayCommand]
    private void ReloadPlugins()
    {
        PluginsManager?.ReloadPlugins();
    }
}

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

public partial class CloneProfileViewModel : ObservableObject
{
    private readonly InstanceModel _source;
    private readonly IInstanceService _instanceService;

        [ObservableProperty] private string _profileName;
    [ObservableProperty] private bool _selectAll = true;
    [ObservableProperty] private bool _copyMods = true;
    [ObservableProperty] private bool _copyResourcePacks = true;
    [ObservableProperty] private bool _copyShaderPacks = true;
    [ObservableProperty] private bool _copyConfigs = true;
    [ObservableProperty] private bool _copyOptions = true;
    [ObservableProperty] private bool _copyServers = true;
    [ObservableProperty] private bool _copyWorlds = true;
    [ObservableProperty] private bool _copyDataPacks = true;
    [ObservableProperty] private bool _copyScreenshots = true;
    [ObservableProperty] private bool _copyLogs = true;

    public string SourceTitle => $"{_source.Name} • {_source.LoaderType} • Minecraft {_source.Version}";
    public bool IsNameDuplicate => !string.IsNullOrWhiteSpace(ProfileName)
        && _instanceService.GetInstances().Any(i => i.Name.Equals(ProfileName.Trim(), StringComparison.OrdinalIgnoreCase));
    public bool CanClone => !string.IsNullOrWhiteSpace(ProfileName) && !IsNameDuplicate;

    public event Action<InstanceModel>? Cloned;
    public event Action? RequestClose;

    public CloneProfileViewModel(InstanceModel source, IInstanceService instanceService)
    {
        _source = source;
        _instanceService = instanceService;
        _profileName = $"{source.Name} (Clone)";
    }

    partial void OnProfileNameChanged(string value)
    {
        OnPropertyChanged(nameof(IsNameDuplicate));
        OnPropertyChanged(nameof(CanClone));
    }

    partial void OnSelectAllChanged(bool value) => SetAllComponents(value);

    [RelayCommand]
    private void Cancel() => RequestClose?.Invoke();

        private void SetAllComponents(bool v)
    {
        CopyMods = v;
        CopyResourcePacks = v;
        CopyShaderPacks = v;
        CopyConfigs = v;
        CopyOptions = v;
        CopyServers = v;
        CopyWorlds = v;
        CopyDataPacks = v;
        CopyScreenshots = v;
        CopyLogs = v;
    }

    [RelayCommand]
    private async Task CloneAsync()
    {
        if (!CanClone) return;

        var name = ProfileName.Trim();
        InstanceModel created;
        try
        {
            using var sourceLease = _instanceService.BeginProfileUse(_source, editing: true);
            using var stage = new ProfileStage(name, _source.Version, _source.LoaderType, _source.LoaderVersion);
            created = stage.Profile;
            var selected = (CopyMods, CopyResourcePacks, CopyShaderPacks, CopyConfigs, CopyOptions,
                CopyServers, CopyScreenshots, CopyLogs, CopyDataPacks, CopyWorlds);
            await Task.Run(() =>
            {
                if (!Directory.Exists(_source.Path)) throw new DirectoryNotFoundException(_source.Path);
                if (selected.CopyMods) CopyDir(created, "mods");
                if (selected.CopyResourcePacks) CopyDir(created, "resourcepacks");
                if (selected.CopyShaderPacks) CopyDir(created, "shaderpacks");
                if (selected.CopyConfigs) CopyDir(created, "config");
                if (selected.CopyOptions) CopyFile(created, "options.txt");
                if (selected.CopyServers) CopyFile(created, "servers.dat");
                if (selected.CopyScreenshots) CopyDir(created, "screenshots");
                if (selected.CopyLogs) CopyDir(created, "logs");
                if (selected.CopyDataPacks)
                {
                    var savesSrc = Path.Combine(_source.Path, "saves");
                    if (Directory.Exists(savesSrc))
                        foreach (var world in Directory.GetDirectories(savesSrc))
                            CopyAbsolute(created, Path.Combine(world, "datapacks"));
                    CopyDir(created, "datapacks");
                }
                if (selected.CopyWorlds) CopyDir(created, "saves");

                // Carry over the profile icon when present
                foreach (var iconFile in Directory.GetFiles(_source.Path, "icon.*"))
                {
                    var dest = Path.Combine(created.Path, Path.GetFileName(iconFile));
                    File.Copy(iconFile, dest, true);
                    created.IconPath = dest;
                }
            });
            ZenithLauncher.Services.Instances.InstanceVersionMigrationService.CopyProfileSettings(_source, created);
            stage.Publish(_instanceService, default, _source.Id);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to clone profile '{_source.Name}'", ex);
            return;
        }

        Cloned?.Invoke(created);
        RequestClose?.Invoke();
    }

    private void CopyDir(InstanceModel target, string relativeFolder)
    {
        var src = Path.Combine(_source.Path, relativeFolder);
        if (!Directory.Exists(src)) return;
        CopyTree(src, Path.Combine(target.Path, relativeFolder));
    }

    private void CopyFile(InstanceModel target, string relativeFile)
    {
        var src = Path.Combine(_source.Path, relativeFile);
        if (!File.Exists(src)) return;
        File.Copy(src, Path.Combine(target.Path, relativeFile), true);
    }

    private void CopyAbsolute(InstanceModel target, string absoluteSource)
    {
        if (!Directory.Exists(absoluteSource)) return;
        var rel = Path.GetRelativePath(_source.Path, absoluteSource);
        CopyTree(absoluteSource, Path.Combine(target.Path, rel));
    }

    private static void CopyTree(string sourceDir, string destinationDir)
    {
        var dir = new DirectoryInfo(sourceDir);
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException(sourceDir);

        Directory.CreateDirectory(destinationDir);
        foreach (var file in dir.GetFiles())
            file.CopyTo(Path.Combine(destinationDir, file.Name), true);

        foreach (var subDir in dir.GetDirectories())
            CopyTree(subDir.FullName, Path.Combine(destinationDir, subDir.Name));
    }
}


using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// Two-step Create Profile wizard coordinator: profile identity/validation,
/// step navigation, default RAM setup, and profile creation persistence.
/// </summary>
public partial class CreateProfileViewModel : ObservableObject, IDisposable
{
    private readonly IInstanceService _instanceService;
    private readonly ModLoaderService _modLoaderService;
    private readonly Func<int>? _getDefaultRamMb;
    private readonly (bool Flat, bool Releases, bool Snapshots, bool Betas, bool Alphas) _initialFilters;

    [ObservableProperty] private int _currentStep = 1;
    public bool IsStep1 => CurrentStep == 1;
    public bool IsStep2 => CurrentStep == 2;
    public string StepTitle => CurrentStep switch { 1 => "Information", 2 => "Game Version", _ => "" };

    [ObservableProperty] private string _profileName = "My Minecraft Profile";
    [ObservableProperty] private string _selectedVersion = "";
    [ObservableProperty] private string _selectedLoader = "Vanilla";
    [ObservableProperty] private string _selectedLoaderBuild = "";
    [ObservableProperty] private string _loaderError = "";
    [ObservableProperty] private bool _loaderErrorVisible;
    [ObservableProperty] private bool _isLoadingLoaders;

    public bool CanCreate => !string.IsNullOrWhiteSpace(SelectedVersion) && !IsNameDuplicate && !IsNameInvalid && (SelectedLoader == "Vanilla" || (!IsLoadingLoaders && !string.IsNullOrWhiteSpace(SelectedLoaderBuild) && AvailableLoaderBuilds.Contains(SelectedLoaderBuild)));
    public bool CanNextStep1 => !string.IsNullOrWhiteSpace(ProfileName) && !IsNameDuplicate && !IsNameInvalid;
    public bool CanNextStep2 => !string.IsNullOrWhiteSpace(SelectedVersion);
    public bool IsLoaderTypesVisible => true;
    public bool IsLoaderBuildsVisible => SelectedLoader != "Vanilla";
    public bool CanSwapLoader => false;

    public bool IsNameInvalid
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ProfileName)) return true;
            return ProfileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0;
        }
    }

    public bool IsNameDuplicate
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ProfileName)) return false;
            return _instanceService.GetInstances().Any(i => i.Name.Equals(ProfileName.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }

    public event Action<InstanceModel>? ProfileCreated;
    public event Action? RequestClose;

    public CreateProfileViewModel(IInstanceService instanceService, ModLoaderService modLoaderService,
        bool flatVersionList = false, bool showReleases = true, bool showSnapshots = false,
        bool showBetas = false, bool showAlphas = false,
        Func<int>? getDefaultRamMb = null)
        : this(instanceService, modLoaderService, flatVersionList, showReleases, showSnapshots, showBetas, showAlphas, getDefaultRamMb, true) { }

    internal CreateProfileViewModel(IInstanceService instanceService, ModLoaderService modLoaderService,
        bool flatVersionList, bool showReleases, bool showSnapshots, bool showBetas, bool showAlphas,
        Func<int>? getDefaultRamMb, bool initializeCatalog)
    {
        _instanceService = instanceService;
        _modLoaderService = modLoaderService;
        _useFlatVersionList = flatVersionList;
        _showReleases = showReleases;
        _showSnapshots = showSnapshots;
        _showBetas = showBetas;
        _showAlphas = showAlphas;
        _getDefaultRamMb = getDefaultRamMb;
        _initialFilters = (flatVersionList, showReleases, showSnapshots, showBetas, showAlphas);
        if (_getDefaultRamMb != null)
        {
            var defRam = _getDefaultRamMb();
            if (defRam > 0) SelectedRamMb = defRam;
        }
        ProfileName = GenerateUniqueProfileName();
        // Seed synchronously so the ComboBox has "Vanilla" at binding time and
        // renders it preselected on first open instead of an empty box.
        foreach (var l in _modLoaderService.GetSupportedLoaders(""))
            if (!AvailableLoaders.Contains(l)) AvailableLoaders.Add(l);
        if (initializeCatalog)
        {
            _ = LoadVersionsAsync();
            _ = InitializeLoadersAsync();
        }
        LoadIcons();
        InitializeResolutions();
        InitializeJavaOptions();
        try
        {
            var physMb = (int)(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024));
            if (physMb > 4096) MaxRamMb = physMb;
        }
        catch { }
    }

    [RelayCommand]
    public void GoToStep(string stepStr)
    {
        if (int.TryParse(stepStr, out var s))
        {
            if (s == 1 && CurrentStep == 2)
                CurrentStep = 1;
            else if (s == 2 && CurrentStep == 1 && CanNextStep1)
                CurrentStep = 2;
        }
    }

    private string GenerateUniqueProfileName()
    {
        const string baseName = "My Minecraft Profile";
        var instances = _instanceService.GetInstances().ToList();
        if (!instances.Any(i => i.Name.Equals(baseName, StringComparison.OrdinalIgnoreCase)))
            return baseName;
        for (var n = 1; ; n++)
        {
            var candidate = $"{baseName} {n}";
            if (!instances.Any(i => i.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase)))
                return candidate;
        }
    }

    partial void OnCurrentStepChanged(int value)
    {
        OnPropertyChanged(nameof(IsStep1));
        OnPropertyChanged(nameof(IsStep2));
        OnPropertyChanged(nameof(StepTitle));
    }

    partial void OnProfileNameChanged(string value)
    {
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(CanNextStep1));
        OnPropertyChanged(nameof(IsNameDuplicate));
        OnPropertyChanged(nameof(IsNameInvalid));
    }

    partial void OnSelectedVersionChanged(string value)
    {
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(CanNextStep2));
        InitializeJavaOptions();
        // The loader list is static (every loader is always selectable) - it must NOT
        // be rebuilt here: rebuilding reset the ComboBox selection and visually
        // collapsed/blocked the loader dropdown whenever the user clicked a version.
        _ = UpdateLoaderBuildsAsync();
    }

    partial void OnSelectedLoaderChanged(string value)
    {
        _ = UpdateLoaderBuildsAsync();
        _ = RefreshLoaderGameFilterAsync();
        OnPropertyChanged(nameof(CanSwapLoader));
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(IsLoaderBuildsVisible));
    }

    partial void OnSelectedLoaderBuildChanged(string value) => OnPropertyChanged(nameof(CanCreate));
    partial void OnIsLoadingLoadersChanged(bool value) => OnPropertyChanged(nameof(CanCreate));

    [RelayCommand]
    private void NextStep()
    {
        if (CurrentStep == 1 && !CanNextStep1) return;
        if (CurrentStep < 2) CurrentStep++;
    }

    [RelayCommand]
    private void PreviousStep()
    {
        if (CurrentStep > 1) CurrentStep--;
    }

    public void RefreshDefaultRam(int? explicitRam = null)
    {
        var ram = explicitRam ?? _getDefaultRamMb?.Invoke();
        if (ram.HasValue && ram.Value > 0)
        {
            SelectedRamMb = ram.Value;
        }
    }

    [RelayCommand]
    private void ResetWizard()
    {
        ProfileName = GenerateUniqueProfileName();
        SelectedLoader = "Vanilla";
        UseFlatVersionList = _initialFilters.Flat;
        ShowReleases = _initialFilters.Releases;
        ShowSnapshots = _initialFilters.Snapshots;
        ShowBetas = _initialFilters.Betas;
        ShowAlphas = _initialFilters.Alphas;
        VersionSearchQuery = "";
        BuildVersionGroups();
        SelectedVersion = AvailableVersions.FirstOrDefault() ?? "";
        SelectedRamMb = 4096;
        InitializeResolutions();
        IsFullscreen = false;
        SelectedJavaOption = JavaOptions.FirstOrDefault(o => o.Id == "Recommended");
        SelectedJavaMode = "Recommended";
        CustomJavaPath = "";
        InitializeJavaOptions();
        SelectedIconOption = null;
        IconPreview = null;
        IconPath = "";
        _pickedIconPath = null;
        VersionSearchQuery = "";
        CurrentStep = 1;
        RefreshDefaultRam();
    }

    private static void ParseResolution(string res, out int width, out int height)
    {
        width = 1280;
        height = 720;
        var m = Regex.Match(res, @"^(\d+)x(\d+)");
        if (m.Success && int.TryParse(m.Groups[1].Value, out var w) && int.TryParse(m.Groups[2].Value, out var h))
        {
            width = w;
            height = h;
        }
    }

    [RelayCommand]
    private void Cancel() => RequestClose?.Invoke();

    [RelayCommand]
    private async Task CreateAsync()
    {
        if (!CanCreate) return;
        var name = ProfileName.Trim();
        if (string.IsNullOrWhiteSpace(name)) name = "My Minecraft Profile";
        var ram = SelectedRamMb;
        var fullscreen = IsFullscreen;
        var javaMode = SelectedJavaMode;
        var javaPath = EffectiveJavaPath;
        var iconPath = _pickedIconPath;
        ParseResolution(SelectedResolution, out var w, out var h);
        var inst = await _instanceService.CreateInstanceAsync(name, SelectedVersion, SelectedLoader, SelectedLoaderBuild);
        if (inst != null)
        {
            inst.RamMb = ram;
            inst.GameWidth = w;
            inst.GameHeight = h;
            inst.IsFullscreen = fullscreen;
            inst.JavaMode = javaMode;
            if (javaMode == "Custom" && !string.IsNullOrWhiteSpace(javaPath))
                inst.CustomJavaPath = javaPath;

            if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath))
            {
                var dest = Path.Combine(inst.Path, $"icon{Path.GetExtension(iconPath)}");
                try { File.Copy(iconPath, dest, true); inst.IconPath = dest; }
                catch (Exception ex) { LauncherLog.Error("Failed to persist profile icon", ex); }
            }
            try { await _instanceService.SaveInstanceAsync(inst); }
            catch (OperationCanceledException) { /* The initial profile already exists. */ }
            ProfileCreated?.Invoke(inst);
        }
    }

    public void Dispose()
    {
        try { IconPreview?.Dispose(); } catch { }
        IconPreview = null;
        AvailableIcons.Clear();
        ++_buildsRequestId;
        ++_filterRequestId;
        _cachedVersions.Clear();
    }
}

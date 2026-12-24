using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels.Pages;

public partial class LauncherSettingsViewModel
{
    // --- Background Particles & Dynamic Weather ---
    [ObservableProperty] private string _particleType = "Off";
    [ObservableProperty] private string _particleLeafPalette = "Autumn";
    [ObservableProperty] private string _particleCustomImagePath = string.Empty;
    [ObservableProperty] private int _particleCount = 45;
    [ObservableProperty] private double _particleSpeed = 1.0;
    [ObservableProperty] private double _particleWind = 0.25;
    [ObservableProperty] private double _particleSize = 1.0;
    [ObservableProperty] private double _particleOpacity = 0.65;
    [ObservableProperty] private bool _snowPhysicsEnabled = false;
    [ObservableProperty] private bool _weatherSnowEnabled = true;
    [ObservableProperty] private bool _weatherLeavesEnabled = true;
    [ObservableProperty] private bool _weatherSakuraEnabled = true;
    [ObservableProperty] private bool _snowBottomAccumulationEnabled = false;
    [ObservableProperty] private bool _snowCursorInteractionEnabled = true;
    [ObservableProperty] private bool _snowCursorWakeEnabled = true;
    [ObservableProperty] private bool _snowHoverPopEnabled = true;
    [ObservableProperty] private bool _snowPersistenceEnabled = true;
    [ObservableProperty] private double _snowAccumulationRate = 1.0;
    [ObservableProperty] private double _snowMaxHeight = 24.0;
    [ObservableProperty] private bool _isParticlesDetailsExpanded = false;
    [ObservableProperty] private bool _isSnowPhysicsDetailsExpanded = false;

    public bool AreParticlesEnabled => !string.Equals(ParticleType, "Off", StringComparison.OrdinalIgnoreCase);
    public bool IsDynamicWeatherSupported => IsParticleSnow || IsParticleLeaves || IsParticleSakura;
    public bool IsParticleOff => !AreParticlesEnabled;
    public bool IsParticleSnow => string.Equals(ParticleType, "Snow", StringComparison.OrdinalIgnoreCase);
    public bool IsParticleLeaves => string.Equals(ParticleType, "Leaves", StringComparison.OrdinalIgnoreCase);
    public bool IsParticleSakura => string.Equals(ParticleType, "Sakura", StringComparison.OrdinalIgnoreCase);
    public bool IsParticleCustom => string.Equals(ParticleType, "Custom", StringComparison.OrdinalIgnoreCase);

    public bool IsLeafPaletteSpring => string.Equals(ParticleLeafPalette, "Spring", StringComparison.OrdinalIgnoreCase);
    public bool IsLeafPaletteGolden => string.Equals(ParticleLeafPalette, "Golden", StringComparison.OrdinalIgnoreCase);
    public bool IsLeafPaletteAutumn => string.Equals(ParticleLeafPalette, "Autumn", StringComparison.OrdinalIgnoreCase);
    public bool IsLeafPaletteForest => string.Equals(ParticleLeafPalette, "Forest", StringComparison.OrdinalIgnoreCase);

    public bool HasParticleCustomImage => !string.IsNullOrWhiteSpace(ParticleCustomImagePath);
    public string ParticleCustomImageDisplayName => string.IsNullOrWhiteSpace(ParticleCustomImagePath)
        ? L10n.T("particles_image_none")
        : Path.GetFileName(ParticleCustomImagePath);

    public string ParticleCountText => ParticleCount.ToString("0");
    public string ParticleSpeedText => ParticleSpeed.ToString("0.0x", CultureInfo.InvariantCulture);
    public string ParticleWindText => (ParticleWind >= 0 ? "+" : "") + ParticleWind.ToString("0.0", CultureInfo.InvariantCulture);
    public string ParticleSizeText => ParticleSize.ToString("0.0x", CultureInfo.InvariantCulture);
    public string ParticleOpacityText => $"{Math.Round(ParticleOpacity * 100):0}%";
    public string SnowAccumulationRateText => SnowAccumulationRate.ToString("0.0x", CultureInfo.InvariantCulture);
    public string SnowMaxHeightText => $"{Math.Round(SnowMaxHeight):0} px";

    partial void OnParticleTypeChanged(string value)
    {
        OnPropertyChanged(nameof(AreParticlesEnabled));
        OnPropertyChanged(nameof(IsDynamicWeatherSupported));
        OnPropertyChanged(nameof(IsParticleOff));
        OnPropertyChanged(nameof(IsParticleSnow));
        OnPropertyChanged(nameof(IsParticleLeaves));
        OnPropertyChanged(nameof(IsParticleSakura));
        OnPropertyChanged(nameof(IsParticleCustom));
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnParticleLeafPaletteChanged(string value)
    {
        OnPropertyChanged(nameof(IsLeafPaletteSpring));
        OnPropertyChanged(nameof(IsLeafPaletteGolden));
        OnPropertyChanged(nameof(IsLeafPaletteAutumn));
        OnPropertyChanged(nameof(IsLeafPaletteForest));
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnParticleCustomImagePathChanged(string value)
    {
        OnPropertyChanged(nameof(HasParticleCustomImage));
        OnPropertyChanged(nameof(ParticleCustomImageDisplayName));
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnParticleCountChanged(int value) => OnPropertyChanged(nameof(ParticleCountText));
    partial void OnParticleSpeedChanged(double value) => OnPropertyChanged(nameof(ParticleSpeedText));
    partial void OnParticleWindChanged(double value) => OnPropertyChanged(nameof(ParticleWindText));
    partial void OnParticleSizeChanged(double value) => OnPropertyChanged(nameof(ParticleSizeText));
    partial void OnParticleOpacityChanged(double value) => OnPropertyChanged(nameof(ParticleOpacityText));

    partial void OnSnowPhysicsEnabledChanged(bool value)
    {
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnWeatherSnowEnabledChanged(bool value)
    {
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnWeatherLeavesEnabledChanged(bool value)
    {
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnWeatherSakuraEnabledChanged(bool value)
    {
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    [RelayCommand]
    private void ToggleWeatherSnow() => WeatherSnowEnabled = !WeatherSnowEnabled;

    [RelayCommand]
    private void ToggleWeatherLeaves() => WeatherLeavesEnabled = !WeatherLeavesEnabled;

    [RelayCommand]
    private void ToggleWeatherSakura() => WeatherSakuraEnabled = !WeatherSakuraEnabled;

    partial void OnSnowBottomAccumulationEnabledChanged(bool value)
    {
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnSnowCursorInteractionEnabledChanged(bool value)
    {
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnSnowCursorWakeEnabledChanged(bool value)
    {
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnSnowHoverPopEnabledChanged(bool value)
    {
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnSnowPersistenceEnabledChanged(bool value)
    {
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }

    partial void OnSnowAccumulationRateChanged(double value) => OnPropertyChanged(nameof(SnowAccumulationRateText));

    partial void OnSnowMaxHeightChanged(double value) => OnPropertyChanged(nameof(SnowMaxHeightText));

    [RelayCommand]
    private void ToggleParticlesDetails()
    {
        if (AreParticlesEnabled)
            IsParticlesDetailsExpanded = !IsParticlesDetailsExpanded;
    }

    [RelayCommand]
    private void ToggleSnowPhysicsDetails() => IsSnowPhysicsDetailsExpanded = !IsSnowPhysicsDetailsExpanded;

    [RelayCommand]
    private void ClearSnowAccumulation()
    {
        ClearSnowAccumulationRequested?.Invoke();
    }

    [RelayCommand]
    private void SelectParticleType(string type)
    {
        if (!string.IsNullOrWhiteSpace(type))
            ParticleType = type;
    }

    [RelayCommand]
    private void SelectLeafPalette(string palette)
    {
        if (!string.IsNullOrWhiteSpace(palette))
            ParticleLeafPalette = palette;
    }

    [RelayCommand]
    private async Task PickParticleImageAsync()
    {
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (topLevel?.StorageProvider == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L10n.T("particles_pick_image_title"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Image Files (*.png, *.webp, *.jpg)") { Patterns = new[] { "*.png", "*.webp", "*.jpg", "*.jpeg" } },
                FilePickerFileTypes.All
            }
        });

        if (files.Count > 0)
        {
            ParticleCustomImagePath = files[0].Path.LocalPath;
            ParticleType = "Custom";
        }
    }

    [RelayCommand]
    private void ClearParticleImage()
    {
        ParticleCustomImagePath = string.Empty;
    }

    public void CommitParticleSettings()
    {
        if (!_isLoadingConfig) SaveConfigRequested?.Invoke();
    }
}

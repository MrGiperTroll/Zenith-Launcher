using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

public class JavaModeOption
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Path { get; set; } = "";
    public override string ToString() => DisplayName;
}

/// <summary>
/// Environment configuration (RAM, display resolutions, Java selection)
/// and icon gallery/custom image rendering for the Create Profile wizard.
/// </summary>
public partial class CreateProfileViewModel
{
    private string? _pickedIconPath;

    [ObservableProperty] private Bitmap? _iconPreview;
    [ObservableProperty] private string _iconPath = "";
    [ObservableProperty] private IconOption? _selectedIconOption;
    public ObservableCollection<IconOption> AvailableIcons { get; } = new();

    [ObservableProperty] private int _selectedRamMb = 4096;
    [ObservableProperty] private int _maxRamMb = 16384;
    [ObservableProperty] private string _selectedResolution = "1920x1080";
    [ObservableProperty] private bool _isFullscreen;
    [ObservableProperty] private string _selectedJavaMode = "Recommended";
    [ObservableProperty] private string _customJavaPath = "";
    [ObservableProperty] private string _resolvedJavaPath = "";
    [ObservableProperty] private string _effectiveJavaPath = "";
    [ObservableProperty] private JavaModeOption? _selectedJavaOption;

    public bool IsCustomJavaMode => SelectedJavaMode == "Custom";
    partial void OnSelectedJavaModeChanged(string value) => OnPropertyChanged(nameof(IsCustomJavaMode));

    public ObservableCollection<string> ResolutionOptions { get; } = new();
    public ObservableCollection<JavaModeOption> JavaOptions { get; } = new();

    public ObservableCollection<string> JavaModes { get; } = new()
    {
        "Recommended",
        "System",
        "Custom"
    };

    private void InitializeResolutions()
    {
        ResolutionOptions.Clear();

        var nativeWidth = 1920;
        var nativeHeight = 1080;
        try
        {
            var topLevel = Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d ? d.MainWindow : null;
            var screen = topLevel?.Screens.Primary ?? topLevel?.Screens.All.FirstOrDefault();
            if (screen != null && screen.Bounds.Width > 0 && screen.Bounds.Height > 0)
            {
                nativeWidth = screen.Bounds.Width;
                nativeHeight = screen.Bounds.Height;
            }
        }
        catch { }

        var list = new List<(int Width, int Height)>
        {
            (1024, 768),
            (1280, 720),
            (1280, 800),
            (1366, 768),
            (1440, 900),
            (1280, 1024),
            (1600, 900),
            (1680, 1050),
            (1920, 1080),
            (1920, 1200),
            (2560, 1440),
            (2560, 1600),
            (3840, 2160)
        };

        if (!list.Any(r => r.Width == nativeWidth && r.Height == nativeHeight))
        {
            list.Add((nativeWidth, nativeHeight));
        }

        var sorted = list.OrderByDescending(r => r.Width * r.Height).ThenByDescending(r => r.Width).ToList();
        string? selectedItem = null;
        var currentSuffix = L10n.T("res_current");

        foreach (var (w, h) in sorted)
        {
            if (w == nativeWidth && h == nativeHeight)
            {
                var label = $"{w}x{h} {currentSuffix}".Trim();
                ResolutionOptions.Add(label);
                selectedItem = label;
            }
            else
            {
                ResolutionOptions.Add($"{w}x{h}");
            }
        }

        SelectedResolution = selectedItem ?? ResolutionOptions.FirstOrDefault(r => r.StartsWith("1920x1080")) ?? ResolutionOptions.FirstOrDefault() ?? "1920x1080";
    }

    partial void OnEffectiveJavaPathChanged(string value)
    {
        if (!string.Equals(value, ResolvedJavaPath, StringComparison.Ordinal))
        {
            CustomJavaPath = value;
            ResolvedJavaPath = value;
            if (SelectedJavaMode != "Custom")
            {
                SelectedJavaMode = "Custom";
                SelectedJavaOption = JavaOptions.FirstOrDefault(o => o.Id == "Custom");
            }
        }
    }

    private void InitializeJavaOptions()
    {
        var prevSelectedId = SelectedJavaOption?.Id ?? SelectedJavaMode;
        JavaOptions.Clear();
        var recMajor = JavaVersionHelper.InferRequiredJavaMajor(SelectedVersion ?? "1.21.4");
        var recPath = JavaVersionHelper.FindJavaForVersion(recMajor) ?? JavaVersionHelper.FindSystemJavaPath() ?? "";
        var sysPath = JavaVersionHelper.FindSystemJavaPath() ?? "";
        var sysMajor = JavaVersionHelper.GetJavaMajor(sysPath);

        var recOption = new JavaModeOption
        {
            Id = "Recommended",
            DisplayName = string.Format(L10n.T("java_mode_rec_fmt"), recMajor),
            Path = recPath
        };

        var sysOption = new JavaModeOption
        {
            Id = "System",
            DisplayName = string.Format(L10n.T("java_mode_sys_fmt"), sysMajor),
            Path = sysPath
        };

        var customOption = new JavaModeOption
        {
            Id = "Custom",
            DisplayName = L10n.T("java_mode_custom"),
            Path = !string.IsNullOrWhiteSpace(CustomJavaPath) ? CustomJavaPath : sysPath
        };

        JavaOptions.Add(recOption);
        JavaOptions.Add(sysOption);
        JavaOptions.Add(customOption);

        var matched = JavaOptions.FirstOrDefault(o => o.Id == prevSelectedId) ?? recOption;
        SelectedJavaOption = matched;
        SelectedJavaMode = matched.Id;
        ResolvedJavaPath = matched.Id == "Custom" ? (string.IsNullOrWhiteSpace(CustomJavaPath) ? sysPath : CustomJavaPath) : matched.Path;
        EffectiveJavaPath = ResolvedJavaPath;
    }

    partial void OnSelectedJavaOptionChanged(JavaModeOption? value)
    {
        if (value == null) return;
        SelectedJavaMode = value.Id;
        ResolvedJavaPath = value.Id == "Custom" ? (!string.IsNullOrWhiteSpace(CustomJavaPath) ? CustomJavaPath : value.Path) : value.Path;
        EffectiveJavaPath = ResolvedJavaPath;
        OnPropertyChanged(nameof(IsCustomJavaMode));
    }

    partial void OnCustomJavaPathChanged(string value)
    {
        if (SelectedJavaMode == "Custom")
        {
            ResolvedJavaPath = value;
            EffectiveJavaPath = value;
        }
    }

    [RelayCommand]
    private async Task PickCustomJavaAsync()
    {
        var topLevel = Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d ? d.MainWindow : null;
        if (topLevel?.StorageProvider == null) return;
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L10n.T("dlg_select_java"),
            AllowMultiple = false
        });
        if (files.Count > 0)
        {
            var chosen = files[0].Path.LocalPath;
            CustomJavaPath = chosen;
            ResolvedJavaPath = chosen;
            EffectiveJavaPath = chosen;
            SelectedJavaMode = "Custom";
            SelectedJavaOption = JavaOptions.FirstOrDefault(o => o.Id == "Custom");
        }
    }

    private void LoadIcons()
    {
        AvailableIcons.Clear();
        foreach (var icon in IconGalleryService.GetAllIcons())
            AvailableIcons.Add(icon);
    }

    [RelayCommand]
    private void SelectIcon(IconOption? icon)
    {
        if (icon == null) return;
        SelectedIconOption = icon;
        if (!string.IsNullOrWhiteSpace(icon.FilePath) && File.Exists(icon.FilePath))
        {
            _pickedIconPath = icon.FilePath;
            IconPath = icon.FilePath;
            try { var old = IconPreview; IconPreview = DecodePreviewBitmap(icon.FilePath); old?.Dispose(); } catch { }
        }
        else if (!string.IsNullOrWhiteSpace(icon.GeometryData))
        {
            try
            {
                var bmp = RenderIconToBitmap(icon.GeometryData, icon.Color, 128);
                var tmp = Path.Combine(Path.GetTempPath(), $"zenith_icon_{Guid.NewGuid():N}.png");
#pragma warning disable CS0618 // Bitmap.Save(string) is obsolete in Avalonia 12 but still works
                bmp.Save(tmp);
#pragma warning restore CS0618
                _pickedIconPath = tmp;
                IconPath = tmp;
                IconPreview?.Dispose();
                IconPreview = bmp;
            }
            catch { }
        }
    }

    [RelayCommand]
    private async Task PickCustomIconAsync()
    {
        var topLevel = Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d ? d.MainWindow : null;
        if (topLevel?.StorageProvider == null) return;
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L10n.T("dlg_select_icon"),
            AllowMultiple = false,
            FileTypeFilter = new[] { FilePickerFileTypes.ImageAll }
        });
        if (files.Count > 0)
        {
            var src = files[0].Path.LocalPath;
            var ext = Path.GetExtension(src).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp"))
            {
                // Invalid type
                return;
            }
            var info = new FileInfo(src);
            if (info.Length > 5 * 1024 * 1024)
            {
                // Too large
                return;
            }
            var dest = IconGalleryService.SaveCustomIcon(src);
            var newIcon = new IconOption { Name = Path.GetFileNameWithoutExtension(dest), Category = "Custom", FilePath = dest, IsCustom = true };
            AvailableIcons.Add(newIcon);
            SelectedIconOption = newIcon;
            _pickedIconPath = dest;
            IconPath = dest;
            try { var old = IconPreview; IconPreview = DecodePreviewBitmap(dest); old?.Dispose(); } catch { }
        }
    }

    [RelayCommand]
    private void ResetIcon()
    {
        SelectedIconOption = null;
        var old = IconPreview;
        IconPreview = null;
        try { old?.Dispose(); } catch { }
        IconPath = "";
        _pickedIconPath = null;
    }

    private static Bitmap DecodePreviewBitmap(string path)
    {
        using var fs = File.OpenRead(path);
        return Bitmap.DecodeToWidth(fs, 128, BitmapInterpolationMode.MediumQuality);
    }

    private static Bitmap RenderIconToBitmap(string geometryData, string colorHex, int size)
    {
        var geometry = Geometry.Parse(geometryData);
        var bgColor = Color.Parse(colorHex);
        var pixelSize = new PixelSize(size, size);
        var dpi = new Vector(96, 96);
        var rtb = new RenderTargetBitmap(pixelSize, dpi);
        using (var ctx = rtb.CreateDrawingContext())
        {
            ctx.FillRectangle(new SolidColorBrush(bgColor), new Rect(0, 0, size, size));
            var bounds = geometry.Bounds;
            if (bounds.Width > 0 && bounds.Height > 0)
            {
                var scale = Math.Min((size * 0.55) / bounds.Width, (size * 0.55) / bounds.Height);
                var tx = (size - bounds.Width * scale) / 2 - bounds.X * scale;
                var ty = (size - bounds.Height * scale) / 2 - bounds.Y * scale;
                var transform = new Matrix(scale, 0, 0, scale, tx, ty);
                using (ctx.PushTransform(transform))
                {
                    ctx.DrawGeometry(Brushes.White, null, geometry);
                }
            }
        }
        return rtb;
    }

    [RelayCommand]
    private void SelectPresetIcon(IconOption option)
    {
        SelectedIconOption = option;
        if (option.IsCustom && !string.IsNullOrEmpty(option.FilePath) && File.Exists(option.FilePath))
        {
            _pickedIconPath = option.FilePath;
            IconPath = option.FilePath;
            try { var old = IconPreview; IconPreview = DecodePreviewBitmap(option.FilePath); old?.Dispose(); } catch { }
        }
        else if (!string.IsNullOrEmpty(option.GeometryData))
        {
            try
            {
                var bmp = RenderIconToBitmap(option.GeometryData, option.Color, 128);
                var cacheDir = Path.Combine(ZenithPaths.AppDataDir, "temp_icons");
                Directory.CreateDirectory(cacheDir);
                var safeName = Regex.Replace(option.Name, @"[^\w]", "_");
                var outPath = Path.Combine(cacheDir, $"{safeName}.png");
                using (var fs = File.Create(outPath)) bmp.Save(fs, PngBitmapEncoderOptions.Default);
                _pickedIconPath = outPath;
                IconPath = outPath;
                IconPreview?.Dispose();
                IconPreview = bmp;
            }
            catch (Exception ex)
            {
                LauncherLog.Error("Failed to select preset icon", ex);
            }
        }
    }
}

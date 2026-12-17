using System;
using System.IO;
using Avalonia.Media.Imaging;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using ZenithLauncher.Models.Catalog;
using ZenithLauncher.Services;

namespace ZenithLauncher.Models;

public enum InstanceFileKind
{
    Generic,
    Mod,
    ResourcePack,
    ShaderPack,
    World,
    Screenshot,
    Server,
    DataPack
}

public partial class InstanceFileEntry : ObservableObject, IDisposable
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    private string _name = "";

    public string FullPath { get; set; } = "";
    public bool IsDirectory { get; init; }
    public DateTime ModifiedAt { get; init; } = DateTime.MinValue;
    public long FileSize { get; init; } = -1;
    public InstanceFileKind Kind { get; set; } = InstanceFileKind.Generic;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    private bool _isEnabled = true;

    // Rich card metadata (populated by ContentMetadataReader / servers reader)
    [ObservableProperty]
    private string _title = "";

    [ObservableProperty]
    private string _subtitle = "";

    [ObservableProperty]
    private string _meta = "";

    [ObservableProperty]
    private string _description = "";

    [ObservableProperty]
    private string _modrinthProjectId = "";

    [JsonIgnore]
    [ObservableProperty]
    private byte[]? _previewBytes;

    // Owned by the entry: decoded in FileListViewModel's background scan, not a UI converter.
    [JsonIgnore]
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    private Bitmap? _screenshotPreview;

    [JsonIgnore]
    public bool HasPreview => ScreenshotPreview != null || PreviewBytes is { Length: > 0 };

    [JsonIgnore]
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    [NotifyPropertyChangedFor(nameof(LatestVersionText))]
    [NotifyPropertyChangedFor(nameof(UpdateTooltip))]
    private ContentUpdateCandidate? _availableUpdate;

    [JsonIgnore]
    public bool HasUpdate => AvailableUpdate != null;

    [JsonIgnore]
    public string? LatestVersionText => AvailableUpdate?.LatestVersionNumber;

    [JsonIgnore]
    public string UpdateTooltip => AvailableUpdate == null
        ? string.Empty
        : string.Format(L10n.T("fl_update_single_tip"), AvailableUpdate.LatestVersionNumber);

    [JsonIgnore]
    [ObservableProperty]
    private bool _isUpdating;

    public string DisplayName =>
        IsEnabled ? (IsDirectory ? Name.TrimEnd(Path.DirectorySeparatorChar) : Name)
                  : (Path.GetExtension(Name).Equals(".disabled", StringComparison.OrdinalIgnoreCase)
                      ? Name[..^9]
                      : Name + " (disabled)");

    public string GameModeDisplay
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Meta)) return "Survival mode";
            if (Meta.Contains("Creative", StringComparison.OrdinalIgnoreCase)) return "Creative mode";
            if (Meta.Contains("Survival", StringComparison.OrdinalIgnoreCase)) return "Survival mode";
            if (Meta.Contains("Hardcore", StringComparison.OrdinalIgnoreCase)) return "Hardcore mode";
            if (Meta.Contains("Adventure", StringComparison.OrdinalIgnoreCase)) return "Adventure mode";
            if (Meta.Contains("Spectator", StringComparison.OrdinalIgnoreCase)) return "Spectator mode";
            return $"{Meta} mode";
        }
    }

    public string RelativeTimeDisplay
    {
        get
        {
            DateTime dt = DateTime.MinValue;
            if (!string.IsNullOrWhiteSpace(Subtitle) && DateTime.TryParse(Subtitle, out var parsed))
                dt = parsed;
            else if (ModifiedAt != DateTime.MinValue)
                dt = ModifiedAt;

            if (dt == DateTime.MinValue) return "Recently";
            var diff = DateTime.Now - dt;
            if (diff.TotalSeconds < 0) return "Just now";
            if (diff.TotalMinutes < 1) return "Just now";
            if (diff.TotalHours < 1) return $"{(int)diff.TotalMinutes}m ago";
            if (diff.TotalHours < 24) return $"{(int)diff.TotalHours}h ago";
            if (diff.TotalDays < 2) return "Yesterday";
            if (diff.TotalDays < 30) return $"{(int)diff.TotalDays} days ago";
            if (diff.TotalDays < 365) return $"{(int)(diff.TotalDays / 30)} mo. ago";
            return $"{(int)(diff.TotalDays / 365)} y. ago";
        }
    }

    public void SetPreviewFromFile(string filePath, int decodeWidth = 640)
    {
        if (Kind == InstanceFileKind.Screenshot)
        {
            var previous = ScreenshotPreview;
            ScreenshotPreview = null;
            previous?.Dispose();
            PreviewBytes = null;
            if (IsDirectory || string.IsNullOrWhiteSpace(filePath)) return;
            try
            {
                using var source = new MemoryStream(File.ReadAllBytes(filePath));
                ScreenshotPreview = Bitmap.DecodeToWidth(source, 360, BitmapInterpolationMode.HighQuality);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // Missing, unreadable or invalid images retain the gallery's existing placeholder.
            }
            OnPropertyChanged(nameof(HasPreview));
            return;
        }
        if (string.IsNullOrWhiteSpace(filePath) || IsDirectory || !File.Exists(filePath))
        {
            PreviewBytes = null;
            OnPropertyChanged(nameof(HasPreview));
            return;
        }

        try
        {
            using var stream = File.OpenRead(filePath);
            using var codec = SkiaSharp.SKCodec.Create(stream);
            if (codec != null)
            {
                int targetW = Math.Clamp(decodeWidth, 32, 800);
                int targetH = Math.Max(1, (int)((double)codec.Info.Height * targetW / Math.Max(1, codec.Info.Width)));
                var info = new SkiaSharp.SKImageInfo(targetW, targetH, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
                using var skBmp = new SkiaSharp.SKBitmap(info);
                var opts = new SkiaSharp.SKCodecOptions(0);
                if (codec.GetPixels(info, skBmp.GetPixels(), opts) == SkiaSharp.SKCodecResult.Success)
                {
                    using var img = SkiaSharp.SKImage.FromBitmap(skBmp);
                    using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 88);
                    PreviewBytes = data.ToArray();
                    OnPropertyChanged(nameof(HasPreview));
                    return;
                }
            }
        }
        catch { }

        PreviewBytes = null;
        OnPropertyChanged(nameof(HasPreview));
    }

    public void SetPreview(byte[]? bytes, int decodeWidth = 64, bool allowDirectory = false)
    {
        if (bytes is { Length: > 0 } && (!IsDirectory || allowDirectory))
        {
            if (bytes.Length > 65536)
            {
                try
                {
                    using var stream = new MemoryStream(bytes);
                    using var codec = SkiaSharp.SKCodec.Create(stream);
                    if (codec != null)
                    {
                        int targetW = Math.Clamp(decodeWidth, 32, 800);
                        int targetH = Math.Max(1, (int)((double)codec.Info.Height * targetW / Math.Max(1, codec.Info.Width)));
                        var info = new SkiaSharp.SKImageInfo(targetW, targetH, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
                        using var skBmp = new SkiaSharp.SKBitmap(info);
                        var opts = new SkiaSharp.SKCodecOptions(0);
                        if (codec.GetPixels(info, skBmp.GetPixels(), opts) == SkiaSharp.SKCodecResult.Success)
                        {
                            using var img = SkiaSharp.SKImage.FromBitmap(skBmp);
                            using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 95);
                            PreviewBytes = data.ToArray();
                        }
                        else
                        {
                            PreviewBytes = bytes;
                        }
                    }
                    else
                    {
                        PreviewBytes = bytes;
                    }
                }
                catch
                {
                    PreviewBytes = bytes;
                }
            }
            else
            {
                PreviewBytes = bytes;
            }
        }
        else
        {
            PreviewBytes = null;
        }

        OnPropertyChanged(nameof(HasPreview));
    }

    public void Dispose()
    {
        var preview = ScreenshotPreview;
        ScreenshotPreview = null;
        preview?.Dispose();
        PreviewBytes = null;
        OnPropertyChanged(nameof(HasPreview));
    }
}
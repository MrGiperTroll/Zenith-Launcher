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

    private const long MaxScreenshotBytes = 32L * 1024 * 1024;
    private const int MaxCodecDimension = 16384;
    private const long MaxCodecPixels = 64L * 1024 * 1024;
    private const int MaxScaledHeight = 2048;
    private volatile bool _disposed;

    private static bool TryComputeScaledTarget(SkiaSharp.SKCodec codec, int decodeWidth, out int targetW, out int targetH)
    {
        targetW = 0;
        targetH = 0;
        int w = codec.Info.Width;
        int h = codec.Info.Height;
        if (w <= 0 || h <= 0 || w > MaxCodecDimension || h > MaxCodecDimension || (long)w * h > MaxCodecPixels)
            return false;

        targetW = Math.Clamp(decodeWidth, 32, 800);
        var scaledH = (double)h * targetW / w;
        if (!double.IsFinite(scaledH) || scaledH <= 0)
            return false;
        targetH = Math.Clamp((int)Math.Round(scaledH), 1, MaxScaledHeight);
        return true;
    }

    private void ReplaceScreenshotPreview(Bitmap? next)
    {
        if (Avalonia.Application.Current != null && !Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_disposed && next != null)
                {
                    next.Dispose();
                    return;
                }
                var previous = ScreenshotPreview;
                ScreenshotPreview = next;
                previous?.Dispose();
                OnPropertyChanged(nameof(HasPreview));
            });
            return;
        }

        var old = ScreenshotPreview;
        ScreenshotPreview = next;
        old?.Dispose();
        OnPropertyChanged(nameof(HasPreview));
    }

    private static byte[]? ReadFileWithLimit(string filePath, long maxBytes)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Length > maxBytes)
            return null;

        using var ms = new MemoryStream((int)Math.Min(fs.Length, 1024 * 1024));
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
                return null;
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static Bitmap? DecodeScreenshot(string filePath)
    {
        try
        {
            var bytes = ReadFileWithLimit(filePath, MaxScreenshotBytes);
            if (bytes == null) return null;
            using var source = new MemoryStream(bytes);
            return Bitmap.DecodeToWidth(source, 360, BitmapInterpolationMode.HighQuality);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Missing, unreadable or invalid images retain the gallery placeholder.
            return null;
        }
    }

    // The scanner owns this new entry exclusively until RefreshAsync publishes its list.
    // A dispatcher post here would race the continuation that displays the entry.
    internal void InitializeScreenshotPreview()
    {
        if (!_disposed && !IsDirectory && ScreenshotPreview == null)
            ScreenshotPreview = DecodeScreenshot(FullPath);
    }

    public void SetPreviewFromFile(string filePath, int decodeWidth = 640)
    {
        if (Kind == InstanceFileKind.Screenshot)
        {
            PreviewBytes = null;
            ReplaceScreenshotPreview(IsDirectory || string.IsNullOrWhiteSpace(filePath) ? null : DecodeScreenshot(filePath));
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
            if (codec != null && TryComputeScaledTarget(codec, decodeWidth, out var targetW, out var targetH))
            {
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
                    if (codec != null && TryComputeScaledTarget(codec, decodeWidth, out var targetW, out var targetH))
                    {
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
                        PreviewBytes = null;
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
        _disposed = true;
        ReplaceScreenshotPreview(null);
        PreviewBytes = null;
        OnPropertyChanged(nameof(HasPreview));
    }
}
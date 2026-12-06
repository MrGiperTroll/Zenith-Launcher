using System;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using ZenithLauncher.Controls.Markdown;

namespace ZenithLauncher.Common.Utils;

public partial class MarkdownSocialButton : ObservableObject, IDisposable
{
    public string LinkUrl { get; init; } = "";
    public string ImageUrl { get; init; } = "";
    public string Alt { get; init; } = "";

    private volatile bool _disposed;

    [ObservableProperty]
    private Bitmap? _iconBitmap;

    public bool HasIconBitmap => IconBitmap != null;

    public void LoadIcon()
    {
        if (_disposed || string.IsNullOrWhiteSpace(ImageUrl) || IconBitmap != null) return;
        MarkdownImageHelper.LoadBitmapAsync(
            ImageUrl,
            () => _disposed,
            ms => Bitmap.DecodeToWidth(ms, 96, BitmapInterpolationMode.MediumQuality),
            bmp =>
            {
                var old = IconBitmap;
                IconBitmap = bmp;
                try { old?.Dispose(); } catch { }
                OnPropertyChanged(nameof(HasIconBitmap));
            });
    }

    public void Dispose()
    {
        _disposed = true;
        try { IconBitmap?.Dispose(); } catch { }
        IconBitmap = null;
    }
}

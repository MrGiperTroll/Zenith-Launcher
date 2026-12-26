using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using SkiaSharp;

namespace ZenithLauncher.Models;

public partial class ModrinthGalleryItem : ObservableObject, IDisposable
{
    public string Url { get; init; } = "";
    public bool Featured { get; init; }
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";

    public string DisplayTitle => !string.IsNullOrWhiteSpace(Title) ? Title : (!string.IsNullOrWhiteSpace(Description) ? Description : "");
    public bool HasDisplayTitle => !string.IsNullOrWhiteSpace(DisplayTitle);
    public DateTime Created { get; init; }
    public string CreatedDisplay => Created == default ? "" : Created.ToString("MMMM dd, yyyy", CultureInfo.InvariantCulture);

    [ObservableProperty]
    private Bitmap? _image;
    public bool HasImage => Image != null;

    private static readonly SemaphoreSlim GalleryLoadGate = new(3, 3);
    private CancellationTokenSource? _animCts;
    private readonly List<Bitmap> _allFrames = new();
    private volatile bool _disposed;
    private int _loadStarted;

    public void LoadImage()
    {
        if (_disposed || string.IsNullOrWhiteSpace(Url) || Image != null) return;
        if (Interlocked.Exchange(ref _loadStarted, 1) != 0) return;
        Task.Run(async () =>
        {
            await GalleryLoadGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed) return;
                var bytes = await Services.ModrinthApiService.GetIconAsync(Url).ConfigureAwait(false);
                if (_disposed) return;
                if (bytes is not { Length: > 0 })
                {
                    Interlocked.Exchange(ref _loadStarted, 0);
                    return;
                }

                try
                {
                    using var stream = new MemoryStream(bytes);
                    using var codec = SKCodec.Create(stream);
                    if (codec != null && codec.FrameCount > 1)
                    {
                        int targetW = Math.Clamp(codec.Info.Width, 1, 420);
                        int targetH = Math.Clamp((int)((double)codec.Info.Height * targetW / Math.Max(1, codec.Info.Width)), 1, 2048);
                        var info = new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul);
                        using var skBmp = new SKBitmap(info);
                        var frames = new List<(Bitmap bitmap, int durationMs)>();

                        int maxFrames = 6;
                        int step = Math.Max(1, codec.FrameCount / maxFrames);
                        for (int i = 0; i < codec.FrameCount; i += step)
                        {
                            if (_disposed) break;
                            var opts = new SKCodecOptions(i);
                            if (codec.GetPixels(info, skBmp.GetPixels(), opts) == SKCodecResult.Success)
                            {
                                using var img = SKImage.FromBitmap(skBmp);
                                using var data = img.Encode(SKEncodedImageFormat.Png, 80);
                                using var ms = new MemoryStream();
                                data.SaveTo(ms);
                                ms.Position = 0;
                                var bmp = new Bitmap(ms);
                                int dur = codec.FrameInfo[i].Duration;
                                if (dur <= 15) dur = 80;
                                frames.Add((bmp, dur));
                                lock (_allFrames)
                                {
                                    if (_disposed)
                                    {
                                        try { bmp.Dispose(); } catch { }
                                    }
                                    else
                                    {
                                        _allFrames.Add(bmp);
                                    }
                                }
                            }
                        }

                        if (_disposed)
                        {
                            foreach (var f in frames) { try { f.bitmap.Dispose(); } catch { } }
                            return;
                        }

                        if (frames.Count > 0)
                        {
                            var cts = new CancellationTokenSource();
                            var prevCts = Interlocked.Exchange(ref _animCts, cts);
                            try { prevCts?.Cancel(); prevCts?.Dispose(); } catch { }
                            if (_disposed)
                            {
                                Interlocked.CompareExchange(ref _animCts, null, cts);
                                try { cts.Cancel(); cts.Dispose(); } catch { }
                                foreach (var f in frames) { try { f.bitmap.Dispose(); } catch { } }
                                return;
                            }

                            var animToken = cts.Token;
                            var firstFrame = frames[0].bitmap;
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (_disposed || animToken.IsCancellationRequested || !ReferenceEquals(Volatile.Read(ref _animCts), cts)) return;
                                Image = firstFrame;
                                OnPropertyChanged(nameof(HasImage));
                            });

                            _ = Task.Run(async () =>
                            {
                                int idx = 0;
                                while (!_disposed && !animToken.IsCancellationRequested && ReferenceEquals(Volatile.Read(ref _animCts), cts) && frames.Count > 1)
                                {
                                    try
                                    {
                                        await Task.Delay(frames[idx].durationMs, animToken);
                                        if (_disposed || animToken.IsCancellationRequested || !ReferenceEquals(Volatile.Read(ref _animCts), cts)) break;
                                        idx = (idx + 1) % frames.Count;
                                        var f = frames[idx].bitmap;
                                        Dispatcher.UIThread.Post(() =>
                                        {
                                            if (_disposed || animToken.IsCancellationRequested || !ReferenceEquals(Volatile.Read(ref _animCts), cts)) return;
                                            Image = f;
                                        });
                                    }
                                    catch { break; }
                                }
                            }, animToken);
                            return;
                        }
                    }
                }
                catch { }

                if (_disposed) return;

                try
                {
                    using var ms = new MemoryStream(bytes);
                    var bmp = Bitmap.DecodeToWidth(ms, 720, BitmapInterpolationMode.MediumQuality);
                    if (_disposed)
                    {
                        try { bmp.Dispose(); } catch { }
                        return;
                    }
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_disposed)
                        {
                            try { bmp.Dispose(); } catch { }
                            return;
                        }
                        var old = Image;
                        Image = bmp;
                        if (!ReferenceEquals(old, bmp))
                        {
                            try { old?.Dispose(); } catch { }
                        }
                        OnPropertyChanged(nameof(HasImage));
                    });
                }
                catch { }
            }
            finally
            {
                GalleryLoadGate.Release();
            }
        });
    }

    public void StopAnimation()
    {
        try { Volatile.Read(ref _animCts)?.Cancel(); } catch { }
    }

    public void UnloadImage()
    {
        var prevCts = Interlocked.Exchange(ref _animCts, null);
        try { prevCts?.Cancel(); prevCts?.Dispose(); } catch { }

        void ReleaseBitmaps()
        {
            var currentImage = Image;
            Image = null;
            OnPropertyChanged(nameof(HasImage));
            bool currentWasInFrames = false;
            lock (_allFrames)
            {
                foreach (var f in _allFrames)
                {
                    if (ReferenceEquals(f, currentImage)) currentWasInFrames = true;
                    try { f?.Dispose(); } catch { }
                }
                _allFrames.Clear();
            }
            if (!currentWasInFrames && currentImage != null)
            {
                try { currentImage.Dispose(); } catch { }
            }
            if (!_disposed)
                Interlocked.Exchange(ref _loadStarted, 0);
        }

        if (Dispatcher.UIThread.CheckAccess()) ReleaseBitmaps();
        else Dispatcher.UIThread.Post(ReleaseBitmaps);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var prevCts = Interlocked.Exchange(ref _animCts, null);
        try { prevCts?.Cancel(); prevCts?.Dispose(); } catch { }
        var currentImage = Image;
        Image = null;
        bool currentWasInFrames = false;
        lock (_allFrames)
        {
            foreach (var f in _allFrames)
            {
                if (ReferenceEquals(f, currentImage)) currentWasInFrames = true;
                try { f?.Dispose(); } catch { }
            }
            _allFrames.Clear();
        }
        if (!currentWasInFrames && currentImage != null)
        {
            try { currentImage.Dispose(); } catch { }
        }
    }
}

public partial class ModrinthTeamMember : ObservableObject, IDisposable
{
    public string Id { get; init; } = "";
    public string Username { get; init; } = "";
    public string AvatarUrl { get; init; } = "";
    public string Role { get; init; } = "";
    public bool IsOwner => string.Equals(Role, "Owner", StringComparison.OrdinalIgnoreCase);

    [ObservableProperty]
    private Bitmap? _avatar;
    public bool HasAvatar => Avatar != null;
    private static readonly SemaphoreSlim AvatarLoadGate = new(4, 4);
    private volatile bool _disposed;

    public void LoadAvatar()
    {
        if (_disposed || string.IsNullOrWhiteSpace(AvatarUrl) || Avatar != null) return;
        Task.Run(async () =>
        {
            await AvatarLoadGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed) return;
                var bytes = await Services.ModrinthApiService.GetIconAsync(AvatarUrl).ConfigureAwait(false);
                if (_disposed || bytes is not { Length: > 0 }) return;
                using var ms = new MemoryStream(bytes);
                var bmp = Bitmap.DecodeToWidth(ms, 64);
                if (_disposed)
                {
                    try { bmp.Dispose(); } catch { }
                    return;
                }
                Dispatcher.UIThread.Post(() =>
                {
                    if (_disposed)
                    {
                        try { bmp.Dispose(); } catch { }
                        return;
                    }
                    var old = Avatar;
                    Avatar = bmp;
                    try { old?.Dispose(); } catch { }
                    OnPropertyChanged(nameof(HasAvatar));
                });
            }
            catch { }
            finally
            {
                AvatarLoadGate.Release();
            }
        });
    }

    public void Dispose()
    {
        _disposed = true;
        try { Avatar?.Dispose(); } catch { }
        Avatar = null;
    }
}

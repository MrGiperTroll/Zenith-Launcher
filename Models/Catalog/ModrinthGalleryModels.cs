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
    // Load ownership and displayed frames live on the UI thread. The worker owns decoded
    // frames until the current (not unloaded/replaced) request accepts them.
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _animCts;
    private List<(Bitmap Bitmap, int Duration)>? _allFrames;
    private volatile bool _disposed;

    internal Func<string, Task<byte[]?>>? ImageProviderOverride { get; init; }
    internal bool HasImageRequest => _loadCts != null;

    public void LoadImage()
    {
        if (Dispatcher.UIThread.CheckAccess())
            _ = LoadImageAsync(ImageProviderOverride ?? Services.ModrinthApiService.GetIconAsync);
        else
            Dispatcher.UIThread.Post(LoadImage);
    }

    internal Task LoadImageAsync(Func<string, Task<byte[]?>> getBytes)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed || string.IsNullOrWhiteSpace(Url) || Image != null || _loadCts != null)
            return Task.CompletedTask;

        var request = new CancellationTokenSource();
        _loadCts = request;
        var token = request.Token;
        return Task.Run(async () =>
        {
            bool acquired = false;
            bool retry = false;
            List<(Bitmap Bitmap, int Duration)>? frames = null;
            try
            {
                await GalleryLoadGate.WaitAsync(token).ConfigureAwait(false);
                acquired = true;
                token.ThrowIfCancellationRequested();
                // The service deduplicates network requests. Cancel this consumer's wait
                // rather than cancelling the shared download used by other controls.
                var bytes = await getBytes(Url).WaitAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (bytes is not { Length: > 0 })
                {
                    retry = true;
                    return;
                }

                frames = DecodeFrames(bytes, token);
                token.ThrowIfCancellationRequested();
                if (frames.Count == 0) return;

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_disposed || token.IsCancellationRequested || !ReferenceEquals(_loadCts, request))
                        return;
                    var acceptedFrames = frames;
                    if (acceptedFrames == null) return;
                    _allFrames = acceptedFrames;
                    frames = null;
                    Image = acceptedFrames[0].Bitmap;
                    OnPropertyChanged(nameof(HasImage));
                    if (acceptedFrames.Count > 1 && ReferenceEquals(_loadCts, request) && !_disposed)
                        StartAnimation(acceptedFrames);
                });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch { /* Unsupported/corrupt images stay as placeholders until the next visibility cycle. */ }
            finally
            {
                DisposeFrames(frames);
                if (acquired) GalleryLoadGate.Release();
                if (retry)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (ReferenceEquals(_loadCts, request))
                        {
                            _loadCts = null;
                            request.Dispose();
                        }
                    });
                }
            }
        });
    }

    internal static int GalleryFrameStep(int frameCount) => Math.Max(1, (frameCount - 1) / 6 + 1);

    private static List<(Bitmap Bitmap, int Duration)> DecodeFrames(byte[] bytes, CancellationToken token)
    {
        var frames = new List<(Bitmap Bitmap, int Duration)>();
        try
        {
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
                    int frameCount = codec.FrameCount;
                    var frameInfo = codec.FrameInfo;
                    int step = GalleryFrameStep(frameCount);
                    for (int i = 0; i < frameCount; i += step)
                    {
                        token.ThrowIfCancellationRequested();
                        var opts = new SKCodecOptions(i);
                        if (codec.GetPixels(info, skBmp.GetPixels(), opts) != SKCodecResult.Success) continue;
                        using var img = SKImage.FromBitmap(skBmp);
                        using var data = img.Encode(SKEncodedImageFormat.Png, 80);
                        using var ms = new MemoryStream();
                        data.SaveTo(ms);
                        ms.Position = 0;
                        int dur = frameInfo[i].Duration;
                        var bmp = new Bitmap(ms);
                        frames.Add((bmp, dur <= 15 ? 80 : dur));
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch { /* Unsupported animation: show a still if no frame could be decoded. */ }

            token.ThrowIfCancellationRequested();
            if (frames.Count == 0)
            {
                using var ms = new MemoryStream(bytes);
                frames.Add((Bitmap.DecodeToWidth(ms, 720, BitmapInterpolationMode.MediumQuality), 80));
            }
            return frames;
        }
        catch
        {
            DisposeFrames(frames);
            throw;
        }
    }

    private void StartAnimation(List<(Bitmap Bitmap, int Duration)> frames)
    {
        var cts = new CancellationTokenSource();
        _animCts = cts;
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                int idx = 0;
                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(frames[idx].Duration, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    idx = (idx + 1) % frames.Count;
                    var next = frames[idx].Bitmap;
                    // Await publication to avoid accumulating callbacks on a busy dispatcher.
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (!_disposed && !token.IsCancellationRequested && ReferenceEquals(_animCts, cts))
                            Image = next;
                    });
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch { /* The item may have detached during application shutdown. */ }
        });
    }

    private static void DisposeFrames(List<(Bitmap Bitmap, int Duration)>? frames)
    {
        if (frames == null) return;
        foreach (var frame in frames)
            try { frame.Bitmap.Dispose(); } catch { }
        // An animation may still be observing the immutable list until its token is cancelled.
        // Do not mutate the list.
    }

    private static void CancelRequest(ref CancellationTokenSource? cts)
    {
        var previous = cts;
        cts = null;
        if (previous == null) return;
        try { previous.Cancel(); } catch { } finally { previous.Dispose(); }
    }

    public void StopAnimation()
    {
        if (Dispatcher.UIThread.CheckAccess()) CancelRequest(ref _animCts);
        else Dispatcher.UIThread.Post(StopAnimation);
    }

    public void UnloadImage()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(UnloadImage);
            return;
        }
        CancelRequest(ref _loadCts);
        CancelRequest(ref _animCts);
        var current = Image;
        var frames = _allFrames;
        _allFrames = null;
        Image = null;
        OnPropertyChanged(nameof(HasImage));
        DisposeFrames(frames);
        if (current != null && !(frames?.Exists(f => ReferenceEquals(f.Bitmap, current)) ?? false))
            try { current.Dispose(); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnloadImage();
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

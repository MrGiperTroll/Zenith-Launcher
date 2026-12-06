using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;
using ZenithLauncher.Services;

namespace ZenithLauncher.Controls.Markdown;

internal static class MarkdownImageHelper
{
    public static void LoadBitmapAsync(
        string? url,
        Func<bool> isDisposed,
        Func<MemoryStream, Bitmap?> decodeBitmap,
        Action<Bitmap?> assignOnUiThread)
    {
        if (isDisposed() || string.IsNullOrWhiteSpace(url)) return;
        Task.Run(async () =>
        {
            try
            {
                var bytes = await ModrinthApiService.GetIconAsync(url);
                if (isDisposed() || bytes is not { Length: > 0 }) return;
                using var ms = new MemoryStream(bytes);
                var bmp = decodeBitmap(ms);
                if (bmp == null) return;
                if (isDisposed())
                {
                    try { bmp.Dispose(); } catch { }
                    return;
                }
                Dispatcher.UIThread.Post(() =>
                {
                    if (isDisposed())
                    {
                        try { bmp.Dispose(); } catch { }
                        return;
                    }
                    assignOnUiThread(bmp);
                });
            }
            catch { }
        });
    }

    public static Bitmap DecodeMaxWidth720(MemoryStream ms)
    {
        using var codec = SKCodec.Create(ms);
        ms.Position = 0;
        if (codec != null && codec.Info.Width > 720)
            return Bitmap.DecodeToWidth(ms, 720, BitmapInterpolationMode.MediumQuality);
        return new Bitmap(ms);
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace ZenithLauncher.Services.Catalog;

/// <summary>
/// Shared catalog I/O helpers for resilient file downloads, icon/banner caching,
/// path sanitization, safe deletion, and external browser navigation.
/// </summary>
public static class CatalogDownloadHelper
{
    public static IProgress<double> CreateDownloadProgress(string fileName, Action<string> setStatus, CancellationToken token = default)
    {
        int lastPct = -1;
        return new Progress<double>(p =>
        {
            if (token.IsCancellationRequested) return;
            var pct = Math.Clamp((int)(p * 100), 0, 100);
            if (pct == lastPct || (pct < 100 && pct - lastPct < 5)) return;
            lastPct = pct;
            var msg = string.Format(L10n.T("mp_downloading"), $"{fileName} ({pct}%)");
            if (Dispatcher.UIThread.CheckAccess())
            {
                if (!token.IsCancellationRequested)
                    setStatus(msg);
            }
            else
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!token.IsCancellationRequested)
                        setStatus(msg);
                });
            }
        });
    }

    public static async Task<bool> StreamDownloadAsync(
        IReadOnlyList<string> urls,
        string destPath,
        string displayName,
        string? sha256Hex,
        Action<string> setStatus,
        CancellationToken ct,
        int maxRounds = 2)
    {
        try
        {
            await ResilientDownloadService.DownloadFileAsync(
                urls,
                destPath,
                sha256Hex: sha256Hex,
                ct: ct,
                progress: CreateDownloadProgress(displayName, setStatus, ct),
                maxRounds: maxRounds);
            return File.Exists(destPath) && new FileInfo(destPath).Length > 0;
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(destPath + ".part")) File.Delete(destPath + ".part"); } catch { }
            throw;
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Streaming download failed ({displayName})", ex);
            return false;
        }
    }

    public static async Task CacheProjectIconAsync(
        string? iconUrl,
        string projectId,
        string destPath,
        bool includeFileNameKey,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(iconUrl)) return;
        try
        {
            var iconBytes = await ModrinthApiService.GetIconAsync(iconUrl);
            if (iconBytes is not { Length: > 0 }) return;
            var cacheDir = Path.Combine(ZenithPaths.AppDataDir, "cache", "icons");
            Directory.CreateDirectory(cacheDir);
            await File.WriteAllBytesAsync(Path.Combine(cacheDir, Path.GetFileNameWithoutExtension(destPath) + ".png"), iconBytes, ct);
            if (includeFileNameKey)
                await File.WriteAllBytesAsync(Path.Combine(cacheDir, Path.GetFileName(destPath) + ".png"), iconBytes, ct);
            await File.WriteAllBytesAsync(Path.Combine(cacheDir, $"{projectId}.png"), iconBytes, ct);
        }
        catch { }
    }

    public static void LoadHeaderBannerInBackground(
        string? bannerUrl,
        Func<bool> isCancelledOrDisposed,
        Func<bool> isStillCurrentProject,
        Func<Bitmap?> getHeaderImage,
        Action<Bitmap?> setHeaderImage,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(bannerUrl)) return;
        _ = Task.Run(async () =>
        {
            var bytes = await ModrinthApiService.GetIconAsync(bannerUrl);
            if (isCancelledOrDisposed() || bytes is not { Length: > 0 }) return;
            using var ms = new MemoryStream(bytes);
            var bmp = Bitmap.DecodeToWidth(ms, 1200);
            if (isCancelledOrDisposed())
            {
                try { bmp.Dispose(); } catch { }
                return;
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (isCancelledOrDisposed() || !isStillCurrentProject())
                {
                    try { bmp.Dispose(); } catch { }
                    return;
                }
                var old = getHeaderImage();
                setHeaderImage(bmp);
                try { old?.Dispose(); } catch { }
            });
        }, token);
    }

    public static string SanitizeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name;
    }

    public static string SanitizeFolderName(string name, string fallback = "WorldMap")
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(Array.ConvertAll(name.ToCharArray(), c => Array.IndexOf(invalid, c) >= 0 ? '_' : c)).Trim();
        return string.IsNullOrWhiteSpace(clean) ? fallback : clean;
    }

    public static void OpenUrlExternal(string? url, string logContext)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            LauncherLog.Error(logContext, ex);
        }
    }

    public static void SafeDeleteFile(string path)
    {
        try { File.Delete(path); } catch (Exception ex) { LauncherLog.Error($"Failed to delete file {path}", ex); }
    }

    public static void SafeDeleteDir(string path)
    {
        try { Directory.Delete(path, true); } catch (Exception ex) { LauncherLog.Error($"Failed to delete directory {path}", ex); }
    }
}

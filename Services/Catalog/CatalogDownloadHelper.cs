using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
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

    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static async Task CacheProjectIconAsync(
        string? iconUrl,
        string projectId,
        string destPath,
        bool includeFileNameKey,
        CancellationToken ct)
    {
        if (!TryGetSafeExternalHttpUrl(iconUrl, out var safeIconUrl)) return;
        try
        {
            var iconBytes = await ModrinthApiService.GetIconAsync(safeIconUrl);
            if (iconBytes is not { Length: > 0 }) return;
            var cacheDir = Path.GetFullPath(Path.Combine(ZenithPaths.AppDataDir, "cache", "icons"));
            Directory.CreateDirectory(cacheDir);

            await WriteIconCacheEntryAsync(cacheDir, Path.GetFileNameWithoutExtension(destPath) + ".png", iconBytes, ct);
            if (includeFileNameKey)
                await WriteIconCacheEntryAsync(cacheDir, Path.GetFileName(destPath) + ".png", iconBytes, ct);
            await WriteIconCacheEntryAsync(cacheDir, $"{SanitizeCacheKey(projectId)}.png", iconBytes, ct);
        }
        catch { }
    }

    private static string SanitizeCacheKey(string? raw)
    {
        var clean = SanitizeFileName(raw ?? string.Empty).Replace("..", "_").Trim().TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(clean))
            return "icon";
        return WindowsPathSafety.IsWindowsReservedName(clean) ? "_" + clean : clean;
    }

    private static async Task WriteIconCacheEntryAsync(string cacheDir, string rawFileName, byte[] bytes, CancellationToken ct)
    {
        var safeFileName = SanitizeCacheKey(rawFileName);
        if (!safeFileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            safeFileName += ".png";
        var rootWithSep = Path.TrimEndingDirectorySeparator(cacheDir) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(cacheDir, safeFileName));
        if (!fullPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            return;
        if (File.Exists(fullPath) && File.GetAttributes(fullPath).HasFlag(FileAttributes.ReparsePoint))
            return;
        await File.WriteAllBytesAsync(fullPath, bytes, ct);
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
        var leaf = Path.GetFileName((name ?? string.Empty).Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(leaf) || leaf is "." or "..")
            return string.Empty;
        return WindowsPathSafety.SanitizeSegment(leaf, string.Empty);
    }

    public static string SanitizeFolderName(string name, string fallback = "WorldMap") =>
        WindowsPathSafety.SanitizeSegment(name, fallback);

    internal static bool VerifyExpectedDigest(
        string path,
        string? expectedSha512,
        string? expectedSha1,
        string? expectedSha256 = null)
    {
        if (!string.IsNullOrWhiteSpace(expectedSha512))
        {
            var expected = expectedSha512.Trim();
            if (expected.Length != 128 || !expected.All(char.IsAsciiHexDigit))
                return false;
            using var fs = File.OpenRead(path);
            var actual = Convert.ToHexStringLower(SHA512.HashData(fs));
            return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        }
        if (!string.IsNullOrWhiteSpace(expectedSha256))
        {
            var expected = expectedSha256.Trim();
            if (expected.Length != 64 || !expected.All(char.IsAsciiHexDigit))
                return false;
            using var fs = File.OpenRead(path);
            var actual = Convert.ToHexStringLower(SHA256.HashData(fs));
            return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        }
        if (!string.IsNullOrWhiteSpace(expectedSha1))
        {
            var expected = expectedSha1.Trim();
            if (expected.Length != 40 || !expected.All(char.IsAsciiHexDigit))
                return false;
            using var fs = File.OpenRead(path);
            var actual = Convert.ToHexStringLower(SHA1.HashData(fs));
            return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        }
        return true;
    }

    internal static bool IsSafeExternalHttpUrl(string? url) =>
        TryGetSafeExternalHttpUrl(url, out _);

    internal static bool TryGetSafeExternalHttpUrl(string? url, out string safeUrl)
    {
        safeUrl = string.Empty;
        if (string.IsNullOrWhiteSpace(url))
            return false;

        var candidate = url.Trim();
        for (int i = 0; i < 3; i++)
        {
            var decoded = WebUtility.HtmlDecode(candidate);
            if (string.Equals(decoded, candidate, StringComparison.Ordinal))
                break;
            candidate = decoded.Trim();
        }

        if (candidate.Length == 0)
            return false;

        foreach (var ch in candidate)
        {
            if (ch < 0x20 || ch == 0x7F)
                return false;
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
            return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;
        if (uri.IsUnc || !string.IsNullOrEmpty(uri.UserInfo) || string.IsNullOrWhiteSpace(uri.Host))
            return false;

        safeUrl = uri.AbsoluteUri;
        return true;
    }

    public static void OpenUrlExternal(string? url, string logContext)
    {
        if (!TryGetSafeExternalHttpUrl(url, out var safeUrl))
        {
            if (!string.IsNullOrWhiteSpace(url))
                LauncherLog.Warn($"Blocked unsafe external URL ({logContext}).");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = safeUrl,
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

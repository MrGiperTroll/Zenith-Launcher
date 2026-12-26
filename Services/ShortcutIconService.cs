using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services;

/// <summary>
/// Produces real Windows .ico files for profile shortcuts.
/// A desktop shortcut cannot point at a .png, so the profile's custom image is
/// re-encoded and wrapped into the ICO container (PNG payload, supported since Vista).
/// </summary>
public static class ShortcutIconService
{
    public static string ShortcutsIcoDir => Path.Combine(ZenithPaths.AppDataDir, "icons", "shortcuts");

    /// <summary>Returns an .ico path for the instance's custom icon, or null when the
    /// profile has none (the caller then falls back to the launcher's own exe icon).</summary>
    public static string? GetOrCreateInstanceIco(InstanceModel? instance)
    {
        try
        {
            if (instance == null || !WindowsPathSafety.IsValidInstanceId(instance.Id))
            {
                if (instance != null)
                    LauncherLog.Warn($"Refused to create shortcut icon for invalid instance ID '{instance.Id}'.");
                return null;
            }

            var src = instance.IconPath;
            if (string.IsNullOrWhiteSpace(src) || WindowsPathSafety.HasAlternateDataStream(src)) return null;
            var srcInfo = new FileInfo(src);
            if (!srcInfo.Exists) return null;
            if ((srcInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                LauncherLog.Warn($"Refused to build shortcut icon from reparse point '{src}'.");
                return null;
            }
            if (srcInfo.Length > IconGalleryService.MaxIconFileBytes)
            {
                LauncherLog.Warn($"Refused to build shortcut icon exceeding {IconGalleryService.MaxIconFileBytes / (1024 * 1024)} MB from '{src}'.");
                return null;
            }

            Directory.CreateDirectory(ShortcutsIcoDir);
            var dest = Path.Combine(ShortcutsIcoDir, $"{instance.Id}.ico");
            var metaPath = dest + ".key";
            if (!WindowsPathSafety.IsDirectChildOf(dest, ShortcutsIcoDir))
            {
                LauncherLog.Warn($"Refused to write shortcut icon outside shortcuts directory for instance ID '{instance.Id}'.");
                return null;
            }

            var cacheKeyInput = $"{WindowsPathSafety.NormalizeFullPath(srcInfo.FullName)}|{srcInfo.Length}|{srcInfo.LastWriteTimeUtc.Ticks}";
            var cacheKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cacheKeyInput)));

            // Reuse the cached ico only when source path, size, and mtime match.
            if (File.Exists(dest) && File.Exists(metaPath) &&
                string.Equals(File.ReadAllText(metaPath).Trim(), cacheKey, StringComparison.Ordinal))
            {
                return dest;
            }

            byte[] srcBytes;
            using (var srcStream = new FileStream(srcInfo.FullName, FileMode.Open, FileAccess.Read, FileShare.Read))
                srcBytes = InstanceImportService.ReadBoundedStream(srcStream, (int)IconGalleryService.MaxIconFileBytes);

            using var ms = new MemoryStream(srcBytes, writable: false);
            using var bmp = new Bitmap(ms);
            int width = bmp.PixelSize.Width;
            int height = bmp.PixelSize.Height;
            if (width <= 0 || height <= 0) return null;

            var maxSide = Math.Max(width, height);
            Bitmap effective = bmp;
            if (maxSide > 256)
            {
                double scale = 256.0 / maxSide;
                int scaledW = Math.Clamp((int)Math.Round(width * scale), 1, 256);
                int scaledH = Math.Clamp((int)Math.Round(height * scale), 1, 256);
                effective = bmp.CreateScaledBitmap(new PixelSize(scaledW, scaledH));
                width = effective.PixelSize.Width;
                height = effective.PixelSize.Height;
            }
            // In the ICO directory entry, 0 denotes 256 px.
            var widthByte = (byte)(width >= 256 ? 0 : width);
            var heightByte = (byte)(height >= 256 ? 0 : height);

            using var png = new MemoryStream();
            effective.Save(png, PngBitmapEncoderOptions.Default);
            if (!ReferenceEquals(effective, bmp)) effective.Dispose();
            var pngBytes = png.ToArray();

            using var ico = new MemoryStream();
            using (var w = new BinaryWriter(ico))
            {
                w.Write((short)0);     // reserved
                w.Write((short)1);     // type: icon
                w.Write((short)1);     // image count
                w.Write(widthByte);    // width  (0 = 256)
                w.Write(heightByte);   // height (0 = 256)
                w.Write((byte)0);      // palette size
                w.Write((byte)0);      // reserved
                w.Write((short)1);     // color planes
                w.Write((short)32);    // bits per pixel
                w.Write(pngBytes.Length);
                w.Write(22);           // 6-byte header + 16-byte entry
                w.Write(pngBytes);
            }

            var tempPath = $"{dest}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(tempPath, ico.ToArray());
                FileRetry.MoveFile(tempPath, dest, overwrite: true);
                AtomicFileWriter.WriteAllText(metaPath, cacheKey);
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                catch (Exception cleanup) { LauncherLog.Warn($"Shortcut icon temp cleanup failed: {cleanup.Message}"); }
                throw;
            }
            return dest;
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to build shortcut icon", ex);
            return null;
        }
    }
}

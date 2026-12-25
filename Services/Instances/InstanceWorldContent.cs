using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Instances;

internal static class InstanceWorldContent
{
    public static List<InstanceFileEntry> ReadWorlds(string root)
    {
        var saves = Path.Combine(root, "saves");
        var worldEntries = new List<InstanceFileEntry>();
        if (Directory.Exists(saves))
        {
            foreach (var dir in Directory.GetDirectories(saves))
            {
                var levelDat = Path.Combine(dir, "level.dat");
                var dpDir = Path.Combine(dir, "datapacks");
                if (!File.Exists(levelDat) && !Directory.Exists(dpDir))
                    continue;

                var entry = new InstanceFileEntry
                {
                    Name = Path.GetFileName(dir),
                    FullPath = dir,
                    IsDirectory = true,
                    IsEnabled = true,
                    Kind = InstanceFileKind.World,
                    Title = Path.GetFileName(dir),
                    ModifiedAt = SafeGetWriteTime(levelDat, dir)
                };
                try { ContentMetadataReader.Enrich(entry); } catch { }
                worldEntries.Add(entry);
            }
        }

        return worldEntries
            .OrderByDescending(w => w.ModifiedAt)
            .ThenBy(w => w.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static DateTime SafeGetWriteTime(string primaryFile, string fallbackDir)
    {
        try
        {
            if (File.Exists(primaryFile)) return File.GetLastWriteTime(primaryFile);
            if (Directory.Exists(fallbackDir)) return Directory.GetLastWriteTime(fallbackDir);
        }
        catch { }
        return DateTime.MinValue;
    }

    private const long MaxRawLevelDatBytes = 64L * 1024 * 1024;

    public static string PackFolder(string root, string world)
    {
        if (string.IsNullOrWhiteSpace(root) || WindowsPathSafety.HasAlternateDataStream(root))
            throw new ArgumentException("Invalid instance root path.", nameof(root));
        if (!WindowsPathSafety.IsSinglePathSegment(world))
            throw new ArgumentException($"Invalid world folder name: '{world}'.", nameof(world));

        var savesDir = Path.Combine(root, "saves");
        var worldDir = Path.Combine(savesDir, world);
        if (!WindowsPathSafety.IsDirectChildOf(worldDir, savesDir))
            throw new InvalidDataException($"World folder escapes saves directory: '{world}'.");

        return Path.Combine(worldDir, "datapacks");
    }

    public static bool OpenPackFolder(InstanceModel instance, string world)
    {
        var root = FolderOpener.ResolveInstanceFolderPath(instance);
        if (string.IsNullOrWhiteSpace(root)) return false;
        FolderOpener.EnsureAndOpen(PackFolder(root, world));
        return true;
    }

    public static bool ReadPacks(string root, string world, Action<InstanceFileEntry> add)
    {
        if (string.IsNullOrWhiteSpace(root) || !WindowsPathSafety.IsSinglePathSegment(world)) return false;
        var dpFolder = PackFolder(root, world);
        if (!Directory.Exists(dpFolder)) return false;
        try
        {
            foreach (var f in Directory.GetFiles(dpFolder))
            {
                var ext = Path.GetExtension(f);
                var isDisabled = ext.Equals(".disabled", StringComparison.OrdinalIgnoreCase);
                var effectiveExt = Path.GetExtension(isDisabled ? f[..^9] : f);
                if (!effectiveExt.Equals(".zip", StringComparison.OrdinalIgnoreCase))
                    continue;
                var entry = new InstanceFileEntry
                {
                    Name = Path.GetFileName(f),
                    FullPath = f,
                    IsDirectory = false,
                    IsEnabled = !isDisabled,
                    Kind = InstanceFileKind.DataPack,
                    Title = Path.GetFileNameWithoutExtension(isDisabled ? f[..^9] : f),
                    ModifiedAt = File.GetLastWriteTime(f)
                };
                try { ContentMetadataReader.Enrich(entry); } catch { }
                add(entry);
            }
            foreach (var d in Directory.GetDirectories(dpFolder))
            {
                var entry = new InstanceFileEntry
                {
                    Name = Path.GetFileName(d),
                    FullPath = d,
                    IsDirectory = true,
                    IsEnabled = true,
                    Kind = InstanceFileKind.DataPack,
                    Title = Path.GetFileName(d),
                    ModifiedAt = Directory.GetLastWriteTime(d)
                };
                try { ContentMetadataReader.Enrich(entry); } catch { }
                add(entry);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to read datapacks", ex);
        }
        return true;
    }

    public static void DeletePack(InstanceFileEntry entry)
    {
        if (entry == null || string.IsNullOrWhiteSpace(entry.FullPath))
            throw new ArgumentException("Data pack path is required.", nameof(entry));
        if (WindowsPathSafety.HasAlternateDataStream(entry.FullPath))
            throw new InvalidOperationException("Refused to delete data pack path containing an alternate data stream.");

        var full = WindowsPathSafety.NormalizeFullPath(entry.FullPath);
        var leaf = Path.GetFileName(full);
        var dpDir = Path.GetDirectoryName(full);
        var worldDir = dpDir != null ? Path.GetDirectoryName(dpDir) : null;
        var savesDir = worldDir != null ? Path.GetDirectoryName(worldDir) : null;
        if (!WindowsPathSafety.IsSinglePathSegment(leaf) ||
            dpDir == null ||
            !WindowsPathSafety.IsDirectChildOf(full, dpDir) ||
            !string.Equals(Path.GetFileName(dpDir), "datapacks", StringComparison.OrdinalIgnoreCase) ||
            savesDir == null ||
            !string.Equals(Path.GetFileName(savesDir), "saves", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Refused to delete data pack outside a world datapacks folder: '{entry.FullPath}'.");
        }

        var resolvedDpDir = WindowsPathSafety.ResolveFinalPathWithAncestors(dpDir);
        var resolvedWorldDir = Path.GetDirectoryName(resolvedDpDir);
        var resolvedSavesDir = resolvedWorldDir != null ? Path.GetDirectoryName(resolvedWorldDir) : null;
        if (!string.Equals(Path.GetFileName(resolvedDpDir), "datapacks", StringComparison.OrdinalIgnoreCase) ||
            resolvedSavesDir == null ||
            !string.Equals(Path.GetFileName(resolvedSavesDir), "saves", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Refused to delete data pack through redirected folder: '{entry.FullPath}'.");
        }

        if (Directory.Exists(full))
        {
            if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Refusing to recursively delete reparse point directory: '{full}'.");
            FileRetry.DeleteDirectory(full, recursive: true);
        }
        else if (File.Exists(full))
        {
            FileRetry.DeleteFile(full);
        }
    }

    public static void OpenPack(string path) =>
        Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });

    public static Task DeleteWorldAsync(InstanceFileEntry world) =>
        Task.Run(() =>
        {
            try
            {
                if (world == null || string.IsNullOrWhiteSpace(world.FullPath))
                    throw new ArgumentException("World path is required.", nameof(world));
                if (WindowsPathSafety.HasAlternateDataStream(world.FullPath))
                    throw new InvalidOperationException("Refused to delete world path containing an alternate data stream.");

                var full = WindowsPathSafety.NormalizeFullPath(world.FullPath);
                var leaf = Path.GetFileName(full);
                var savesDir = Path.GetDirectoryName(full);
                if (!WindowsPathSafety.IsSinglePathSegment(leaf) ||
                    savesDir == null ||
                    !WindowsPathSafety.IsDirectChildOf(full, savesDir) ||
                    !string.Equals(Path.GetFileName(savesDir), "saves", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"Refused to delete world outside a saves directory: '{world.FullPath}'.");
                }

                var resolvedSavesDir = WindowsPathSafety.ResolveFinalPathWithAncestors(savesDir);
                if (!string.Equals(Path.GetFileName(resolvedSavesDir), "saves", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Refused to delete world through redirected saves directory: '{world.FullPath}'.");

                if (Directory.Exists(full))
                {
                    if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException($"Refusing to recursively delete reparse point world directory: '{full}'.");
                    FileRetry.DeleteDirectory(full, recursive: true);
                }
            }
            catch (Exception ex)
            {
                LauncherLog.Error($"Failed to delete world '{world?.Name}'", ex);
                throw;
            }
        });

    private static bool IsModernQuickPlaySupported(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return true;
        var parts = version.Split('.');
        if (int.TryParse(parts[0], out var major))
        {
            if (major >= 2) return true;
            if (major == 1 && parts.Length > 1 && int.TryParse(parts[1], out var minor))
            {
                return minor >= 20;
            }
        }
        return false;
    }

    public static string? QuickPlayArgument(string version, InstanceFileEntry world)
    {
        var worldFolder = !string.IsNullOrWhiteSpace(world.Name) ? world.Name : world.Title;
        if (!WindowsPathSafety.IsSinglePathSegment(worldFolder) ||
            worldFolder.StartsWith("-", StringComparison.Ordinal) ||
            worldFolder.IndexOfAny(['"', '\'', '\r', '\n', '\0']) >= 0)
        {
            return null;
        }
        string? quickPlayArg = null;
        if (IsModernQuickPlaySupported(version))
        {
            quickPlayArg = $"--quickPlaySingleplayer \"{worldFolder}\"";
        }
        return quickPlayArg;
    }

    /// <summary>
    /// Updates <c>Data.LevelName</c> inside <c>level.dat</c> losslessly (preserving all unknown/modded NBT tags)
    /// and writes the updated file atomically.
    /// </summary>
    public static void RenameWorld(string worldDir, string newName)
    {
        if (string.IsNullOrWhiteSpace(worldDir))
            throw new ArgumentException("World folder path is required.", nameof(worldDir));
        var trimmed = (newName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            throw new ArgumentException("World name cannot be empty.", nameof(newName));

        var levelDatPath = Path.Combine(worldDir, "level.dat");
        if (!File.Exists(levelDatPath))
            throw new FileNotFoundException("World level.dat was not found.", levelDatPath);

        var levelDatInfo = new FileInfo(levelDatPath);
        if (levelDatInfo.Length > MaxRawLevelDatBytes)
            throw new InvalidDataException($"level.dat exceeds maximum allowed size of {MaxRawLevelDatBytes} bytes.");

        var rawBytes = File.ReadAllBytes(levelDatPath);
        var isGzip = rawBytes.Length >= 2 && rawBytes[0] == 0x1F && rawBytes[1] == 0x8B;
        var nbtBytes = isGzip ? ServersDatService.DecompressAll(rawBytes) : rawBytes;

        var patched = PatchLevelNameNbt(nbtBytes, trimmed);
        var tempPath = levelDatPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = File.Create(tempPath))
            {
                if (isGzip)
                {
                    using var gz = new GZipStream(fs, CompressionLevel.Optimal);
                    gz.Write(patched);
                }
                else
                {
                    fs.Write(patched);
                }
            }

            File.Replace(tempPath, levelDatPath, levelDatPath + ".bak");
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); }
            catch (Exception ex) { LauncherLog.Warn($"World rename temp cleanup failed: {ex.Message}"); }
        }
    }

    internal static byte[] PatchLevelNameNbt(byte[] data, string newName)
    {
        var newNameBytes = Encoding.UTF8.GetBytes(newName);
        if (newNameBytes.Length > ushort.MaxValue)
            throw new InvalidDataException("World name exceeds NBT string length limit.");

        int pos = 0;
        const int MaxDepth = 64;

        byte U8() => pos < data.Length ? data[pos++] : throw new EndOfStreamException();
        int U16() => (U8() << 8) | U8();
        int I32() => (U8() << 24) | (U8() << 16) | (U8() << 8) | U8();
        string ReadStr()
        {
            var len = U16();
            if (pos + len > data.Length) throw new EndOfStreamException();
            var s = Encoding.UTF8.GetString(data, pos, len);
            pos += len;
            return s;
        }
        void SkipBytes(long count)
        {
            if (count < 0 || count > data.Length - pos) throw new EndOfStreamException();
            pos += (int)count;
        }
        void SkipPayload(int id, int depth)
        {
            if (depth > MaxDepth) throw new InvalidDataException("NBT nesting depth limit exceeded.");
            switch (id)
            {
                case 1: SkipBytes(1); break;
                case 2: SkipBytes(2); break;
                case 3:
                case 5: SkipBytes(4); break;
                case 4:
                case 6: SkipBytes(8); break;
                case 7: SkipBytes(I32()); break;
                case 8: SkipBytes(U16()); break;
                case 9:
                    var elemType = U8();
                    var count = I32();
                    if (count < 0) throw new InvalidDataException("Negative NBT list length.");
                    if (elemType == 0 && count > 0) throw new InvalidDataException("Invalid NBT list element type.");
                    for (int i = 0; i < count; i++) SkipPayload(elemType, depth + 1);
                    break;
                case 10:
                    while (true)
                    {
                        var childId = U8();
                        if (childId == 0) break;
                        _ = ReadStr();
                        SkipPayload(childId, depth + 1);
                    }
                    break;
                case 11: SkipBytes((long)I32() * 4); break;
                case 12: SkipBytes((long)I32() * 8); break;
                default: throw new InvalidDataException($"Unknown NBT tag id {id}.");
            }
        }

        if (U8() != 10) throw new InvalidDataException("Root NBT tag is not a compound.");
        _ = ReadStr();

        int valueStart = -1;
        int valueEnd = -1;
        while (true)
        {
            var rootChildId = U8();
            if (rootChildId == 0) break;
            var rootChildName = ReadStr();
            if (rootChildId == 10 && rootChildName == "Data")
            {
                while (true)
                {
                    var dataTagId = U8();
                    if (dataTagId == 0) break;
                    var dataTagName = ReadStr();
                    if (dataTagId == 8 && dataTagName == "LevelName")
                    {
                        valueStart = pos;
                        var oldLen = U16();
                        SkipBytes(oldLen);
                        valueEnd = pos;
                    }
                    else
                    {
                        SkipPayload(dataTagId, 1);
                    }
                }
            }
            else
            {
                SkipPayload(rootChildId, 1);
            }
        }

        if (valueStart < 0 || valueEnd < valueStart)
            throw new InvalidDataException("level.dat does not contain Data.LevelName.");

        var result = new byte[valueStart + 2 + newNameBytes.Length + (data.Length - valueEnd)];
        Buffer.BlockCopy(data, 0, result, 0, valueStart);
        result[valueStart] = (byte)(newNameBytes.Length >> 8);
        result[valueStart + 1] = (byte)(newNameBytes.Length & 0xFF);
        Buffer.BlockCopy(newNameBytes, 0, result, valueStart + 2, newNameBytes.Length);
        Buffer.BlockCopy(data, valueEnd, result, valueStart + 2 + newNameBytes.Length, data.Length - valueEnd);
        return result;
    }
}

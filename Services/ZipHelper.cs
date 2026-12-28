using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace ZenithLauncher.Services;

/// <summary>
/// Safe archive extraction helpers protecting against Zip-Slip, reparse-point escapes,
/// NTFS alternate data streams, reserved device names, and decompression bombs.
/// </summary>
public static class ZipHelper
{
    public const int DefaultMaxEntries = 20_000;
    public const long DefaultMaxSingleEntryBytes = 512L * 1024 * 1024;
    public const long DefaultMaxTotalExtractedBytes = 4L * 1024 * 1024 * 1024;
    public const double DefaultMaxCompressionRatio = 200.0;
    private const long RatioCheckThresholdBytes = 1024L * 1024;

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static void SafeExtractZip(string zipPath, string destDir, bool overwriteFiles = true) =>
        SafeExtractZip(zipPath, destDir, overwriteFiles, DefaultMaxEntries, DefaultMaxSingleEntryBytes, DefaultMaxTotalExtractedBytes, DefaultMaxCompressionRatio);

    public static void SafeExtractZip(
        string zipPath,
        string destDir,
        bool overwriteFiles,
        int maxEntries,
        long maxSingleEntryBytes,
        long maxTotalExtractedBytes,
        double maxCompressionRatio)
    {
        if (string.IsNullOrWhiteSpace(zipPath))
            throw new ArgumentException("Zip path cannot be empty.", nameof(zipPath));
        if (string.IsNullOrWhiteSpace(destDir))
            throw new ArgumentException("Destination directory cannot be empty.", nameof(destDir));

        Directory.CreateDirectory(destDir);

        var destFull = Path.GetFullPath(destDir);
        if (!destFull.EndsWith(Path.DirectorySeparatorChar))
            destFull += Path.DirectorySeparatorChar;
        var destRootNoSep = destFull.TrimEnd(Path.DirectorySeparatorChar);

        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > maxEntries)
            throw new InvalidDataException($"Archive contains too many entries ({archive.Entries.Count} > {maxEntries}).");

        long totalExtracted = 0;
        long totalCompressed = 0;
        var buffer = new byte[81920];

        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.FullName))
                continue;

            // Reject Unix symlink entries (S_IFLNK = 0xA000).
            if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new InvalidDataException($"Archive contains disallowed symlink entry: '{entry.FullName}'");

            ValidateEntrySegments(entry.FullName);

            var targetPath = Path.GetFullPath(Path.Combine(destFull, entry.FullName));
            if (!targetPath.StartsWith(destFull, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(targetPath, destRootNoSep, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Zip entry escapes destination directory: '{entry.FullName}'");
            }

            EnsureNoReparsePointsUnderRoot(destRootNoSep, targetPath);

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\') || string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(targetPath);
                EnsureNoReparsePointsUnderRoot(destRootNoSep, targetPath);
                continue;
            }

            if (entry.Length > maxSingleEntryBytes)
                throw new InvalidDataException($"Archive entry exceeds maximum size ({entry.Length} > {maxSingleEntryBytes}): '{entry.FullName}'");
            if (entry.Length > RatioCheckThresholdBytes &&
                (entry.CompressedLength <= 0 || (double)entry.Length / entry.CompressedLength > maxCompressionRatio))
                throw new InvalidDataException($"Archive entry exceeds maximum compression ratio: '{entry.FullName}'");

            var entryDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(entryDir))
            {
                Directory.CreateDirectory(entryDir);
                EnsureNoReparsePointsUnderRoot(destRootNoSep, entryDir);
            }

            if (IsPathReparsePoint(targetPath))
                throw new InvalidDataException($"Destination file is a reparse point: '{entry.FullName}'");

            totalCompressed += Math.Max(0, entry.CompressedLength);
            // Never truncate an existing entry until all reads and size checks have succeeded.
            var outputPath = overwriteFiles
                ? Path.Combine(entryDir!, $".extract-{Guid.NewGuid():N}.tmp")
                : targetPath;
            bool createdFile = false;
            try
            {
                using var input = entry.Open();
                using (var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length))
                {
                    createdFile = true;
                    long entryBytes = 0;
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        entryBytes += read;
                        totalExtracted += read;

                        if (entryBytes > maxSingleEntryBytes)
                            throw new InvalidDataException($"Archive entry exceeds maximum size: '{entry.FullName}'");
                        if (totalExtracted > maxTotalExtractedBytes)
                            throw new InvalidDataException($"Archive exceeds total extracted size limit ({maxTotalExtractedBytes} bytes).");
                        if (entryBytes > RatioCheckThresholdBytes &&
                            (entry.CompressedLength <= 0 || (double)entryBytes / entry.CompressedLength > maxCompressionRatio))
                            throw new InvalidDataException($"Archive entry exceeds maximum compression ratio: '{entry.FullName}'");
                        if (totalExtracted > RatioCheckThresholdBytes * 16 &&
                            (totalCompressed <= 0 || (double)totalExtracted / totalCompressed > maxCompressionRatio))
                            throw new InvalidDataException($"Archive exceeds aggregate compression ratio limit ({maxCompressionRatio}:1).");

                        output.Write(buffer, 0, read);
                    }
                    if (entryBytes != entry.Length)
                        throw new InvalidDataException($"Archive entry length mismatch: '{entry.FullName}'");
                }
                if (overwriteFiles)
                    File.Move(outputPath, targetPath, overwrite: true);
            }
            catch
            {
                if (createdFile)
                {
                    try { File.Delete(outputPath); }
                    catch (Exception ex) { LauncherLog.Warn($"Failed to remove partial zip extraction '{outputPath}': {ex.Message}"); }
                }
                throw;
            }
        }
    }

    private static void ValidateEntrySegments(string fullName)
    {
        if (fullName.Contains(':') || fullName.Contains('\0'))
            throw new InvalidDataException($"Archive entry contains invalid characters: '{fullName}'");

        var segments = fullName.Split(['/', '\\']);
        foreach (var segment in segments)
        {
            if (segment.Length == 0 || segment == ".")
                continue;
            if (segment == "..")
                throw new InvalidDataException($"Archive entry contains path traversal: '{fullName}'");
            if (segment.EndsWith('.') || segment.EndsWith(' '))
                throw new InvalidDataException($"Archive entry segment ends with dot or space: '{fullName}'");
            foreach (var ch in segment)
            {
                if (ch < 0x20)
                    throw new InvalidDataException($"Archive entry contains control characters: '{fullName}'");
            }
            if (WindowsPathSafety.IsWindowsReservedName(segment))
                throw new InvalidDataException($"Archive entry uses reserved Windows device name: '{fullName}'");
        }
    }

    private static bool IsPathReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void EnsureNoReparsePointsUnderRoot(string destRootNoSep, string targetPath)
    {
        var relative = Path.GetRelativePath(destRootNoSep, targetPath);
        if (string.IsNullOrEmpty(relative) || relative == ".")
            return;

        var current = destRootNoSep;
        foreach (var segment in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (IsPathReparsePoint(current))
            {
                throw new InvalidDataException($"Extraction path traverses a reparse point: '{current}'");
            }
        }
    }
}

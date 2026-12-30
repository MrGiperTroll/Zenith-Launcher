using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace ZenithLauncher.Services.Plugins;

internal static class PluginHostFsOperations
{
    internal const int MaxJsReadTextChars = 16 * 1024 * 1024;
    private static readonly ConcurrentDictionary<string, object> ConfigLocks = new(StringComparer.OrdinalIgnoreCase);

    private static object GetConfigLock(string pluginId) =>
        ConfigLocks.GetOrAdd(SanitizePluginFolderName(pluginId), static _ => new object());
    public static string GetPluginDataDir(string pluginId)
    {
        var safeId = SanitizePluginFolderName(pluginId);
        var dir = Path.Combine(ZenithPaths.PluginsDir, safeId);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static bool FileExists(string path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);
    public static bool DirectoryExists(string path) => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);

    public static string ReadFileText(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("File path cannot be empty.", nameof(path));
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    public static string ReadFileTextCapped(string path, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("File path cannot be empty.", nameof(path));
        if (maxChars <= 0)
            return string.Empty;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.CanSeek && stream.Length > (long)maxChars * 4L)
            throw new InvalidOperationException($"File exceeds maximum readable size ({maxChars / (1024 * 1024)} MB).");

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var sb = new StringBuilder();
        var buffer = new char[8192];
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (sb.Length + read > maxChars)
                throw new InvalidOperationException($"File exceeds maximum readable size ({maxChars / (1024 * 1024)} MB).");
            sb.Append(buffer, 0, read);
        }
        return sb.ToString();
    }

    public static string ReadFileTextBounded(string path, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("File path cannot be empty.", nameof(path));
        if (maxChars <= 0)
            return string.Empty;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (!stream.CanSeek || stream.Length <= maxChars)
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var full = reader.ReadToEnd();
            if (full.Length <= maxChars)
                return full;
            var headLen = Math.Max(1, (int)(maxChars * 0.35));
            var tailLen = Math.Max(1, maxChars - headLen);
            return string.Concat(full.AsSpan(0, headLen), "\n...\n", full.AsSpan(full.Length - tailLen));
        }

        var headChars = Math.Max(1, (int)(maxChars * 0.35));
        var tailChars = Math.Max(1, maxChars - headChars);
        var headByteCount = (int)Math.Min(stream.Length, (long)headChars * 4L);
        var headBuf = new byte[headByteCount];
        var headRead = ReadExactlyUpTo(stream, headBuf);
        var headText = Encoding.UTF8.GetString(headBuf, 0, headRead).TrimStart('\uFEFF');
        if (headText.Length > headChars)
            headText = headText[..headChars];

        var tailByteCount = (int)Math.Min(stream.Length, (long)tailChars * 4L);
        stream.Seek(Math.Max(0, stream.Length - tailByteCount), SeekOrigin.Begin);
        var tailBuf = new byte[tailByteCount];
        var tailRead = ReadExactlyUpTo(stream, tailBuf);
        var tailText = Encoding.UTF8.GetString(tailBuf, 0, tailRead);
        if (tailText.Length > tailChars)
            tailText = tailText[^tailChars..];

        return headText + "\n...\n" + tailText;
    }

    private static int ReadExactlyUpTo(Stream stream, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer, total, buffer.Length - total);
            if (read <= 0)
                break;
            total += read;
        }
        return total;
    }

    public static void WriteFileText(string path, string content)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("File path cannot be empty.", nameof(path));
        AtomicFileWriter.WriteAllText(path, content ?? string.Empty);
    }

    public static void CreateDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Directory path cannot be empty.", nameof(path));
        Directory.CreateDirectory(path);
    }

    public static void CopyDirectory(string sourceDir, string targetDir, bool overwrite = true)
    {
        if (string.IsNullOrWhiteSpace(sourceDir))
            throw new ArgumentException("Source directory cannot be empty.", nameof(sourceDir));
        if (string.IsNullOrWhiteSpace(targetDir))
            throw new ArgumentException("Target directory cannot be empty.", nameof(targetDir));

        var fullSource = Path.GetFullPath(sourceDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullTarget = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!Directory.Exists(fullSource))
            throw new DirectoryNotFoundException($"Source directory not found: {fullSource}");

        if (fullTarget.Equals(fullSource, StringComparison.OrdinalIgnoreCase) ||
            fullTarget.StartsWith(fullSource + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Cannot copy a directory into itself or its subdirectory.");
        }

        CopyDirectoryRecursive(fullSource, fullTarget, overwrite);
    }

    public static void ZipDirectory(string sourceDir, string zipFilePath)
    {
        if (string.IsNullOrWhiteSpace(sourceDir))
            throw new ArgumentException("Source directory cannot be empty.", nameof(sourceDir));
        if (string.IsNullOrWhiteSpace(zipFilePath))
            throw new ArgumentException("Zip file path cannot be empty.", nameof(zipFilePath));

        var fullSource = Path.GetFullPath(sourceDir);
        if (!Directory.Exists(fullSource))
            throw new DirectoryNotFoundException($"Source directory not found: {fullSource}");

        var fullZip = Path.GetFullPath(zipFilePath);
        var parentDir = Path.GetDirectoryName(fullZip);
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);

        var tempZip = $"{fullZip}.{Guid.NewGuid():N}.tmp";
        try
        {
            if ((new DirectoryInfo(fullSource).Attributes & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException($"Refusing to zip reparse point directory '{fullSource}'.");

            var sourceRoot = fullSource.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            using (var fs = new FileStream(tempZip, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                AddDirectoryEntriesToZip(archive, sourceRoot, sourceRoot);
            }
            FileRetry.MoveFile(tempZip, fullZip, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempZip))
            {
                try { File.Delete(tempZip); } catch { /* ignore temp cleanup failure */ }
            }
            throw;
        }
    }

    public static void DeleteFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("File path cannot be empty.", nameof(path));

        var full = Path.GetFullPath(path.Trim());
        if (File.Exists(full))
            File.Delete(full);
    }

    public static void DeleteDirectory(string path, bool recursive = true)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Directory path cannot be empty.", nameof(path));

        var full = Path.GetFullPath(path.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (Directory.GetParent(full) == null)
            throw new UnauthorizedAccessException("Cannot delete a filesystem root directory.");

        if (Directory.Exists(full))
            Directory.Delete(full, recursive);
    }

    public static void MovePath(string sourcePath, string destPath, bool overwrite = true) =>
        MovePath(sourcePath, destPath, overwrite, Directory.Move);

    internal static void MovePath(string sourcePath, string destPath, bool overwrite, Action<string, string> publishDirectory)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            throw new ArgumentException("Source path cannot be empty.", nameof(sourcePath));
        if (string.IsNullOrWhiteSpace(destPath))
            throw new ArgumentException("Destination path cannot be empty.", nameof(destPath));

        var fullSource = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourcePath.Trim()));
        var fullDest = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destPath.Trim()));

        if (string.Equals(fullSource, fullDest, StringComparison.OrdinalIgnoreCase))
            return;

        if (File.Exists(fullSource))
        {
            var destParent = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destParent))
                Directory.CreateDirectory(destParent);
            File.Move(fullSource, fullDest, overwrite);
            return;
        }

        if (Directory.Exists(fullSource))
        {
            if (Directory.GetParent(fullSource) == null || Directory.GetParent(fullDest) == null)
                throw new InvalidOperationException("Cannot move or replace a filesystem root.");
            RejectRelatedDirectories(fullSource, fullDest);
            RejectRelatedDirectories(PluginScopedHost.ResolveLinkTargetIfPresent(fullSource) ?? fullSource,
                PluginScopedHost.ResolveLinkTargetIfPresent(fullDest) ?? fullDest);

            var destParent = Path.GetDirectoryName(fullDest)!;
            Directory.CreateDirectory(destParent);
            if (!Directory.Exists(fullDest))
            {
                publishDirectory(fullSource, fullDest);
                return;
            }
            if (!overwrite)
                throw new IOException($"Destination directory already exists: {fullDest}");

            // Rename the old tree on the same volume. Never delete it to make room
            // for an operation which can still fail (cross-volume, sharing, permissions).
            var backup = Path.Combine(destParent, $".zenith-move-{Guid.NewGuid():N}.bak");
            Directory.Move(fullDest, backup);
            try
            {
                publishDirectory(fullSource, fullDest);
            }
            catch (Exception moveError)
            {
                try { Directory.Move(backup, fullDest); }
                catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException)
                {
                    throw new IOException($"Could not restore the previous directory. Its backup is at '{backup}'.",
                        new AggregateException(moveError, rollbackError));
                }
                throw;
            }

            // Replacement committed. A cleanup failure must not imply that the move failed.
            try { Directory.Delete(backup, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LauncherLog.Warn($"Plugin directory move succeeded; backup cleanup failed at '{backup}': {ex.Message}");
            }
            return;
        }

        throw new FileNotFoundException($"Source path not found: {fullSource}");
    }

    private static void RejectRelatedDirectories(string source, string destination)
    {
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) ||
            source.StartsWith(destination + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            destination.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Cannot replace a directory with itself, an ancestor or a descendant.");
    }

    public static void UnzipArchive(string zipPath, string destDir, bool overwrite = true) =>
        ZipHelper.SafeExtractZip(zipPath, destDir, overwriteFiles: overwrite);

    public static IReadOnlyList<string> ListDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return Array.Empty<string>();

        return Directory.EnumerateFileSystemEntries(path)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrEmpty(n))
            .Cast<string>()
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static Dictionary<string, JsonElement> LoadPluginConfig(string pluginId)
    {
        lock (GetConfigLock(pluginId))
            return LoadPluginConfigUnlocked(pluginId);
    }

    private static Dictionary<string, JsonElement> LoadPluginConfigUnlocked(string pluginId)
    {
        var configPath = Path.Combine(GetPluginDataDir(pluginId), "config.json");
        if (!File.Exists(configPath))
            return new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        try
        {
            var json = File.ReadAllText(configPath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
                return new Dictionary<string, JsonElement>(StringComparer.Ordinal);

            var parsed = JsonSerializer.Deserialize(json, Models.LauncherJsonContext.Default.DictionaryStringJsonElement);
            return parsed != null
                ? new Dictionary<string, JsonElement>(parsed, StringComparer.Ordinal)
                : new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Plugin:{pluginId}] Failed to load config.json ({ex.Message}); using defaults.");
            return new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        }
    }

    public static void SavePluginConfig(string pluginId, Dictionary<string, JsonElement> values)
    {
        lock (GetConfigLock(pluginId))
        {
            var configPath = Path.Combine(GetPluginDataDir(pluginId), "config.json");
            var json = JsonSerializer.Serialize(values, Models.LauncherJsonContext.Default.DictionaryStringJsonElement);
            AtomicFileWriter.WriteAllText(configPath, json);
        }
    }

    public static Dictionary<string, JsonElement> UpdatePluginConfigKey(string pluginId, string key, JsonElement value)
    {
        lock (GetConfigLock(pluginId))
        {
            var current = LoadPluginConfigUnlocked(pluginId);
            current[key] = value;
            var configPath = Path.Combine(GetPluginDataDir(pluginId), "config.json");
            var json = JsonSerializer.Serialize(current, Models.LauncherJsonContext.Default.DictionaryStringJsonElement);
            AtomicFileWriter.WriteAllText(configPath, json);
            return current;
        }
    }

    internal static string SanitizePluginFolderName(string pluginId)
    {
        var raw = string.IsNullOrWhiteSpace(pluginId) ? "plugin" : pluginId.Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            sb.Append(invalid.Contains(ch) ? '_' : ch);
        }

        var result = sb.ToString().Trim('.', ' ');
        if (string.IsNullOrWhiteSpace(result))
            return "plugin";
        return WindowsPathSafety.IsWindowsReservedName(result) ? "_" + result : result;
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir, bool overwrite)
    {
        if ((new DirectoryInfo(sourceDir).Attributes & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException($"Refusing to copy reparse point directory '{sourceDir}'.");

        var fullSource = Path.GetFullPath(sourceDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullTarget = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        Directory.CreateDirectory(fullTarget);

        foreach (var file in Directory.GetFiles(fullSource))
        {
            var info = new FileInfo(file);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException($"Refusing to copy reparse point file '{file}'.");

            var dest = Path.GetFullPath(Path.Combine(fullTarget, info.Name));
            if (!dest.StartsWith(fullTarget + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException($"Destination path escapes target directory: '{dest}'.");

            File.Copy(file, dest, overwrite);
        }

        foreach (var subDir in Directory.GetDirectories(fullSource))
        {
            var dirInfo = new DirectoryInfo(subDir);
            if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException($"Refusing to copy reparse point directory '{subDir}'.");

            var destSub = Path.GetFullPath(Path.Combine(fullTarget, dirInfo.Name));
            if (!destSub.StartsWith(fullTarget + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException($"Destination path escapes target directory: '{destSub}'.");

            CopyDirectoryRecursive(subDir, destSub, overwrite);
        }
    }

    private static void AddDirectoryEntriesToZip(ZipArchive archive, string rootDir, string currentDir)
    {
        var dirInfo = new DirectoryInfo(currentDir);
        if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException($"Refusing to zip reparse point directory '{currentDir}'.");

        var entries = Directory.GetFileSystemEntries(currentDir);
        if (entries.Length == 0 && !string.Equals(currentDir, rootDir, StringComparison.OrdinalIgnoreCase))
        {
            var relDir = Path.GetRelativePath(rootDir, currentDir).Replace('\\', '/').TrimEnd('/') + "/";
            archive.CreateEntry(relDir);
            return;
        }

        foreach (var entryPath in entries)
        {
            var attrs = File.GetAttributes(entryPath);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException($"Refusing to zip reparse point '{entryPath}'.");

            if ((attrs & FileAttributes.Directory) != 0)
            {
                AddDirectoryEntriesToZip(archive, rootDir, entryPath);
                continue;
            }

            var relPath = Path.GetRelativePath(rootDir, entryPath).Replace('\\', '/');
            var zipEntry = archive.CreateEntry(relPath, CompressionLevel.Optimal);
            using var src = new FileStream(entryPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var dst = zipEntry.Open();
            src.CopyTo(dst);
        }
    }
}

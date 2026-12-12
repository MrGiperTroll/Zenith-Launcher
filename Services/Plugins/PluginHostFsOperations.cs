using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace ZenithLauncher.Services.Plugins;

internal static class PluginHostFsOperations
{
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
            ZipFile.CreateFromDirectory(fullSource, tempZip, CompressionLevel.Optimal, includeBaseDirectory: false);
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

    public static void MovePath(string sourcePath, string destPath, bool overwrite = true)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            throw new ArgumentException("Source path cannot be empty.", nameof(sourcePath));
        if (string.IsNullOrWhiteSpace(destPath))
            throw new ArgumentException("Destination path cannot be empty.", nameof(destPath));

        var fullSource = Path.GetFullPath(sourcePath.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullDest = Path.GetFullPath(destPath.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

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
            if (fullDest.StartsWith(fullSource + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Cannot move a directory into itself or its subdirectory.");

            if (Directory.Exists(fullDest))
            {
                if (!overwrite)
                    throw new IOException($"Destination directory already exists: {fullDest}");
                Directory.Delete(fullDest, recursive: true);
            }

            var destParent = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destParent))
                Directory.CreateDirectory(destParent);
            Directory.Move(fullSource, fullDest);
            return;
        }

        throw new FileNotFoundException($"Source path not found: {fullSource}");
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
        var configPath = Path.Combine(GetPluginDataDir(pluginId), "config.json");
        var json = JsonSerializer.Serialize(values, Models.LauncherJsonContext.Default.DictionaryStringJsonElement);
        AtomicFileWriter.WriteAllText(configPath, json);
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
        return string.IsNullOrWhiteSpace(result) ? "plugin" : result;
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir, bool overwrite)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var dest = Path.Combine(targetDir, Path.GetFileName(file));
            File.Copy(file, dest, overwrite);
        }

        foreach (var subDir in Directory.GetDirectories(sourceDir))
        {
            var destSub = Path.Combine(targetDir, Path.GetFileName(subDir));
            CopyDirectoryRecursive(subDir, destSub, overwrite);
        }
    }
}

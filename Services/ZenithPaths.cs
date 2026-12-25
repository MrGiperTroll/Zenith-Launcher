using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace ZenithLauncher.Services;

public static class ZenithPaths
{
    private const string DataRootPointerFileName = "data_root.txt";
    private const int MaxReparseHops = 16;
    private static readonly TimeSpan VolumeProbeTimeout = TimeSpan.FromSeconds(2);
    private static readonly object StartupRootGate = new();
    private static bool _startupDataRootResolved;
    private static string? _startupConfiguredDataRoot;

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    internal static string? AppDataDirOverride { get; set; }
    internal static string? DataRootPointerPathOverride { get; set; }

    public static bool IsDataDirOverridden => IsOverridden;

    private static bool IsOverridden =>
        !string.IsNullOrWhiteSpace(AppDataDirOverride) ||
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ZENITH_APPDATA_DIR"));

    public static string DefaultAppDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".zenith");

    private static string DataRootPointerPath =>
        !string.IsNullOrWhiteSpace(DataRootPointerPathOverride)
            ? DataRootPointerPathOverride
            : Path.Combine(DefaultAppDataDir, DataRootPointerFileName);

    public static string DefaultInstancesDir => Path.Combine(AppDataDir, "instances");
    public static string InstancesDir => DefaultInstancesDir;
    public static string SharedRootDir => AppDataDir;

    internal static void ResetConfiguredDataRootCacheForTests()
    {
        lock (StartupRootGate)
        {
            _startupDataRootResolved = false;
            _startupConfiguredDataRoot = null;
        }
    }

    private static string? GetStartupConfiguredDataRoot()
    {
        lock (StartupRootGate)
        {
            if (!_startupDataRootResolved)
            {
                _startupConfiguredDataRoot = ReadConfiguredDataRoot();
                _startupDataRootResolved = true;
            }
            return _startupConfiguredDataRoot;
        }
    }

    /// <summary>
    /// Reads the user-selected custom .zenith root path from the default OS AppData pointer file.
    /// Returns null if unset, invalid, or on an unmounted/unreachable volume so startup safely falls back.
    /// </summary>
    public static string? ReadConfiguredDataRoot()
    {
        try
        {
            var pointer = DataRootPointerPath;
            if (!File.Exists(pointer)) return null;
            var raw = File.ReadAllText(pointer).TrimStart().TrimEnd('\r', '\n');
            var full = NormalizeDataRootPath(raw);
            if (full == null) return null;
            if (File.Exists(full)) return null;
            var volume = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(volume) || !DirectoryExistsWithTimeout(volume, VolumeProbeTimeout)) return null;
            if (string.Equals(full, Path.TrimEndingDirectorySeparator(volume), StringComparison.OrdinalIgnoreCase))
                return null;
            var (resolvedOk, resolved) = ResolvePhysicalPath(full);
            if (!resolvedOk || string.IsNullOrWhiteSpace(resolved) || File.Exists(resolved))
                return null;
            return full;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Paths] Could not read data_root.txt: {ex.Message}");
            return null;
        }
    }

    public static void SaveConfiguredDataRoot(string? targetPath)
    {
        var pointer = DataRootPointerPath;
        var pointerDir = Path.GetDirectoryName(pointer);
        if (!string.IsNullOrEmpty(pointerDir))
            Directory.CreateDirectory(pointerDir);

        if (string.IsNullOrWhiteSpace(targetPath))
        {
            if (File.Exists(pointer))
                File.Delete(pointer);
            return;
        }

        var full = NormalizeDataRootPath(targetPath);
        if (full == null)
            throw new ArgumentException("Invalid data folder path.", nameof(targetPath));

        var defaultFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(DefaultAppDataDir));
        if (string.Equals(full, defaultFull, StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(pointer))
                File.Delete(pointer);
            return;
        }

        AtomicFileWriter.WriteAllText(pointer, full);
    }

    /// <summary>
    /// Validates whether <paramref name="targetDir"/> is a safe destination for relocating the .zenith root.
    /// </summary>
    public static (bool Valid, string? NormalizedPath) ValidateDataRootCandidate(string? sourceDir, string? targetDir)
    {
        var target = NormalizeDataRootPath(targetDir);
        if (target == null)
            return (false, null);

        var volume = Path.TrimEndingDirectorySeparator(Path.GetPathRoot(target) ?? string.Empty);
        if (string.IsNullOrWhiteSpace(volume) || string.Equals(target, volume, StringComparison.OrdinalIgnoreCase))
            return (false, null);

        if (File.Exists(target))
            return (false, null);

        var (targetOk, resolvedTarget) = ResolvePhysicalPath(target);
        if (!targetOk || resolvedTarget == null)
            return (false, null);

        var resolvedVolume = Path.TrimEndingDirectorySeparator(Path.GetPathRoot(resolvedTarget) ?? string.Empty);
        if (string.IsNullOrWhiteSpace(resolvedVolume) ||
            string.Equals(resolvedTarget, resolvedVolume, StringComparison.OrdinalIgnoreCase) ||
            File.Exists(resolvedTarget))
            return (false, null);

        if (!string.IsNullOrWhiteSpace(sourceDir))
        {
            var source = NormalizeDataRootPath(sourceDir);
            if (source == null)
                return (false, null);

            var (sourceOk, resolvedSource) = ResolvePhysicalPath(source);
            if (!sourceOk || resolvedSource == null)
                return (false, null);

            if (PathsConflict(source, target) || PathsConflict(resolvedSource, resolvedTarget))
                return (false, null);
        }

        return (true, target);
    }

    private static bool PathsConflict(string source, string target)
    {
        if (string.Equals(target, source, StringComparison.OrdinalIgnoreCase))
            return true;

        var sourcePrefix = source + Path.DirectorySeparatorChar;
        if (target.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase))
            return true;

        var targetPrefix = target + Path.DirectorySeparatorChar;
        if (source.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static string? NormalizeDataRootPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return null;

        var trimmedStart = rawPath.TrimStart().TrimEnd('\r', '\n');
        var slashNorm = trimmedStart.Replace('/', '\\');
        var cleaned = slashNorm.TrimEnd();
        if (cleaned.StartsWith(@"\\.\", StringComparison.Ordinal))
            return null;

        var extendedStripped = false;
        if (cleaned.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            cleaned = StripExtendedPrefix(cleaned);
            if (cleaned == null)
                return null;
            extendedStripped = true;
        }

        if (!Path.IsPathFullyQualified(cleaned))
            return null;

        var segmentCheckInput = extendedStripped ? cleaned : slashNorm;
        if (WindowsPathSafety.HasAlternateDataStream(segmentCheckInput))
            return null;
        if (HasInvalidWindowsSegments(segmentCheckInput))
            return null;

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(cleaned));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? StripExtendedPrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            var uncBody = path[8..];
            return string.IsNullOrWhiteSpace(uncBody) ? null : @"\\" + uncBody;
        }

        if (path.Length >= 7 && char.IsAsciiLetter(path[4]) && path[5] == ':' && path[6] == '\\')
            return path[4..];

        return null;
    }

    private static bool HasInvalidWindowsSegments(string path)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        var root = Path.GetPathRoot(path) ?? string.Empty;
        var remainder = path.Length > root.Length ? path[root.Length..] : string.Empty;
        var parts = remainder.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (part is "." or "..")
                continue;
            if (part.EndsWith('.') || part.EndsWith(' '))
                return true;

            if (WindowsPathSafety.IsWindowsReservedName(part))
                return true;
        }

        return false;
    }

    private static (bool Ok, string? ResolvedPath) ResolvePhysicalPath(string fullPath)
    {
        var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
        for (int hop = 0; hop < MaxReparseHops; hop++)
        {
            var root = Path.GetPathRoot(current);
            if (string.IsNullOrEmpty(root))
                return (false, null);

            var rootTrimmed = Path.TrimEndingDirectorySeparator(root);
            if (string.Equals(current, rootTrimmed, StringComparison.OrdinalIgnoreCase))
                return (true, current);

            var relative = Path.GetRelativePath(root, current);
            var segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

            var prefix = root;
            bool redirected = false;
            for (int i = 0; i < segments.Length; i++)
            {
                prefix = Path.Combine(prefix, segments[i]);
                FileAttributes attrs;
                try
                {
                    attrs = File.GetAttributes(prefix);
                }
                catch (FileNotFoundException) { break; }
                catch (DirectoryNotFoundException) { break; }
                catch (UnauthorizedAccessException) { return (false, null); }
                catch (IOException) { return (false, null); }

                if ((attrs & FileAttributes.ReparsePoint) == 0)
                    continue;

                FileSystemInfo info = (attrs & FileAttributes.Directory) != 0
                    ? new DirectoryInfo(prefix)
                    : new FileInfo(prefix);

                if (info.LinkTarget == null)
                    continue;

                FileSystemInfo? target;
                try
                {
                    target = info.ResolveLinkTarget(returnFinalTarget: true);
                }
                catch (Exception)
                {
                    return (false, null);
                }

                if (target == null)
                    return (false, null);

                var resolvedPrefix = NormalizeDataRootPath(target.FullName);
                if (resolvedPrefix == null)
                    return (false, null);

                for (int j = i + 1; j < segments.Length; j++)
                    resolvedPrefix = Path.Combine(resolvedPrefix, segments[j]);

                current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(resolvedPrefix));
                redirected = true;
                break;
            }

            if (!redirected)
                return (true, current);
        }

        return (false, null);
    }

    private static bool DirectoryExistsWithTimeout(string path, TimeSpan timeout)
    {
        bool exists = false;
        var thread = new Thread(() =>
        {
            try { exists = Directory.Exists(path); }
            catch { exists = false; }
        })
        {
            IsBackground = true,
            Name = "ZenithPaths.VolumeProbe"
        };
        thread.Start();
        if (!thread.Join(timeout))
        {
            LauncherLog.Warn($"[Paths] Timed out probing data root volume '{path}' after {timeout.TotalSeconds:0.#}s.");
            return false;
        }
        return exists;
    }

    internal static bool CopyFileNoOverwriteAtomic(string srcFile, string dstFile)
    {
        try
        {
            if ((File.GetAttributes(srcFile) & FileAttributes.ReparsePoint) != 0)
                return false;
        }
        catch (FileNotFoundException) { return false; }

        try
        {
            if ((File.GetAttributes(dstFile) & FileAttributes.ReparsePoint) != 0)
                return false;
            return false;
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }

        var dstParent = Path.GetDirectoryName(dstFile);
        if (!string.IsNullOrEmpty(dstParent))
        {
            Directory.CreateDirectory(dstParent);
            var resolvedParent = WindowsPathSafety.ResolveFinalPathWithAncestors(dstParent);
            var fullParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dstParent));
            if (!string.Equals(resolvedParent, fullParent, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Destination directory traverses a reparse point: '{dstParent}'.");
        }

        var tmpPath = $"{dstFile}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(srcFile, tmpPath, overwrite: false);
            if (File.Exists(dstFile))
            {
                TryDeleteTemp(tmpPath);
                return false;
            }

            try
            {
                File.Move(tmpPath, dstFile, overwrite: false);
                return true;
            }
            catch (IOException) when (File.Exists(dstFile))
            {
                TryDeleteTemp(tmpPath);
                return false;
            }
        }
        catch
        {
            TryDeleteTemp(tmpPath);
            throw;
        }
    }

    private static void TryDeleteTemp(string tmpPath)
    {
        try
        {
            if (File.Exists(tmpPath))
                File.Delete(tmpPath);
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Paths] Could not remove temp file '{tmpPath}': {ex.Message}");
        }
    }

    /// <summary>
    /// Copies launcher data from <paramref name="sourceDir"/> into <paramref name="targetDir"/> without ever
    /// deleting source files, following reparse points, or overwriting existing files at the destination.
    /// </summary>
    public static (bool Ok, string? Error, int CopiedFiles) CopyDataRootSafely(
        string sourceDir,
        string targetDir,
        CancellationToken ct = default)
    {
        var (valid, normalizedTarget) = ValidateDataRootCandidate(sourceDir, targetDir);
        if (!valid || normalizedTarget == null)
            return (false, "Invalid target folder.", 0);

        var normalizedSource = NormalizeDataRootPath(sourceDir);
        if (normalizedSource == null)
            return (false, "Invalid source folder.", 0);

        int copied = 0;
        try
        {
            Directory.CreateDirectory(normalizedTarget);
            if (!Directory.Exists(normalizedSource))
                return (true, null, 0);

            var filesToCopy = new List<(string Src, string Dst, long Size)>();
            long totalBytesToCopy = 0;
            var stack = new Stack<string>();
            stack.Push(normalizedSource);

            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var currentDir = stack.Pop();

                foreach (var subDir in Directory.EnumerateDirectories(currentDir))
                {
                    ct.ThrowIfCancellationRequested();
                    var subRel = Path.GetRelativePath(normalizedSource, subDir);
                    if (ShouldSkipDataRootMigrationDir(subRel))
                        continue;

                    if ((new DirectoryInfo(subDir).Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;

                    stack.Push(subDir);
                }

                foreach (var srcFile in Directory.EnumerateFiles(currentDir))
                {
                    ct.ThrowIfCancellationRequested();
                    var rel = Path.GetRelativePath(normalizedSource, srcFile);
                    if (ShouldSkipDataRootMigrationEntry(rel))
                        continue;

                    var info = new FileInfo(srcFile);
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;

                    var dstFile = Path.Combine(normalizedTarget, rel);
                    if (File.Exists(dstFile))
                        continue;

                    filesToCopy.Add((srcFile, dstFile, info.Length));
                    totalBytesToCopy += info.Length;
                }
            }

            if (totalBytesToCopy > 0 && !HasSufficientDiskSpace(normalizedTarget, totalBytesToCopy))
                return (false, "Not enough free disk space on the target drive.", 0);

            foreach (var (srcFile, dstFile, _) in filesToCopy)
            {
                ct.ThrowIfCancellationRequested();
                if (CopyFileNoOverwriteAtomic(srcFile, dstFile))
                    copied++;
            }

            return (true, null, copied);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            LauncherLog.Error($"[Paths] Failed copying data root from '{normalizedSource}' to '{normalizedTarget}'", ex);
            return (false, ex.Message, copied);
        }
    }

    private static bool HasSufficientDiskSpace(string targetDir, long requiredBytes)
    {
        try
        {
            var root = Path.GetPathRoot(targetDir);
            if (string.IsNullOrWhiteSpace(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
                return true;

            var drive = new DriveInfo(root);
            return drive.AvailableFreeSpace >= requiredBytes;
        }
        catch
        {
            return true;
        }
    }

    private static bool ShouldSkipDataRootMigrationDir(string relativePath)
    {
        var parts = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (part.Equals(".zenith_staging", StringComparison.OrdinalIgnoreCase) ||
                part.StartsWith(".install-", StringComparison.OrdinalIgnoreCase) ||
                part.StartsWith(".deleting-", StringComparison.OrdinalIgnoreCase) ||
                part.StartsWith(".mpupdate-", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool ShouldSkipDataRootMigrationEntry(string relativePath)
    {
        var norm = relativePath.Replace('\\', '/');
        var fileName = Path.GetFileName(norm);
        if (norm.Equals(DataRootPointerFileName, StringComparison.OrdinalIgnoreCase) ||
            norm.Equals("crash.log", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("launcher.log", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("launcher.log.old", StringComparison.OrdinalIgnoreCase) ||
            norm.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) ||
            norm.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            return true;

        return ShouldSkipDataRootMigrationDir(norm);
    }

    /// <summary>
    /// Returns a staging parent directory guaranteed to sit on the same volume as <paramref name="targetDir"/>
    /// (falling back to <see cref="AppDataDir"/> when on the default volume) so atomic moves never fail cross-drive.
    /// </summary>
    internal static string StagingParentFor(string? targetDir = null)
    {
        var candidate = !string.IsNullOrWhiteSpace(targetDir) ? targetDir : InstancesDir;
        try
        {
            var fullTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            var defaultRoot = Path.GetPathRoot(Path.GetFullPath(AppDataDir));
            var sharedRoot = Path.GetPathRoot(Path.GetFullPath(SharedRootDir));
            var targetRoot = Path.GetPathRoot(fullTarget);
            if (string.Equals(defaultRoot, targetRoot, StringComparison.OrdinalIgnoreCase))
                return AppDataDir;

            string staging;
            if (string.Equals(sharedRoot, targetRoot, StringComparison.OrdinalIgnoreCase))
            {
                staging = Path.Combine(SharedRootDir, ".zenith_staging");
            }
            else
            {
                var parent = Path.GetDirectoryName(fullTarget);
                var anchor = !string.IsNullOrWhiteSpace(parent) && !string.Equals(parent, targetRoot, StringComparison.OrdinalIgnoreCase)
                    ? parent
                    : (targetRoot ?? fullTarget);
                staging = Path.Combine(anchor, ".zenith_staging");
            }
            Directory.CreateDirectory(staging);
            return staging;
        }
        catch
        {
            return AppDataDir;
        }
    }

    public static string AppDataDir
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(AppDataDirOverride))
                return AppDataDirOverride;

            var envOverride = Environment.GetEnvironmentVariable("ZENITH_APPDATA_DIR");
            if (!string.IsNullOrWhiteSpace(envOverride))
                return envOverride;

            return GetStartupConfiguredDataRoot() ?? DefaultAppDataDir;
        }
    }

    public static string CrashLogPath => Path.Combine(AppDataDir, "crash.log");

    public static string SnowAccumulationFilePath => Path.Combine(AppDataDir, "snow_accumulation.json");
    public static string WeatherAccumulationFilePath => Path.Combine(AppDataDir, "weather_accumulation.json");
    public static string PluginsDir => Path.Combine(AppDataDir, "plugins");
    public static string PluginsStateFilePath => Path.Combine(AppDataDir, "plugins_state.json");
    public static string AccountsFilePath => Path.Combine(AppDataDir, "accounts.json");

    private static bool _configMigrated;

    public static string ConfigFilePath
    {
        get
        {
            var path = Path.Combine(AppDataDir, "launcher_config.json");
            MigrateLegacyConfig(path);
            return path;
        }
    }

    private static void MigrateLegacyConfig(string newPath)
    {
        if (_configMigrated || IsOverridden) return;
        _configMigrated = true;

        try
        {
            if (File.Exists(newPath)) return;

            var legacy = Path.Combine(AppContext.BaseDirectory, "launcher_config.json");
            if (File.Exists(legacy))
            {
                Directory.CreateDirectory(AppDataDir);
                File.Copy(legacy, newPath);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to migrate legacy config, falling back to defaults", ex);
        }
    }

    private static bool _appDataMigrated;

    public static void EnsureAppDataExists()
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            MigrateLegacyAppData();
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to create app data directory", ex);
        }
    }

    private static void MigrateLegacyAppData()
    {
        if (_appDataMigrated || IsOverridden) return;
        _appDataMigrated = true;

        try
        {
            var legacyAppData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CustomMcLauncher");
            if (Directory.Exists(legacyAppData))
            {
                foreach (var file in Directory.GetFiles(legacyAppData, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(legacyAppData, file);
                    var target = Path.Combine(AppDataDir, rel);
                    var targetDir = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(targetDir))
                        Directory.CreateDirectory(targetDir);

                    if (!File.Exists(target))
                    {
                        File.Copy(file, target, false);
                    }
                }
                LauncherLog.Info($"Migrated legacy user data from {legacyAppData} to {AppDataDir}");
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to migrate legacy CustomMcLauncher AppData", ex);
        }
    }
}
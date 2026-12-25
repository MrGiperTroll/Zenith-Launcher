using System;
using System.IO;
using System.Threading;

namespace ZenithLauncher.Services;

public static class ZenithPaths
{
    private const string DataRootPointerFileName = "data_root.txt";

    internal static string? AppDataDirOverride { get; set; }

    private static bool IsOverridden =>
        !string.IsNullOrWhiteSpace(AppDataDirOverride) ||
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ZENITH_APPDATA_DIR"));

    public static string DefaultAppDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".zenith");

    private static string DataRootPointerPath =>
        Path.Combine(DefaultAppDataDir, DataRootPointerFileName);

    public static string DefaultInstancesDir => Path.Combine(AppDataDir, "instances");
    public static string InstancesDir => DefaultInstancesDir;
    public static string SharedRootDir => AppDataDir;

    /// <summary>
    /// Reads the user-selected custom .zenith root path from the default OS AppData pointer file.
    /// Returns null if unset, invalid, or on an unmounted volume so startup safely falls back.
    /// </summary>
    public static string? ReadConfiguredDataRoot()
    {
        try
        {
            var pointer = DataRootPointerPath;
            if (!File.Exists(pointer)) return null;
            var raw = File.ReadAllText(pointer).Trim();
            if (string.IsNullOrWhiteSpace(raw) || !Path.IsPathRooted(raw)) return null;
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
            var volume = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(volume) || !Directory.Exists(volume)) return null;
            if (string.Equals(full, Path.TrimEndingDirectorySeparator(volume), StringComparison.OrdinalIgnoreCase))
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
        Directory.CreateDirectory(DefaultAppDataDir);
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            if (File.Exists(DataRootPointerPath))
                File.Delete(DataRootPointerPath);
            return;
        }

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetPath.Trim()));
        var defaultFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(DefaultAppDataDir));
        if (string.Equals(full, defaultFull, StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(DataRootPointerPath))
                File.Delete(DataRootPointerPath);
            return;
        }

        AtomicFileWriter.WriteAllText(DataRootPointerPath, full);
    }

    /// <summary>
    /// Validates whether <paramref name="targetDir"/> is a safe destination for relocating the .zenith root.
    /// </summary>
    public static (bool Valid, string? NormalizedPath) ValidateDataRootCandidate(string? sourceDir, string? targetDir)
    {
        if (string.IsNullOrWhiteSpace(targetDir) || !Path.IsPathRooted(targetDir))
            return (false, null);

        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDir.Trim()));
        var volume = Path.TrimEndingDirectorySeparator(Path.GetPathRoot(target) ?? string.Empty);
        if (string.IsNullOrWhiteSpace(volume) || string.Equals(target, volume, StringComparison.OrdinalIgnoreCase))
            return (false, null);

        if (!string.IsNullOrWhiteSpace(sourceDir))
        {
            var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceDir.Trim()));
            if (string.Equals(target, source, StringComparison.OrdinalIgnoreCase))
                return (false, null);
            var sourcePrefix = source + Path.DirectorySeparatorChar;
            if (target.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase))
                return (false, null);
        }

        return (true, target);
    }

    /// <summary>
    /// Copies launcher data from <paramref name="sourceDir"/> into <paramref name="targetDir"/> without ever
    /// deleting source files or overwriting existing files at the destination.
    /// </summary>
    public static (bool Ok, string? Error, int CopiedFiles) CopyDataRootSafely(
        string sourceDir,
        string targetDir,
        CancellationToken ct = default)
    {
        var (valid, normalizedTarget) = ValidateDataRootCandidate(sourceDir, targetDir);
        if (!valid || normalizedTarget == null)
            return (false, "Invalid target folder.", 0);

        var normalizedSource = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceDir));
        int copied = 0;
        try
        {
            Directory.CreateDirectory(normalizedTarget);
            if (!Directory.Exists(normalizedSource))
                return (true, null, 0);

            foreach (var srcFile in Directory.EnumerateFiles(normalizedSource, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                var rel = Path.GetRelativePath(normalizedSource, srcFile);
                if (ShouldSkipDataRootMigrationEntry(rel))
                    continue;

                var dstFile = Path.Combine(normalizedTarget, rel);
                var dstParent = Path.GetDirectoryName(dstFile);
                if (!string.IsNullOrEmpty(dstParent))
                    Directory.CreateDirectory(dstParent);

                if (File.Exists(dstFile))
                    continue;

                File.Copy(srcFile, dstFile, overwrite: false);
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

    private static bool ShouldSkipDataRootMigrationEntry(string relativePath)
    {
        var norm = relativePath.Replace('\\', '/');
        if (norm.Equals(DataRootPointerFileName, StringComparison.OrdinalIgnoreCase) ||
            norm.Equals("crash.log", StringComparison.OrdinalIgnoreCase) ||
            norm.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
            return true;

        var parts = norm.Split('/', StringSplitOptions.RemoveEmptyEntries);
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

            return ReadConfiguredDataRoot() ?? DefaultAppDataDir;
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
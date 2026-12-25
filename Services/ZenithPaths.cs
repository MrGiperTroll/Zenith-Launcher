using System;
using System.IO;

namespace ZenithLauncher.Services;

public static class ZenithPaths
{
    internal static string? AppDataDirOverride { get; set; }
    public static string CustomInstancesDirOverride { get; set; } = string.Empty;

    private static bool IsOverridden =>
        !string.IsNullOrWhiteSpace(AppDataDirOverride) ||
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ZENITH_APPDATA_DIR"));

    public static string DefaultInstancesDir => Path.Combine(AppDataDir, "instances");

    public static string InstancesDir
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(CustomInstancesDirOverride) &&
                Path.IsPathRooted(CustomInstancesDirOverride))
            {
                return Path.GetFullPath(CustomInstancesDirOverride.Trim());
            }
            return DefaultInstancesDir;
        }
    }

    public static string SharedRootDir =>
        !string.IsNullOrWhiteSpace(CustomInstancesDirOverride) && Path.IsPathRooted(CustomInstancesDirOverride)
            ? Path.GetFullPath(CustomInstancesDirOverride.Trim())
            : AppDataDir;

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

            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".zenith");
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
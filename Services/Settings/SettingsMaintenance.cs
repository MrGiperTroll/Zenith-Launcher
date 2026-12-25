using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace ZenithLauncher.Services.Settings;

internal static class SettingsMaintenance
{
    public static async Task<long> ClearCacheAsync(IReadOnlyCollection<string>? activeInstanceIds = null)
    {
        long bytesFreed = 0;
        var activeIds = activeInstanceIds != null && activeInstanceIds.Count > 0
            ? new HashSet<string>(activeInstanceIds, StringComparer.OrdinalIgnoreCase)
            : null;

        await Task.Run(() =>
        {
            var appDataDir = ZenithPaths.AppDataDir;
            var protectedInstalledDir = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(Path.Combine(appDataDir, "cache", "installed")));
            var targetDirs = new[]
            {
                Path.Combine(appDataDir, "cache"),
                Path.Combine(appDataDir, "temp"),
                Path.Combine(appDataDir, "logs")
            };

            foreach (var dir in targetDirs)
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    var rootInfo = new DirectoryInfo(dir);
                    if ((rootInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;

                    var stack = new Stack<DirectoryInfo>();
                    stack.Push(rootInfo);

                    while (stack.Count > 0)
                    {
                        var current = stack.Pop();
                        var currentFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(current.FullName));
                        if (string.Equals(currentFull, protectedInstalledDir, StringComparison.OrdinalIgnoreCase))
                            continue;

                        try
                        {
                            foreach (var subDir in current.EnumerateDirectories())
                            {
                                if ((subDir.Attributes & FileAttributes.ReparsePoint) != 0)
                                    continue;

                                var subFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(subDir.FullName));
                                if (string.Equals(subFull, protectedInstalledDir, StringComparison.OrdinalIgnoreCase))
                                    continue;

                                stack.Push(subDir);
                            }

                            foreach (var file in current.EnumerateFiles())
                            {
                                try
                                {
                                    if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                                        continue;
                                    if (ShouldPreserveFile(file.Name, activeIds))
                                        continue;

                                    var fileLength = file.Length;
                                    file.Delete();
                                    bytesFreed += fileLength;
                                }
                                catch (Exception ex)
                                {
                                    LauncherLog.Warn($"Failed to delete cache file '{file.FullName}': {ex.Message}");
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            LauncherLog.Warn($"Failed to enumerate cache directory '{current.FullName}': {ex.Message}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    LauncherLog.Warn($"Failed to enumerate cache directory '{dir}': {ex.Message}");
                }
            }
        });

        CatalogFirstPageCache.Clear();
        ModrinthApiService.ClearMemoryCache();

        return bytesFreed;
    }

    private static bool ShouldPreserveFile(string fileName, HashSet<string>? activeIds)
    {
        if (fileName.Equals("launcher.log", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("launcher.log.old", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("crash.log", StringComparison.OrdinalIgnoreCase))
            return true;

        if (activeIds != null &&
            fileName.StartsWith("instance_", StringComparison.OrdinalIgnoreCase) &&
            fileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
        {
            var id = fileName["instance_".Length..^".log".Length];
            if (activeIds.Contains(id))
                return true;
        }

        return false;
    }
}

using System;
using System.IO;
using System.Threading.Tasks;

namespace ZenithLauncher.Services.Settings;

internal static class SettingsMaintenance
{
    public static async Task<long> ClearCacheAsync()
    {
        long bytesFreed = 0;

        await Task.Run(() =>
        {
            var targetDirs = new[]
            {
                Path.Combine(ZenithPaths.AppDataDir, "cache"),
                Path.Combine(ZenithPaths.AppDataDir, "temp"),
                Path.Combine(ZenithPaths.AppDataDir, "logs")
            };

            foreach (var dir in targetDirs)
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    var di = new DirectoryInfo(dir);
                    foreach (var file in di.GetFiles("*", SearchOption.AllDirectories))
                    {
                        try
                        {
                            if (file.Name.Equals("launcher.log", StringComparison.OrdinalIgnoreCase)) continue;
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
                    LauncherLog.Warn($"Failed to enumerate cache directory '{dir}': {ex.Message}");
                }
            }
        });

        CatalogFirstPageCache.Clear();
        ModrinthApiService.ClearMemoryCache();

        return bytesFreed;
    }
}

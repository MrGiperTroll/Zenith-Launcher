using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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

    public static string PackFolder(string root, string world) =>
        Path.Combine(root, "saves", world, "datapacks");

    public static bool OpenPackFolder(InstanceModel instance, string world)
    {
        var root = FolderOpener.ResolveInstanceFolderPath(instance);
        if (string.IsNullOrWhiteSpace(root)) return false;
        FolderOpener.EnsureAndOpen(PackFolder(root, world));
        return true;
    }

    public static bool ReadPacks(string root, string world, Action<InstanceFileEntry> add)
    {
        if (string.IsNullOrWhiteSpace(world)) return false;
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
        if (Directory.Exists(entry.FullPath)) Directory.Delete(entry.FullPath, true);
        else if (File.Exists(entry.FullPath)) File.Delete(entry.FullPath);
    }

    public static void OpenPack(string path) =>
        Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });

    public static Task DeleteWorldAsync(InstanceFileEntry world) =>
        Task.Run(() =>
        {
            try
            {
                if (Directory.Exists(world.FullPath))
                    Directory.Delete(world.FullPath, true);
            }
            catch (Exception ex)
            {
                LauncherLog.Error($"Failed to delete world '{world.Name}'", ex);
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
        string? quickPlayArg = null;
        if (IsModernQuickPlaySupported(version))
        {
            quickPlayArg = $"--quickPlaySingleplayer \"{worldFolder}\"";
        }
        return quickPlayArg;
    }
}

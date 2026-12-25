using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Instances;

internal sealed class InstanceEditorFiles(InstanceModel instance, IInstanceService instances)
{
    private const long MaxIconFileBytes = 10L * 1024 * 1024;
    private static readonly HashSet<string> AllowedIconExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".ico"
    };

    public string Mods => Path.Combine(instance.Path, "mods");
    public string Resources => Path.Combine(instance.Path, "resourcepacks");
    public string Shaders => Path.Combine(instance.Path, "shaderpacks");
    public string Worlds => Path.Combine(instance.Path, "saves");
    public string Screenshots => Path.Combine(instance.Path, "screenshots");

    public async Task<(string Directory, IReadOnlyList<ModConflict> Conflicts)> AuditAsync()
    {
        var dir = Mods;
        return (dir, await Task.Run(() => ModConflictAudit.AnalyzeDirectory(dir)));
    }

    public static (long Bytes, DateTime Modified) Stat(string path)
    {
        var file = new FileInfo(path);
        return (file.Length, file.LastWriteTime);
    }

    public void DeleteMod(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        var modsDir = Mods;
        if (!WindowsPathSafety.IsDirectChildOf(path, modsDir))
            throw new InvalidOperationException($"Refused to delete mod outside '{modsDir}'.");
        var resolvedMods = WindowsPathSafety.ResolveFinalPathWithAncestors(modsDir);
        var resolvedParent = WindowsPathSafety.ResolveFinalPathWithAncestors(
            Path.GetDirectoryName(WindowsPathSafety.NormalizeFullPath(path))!);
        if (!string.Equals(resolvedParent, resolvedMods, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Refused to delete mod outside '{modsDir}'.");

        var op = instance.Operations?.Begin(PluginApi.PluginOperationKind.ModDelete, instance.Id, Path.GetFileName(path), "delete");
        Plugins.PluginOperations.BackupIfRequested(op, instance.Path, path);
        File.Delete(path);
        instance.Operations?.Complete(op);
    }

    public bool OpenFolder()
    {
        var target = FolderOpener.ResolveInstanceFolderPath(instance);
        if (!FolderOpener.EnsureAndOpen(target)) return false;
        if (string.IsNullOrWhiteSpace(instance.Path) && !string.IsNullOrWhiteSpace(target))
            instance.Path = target;
        return true;
    }

    internal static string CopyIconFile(string instancePath, string srcFile)
    {
        if (string.IsNullOrWhiteSpace(instancePath) || WindowsPathSafety.HasAlternateDataStream(instancePath))
            throw new InvalidDataException("Invalid instance folder path.");
        if (string.IsNullOrWhiteSpace(srcFile) || WindowsPathSafety.HasAlternateDataStream(srcFile))
            throw new InvalidDataException("Invalid icon file path.");

        var srcInfo = new FileInfo(srcFile);
        if (!srcInfo.Exists)
            throw new FileNotFoundException("Selected icon file was not found.", srcFile);
        if (srcInfo.Length > MaxIconFileBytes)
            throw new InvalidDataException($"Icon file exceeds maximum allowed size of {MaxIconFileBytes / (1024 * 1024)} MB.");

        var targetExt = srcInfo.Extension.ToLowerInvariant();
        if (!AllowedIconExtensions.Contains(targetExt))
            throw new InvalidDataException($"Unsupported icon file extension '{targetExt}'.");

        Directory.CreateDirectory(instancePath);
        var destIcon = Path.Combine(instancePath, $"icon{targetExt}");
        if (!WindowsPathSafety.IsDirectChildOf(destIcon, instancePath))
            throw new InvalidDataException("Icon destination escapes instance folder.");

        var srcNormalized = WindowsPathSafety.NormalizeFullPath(srcInfo.FullName);
        var destNormalized = WindowsPathSafety.NormalizeFullPath(destIcon);
        if (string.Equals(srcNormalized, destNormalized, StringComparison.OrdinalIgnoreCase))
            return destIcon;
        if (File.Exists(destIcon))
        {
            var srcResolved = WindowsPathSafety.ResolveFinalPathWithAncestors(srcNormalized);
            var destResolved = WindowsPathSafety.ResolveFinalPathWithAncestors(destNormalized);
            if (string.Equals(srcResolved, destResolved, StringComparison.OrdinalIgnoreCase))
                return destIcon;
        }

        var tempIcon = $"{destIcon}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(srcInfo.FullName, tempIcon, overwrite: false);
            FileRetry.MoveFile(tempIcon, destIcon, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempIcon)) File.Delete(tempIcon); }
            catch (Exception cleanup) { LauncherLog.Warn($"Icon temp cleanup failed: {cleanup.Message}"); }
            throw;
        }
        return destIcon;
    }

    public Task ChangeIconAsync(string srcFile)
    {
        var destIcon = CopyIconFile(instance.Path, srcFile);
        instance.IconPath = destIcon;
        return instances.SaveInstanceAsync(instance);
    }

    public Task SaveNameAsync()
    {
        if (string.IsNullOrWhiteSpace(instance.Name)) instance.Name = "Profile";
        return instances.SaveInstanceAsync(instance);
    }
}

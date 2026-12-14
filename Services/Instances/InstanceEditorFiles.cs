using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Instances;

internal sealed class InstanceEditorFiles(InstanceModel instance, IInstanceService instances)
{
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
        if (!File.Exists(path)) return;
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

    public Task ChangeIconAsync(string srcFile)
    {
        var targetExt = Path.GetExtension(srcFile);
        var destIcon = Path.Combine(instance.Path, $"icon{targetExt}");
        Directory.CreateDirectory(instance.Path);
        File.Copy(srcFile, destIcon, true);
        instance.IconPath = destIcon;
        return instances.SaveInstanceAsync(instance);
    }

    public Task SaveNameAsync()
    {
        if (string.IsNullOrWhiteSpace(instance.Name)) instance.Name = "Profile";
        return instances.SaveInstanceAsync(instance);
    }
}

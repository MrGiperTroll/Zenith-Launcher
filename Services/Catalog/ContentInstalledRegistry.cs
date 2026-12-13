using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ZenithLauncher.Models;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.Services.Catalog;

/// <summary>
/// Persists and queries per-instance installed content mappings (%AppData%\.zenith\cache\installed\{hash}.json)
/// and resolves installed/deleted artifacts inside an instance folder.
/// </summary>
public static class ContentInstalledRegistry
{
    public static string GetRegistryPath(string instancePath)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(instancePath)))[..12];
        return Path.Combine(ZenithPaths.AppDataDir, "cache", "installed", $"{hash}.json");
    }

    public static Dictionary<string, string> LoadMap(string instancePath)
    {
        var path = GetRegistryPath(instancePath);
        if (!File.Exists(path)) return new(StringComparer.OrdinalIgnoreCase);
        try
        {
            var raw = JsonSerializer.Deserialize(File.ReadAllText(path), LauncherJsonContext.Default.DictionaryStringString);
            return raw != null ? new Dictionary<string, string>(raw, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    public static void SaveMap(string instancePath, Dictionary<string, string> map)
    {
        var path = GetRegistryPath(instancePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicFileWriter.WriteAllText(path, JsonSerializer.Serialize(map, LauncherJsonContext.Default.DictionaryStringString));
    }

    public static void MarkInstalled(string instancePath, string projectId, string fileName)
    {
        var map = LoadMap(instancePath);
        map[projectId] = fileName;
        SaveMap(instancePath, map);
    }

    public static bool IsMarkedInstalled(string instancePath, ContentType contentType, string selectedWorld, string projectId)
    {
        var map = LoadMap(instancePath);
        if (!map.TryGetValue(projectId, out var savedFile)) return false;
        var targetFolder = contentType.InstallFolder(instancePath, selectedWorld);
        var fullPath = Path.Combine(targetFolder, savedFile);
        if (File.Exists(fullPath) || Directory.Exists(fullPath)) return true;
        if (File.Exists(fullPath + ".disabled") || Directory.Exists(fullPath + ".disabled")) return true;
        // A missing or temporarily inaccessible file is not a successful uninstall.
        return false;
    }

    public static void UpdateInstalledFlags(
        string instancePath,
        ContentType contentType,
        string selectedWorld,
        IEnumerable<ModrinthProjectItemViewModel> results)
    {
        var resolved = ResolveInstalledStates(instancePath, contentType, selectedWorld, results);
        foreach (var (item, isInstalled) in resolved)
            item.IsInstalled = isInstalled;
    }

    public static List<(ModrinthProjectItemViewModel Item, bool IsInstalled)> ResolveInstalledStates(
        string instancePath,
        ContentType contentType,
        string selectedWorld,
        IEnumerable<ModrinthProjectItemViewModel> results)
    {
        var items = results as IReadOnlyList<ModrinthProjectItemViewModel> ?? results.ToList();
        var states = new List<(ModrinthProjectItemViewModel Item, bool IsInstalled)>(items.Count);
        if (items.Count == 0)
            return states;

        var targetFolder = contentType.InstallFolder(instancePath, selectedWorld);
        if (!Directory.Exists(targetFolder))
        {
            foreach (var p in items) states.Add((p, false));
            return states;
        }

        var map = LoadMap(instancePath);
        foreach (var item in items)
            states.Add((item, ResolveArtifact(map, targetFolder, contentType, selectedWorld, item) != null));
        return states;
    }

    private static string? ResolveArtifact(Dictionary<string, string> map, string folder, ContentType type,
        string world, ModrinthProjectItemViewModel project)
    {
        if (type == ContentType.DataPack && (string.IsNullOrWhiteSpace(world) || world is "." or ".." ||
            Path.GetFileName(world) != world)) return null;
        var tracked = map.TryGetValue(project.ProjectId, out var saved);
        var name = tracked ? saved : InstanceContentService.ExactFileName(project);
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || Path.GetFileName(name) != name)
            return null;

        if (map.Any(entry => !string.Equals(entry.Key, project.ProjectId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.Value, name, StringComparison.OrdinalIgnoreCase))) return null;
        var path = Path.Combine(folder, name);
        if (type == ContentType.World)
            return tracked && Directory.Exists(path) ? path : null;
        if (File.Exists(path)) return path;
        return File.Exists(path + ".disabled") ? path + ".disabled" : null;
    }

    public static bool DeleteInstalledProject(
        string instancePath,
        ContentType contentType,
        string selectedWorld,
        ModrinthProjectItemViewModel project)
    {
        var folder = contentType.InstallFolder(instancePath, selectedWorld);
        var map = LoadMap(instancePath);
        var path = ResolveArtifact(map, folder, contentType, selectedWorld, project);
        if (path == null) return false;

        // File-system errors propagate to the command. Never forget a failed deletion.
        if (contentType == ContentType.World)
            Directory.Delete(path, recursive: true);
        else
            File.Delete(path);
        if (map.Remove(project.ProjectId)) SaveMap(instancePath, map);
        return true;
    }
}

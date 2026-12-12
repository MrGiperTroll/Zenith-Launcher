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
        File.WriteAllText(path, JsonSerializer.Serialize(map, LauncherJsonContext.Default.DictionaryStringString));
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
        map.Remove(projectId);
        SaveMap(instancePath, map);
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

        HashSet<string> installedLower;
        try
        {
            var files = Directory.GetFiles(targetFolder).Select(f => Path.GetFileName(f).ToLowerInvariant()).ToList();
            var dirs = Directory.GetDirectories(targetFolder).Select(d => Path.GetFileName(d).ToLowerInvariant()).ToList();
            installedLower = new HashSet<string>(files.Concat(dirs), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to scan installed content in '{targetFolder}': {ex.Message}");
            return states;
        }

        var installedMap = LoadMap(instancePath);
        foreach (var p in items)
        {
            if (installedMap.TryGetValue(p.ProjectId, out var savedFile))
            {
                var fullPath = Path.Combine(targetFolder, savedFile);
                if (File.Exists(fullPath) || Directory.Exists(fullPath) || File.Exists(fullPath + ".disabled"))
                {
                    states.Add((p, true));
                    continue;
                }
                var savedLower = savedFile.ToLowerInvariant();
                if (installedLower.Contains(savedLower) || installedLower.Contains(savedLower + ".disabled"))
                {
                    states.Add((p, true));
                    continue;
                }
            }

            var slugNorm = p.Slug?.ToLowerInvariant().Replace("-", "").Replace("_", "") ?? "";
            bool isInstalled = false;
            if (!string.IsNullOrWhiteSpace(slugNorm) && slugNorm.Length > 3)
            {
                isInstalled = installedLower.Any(f =>
                {
                    var baseName = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                    if (baseName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                        baseName = Path.GetFileNameWithoutExtension(baseName);
                    var fNorm = baseName.Replace("-", "").Replace("_", "");
                    return fNorm == slugNorm || fNorm.StartsWith(slugNorm);
                });
            }
            states.Add((p, isInstalled));
        }

        return states;
    }

    public static bool DeleteInstalledProject(
        string instancePath,
        ContentType contentType,
        string selectedWorld,
        ModrinthProjectItemViewModel project)
    {
        var targetFolder = contentType.InstallFolder(instancePath, selectedWorld);
        var deleted = false;

        var map = LoadMap(instancePath);
        if (map.TryGetValue(project.ProjectId, out var savedFile))
        {
            DeleteResolved(Path.Combine(targetFolder, savedFile), ref deleted);
            map.Remove(project.ProjectId);
            SaveMap(instancePath, map);
        }

        if (!deleted)
        {
            var slugNorm = project.Slug?.ToLowerInvariant().Replace("-", "").Replace("_", "") ?? "";
            if (Directory.Exists(targetFolder) && !string.IsNullOrWhiteSpace(slugNorm) && slugNorm.Length > 3)
            {
                foreach (var f in Directory.GetFiles(targetFolder))
                {
                    var baseName = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                    if (baseName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                        baseName = Path.GetFileNameWithoutExtension(baseName);
                    var fNorm = baseName.Replace("-", "").Replace("_", "");
                    if (fNorm == slugNorm || fNorm.StartsWith(slugNorm))
                    {
                        CatalogDownloadHelper.SafeDeleteFile(f);
                        deleted = true;
                    }
                }
                foreach (var d in Directory.GetDirectories(targetFolder))
                {
                    var baseName = Path.GetFileName(d).ToLowerInvariant();
                    if (baseName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                        baseName = baseName[..^".disabled".Length];
                    var dNorm = baseName.Replace("-", "").Replace("_", "");
                    if (dNorm == slugNorm || dNorm.StartsWith(slugNorm))
                    {
                        CatalogDownloadHelper.SafeDeleteDir(d);
                        deleted = true;
                    }
                }
            }
        }

        return deleted;
    }

    private static bool DeleteResolved(string path, ref bool deleted)
    {
        if (File.Exists(path)) { CatalogDownloadHelper.SafeDeleteFile(path); deleted = true; return true; }
        if (Directory.Exists(path)) { CatalogDownloadHelper.SafeDeleteDir(path); deleted = true; return true; }
        var disabled = path + ".disabled";
        if (File.Exists(disabled)) { CatalogDownloadHelper.SafeDeleteFile(disabled); deleted = true; return true; }
        if (Directory.Exists(disabled)) { CatalogDownloadHelper.SafeDeleteDir(disabled); deleted = true; return true; }
        return false;
    }
}

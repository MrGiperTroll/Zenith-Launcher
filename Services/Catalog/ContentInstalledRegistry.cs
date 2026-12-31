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
/// Persists and queries per-instance installed content mappings in a portable profile-local file
/// and resolves installed/deleted artifacts inside an instance folder.
/// </summary>
public static partial class ContentInstalledRegistry
{
    private static readonly object Gate = new();
    internal const string FileName = ".zenith-installed.json";
    public static string GetRegistryPath(string instancePath) => Path.Combine(instancePath, FileName);

    private static string LegacyPath(string instancePath)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(instancePath)))[..12];
        return Path.Combine(ZenithPaths.AppDataDir, "cache", "installed", $"{hash}.json");
    }

    internal static void MigrateLegacy(string oldRoot, string newRoot)
    {
        lock (Gate)
        {
            var legacy = LegacyPath(oldRoot);
            var path = GetRegistryPath(newRoot);
            if (!File.Exists(path) && File.Exists(legacy) && Directory.Exists(newRoot))
            {
                AtomicFileWriter.WriteAllText(path, File.ReadAllText(legacy));
                File.Delete(legacy);
            }
        }
    }

    public static Dictionary<string, string> LoadMap(string instancePath)
    {
        lock (Gate)
        {
            MigrateLegacy(instancePath, instancePath);
            var path = GetRegistryPath(instancePath);
            if (!File.Exists(path)) return new(StringComparer.OrdinalIgnoreCase);
            // A malformed registry is not empty. Never replace it during read-modify-write.
            var raw = JsonSerializer.Deserialize(File.ReadAllText(path), LauncherJsonContext.Default.DictionaryStringString)
                ?? throw new InvalidDataException(path);
            return new(raw, StringComparer.OrdinalIgnoreCase);
        }
    }

    public static void SaveMap(string instancePath, Dictionary<string, string> map)
    {
        lock (Gate)
            AtomicFileWriter.WriteAllText(GetRegistryPath(instancePath), JsonSerializer.Serialize(map, LauncherJsonContext.Default.DictionaryStringString));
    }

    // Unprefixed nonnumeric IDs remain the Modrinth namespace for legacy readers.
    // Numeric legacy IDs belong to CurseForge; numeric Modrinth IDs need an explicit prefix.
    private static string Key(string id, ContentSource source, string world)
    {
        var key = source == ContentSource.Plugin ? "plugin:" + id : source == ContentSource.CurseForge
            ? "cf-" + (id.StartsWith("cf-", StringComparison.OrdinalIgnoreCase) ? id[3..] : id)
            : id.All(char.IsDigit) || id.StartsWith("cf-", StringComparison.OrdinalIgnoreCase) ? "mr:" + id : id;
        return world.Length == 0 ? key : $"world:{Uri.EscapeDataString(world)}:{key}";
    }

    private static string Lookup(Dictionary<string, string> map, string id, ContentSource source, string world)
    {
        var key = Key(id, source, world);
        if (map.ContainsKey(key)) return key;
        var legacy = Key(id, source, "");
        if (map.ContainsKey(legacy)) return legacy;
        if (source == ContentSource.CurseForge && legacy[3..].All(char.IsDigit) && map.ContainsKey(legacy[3..])) return legacy[3..];
        return key;
    }

    public static void MarkInstalled(string instancePath, string projectId, string fileName,
        ContentSource source = ContentSource.All, string world = "")
    {
        lock (Gate)
        {
            var map = LoadMap(instancePath);
            if (source == ContentSource.All)
                source = projectId.All(char.IsDigit) || projectId.StartsWith("cf-", StringComparison.OrdinalIgnoreCase)
                    ? ContentSource.CurseForge : ContentSource.Modrinth;
            var key = Key(projectId, source, world);
            if (source == ContentSource.CurseForge && world.Length == 0 && key[3..].All(char.IsDigit)) map.Remove(key[3..]);
            map[key] = fileName;
            SaveMap(instancePath, map);
        }
    }

    internal static void MarkModsInstalled(string root, ContentSource source,
        IEnumerable<(string Id, ModrinthVersionDownload Version)> plan)
    {
        lock (Gate)
        {
            var map = LoadMap(root);
            foreach (var (id, version) in plan)
            {
                var key = Key(id, source, "");
                if (source == ContentSource.CurseForge && key[3..].All(char.IsDigit)) map.Remove(key[3..]);
                map[key] = version.FileName;
            }
            SaveMap(root, map);
        }
    }

    public static bool IsMarkedInstalled(string instancePath, ContentType contentType, string selectedWorld, string projectId,
        ContentSource source = ContentSource.Modrinth)
    {
        var map = LoadMap(instancePath);
        var key = Lookup(map, projectId, source, contentType == ContentType.DataPack ? selectedWorld : "");
        if (!map.TryGetValue(key, out var savedFile) || Path.GetFileName(savedFile) != savedFile ||
            string.IsNullOrWhiteSpace(savedFile) || savedFile is "." or "..") return false;
        var fullPath = Path.Combine(contentType.InstallFolder(instancePath, selectedWorld), savedFile);
        return File.Exists(fullPath) || Directory.Exists(fullPath) || File.Exists(fullPath + ".disabled");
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
        var flags = ResolveFlags(instancePath, contentType, selectedWorld, items.Select(CatalogFirstPageCache.Snapshot).ToList());
        return items.Select((item, index) => (item, flags[index])).ToList();
    }

    internal static bool[] ResolveFlags(string instancePath, ContentType contentType, string selectedWorld,
        IReadOnlyList<CatalogHit> items, Func<bool>? stale = null)
    {
        var flags = new bool[items.Count];
        if (items.Count == 0 || stale?.Invoke() == true) return flags;
        var folder = contentType.InstallFolder(instancePath, selectedWorld);
        if (!Directory.Exists(folder)) return flags;
        var map = LoadMap(instancePath);
        // Single installs/deletions need only one linear scan. A page should not
        // repeat that scan for every card. This index lives for this batch only.
        Dictionary<string, string?>? owners = null;
        if (items.Count > 1 && map.Count > 0)
        {
            var scope = contentType == ContentType.DataPack ? selectedWorld : "";
            var prefix = scope.Length == 0 ? "" : $"world:{Uri.EscapeDataString(scope)}:";
            owners = new(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in map)
            {
                if (stale?.Invoke() == true) return flags;
                if (string.IsNullOrEmpty(entry.Value) || !InScope(entry.Key, prefix)) continue;
                if (!owners.TryAdd(entry.Value, entry.Key)) owners[entry.Value] = null; // shared filename
            }
        }
        for (int i = 0; i < items.Count && stale?.Invoke() != true; i++)
            flags[i] = ResolveArtifact(map, folder, contentType, selectedWorld, items[i], owners) != null;
        return flags;
    }

    private static bool InScope(string key, string prefix) => prefix.Length == 0
        ? !key.StartsWith("world:", StringComparison.OrdinalIgnoreCase)
        : key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    private static string? ResolveArtifact(Dictionary<string, string> map, string folder, ContentType type,
        string world, CatalogHit project, Dictionary<string, string?>? owners = null)
    {
        if (type == ContentType.DataPack && (string.IsNullOrWhiteSpace(world) || world is "." or ".." ||
            Path.GetFileName(world) != world)) return null;
        var scope = type == ContentType.DataPack ? world : "";
        var key = Lookup(map, project.ProjectId, project.Source, scope);
        var tracked = map.TryGetValue(key, out var saved);
        var name = tracked ? saved : InstanceContentService.ExactFileName(project);
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || Path.GetFileName(name) != name)
            return null;

        if (owners != null)
        {
            if (owners.TryGetValue(name, out var owner) && !string.Equals(owner, key, StringComparison.OrdinalIgnoreCase))
                return null;
        }
        else
        {
            var prefix = scope.Length == 0 ? "" : $"world:{Uri.EscapeDataString(scope)}:";
            if (map.Any(entry => !string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase) &&
                InScope(entry.Key, prefix) && string.Equals(entry.Value, name, StringComparison.OrdinalIgnoreCase))) return null;
        }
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
        ModrinthProjectItemViewModel project) =>
        DeleteArtifact(instancePath, contentType, selectedWorld, CatalogFirstPageCache.Snapshot(project));

    internal static bool HasMod(string root, string project, ContentSource source)
    {
        var map = LoadMap(root);
        return map.ContainsKey(Lookup(map, project, source, ""));
    }

    internal static string? FindTrackedModFile(string root, string projectId, ContentSource source)
    {
        lock (Gate)
        {
            var map = LoadMap(root);
            var key = Lookup(map, projectId, source, "");
            if (!map.TryGetValue(key, out var saved) || !WindowsPathSafety.IsSinglePathSegment(saved))
                return null;
            return saved;
        }
    }

    internal static bool DeleteArtifact(string instancePath, ContentType contentType, string selectedWorld, CatalogHit project,
        PluginApi.PluginOperation? operation = null)
    {
        lock (Gate)
        {
            var folder = contentType.InstallFolder(instancePath, selectedWorld);
            var map = LoadMap(instancePath);
            var path = ResolveArtifact(map, folder, contentType, selectedWorld, project);
            if (path == null) return false;
            Plugins.PluginOperations.BackupIfRequested(operation, instancePath, path);

            // File-system errors propagate to the command. Never forget a failed deletion.
            if (contentType == ContentType.World)
                Directory.Delete(path, recursive: true);
            else
                File.Delete(path);
            RemoveKeyLocked(instancePath, map, contentType, selectedWorld, project);
            return true;
        }
    }

    internal static void RemoveEntry(string instancePath, ContentType contentType, string selectedWorld, CatalogHit project)
    {
        lock (Gate)
        {
            var map = LoadMap(instancePath);
            RemoveKeyLocked(instancePath, map, contentType, selectedWorld, project);
        }
    }

    private static void RemoveKeyLocked(string instancePath, Dictionary<string, string> map, ContentType contentType,
        string selectedWorld, CatalogHit project)
    {
        var key = Lookup(map, project.ProjectId, project.Source, contentType == ContentType.DataPack ? selectedWorld : "");
        if ((contentType != ContentType.DataPack || key.StartsWith("world:", StringComparison.OrdinalIgnoreCase)) &&
            map.Remove(key))
        {
            SaveMap(instancePath, map);
        }
    }
}

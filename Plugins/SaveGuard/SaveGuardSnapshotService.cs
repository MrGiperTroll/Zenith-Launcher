using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using ZenithLauncher.PluginApi;

namespace Zenith.SaveGuard;

public enum SnapshotKind
{
    World,
    Configs
}

public sealed class SnapshotRecord
{
    public string InstanceId { get; init; } = string.Empty;
    public string InstanceName { get; init; } = string.Empty;
    public string FilePath { get; init; } = string.Empty;
    public SnapshotKind Kind { get; init; }
    public string TargetName { get; init; } = string.Empty;
    public DateTime CreatedUtc { get; init; }
    public DateTime CreatedLocal { get; init; }
    public long SizeBytes { get; init; }
    public string SizeMbText => SizeBytes >= 1024 * 1024
        ? $"{SizeBytes / (1024.0 * 1024.0):F1} MB"
        : $"{Math.Max(1, SizeBytes / 1024.0):F0} KB";
}

internal sealed class SaveGuardSnapshotService
{
    private readonly string _pluginId;
    private readonly Func<IPluginHost?> _getHost;
    private readonly Func<int> _getMaxSnapshotsPerTarget;

    public SaveGuardSnapshotService(
        string pluginId,
        Func<IPluginHost?> getHost,
        Func<int> getMaxSnapshotsPerTarget)
    {
        _pluginId = pluginId;
        _getHost = getHost;
        _getMaxSnapshotsPerTarget = getMaxSnapshotsPerTarget;
    }

    public int BackupAllWorldsAndConfigs(PluginInstanceInfo inst, bool isAuto)
    {
        int count = 0;
        foreach (var wDir in GetWorldDirs(inst.Path))
        {
            var worldName = Path.GetFileName(wDir);
            if (!string.IsNullOrWhiteSpace(worldName) && BackupWorld(inst, worldName, isAuto))
                count++;
        }

        if (BackupConfigs(inst, isAuto))
            count++;

        return count;
    }

    public bool BackupWorld(PluginInstanceInfo inst, string worldName, bool isAuto)
    {
        var host = _getHost();
        if (host == null || string.IsNullOrWhiteSpace(inst.Path) || string.IsNullOrWhiteSpace(worldName))
            return false;

        var worldDir = Path.Combine(inst.Path, "saves", worldName);
        if (!Directory.Exists(worldDir))
            return false;

        var bucketDir = GetSnapshotBucketDir(host, inst.Id);
        host.CreateDirectory(bucketDir);
        var safeTarget = SanitizeToken(worldName);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var tag = isAuto ? "auto" : "manual";
        var zipName = $"world__{safeTarget}__{stamp}__{tag}.zip";
        var destZip = Path.Combine(bucketDir, zipName);
        host.ZipDirectory(worldDir, destZip);

        SaveSidecarIndexMeta(bucketDir, zipName, worldName);
        PruneOldSnapshots(host, bucketDir, $"world__{safeTarget}__");
        return true;
    }

    public bool BackupConfigs(PluginInstanceInfo inst, bool isAuto)
    {
        var host = _getHost();
        if (host == null || string.IsNullOrWhiteSpace(inst.Path))
            return false;

        var cfgDir = Path.Combine(inst.Path, "config");
        var optionsTxt = Path.Combine(inst.Path, "options.txt");
        if (!Directory.Exists(cfgDir) && !File.Exists(optionsTxt))
            return false;

        var staging = Path.Combine(host.GetPluginDataDir(_pluginId), "_staging_" + Guid.NewGuid().ToString("N"));
        try
        {
            host.CreateDirectory(staging);
            if (Directory.Exists(cfgDir))
                host.CopyDirectory(cfgDir, Path.Combine(staging, "config"), true);
            if (File.Exists(optionsTxt))
                File.Copy(optionsTxt, Path.Combine(staging, "options.txt"), true);

            var bucketDir = GetSnapshotBucketDir(host, inst.Id);
            host.CreateDirectory(bucketDir);
            var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var tag = isAuto ? "auto" : "manual";
            var zipName = $"configs__all__{stamp}__{tag}.zip";
            var destZip = Path.Combine(bucketDir, zipName);
            host.ZipDirectory(staging, destZip);

            PruneOldSnapshots(host, bucketDir, "configs__all__");
            return true;
        }
        finally
        {
            try { host.DeleteDirectory(staging, true); } catch { }
        }
    }

    public bool RestoreSnapshot(SnapshotRecord snap)
    {
        var host = _getHost();
        if (host == null || !File.Exists(snap.FilePath))
            return false;

        var inst = host.GetInstanceById(snap.InstanceId);
        if (inst == null || string.IsNullOrWhiteSpace(inst.Path))
            return false;

        try
        {
            if (snap.Kind == SnapshotKind.Configs)
            {
                host.UnzipArchive(snap.FilePath, inst.Path, overwrite: true);
                return true;
            }

            var worldDir = Path.Combine(inst.Path, "saves", snap.TargetName);
            var safetyStamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            if (Directory.Exists(worldDir))
            {
                // Preserve a pre-restore safety archive before replacing target world
                var bucketDir = GetSnapshotBucketDir(host, inst.Id);
                var safeTarget = SanitizeToken(snap.TargetName);
                host.ZipDirectory(worldDir, Path.Combine(bucketDir, $"world__{safeTarget}__{safetyStamp}__prerestore.zip"));
                host.DeleteDirectory(worldDir, true);
            }

            host.CreateDirectory(worldDir);
            host.UnzipArchive(snap.FilePath, worldDir, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            host.LogError(_pluginId, $"Restore failed: {ex.Message}");
            return false;
        }
    }

    public List<SnapshotRecord> CollectAllSnapshots()
    {
        var host = _getHost();
        if (host == null) return new List<SnapshotRecord>();
        var list = new List<SnapshotRecord>();
        foreach (var inst in host.GetInstances())
            list.AddRange(CollectInstanceSnapshots(inst));
        return list.OrderByDescending(s => s.CreatedUtc).ToList();
    }

    public List<SnapshotRecord> CollectInstanceSnapshots(PluginInstanceInfo inst)
    {
        var host = _getHost();
        if (host == null) return new List<SnapshotRecord>();
        var bucket = GetSnapshotBucketDir(host, inst.Id);
        if (!Directory.Exists(bucket))
            return new List<SnapshotRecord>();

        var metaMap = LoadSidecarIndexMeta(bucket);
        var result = new List<SnapshotRecord>();

        foreach (var zip in Directory.EnumerateFiles(bucket, "*.zip", SearchOption.TopDirectoryOnly))
        {
            var fi = new FileInfo(zip);
            var parts = Path.GetFileNameWithoutExtension(fi.Name).Split("__");
            if (parts.Length < 2)
                continue;

            var kind = string.Equals(parts[0], "configs", StringComparison.OrdinalIgnoreCase)
                ? SnapshotKind.Configs
                : SnapshotKind.World;

            var targetName = kind == SnapshotKind.Configs
                ? "config + options.txt"
                : (metaMap.TryGetValue(fi.Name, out var exact) ? exact : parts[1]);

            result.Add(new SnapshotRecord
            {
                InstanceId = inst.Id,
                InstanceName = inst.Name,
                FilePath = fi.FullName,
                Kind = kind,
                TargetName = targetName,
                CreatedUtc = fi.LastWriteTimeUtc,
                CreatedLocal = fi.LastWriteTime,
                SizeBytes = fi.Length
            });
        }

        return result.OrderByDescending(r => r.CreatedUtc).ToList();
    }

    public static List<string> GetWorldDirs(string? instancePath)
    {
        if (string.IsNullOrWhiteSpace(instancePath))
            return new List<string>();
        var savesDir = Path.Combine(instancePath, "saves");
        if (!Directory.Exists(savesDir))
            return new List<string>();
        return Directory.EnumerateDirectories(savesDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void PruneOldSnapshots(IPluginHost host, string bucketDir, string prefix)
    {
        int limit = Math.Clamp(_getMaxSnapshotsPerTarget(), 1, 50);
        var matching = Directory.EnumerateFiles(bucketDir, "*.zip", SearchOption.TopDirectoryOnly)
            .Where(f => Path.GetFileName(f).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        for (int i = limit; i < matching.Count; i++)
        {
            try { host.DeleteFile(matching[i]); } catch { }
        }
    }

    private string GetSnapshotBucketDir(IPluginHost host, string instanceId) =>
        Path.Combine(host.GetPluginDataDir(_pluginId), "snapshots", instanceId);

    private static Dictionary<string, string> LoadSidecarIndexMeta(string bucketDir)
    {
        var metaPath = Path.Combine(bucketDir, "targets.json");
        if (!File.Exists(metaPath))
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var json = File.ReadAllText(metaPath);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void SaveSidecarIndexMeta(string bucketDir, string zipName, string originalWorldName)
    {
        try
        {
            var map = LoadSidecarIndexMeta(bucketDir);
            map[zipName] = originalWorldName;
            File.WriteAllText(Path.Combine(bucketDir, "targets.json"), JsonSerializer.Serialize(map));
        }
        catch { }
    }

    private static string SanitizeToken(string raw)
    {
        var chars = raw.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray();
        var s = new string(chars).Trim('_');
        return string.IsNullOrEmpty(s) ? "world" : s;
    }
}

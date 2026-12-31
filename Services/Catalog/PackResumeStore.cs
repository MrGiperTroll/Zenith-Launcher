using System;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Catalog;

internal static class PackResumeStore
{
    private static long _revision;
    internal static long Revision => Interlocked.Read(ref _revision);

    private static string Root => Path.Combine(ZenithPaths.AppDataDir, "cache", "pack-downloads");
    private static string Key(CatalogHit hit) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes($"{hit.Source}/{hit.ProjectId}")));

    internal static void Save(PackTransfer transfer)
    {
        if (transfer.Project.Source == ContentSource.Plugin) return;
        try
        {
            var key = Key(transfer.Project);
            var record = JsonSerializer.Serialize(new[] { key, Path.GetFileName(transfer.Directory), transfer.Url,
                transfer.FileName, transfer.Version, transfer.Sha256, transfer.Sha512, transfer.Sha1, transfer.GameVersion });
            var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(record), Encoding.UTF8.GetBytes(key), DataProtectionScope.CurrentUser);
            AtomicFileWriter.WriteAllText(Path.Combine(Root, key + ".resume"), Convert.ToBase64String(data));
            Interlocked.Increment(ref _revision);
        }
        catch (Exception ex) { LauncherLog.Warn($"Cannot persist pack transfer: {ex.Message}"); }
    }

    // Run off the dispatcher. The usual empty store costs a single directory check,
    // not a filesystem probe for every card. Keep discovery bounded for large stores.
    internal static Dictionary<int, PackTransfer> ReadBatch(IReadOnlyList<CatalogHit> hits, Func<bool> stale)
    {
        var found = new Dictionary<int, PackTransfer>();
        HashSet<string>? keys = null;
        for (int i = 0; i < hits.Count && !stale(); i++)
        {
            var hit = hits[i];
            if (hit.Source == ContentSource.Plugin || hit.ProjectType != "modpack") continue;
            if (keys == null)
            {
                keys = new(StringComparer.OrdinalIgnoreCase);
                try
                {
                    if (!Directory.Exists(Root)) break;
                    foreach (var path in Directory.EnumerateFiles(Root, "*.resume"))
                    {
                        if (stale()) return found;
                        keys.Add(Path.GetFileNameWithoutExtension(path));
                        if (keys.Count > 256) break;
                    }
                    if (keys.Count == 0) break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    LauncherLog.Warn($"Cannot list pack transfers: {ex.Message}");
                    return found;
                }
            }

            if ((keys.Count > 256 || keys.Contains(Key(hit))) && Read(hit) is { } transfer)
                found[i] = transfer;
        }
        return found;
    }

    internal static PackTransfer? Read(CatalogHit hit)
    {
        if (hit.Source == ContentSource.Plugin || hit.ProjectType != "modpack") return null;
        try
        {
            var key = Key(hit);
            var path = Path.Combine(Root, key + ".resume");
            if (new FileInfo(path) is not { Exists: true, Length: > 0 and < 65536 }) return null;
            var data = ProtectedData.Unprotect(Convert.FromBase64String(File.ReadAllText(path)),
                Encoding.UTF8.GetBytes(key), DataProtectionScope.CurrentUser);
            var fields = JsonSerializer.Deserialize<string[]>(data);
            if (fields is not { Length: 9 } || fields[0] != key || !Guid.TryParseExact(fields[1], "N", out _)
                || !WindowsPathSafety.IsSinglePathSegment(fields[3])) return null;
            var folder = Path.Combine(Root, fields[1]);
            if (!Directory.Exists(folder) || !string.Equals(WindowsPathSafety.ResolveFinalPathWithAncestors(folder),
                Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase)) return null;
            return new(hit, fields[2], fields[3], fields[4], fields[5], fields[6], fields[7], folder, fields[8]);
        }
        catch (Exception ex) { LauncherLog.Warn($"Cannot restore pack transfer: {ex.Message}"); return null; }
    }

    internal static void Complete(PackTransfer transfer)
    {
        if (transfer.Project.Source == ContentSource.Plugin) return;
        try
        {
            if (Read(transfer.Project)?.Directory == transfer.Directory)
            {
                File.Delete(Path.Combine(Root, Key(transfer.Project) + ".resume"));
                Interlocked.Increment(ref _revision);
            }
        }
        catch (Exception ex) { LauncherLog.Warn($"Cannot clear pack transfer: {ex.Message}"); }
    }
}

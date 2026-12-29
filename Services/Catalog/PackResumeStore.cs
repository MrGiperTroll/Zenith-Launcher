using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Catalog;

internal static class PackResumeStore
{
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
        }
        catch (Exception ex) { LauncherLog.Warn($"Cannot persist pack transfer: {ex.Message}"); }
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
                File.Delete(Path.Combine(Root, Key(transfer.Project) + ".resume"));
        }
        catch (Exception ex) { LauncherLog.Warn($"Cannot clear pack transfer: {ex.Message}"); }
    }
}

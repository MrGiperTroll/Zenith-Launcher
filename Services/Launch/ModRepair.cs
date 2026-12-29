using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Services.Launch;

internal static class ModRepair
{
    internal static void CheckLocal(string root, CancellationToken ct)
    {
        var mods = Path.Combine(root, "mods");
        if (!Directory.Exists(mods)) return;
        foreach (var path in Directory.EnumerateFiles(mods, "*.jar"))
        {
            ct.ThrowIfCancellationRequested();
            if (!ResilientDownloadService.IsReadableJar(path))
                throw new InvalidDataException(Path.GetFileName(path));
        }
    }

    // Profile-local registries contain project IDs, never trusted download URLs.
    internal static async Task<(int Fixed, int Skipped)> CheckAsync(string root, string? apiKey, CancellationToken ct)
    {
        var mods = Path.Combine(root, "mods");
        if (!Directory.Exists(mods)) return (0, 0);
        var map = ContentInstalledRegistry.LoadMap(root);
        var candidates = map.Where(x => WindowsPathSafety.IsSinglePathSegment(x.Value)
            && x.Value.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(mods, x.Value)))
            .GroupBy(x => x.Value, StringComparer.OrdinalIgnoreCase).ToArray();
        var fixedCount = 0;
        var skipped = Directory.EnumerateFiles(mods, "*.jar").Count() - candidates.Length;
        var job = Preparation.Current;
        job?.Start(candidates.Length, 0);
        foreach (var group in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var path = Path.Combine(mods, group.Key);
            job?.Receiving(group.Key, 0);
            try
            {
                var key = group.First().Key;
                var cf = key.StartsWith("cf-", StringComparison.OrdinalIgnoreCase) || key.All(char.IsDigit);
                var id = key.StartsWith("mr:") || key.StartsWith("cf-") ? key[3..] : key;
                if (group.Count() != 1 || !id.All(char.IsAsciiLetterOrDigit) || id.Length is 0 or > 64
                    || !string.Equals(WindowsPathSafety.ResolveFinalPathWithAncestors(path), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                {
                    skipped++;
                    continue;
                }
                // A local edit must never trigger a catalog replacement. Only unresolved
                // broken archives need a provider lookup, even in packs with hundreds of mods.
                if (ResilientDownloadService.IsReadableJar(path)) continue;
                var versions = cf
                    ? await CurseForgeApiService.GetProjectVersionsAsync(id, apiKey, ct).ConfigureAwait(false)
                    : await ModrinthApiService.GetProjectVersionsAsync(id, cancellationToken: ct).ConfigureAwait(false);
                var matches = versions.SelectMany(v => v.Files).Where(f => f.Filename == group.Key).Take(2).ToArray();
                if (matches.Length != 1) { skipped++; continue; }
                var result = await RepairAsync(path, matches[0], DownloadAsync, ct).ConfigureAwait(false);
                if (result == true) fixedCount++;
                if (result == null) skipped++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                skipped++;
                LauncherLog.Error($"Cannot verify {group.Key}", ex);
            }
            finally { job?.Done(0); }
        }
        ct.ThrowIfCancellationRequested();
        return (fixedCount, Math.Max(0, skipped));
    }

    private static Task DownloadAsync(ModrinthVersionFile file, string path, CancellationToken ct) =>
        ResilientDownloadService.DownloadFileAsync([file.Url], path, ct: ct);

    internal static async Task<bool?> RepairAsync(string path, ModrinthVersionFile file,
        Func<ModrinthVersionFile, string, CancellationToken, Task> fetch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (file.Filename != Path.GetFileName(path) || !File.Exists(path)) return null;
        var (algorithm, digest) = file.Sha512 is { Length: 128 } ? ("SHA512", file.Sha512)
            : file.Sha256 is { Length: 64 } ? ("SHA256", file.Sha256) : ("SHA1", file.Sha1);
        if (digest == null || digest.Length < 40 || !digest.All(Uri.IsHexDigit) ||
            (algorithm == "SHA1" && digest.Length != 40)) return null;
        if (ModLoaderInstaller.VerifyFileDigest(path, digest, algorithm)) return false;
        // Preserve deliberately repacked JARs when the registry only proves a filename.
        if (ResilientDownloadService.IsReadableJar(path)) return null;
        var original = Fingerprint(path);
        var stage = path + "." + Guid.NewGuid().ToString("N") + ".repair";
        try
        {
            await fetch(file, stage, ct).ConfigureAwait(false);
            if (!ModLoaderInstaller.VerifyFileDigest(stage, digest, algorithm) || !ResilientDownloadService.IsReadableJar(stage))
                throw new InvalidDataException(file.Filename);
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(path) || original != Fingerprint(path) ||
                !string.Equals(WindowsPathSafety.ResolveFinalPathWithAncestors(path), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                return null;
            File.Replace(stage, path, stage + ".bak");
            return true;
        }
        finally
        {
            foreach (var suffix in new[] { "", ".part", ".part.validator" })
                File.Delete(stage + suffix);
        }

        static string Fingerprint(string fileName)
        {
            using var stream = File.OpenRead(fileName);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
    }
}

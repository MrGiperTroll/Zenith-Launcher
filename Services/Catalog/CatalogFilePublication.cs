using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Catalog;

public static partial class ContentInstalledRegistry
{
    internal static async Task<bool> InstallFileAsync(string root, string dest, string projectId, ContentSource source,
        string world, Func<string, Task<bool>> fetch, CancellationToken token)
    {
        ProfileContentPath.Check(root, dest);
        var stage = Path.Combine(Path.GetDirectoryName(dest)!, $".zenith-{Guid.NewGuid():N}.tmp");
        try
        {
            if (!await fetch(stage).ConfigureAwait(false)) return false;
            token.ThrowIfCancellationRequested();
            if (new FileInfo(stage) is not { Exists: true, Length: > 0 })
                throw new InvalidDataException("Empty catalog download.");
            PublishFile(root, stage, dest, projectId, source, world, token);
            return true;
        }
        finally { CleanScratch(stage); }
    }

    private static void PublishFile(string root, string stage, string dest, string projectId,
        ContentSource source, string world, CancellationToken token)
    {
        lock (Gate)
        {
            token.ThrowIfCancellationRequested();
            ProfileContentPath.Check(root, stage);
            ProfileContentPath.Check(root, dest);
            ProfileContentPath.Check(root, GetRegistryPath(root));
            var map = LoadMap(root);
            var key = Key(projectId, source, world);
            var prior = Lookup(map, projectId, source, world);
            var name = Path.GetFileName(dest);
            var scope = world.Length == 0 ? "" : $"world:{Uri.EscapeDataString(world)}:";
            bool InScope(string entry) => scope.Length == 0
                ? !entry.StartsWith("world:", StringComparison.OrdinalIgnoreCase)
                : entry.StartsWith(scope, StringComparison.OrdinalIgnoreCase);
            bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            var owned = InScope(prior) && map.TryGetValue(prior, out var tracked) && Same(tracked, name);
            if (map.Any(p => InScope(p.Key) && !Same(p.Key, prior) && Same(p.Value, name)) ||
                Directory.Exists(dest) || File.Exists(dest + ".disabled") || (File.Exists(dest) && !owned))
                throw new IOException($"Cannot replace content without exclusive ownership: '{name}'.");

            var backup = stage + ".backup";
            var replacing = File.Exists(dest);
            if (replacing) File.Replace(stage, dest, backup);
            else File.Move(stage, dest); // No overwrite if another writer created it.
            try
            {
                if (InScope(prior) && !Same(prior, key)) map.Remove(prior);
                map[key] = name;
                SaveMap(root, map);
            }
            catch (Exception publicationError)
            {
                try
                {
                    if (replacing) File.Move(backup, dest, overwrite: true);
                    else File.Delete(dest);
                }
                catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException)
                {
                    throw new IOException($"Catalog rollback failed for '{dest}'. Backup: '{backup}'.",
                        new AggregateException(publicationError, rollbackError));
                }
                throw;
            }
            if (replacing) TryClean(backup);
        }
    }

    // Call only for a unique, non-resumable staging target. Never remove stable downloads' sidecars.
    internal static void CleanScratch(string path)
    {
        TryClean(path);
        TryClean(path + ".part");
        TryClean(path + ".part.validator");
    }

    private static void TryClean(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { LauncherLog.Warn($"Could not clean catalog staging file '{path}': {ex.Message}"); }
    }
}

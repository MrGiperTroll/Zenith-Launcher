using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.Services.Instances;

namespace ZenithLauncher.Services.Catalog;

internal sealed record PackJournalEntry(string Relative, string? Before, string? After);
internal sealed record PackJournalState(int Format, string ProfileId, string Root, string Transaction,
    string Version, string Loader, string LoaderVersion, string PackVersion, List<PackJournalEntry> Entries);

[JsonSerializable(typeof(PackJournalState))]
internal partial class PackJournalJson : JsonSerializerContext { }

// The pending file is in launcher-owned storage, never inside an imported pack.
// Publish it only after all before-images have been flushed. Deleting it commits.
internal static class PackUpdateJournal
{
    private const int MaxJournalBytes = 32 * 1024 * 1024;
    internal static string Marker(InstanceModel profile)
    {
        if (!WindowsPathSafety.IsValidInstanceId(profile.Id)) throw new InvalidDataException("Invalid profile ID.");
        return ProfileContentPath.Check(ZenithPaths.AppDataDir,
            Path.Combine(ZenithPaths.AppDataDir, "recovery", "modpacks", profile.Id + ".json"));
    }

    internal static string Backup(InstanceModel profile, string transaction)
    {
        if (!Guid.TryParseExact(transaction, "N", out _)) throw new InvalidDataException("Invalid transaction ID.");
        return ProfileContentPath.Check(profile.Path, Path.Combine(profile.Path, ".zenith_backups", "modpack", transaction));
    }

    private static string ContentPath(string root, string rel)
    {
        if (rel != ModpackUpdateService.TrackingFileName && ModpackUpdateService.IsProtectedRelativePath(rel))
            throw new InvalidDataException("Protected pack path.");
        var path = rel == ModpackUpdateService.TrackingFileName ? Path.Combine(root, rel) : RequiredPackFiles.Under(root, rel);
        return ProfileContentPath.Check(root, path);
    }

    internal static string Hash(string file)
    {
        using var input = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    private static void DurableCopy(string source, string dest)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        using var input = File.OpenRead(source);
        using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
        output.Flush(flushToDisk: true);
    }

    internal static string Prepare(InstanceModel profile, IReadOnlyDictionary<string, string?> after, CancellationToken token)
    {
        var marker = Marker(profile);
        if (Path.Exists(marker)) throw new IOException($"Unresolved pack update: '{marker}'.");
        var txn = Guid.NewGuid().ToString("N");
        var backup = Backup(profile, txn);
        if (Path.Exists(backup)) throw new IOException($"Unexpected pack backup folder: '{backup}'.");
        try
        {
            var entries = new List<PackJournalEntry>();
            foreach (var pair in after)
            {
                token.ThrowIfCancellationRequested();
                var live = ContentPath(profile.Path, pair.Key);
                if (Directory.Exists(live)) throw new IOException($"File blocked by directory: '{live}'.");
                string? before = null;
                if (File.Exists(live))
                {
                    var copy = ContentPath(backup, pair.Key);
                    DurableCopy(live, copy);
                    before = Hash(copy);
                }
                entries.Add(new(pair.Key, before, pair.Value));
            }
            var state = new PackJournalState(1, profile.Id, WindowsPathSafety.ResolveFinalPathWithAncestors(profile.Path), txn,
                profile.Version, profile.LoaderType, profile.LoaderVersion, profile.ModpackVersion, entries);
            var json = JsonSerializer.Serialize(state, PackJournalJson.Default.PackJournalState);
            if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxJournalBytes) throw new IOException("Pack recovery manifest exceeds size limit.");
            AtomicFileWriter.WriteAllText(marker, json);
            return backup;
        }
        catch
        {
            // This unique backup was never published as a transaction unless
            // the marker exists. A crash during copying can still leave copies.
            if (!Path.Exists(marker) && Directory.Exists(backup))
            {
                try
                {
                    ProfileContentPath.Check(profile.Path, backup);
                    Directory.Delete(backup, recursive: true);
                }
                catch (Exception ex) { LauncherLog.Warn($"Cannot remove unused pack backup '{backup}': {ex.Message}"); }
            }
            throw;
        }
    }

    internal static void Complete(InstanceModel profile) => File.Delete(Marker(profile));

    internal static void RecoverAtStartup(IInstanceService instances, InstanceModel profile)
    {
        var restore = RestoreFiles(profile);
        if (restore == null) return;
        restore();
        instances.SaveInstance(profile);
        Complete(profile);
    }

    internal static async Task RecoverAsync(IInstanceService instances, InstanceModel profile, Func<Action, Task> dispatch)
    {
        var restore = RestoreFiles(profile);
        if (restore == null) return;
        await dispatch(restore).ConfigureAwait(false);
        instances.SaveInstance(profile);
        Complete(profile);
    }

    private static Action? RestoreFiles(InstanceModel profile)
    {
        var marker = Marker(profile);
        if (!File.Exists(marker) && !Directory.Exists(marker)) return null;
        using var stream = File.OpenRead(marker);
        if (stream.Length > MaxJournalBytes) throw new InvalidDataException(marker);
        var state = JsonSerializer.Deserialize(stream, PackJournalJson.Default.PackJournalState);
        stream.Dispose();
        if (state is not { Format: 1, Entries.Count: > 0, Version: not null, Loader: not null, LoaderVersion: not null, PackVersion: not null } || state.ProfileId != profile.Id ||
            !string.Equals(WindowsPathSafety.ResolveFinalPathWithAncestors(profile.Path), state.Root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(marker);
        var backup = Backup(profile, state.Transaction);
        var work = new List<(string Live, string? Snapshot)>();
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in state.Entries)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Relative) ||
                (entry.Before != null && (entry.Before.Length != 64 || !entry.Before.All(char.IsAsciiHexDigit))) ||
                (entry.After != null && (entry.After.Length != 64 || !entry.After.All(char.IsAsciiHexDigit))))
                throw new InvalidDataException(marker);
            var live = ContentPath(profile.Path, entry.Relative);
            var copy = ContentPath(backup, entry.Relative);
            if (!unique.Add(live) || Directory.Exists(live) ||
                (entry.Before != null && (!File.Exists(copy) || Hash(copy) != entry.Before)))
                throw new IOException($"Pack recovery needs attention: '{copy}'.");
            var actual = File.Exists(live) ? Hash(live) : null;
            if (actual == entry.Before) continue;
            if (actual != null && actual != entry.After)
                throw new IOException($"File changed outside the pending pack update: '{live}'.");
            work.Add((live, entry.Before == null ? null : copy));
        }
        // Validate the entire journal before touching any live file. Restore via a
        // sibling so another interruption can repeat the same operation safely.
        foreach (var (live, copy) in work)
        {
            if (copy == null) { File.Delete(live); continue; }
            var temp = live + "." + Guid.NewGuid().ToString("N") + ".restore";
            try { DurableCopy(copy, temp); File.Move(temp, live, true); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        return () => (profile.Version, profile.LoaderType, profile.LoaderVersion, profile.ModpackVersion) =
            (state.Version, state.Loader, state.LoaderVersion, state.PackVersion);
    }
}
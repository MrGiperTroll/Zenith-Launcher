using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services.Instances;

internal static class RequiredPackFiles
{
    private sealed record Artifact(string Destination, string[] Urls, long? Size = null, string? Sha512 = null, string? Sha1 = null);

    internal static string Under(string root, string relative)
    {
        var path = Path.GetFullPath(Path.Combine(root, relative));
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':') ||
            !path.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(L10n.T("mp_invalid_modpack"));
        return path;
    }

    private static IEnumerable<JsonElement> Files(JsonElement root)
    {
        if (!root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException(L10n.T("mp_invalid_modpack"));
        return files.EnumerateArray();
    }

    internal static Task ModrinthAsync(JsonElement index, string root, CancellationToken ct, Action<string>? status = null)
    {
        var plan = new List<Artifact>();
        foreach (var file in Files(index))
        {
            ct.ThrowIfCancellationRequested();
            if (file.TryGetProperty("env", out var env) && env.TryGetProperty("client", out var client) &&
                client.GetString() is "unsupported" or "optional") continue;
            var path = Under(root, file.GetProperty("path").GetString() ?? "");
            var urls = file.GetProperty("downloads").EnumerateArray().Select(u => u.GetString() ?? "")
                .Where(url => !string.IsNullOrWhiteSpace(url)).ToArray();
            if (urls.Length == 0) throw Missing(path);
            string? Hash(string key) => file.TryGetProperty("hashes", out var hashes) && hashes.TryGetProperty(key, out var hash)
                ? hash.GetString() : null;
            plan.Add(new(path, urls, file.TryGetProperty("fileSize", out var size) ? size.GetInt64() : null, Hash("sha512"), Hash("sha1")));
        }
        return DownloadAsync(plan, "mp_installing_files_progress", ct, status);
    }

    internal static async Task CurseForgeAsync(JsonElement manifest, string root, string? apiKey, CancellationToken ct,
        Action<string>? status = null, Func<IEnumerable<long>, string?, CancellationToken, Task<List<CurseForgeFileInfo>>>? resolve = null)
    {
        var ids = Files(manifest).Where(f => !f.TryGetProperty("required", out var r) || r.ValueKind != JsonValueKind.False)
            .Select(f => f.GetProperty("fileID").GetInt64()).Distinct().ToArray();
        ct.ThrowIfCancellationRequested();
        if (ids.Length == 0) return;
        if (ids.Any(i => i <= 0)) throw new InvalidDataException(L10n.T("mp_invalid_modpack"));
        status?.Invoke(string.Format(L10n.T("mp_fetching_pack_files"), ids.Length));
        resolve ??= CurseForgeApiService.GetModFilesBatchAsync;
        var resolved = (await resolve(ids, apiKey, ct)).ToDictionary(x => x.FileId);
        ct.ThrowIfCancellationRequested();
        var plan = new List<Artifact>();
        foreach (var id in ids)
        {
            if (!resolved.TryGetValue(id, out var info) || string.IsNullOrWhiteSpace(info.DownloadUrl) ||
                string.IsNullOrWhiteSpace(info.FileName) || Path.GetFileName(info.FileName) != info.FileName)
                throw Missing(id.ToString());
            plan.Add(new(Under(Path.Combine(root, "mods"), info.FileName), [info.DownloadUrl]));
        }
        await DownloadAsync(plan, "mp_downloading_mods_progress", ct, status);
    }

    private static InvalidDataException Missing(string path) => new(string.Format(L10n.T("cb_download_failed"), Path.GetFileName(path)));

    private static async Task DownloadAsync(List<Artifact> plan, string key, CancellationToken ct, Action<string>? status)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in plan)
        {
            if (!paths.Add(file.Destination) || !paths.Add(file.Destination + ".part") || !paths.Add(file.Destination + ".part.validator"))
                throw Missing(file.Destination);
        }
        int done = 0;
        status?.Invoke(string.Format(L10n.T(key), 0, plan.Count));
        using var gate = new SemaphoreSlim(6);
        await Task.WhenAll(plan.Select(async file =>
        {
            await gate.WaitAsync(ct);
            try
            {
                await ResilientDownloadService.DownloadFileAsync(file.Urls, file.Destination, ct: ct, maxRounds: 2);
                await using var stream = File.OpenRead(file.Destination);
                if ((file.Size.HasValue && file.Size != stream.Length) || stream.Length == 0) throw Missing(file.Destination);
                if (file.Sha512 != null || file.Sha1 != null)
                {
                    var digest = file.Sha512 != null ? await SHA512.HashDataAsync(stream, ct) : await SHA1.HashDataAsync(stream, ct);
                    if (!Convert.ToHexString(digest).Equals(file.Sha512 ?? file.Sha1, StringComparison.OrdinalIgnoreCase))
                        throw Missing(file.Destination);
                }
                status?.Invoke(string.Format(L10n.T(key), Interlocked.Increment(ref done), plan.Count));
            }
            finally { gate.Release(); }
        }));
    }
}

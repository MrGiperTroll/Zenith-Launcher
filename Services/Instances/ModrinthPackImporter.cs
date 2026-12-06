using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services.Instances;

/// <summary>
/// Imports Modrinth modpacks (.mrpack archives and extracted modrinth.index.json folders).
/// </summary>
internal static class ModrinthPackImporter
{
    public static bool TryReadArchive(ZipArchive archive, string zipPath, string initialName, out FoundInstance? result)
    {
        result = null;
        var mrEntry = archive.Entries.FirstOrDefault(e => e.Name.Equals("modrinth.index.json", StringComparison.OrdinalIgnoreCase));
        if (mrEntry == null) return false;

        using var stream = mrEntry.Open();
        using var doc = JsonDocument.Parse(stream);
        var (name, mcVer, loader, build) = ParseMetadata(doc.RootElement, initialName);
        result = new FoundInstance(name, mcVer, loader, build, 0, "", "", zipPath);
        return true;
    }

    public static FoundInstance? ReadDir(string dir, string fallbackName)
    {
        try
        {
            var idxPath = Path.Combine(dir, "modrinth.index.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(idxPath));
            var (name, mcVer, loader, build) = ParseMetadata(doc.RootElement, fallbackName);

            var sourceDir = Directory.Exists(Path.Combine(dir, "overrides"))
                ? Path.Combine(dir, "overrides")
                : (Directory.Exists(Path.Combine(dir, "client-overrides")) ? Path.Combine(dir, "client-overrides") : dir);

            return new FoundInstance(name, mcVer, loader, build, 0, "", "", sourceDir, dir);
        }
        catch { return null; }
    }

    private static (string Name, string McVer, string Loader, string Build) ParseMetadata(JsonElement root, string fallbackName)
    {
        var name = root.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? fallbackName : fallbackName;
        var mcVer = "";
        var loader = "Vanilla";
        var build = "";

        if (root.TryGetProperty("dependencies", out var deps))
        {
            if (deps.TryGetProperty("minecraft", out var mcEl)) mcVer = mcEl.GetString() ?? "";
            if (deps.TryGetProperty("fabric-loader", out var fEl)) { loader = "Fabric"; build = fEl.GetString() ?? ""; }
            else if (deps.TryGetProperty("forge", out var foEl)) { loader = "Forge"; build = foEl.GetString() ?? ""; }
            else if (deps.TryGetProperty("neoforge", out var nEl2)) { loader = "NeoForge"; build = nEl2.GetString() ?? ""; }
            else if (deps.TryGetProperty("quilt-loader", out var qEl)) { loader = "Quilt"; build = qEl.GetString() ?? ""; }
        }

        return (name, mcVer, loader, build);
    }

    public static async Task DownloadPackFilesAsync(
        string indexPath,
        string instancePath,
        List<string> warnings,
        CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(indexPath, ct));
            if (!doc.RootElement.TryGetProperty("files", out var filesEl) || filesEl.ValueKind != JsonValueKind.Array)
                return;

            var instRootFull = Path.GetFullPath(instancePath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            using var sem = new SemaphoreSlim(6);
            var tasks = new List<Task>();

            foreach (var fileEl in filesEl.EnumerateArray())
            {
                if (fileEl.TryGetProperty("env", out var envEl) &&
                    envEl.TryGetProperty("client", out var clientEl) &&
                    string.Equals(clientEl.GetString(), "unsupported", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!fileEl.TryGetProperty("path", out var pathEl)) continue;
                var relPath = pathEl.GetString();
                if (string.IsNullOrWhiteSpace(relPath)) continue;

                var destFull = Path.GetFullPath(Path.Combine(instancePath, relPath.Replace('/', Path.DirectorySeparatorChar)));
                if (!destFull.StartsWith(instRootFull, StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add($"Skipped unsafe pack path: {relPath}");
                    continue;
                }

                if (!fileEl.TryGetProperty("downloads", out var dlArr) || dlArr.ValueKind != JsonValueKind.Array)
                    continue;

                var urls = dlArr.EnumerateArray()
                    .Select(u => u.GetString())
                    .Where(u => !string.IsNullOrWhiteSpace(u))
                    .Cast<string>()
                    .ToList();
                if (urls.Count == 0) continue;

                tasks.Add(Task.Run(async () =>
                {
                    await sem.WaitAsync(ct);
                    try
                    {
                        await ResilientDownloadService.DownloadFileAsync(urls, destFull, ct: ct, maxRounds: 2);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        lock (warnings)
                            warnings.Add($"{Path.GetFileName(destFull)}: {ex.Message}");
                    }
                    finally
                    {
                        sem.Release();
                    }
                }, ct));
            }

            if (tasks.Count > 0)
                await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            warnings.Add($"modrinth.index.json: {ex.Message}");
        }
    }
}

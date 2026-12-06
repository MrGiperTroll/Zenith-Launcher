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
/// Imports CurseForge modpacks (.zip archives and extracted manifest.json folders).
/// </summary>
internal static class CurseForgePackImporter
{
    public static bool TryReadArchive(ZipArchive archive, string zipPath, string initialName, out FoundInstance? result)
    {
        result = null;
        var cfEntry = archive.Entries.FirstOrDefault(e => e.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase));
        if (cfEntry == null) return false;

        using var stream = cfEntry.Open();
        using var doc = JsonDocument.Parse(stream);
        var (name, mcVer, loader, build) = ParseMetadata(doc.RootElement, initialName);
        result = new FoundInstance(name, mcVer, loader, build, 0, "", "", zipPath);
        return true;
    }

    public static FoundInstance? ReadDir(string dir, string fallbackName)
    {
        try
        {
            var manifestPath = Path.Combine(dir, "manifest.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var root = doc.RootElement;
            var (name, mcVer, loader, build) = ParseMetadata(root, fallbackName);

            var ovName = root.TryGetProperty("overrides", out var ovEl) && !string.IsNullOrWhiteSpace(ovEl.GetString())
                ? ovEl.GetString()!
                : "overrides";
            var overridesDir = Path.Combine(dir, ovName);
            var sourceDir = Directory.Exists(overridesDir) ? overridesDir : dir;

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

        if (root.TryGetProperty("minecraft", out var mcObj))
        {
            if (mcObj.TryGetProperty("version", out var vEl)) mcVer = vEl.GetString() ?? "";
            if (mcObj.TryGetProperty("modLoaders", out var mlArr) && mlArr.GetArrayLength() > 0)
            {
                var lid = mlArr[0].GetProperty("id").GetString() ?? "";
                if (lid.StartsWith("fabric-", StringComparison.OrdinalIgnoreCase)) { loader = "Fabric"; build = lid[7..]; }
                else if (lid.StartsWith("forge-", StringComparison.OrdinalIgnoreCase)) { loader = "Forge"; build = lid[6..]; }
                else if (lid.StartsWith("neoforge-", StringComparison.OrdinalIgnoreCase)) { loader = "NeoForge"; build = lid[9..]; }
                else if (lid.StartsWith("quilt-", StringComparison.OrdinalIgnoreCase)) { loader = "Quilt"; build = lid[6..]; }
            }
        }

        return (name, mcVer, loader, build);
    }

    public static async Task DownloadPackFilesAsync(
        string manifestPath,
        string instancePath,
        string? curseForgeApiKey,
        List<string> warnings,
        CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath, ct));
            if (!doc.RootElement.TryGetProperty("files", out var filesEl) || filesEl.ValueKind != JsonValueKind.Array)
                return;

            var fileIds = new List<long>();
            foreach (var f in filesEl.EnumerateArray())
            {
                if (f.TryGetProperty("fileID", out var fidEl) && fidEl.TryGetInt64(out var fid) && fid > 0)
                    fileIds.Add(fid);
            }

            if (fileIds.Count == 0) return;

            var apiKey = curseForgeApiKey ?? "";
            var filesInfo = await CurseForgeApiService.GetModFilesBatchAsync(fileIds, apiKey, ct);
            if (filesInfo.Count == 0)
            {
                warnings.Add("CurseForge mod files could not be resolved (API key may be required for third-party downloads).");
                return;
            }

            var modsDir = Path.Combine(instancePath, "mods");
            Directory.CreateDirectory(modsDir);

            using var sem = new SemaphoreSlim(6);
            var tasks = filesInfo.Select(async info =>
            {
                await sem.WaitAsync(ct);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(info.DownloadUrl)) return;
                    var dest = Path.Combine(modsDir, Path.GetFileName(info.FileName));
                    if (!File.Exists(dest))
                    {
                        try
                        {
                            await ResilientDownloadService.DownloadFileAsync(new[] { info.DownloadUrl }, dest, ct: ct, maxRounds: 2);
                        }
                        catch (OperationCanceledException)
                        {
                            try { if (File.Exists(dest + ".part")) File.Delete(dest + ".part"); } catch { }
                            throw;
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    lock (warnings)
                        warnings.Add($"{info.FileName}: {ex.Message}");
                }
                finally
                {
                    sem.Release();
                }
            });

            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            warnings.Add($"CurseForge manifest.json: {ex.Message}");
        }
    }
}

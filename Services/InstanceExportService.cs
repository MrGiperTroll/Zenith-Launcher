using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Services;

public static class InstanceExportService
{
    internal sealed record ModrinthExportMatch(string Sha1, string Sha512, string Url, long FileSize);

    private static readonly string[] RelevantFolders =
    {
        "mods", "config", "scripts", "kubejs", "shaderpacks", "resourcepacks", "datapacks"
    };

    private static readonly string[] CatalogContentFolders =
    {
        "mods", "shaderpacks", "resourcepacks", "datapacks"
    };

    private static readonly string[] RelevantFiles =
    {
        "options.txt", "servers.dat"
    };

    private static readonly HttpClient ExportHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        AutomaticDecompression = System.Net.DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromSeconds(30),
        DefaultRequestHeaders =
        {
            { "User-Agent", "ZenithLauncher/1.5 (ZenithMGT)" },
            { "Accept", "application/json" }
        }
    };

    public static Task ExportAsync(
        InstanceModel instance,
        string format,
        string targetZipPath,
        string? curseForgeApiKey = null,
        CancellationToken cancellationToken = default) =>
        ExportCoreAsync(instance, format, targetZipPath, curseForgeApiKey, cancellationToken);

    internal static async Task ExportCoreAsync(
        InstanceModel instance,
        string format,
        string targetZipPath,
        string? curseForgeApiKey = null,
        CancellationToken cancellationToken = default,
        Func<IReadOnlyList<string>, CancellationToken, Task<Dictionary<string, ModrinthExportMatch>>>? modrinthHashLookup = null,
        Func<IReadOnlyList<uint>, string?, CancellationToken, Task<Dictionary<uint, (long ProjectId, long FileId, string FileName)>>>? curseForgeFingerprintLookup = null)
    {
        var target = Path.GetFullPath(targetZipPath);
        var targetDir = Path.GetDirectoryName(target) ?? throw new IOException(L10n.T("inst_export_inside"));
        var temp = Path.Combine(targetDir, $".export-{Guid.NewGuid():N}.tmp");
        var instRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(instance.Path));
        if (string.Equals(target, instRoot, StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith(instRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException(L10n.T("inst_export_inside"));

        try
        {
            var fmt = format.ToLowerInvariant();
            JsonArray? modrinthFiles = null;
            JsonArray? curseForgeFiles = null;
            var excludedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (fmt == "modrinth")
            {
                (modrinthFiles, excludedPaths) = await BuildModrinthFilesAsync(
                    instance, modrinthHashLookup ?? QueryModrinthBySha512Async, cancellationToken).ConfigureAwait(false);
            }
            else if (fmt == "curseforge")
            {
                (curseForgeFiles, excludedPaths) = await BuildCurseForgeFilesAsync(
                    instance, curseForgeApiKey, curseForgeFingerprintLookup ?? CurseForgeApiService.MatchFingerprintsAsync, cancellationToken).ConfigureAwait(false);
            }

            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var archive = ZipFile.Open(temp, ZipArchiveMode.Create);
                switch (fmt)
                {
                    case "curseforge":
                        ExportCurseForge(archive, instance, curseForgeFiles ?? new JsonArray(), excludedPaths);
                        break;
                    case "modrinth":
                        ExportModrinth(archive, instance, modrinthFiles ?? new JsonArray(), excludedPaths);
                        break;
                    case "prism":
                    case "multimc":
                        ExportPrism(archive, instance);
                        break;
                    default:
                        ExportGeneric(archive, instance);
                        break;
                }
            }, cancellationToken).ConfigureAwait(false);

            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) { LauncherLog.Warn($"Export cleanup failed: {ex.Message}"); }
        }
    }

    private static IEnumerable<FileInfo> EnumerateFilesNoReparsePoints(string rootDir)
    {
        var stack = new Stack<DirectoryInfo>();
        var root = new DirectoryInfo(rootDir);
        if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint))
            yield break;
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            FileInfo[] files;
            try { files = current.GetFiles(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var file in files)
            {
                if (!file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    yield return file;
            }
            DirectoryInfo[] subDirs;
            try { subDirs = current.GetDirectories(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var sub in subDirs)
            {
                if (!sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    stack.Push(sub);
            }
        }
    }

    private static List<(string FullPath, string RelPath, long FileSize)> EnumerateCatalogFiles(string instancePath)
    {
        var files = new List<(string, string, long)>();
        foreach (var folder in CatalogContentFolders)
        {
            var dir = Path.Combine(instancePath, folder);
            if (!Directory.Exists(dir)) continue;
            foreach (var info in EnumerateFilesNoReparsePoints(dir))
            {
                var name = info.Name;
                if (name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!info.Exists || info.Length == 0) continue;
                var rel = Path.GetRelativePath(instancePath, info.FullName).Replace('\\', '/');
                files.Add((info.FullName, rel, info.Length));
            }
        }
        return files;
    }

    private static async Task<(JsonArray Files, HashSet<string> Excluded)> BuildModrinthFilesAsync(
        InstanceModel instance,
        Func<IReadOnlyList<string>, CancellationToken, Task<Dictionary<string, ModrinthExportMatch>>> lookup,
        CancellationToken ct)
    {
        var filesArray = new JsonArray();
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = await Task.Run(() => EnumerateCatalogFiles(instance.Path), ct).ConfigureAwait(false);
        if (candidates.Count == 0) return (filesArray, excluded);

        var hashed = new List<(string FullPath, string RelPath, long FileSize, string Sha1, string Sha512)>(candidates.Count);
        foreach (var (full, rel, size) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var sha512 = Convert.ToHexString(await SHA512.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();
                fs.Position = 0;
                var sha1 = Convert.ToHexString(await SHA1.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();
                hashed.Add((full, rel, size, sha1, sha512));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LauncherLog.Warn($"[Export] Skipping unreadable file '{full}': {ex.Message}");
            }
        }

        Dictionary<string, ModrinthExportMatch> resolved;
        try
        {
            resolved = await lookup(hashed.Select(h => h.Sha512).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Export] Modrinth hash lookup failed; falling back to overrides: {ex.Message}");
            return (filesArray, excluded);
        }

        foreach (var item in hashed)
        {
            if (!resolved.TryGetValue(item.Sha512, out var match) || string.IsNullOrWhiteSpace(match.Url))
                continue;

            bool isClientOnlyAsset =
                item.RelPath.StartsWith("shaderpacks/", StringComparison.OrdinalIgnoreCase) ||
                item.RelPath.StartsWith("resourcepacks/", StringComparison.OrdinalIgnoreCase);

            filesArray.Add(new JsonObject
            {
                ["path"] = item.RelPath,
                ["hashes"] = new JsonObject
                {
                    ["sha1"] = string.IsNullOrWhiteSpace(match.Sha1) ? item.Sha1 : match.Sha1,
                    ["sha512"] = item.Sha512
                },
                ["env"] = new JsonObject
                {
                    ["client"] = "required",
                    ["server"] = isClientOnlyAsset ? "unsupported" : "required"
                },
                ["downloads"] = new JsonArray { match.Url },
                ["fileSize"] = match.FileSize > 0 ? match.FileSize : item.FileSize
            });
            excluded.Add(Path.GetFullPath(item.FullPath));
        }

        return (filesArray, excluded);
    }

    private static async Task<Dictionary<string, ModrinthExportMatch>> QueryModrinthBySha512Async(
        IReadOnlyList<string> sha512Hashes,
        CancellationToken ct)
    {
        var results = new Dictionary<string, ModrinthExportMatch>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in sha512Hashes.Chunk(100))
        {
            var payload = JsonSerializer.Serialize(new { hashes = chunk, algorithm = "sha512" });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var resp = await ExportHttp.PostAsync("https://api.modrinth.com/v2/version_files", content, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                LauncherLog.Warn($"[Export] Modrinth hash lookup returned HTTP {(int)resp.StatusCode}.");
                continue;
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!prop.Value.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
                    continue;
                JsonElement chosen = default;
                bool found = false;
                foreach (var f in files.EnumerateArray())
                {
                    if (f.TryGetProperty("primary", out var pr) && pr.ValueKind == JsonValueKind.True)
                    {
                        chosen = f;
                        found = true;
                        break;
                    }
                    if (!found) { chosen = f; found = true; }
                }
                if (!found) continue;
                var url = chosen.TryGetProperty("url", out var urlEl) && urlEl.ValueKind == JsonValueKind.String ? urlEl.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(url) || !CatalogDownloadHelper.IsSafeExternalHttpUrl(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) continue;
                var size = chosen.TryGetProperty("size", out var sizeEl) && sizeEl.ValueKind == JsonValueKind.Number ? sizeEl.GetInt64() : 0;
                var sha1 = chosen.TryGetProperty("hashes", out var hashes) && hashes.TryGetProperty("sha1", out var s1) && s1.ValueKind == JsonValueKind.String
                    ? s1.GetString() ?? "" : "";
                results[prop.Name] = new ModrinthExportMatch(sha1, prop.Name, url, size);
            }
        }
        return results;
    }

    private static async Task<(JsonArray Files, HashSet<string> Excluded)> BuildCurseForgeFilesAsync(
        InstanceModel instance,
        string? apiKey,
        Func<IReadOnlyList<uint>, string?, CancellationToken, Task<Dictionary<uint, (long ProjectId, long FileId, string FileName)>>> fingerprintLookup,
        CancellationToken ct)
    {
        var filesArray = new JsonArray();
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = await Task.Run(() => EnumerateCatalogFiles(instance.Path), ct).ConfigureAwait(false);
        if (candidates.Count == 0) return (filesArray, excluded);

        var fingerprinted = new List<(string FullPath, string RelPath, string FileName, uint Fingerprint)>(candidates.Count);
        foreach (var (full, rel, _) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var fp = CurseForgeApiService.ComputeMurmur2Fingerprint(full);
                fingerprinted.Add((full, rel, Path.GetFileName(full), fp));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LauncherLog.Warn($"[Export] Skipping unreadable file '{full}': {ex.Message}");
            }
        }

        Dictionary<uint, (long ProjectId, long FileId, string FileName)> fpMatches;
        try
        {
            fpMatches = await fingerprintLookup(
                fingerprinted.Select(f => f.Fingerprint).Distinct().ToList(),
                apiKey,
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Export] CurseForge fingerprint lookup failed: {ex.Message}");
            fpMatches = new Dictionary<uint, (long, long, string)>();
        }

        var seenFileIds = new HashSet<long>();
        var unmatched = new List<(string FullPath, string FileName)>();
        foreach (var item in fingerprinted)
        {
            if (fpMatches.TryGetValue(item.Fingerprint, out var match) && match.ProjectId > 0 && match.FileId > 0)
            {
                if (seenFileIds.Add(match.FileId))
                {
                    filesArray.Add(new JsonObject
                    {
                        ["projectID"] = match.ProjectId,
                        ["fileID"] = match.FileId,
                        ["required"] = true
                    });
                    excluded.Add(Path.GetFullPath(item.FullPath));
                }
            }
            else
            {
                unmatched.Add((item.FullPath, item.FileName));
            }
        }

        // Secondary fallback via ContentInstalledRegistry for CurseForge-tracked files if fingerprint API didn't match.
        if (unmatched.Count > 0)
        {
            Dictionary<string, string> registry;
            try { registry = ContentInstalledRegistry.LoadMap(instance.Path); }
            catch (Exception ex)
            {
                LauncherLog.Warn($"[Export] Failed reading content registry: {ex.Message}");
                registry = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            var unmatchedNameCounts = unmatched
                .GroupBy(u => u.FileName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            var fileToCfProject = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var ambiguousNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, savedFile) in registry)
            {
                var raw = key.StartsWith("cf-", StringComparison.OrdinalIgnoreCase) ? key[3..] : key;
                if (raw.Length > 0 && raw.All(char.IsDigit) && long.TryParse(raw, out var pid) && !string.IsNullOrWhiteSpace(savedFile))
                {
                    if (!fileToCfProject.TryAdd(savedFile, pid) && fileToCfProject[savedFile] != pid)
                        ambiguousNames.Add(savedFile);
                }
            }

            foreach (var (full, fileName) in unmatched)
            {
                ct.ThrowIfCancellationRequested();
                if (ambiguousNames.Contains(fileName) || unmatchedNameCounts.GetValueOrDefault(fileName) > 1)
                    continue;
                if (!fileToCfProject.TryGetValue(fileName, out var pid)) continue;
                try
                {
                    var projectFiles = await CurseForgeApiService.GetProjectFilesAsync(pid.ToString(), apiKey, ct).ConfigureAwait(false);
                    var hit = projectFiles.FirstOrDefault(f => string.Equals(f.FileName, fileName, StringComparison.OrdinalIgnoreCase));
                    if (hit != null && hit.FileId > 0 && seenFileIds.Add(hit.FileId))
                    {
                        filesArray.Add(new JsonObject
                        {
                            ["projectID"] = pid,
                            ["fileID"] = hit.FileId,
                            ["required"] = true
                        });
                        excluded.Add(Path.GetFullPath(full));
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    LauncherLog.Warn($"[Export] CurseForge fallback lookup failed for project {pid} ({fileName}): {ex.Message}");
                }
            }
        }

        return (filesArray, excluded);
    }

    private static void ExportCurseForge(ZipArchive archive, InstanceModel instance, JsonArray files, HashSet<string> excludedPaths)
    {
        var loaderId = instance.LoaderType?.ToLowerInvariant() switch
        {
            "fabric" => $"fabric-{(!string.IsNullOrWhiteSpace(instance.LoaderVersion) ? instance.LoaderVersion : "0.16.9")}",
            "forge" => $"forge-{(!string.IsNullOrWhiteSpace(instance.LoaderVersion) ? instance.LoaderVersion : "latest")}",
            "neoforge" => $"neoforge-{(!string.IsNullOrWhiteSpace(instance.LoaderVersion) ? instance.LoaderVersion : "latest")}",
            "quilt" => $"quilt-{(!string.IsNullOrWhiteSpace(instance.LoaderVersion) ? instance.LoaderVersion : "latest")}",
            _ => "vanilla"
        };

        var manifestObj = new JsonObject
        {
            ["minecraft"] = new JsonObject
            {
                ["version"] = instance.Version,
                ["modLoaders"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["id"] = loaderId,
                        ["primary"] = true
                    }
                }
            },
            ["manifestType"] = "minecraftModpack",
            ["manifestVersion"] = 1,
            ["name"] = instance.Name,
            ["version"] = string.IsNullOrWhiteSpace(instance.ModpackVersion) ? "1.0.0" : instance.ModpackVersion,
            ["author"] = "Zenith Launcher",
            ["files"] = files,
            ["overrides"] = "overrides"
        };

        var jsonOptions = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var manifestEntry = archive.CreateEntry("manifest.json");
        using (var sw = new StreamWriter(manifestEntry.Open()))
            sw.Write(manifestObj.ToJsonString(jsonOptions));

        CopyFoldersToZip(archive, instance.Path, "overrides", excludedPaths);
    }

    private static void ExportModrinth(ZipArchive archive, InstanceModel instance, JsonArray files, HashSet<string> excludedPaths)
    {
        var deps = new JsonObject { ["minecraft"] = instance.Version };
        var lType = instance.LoaderType?.ToLowerInvariant();
        if (lType == "fabric")
            deps["fabric-loader"] = !string.IsNullOrWhiteSpace(instance.LoaderVersion) ? instance.LoaderVersion : "0.16.9";
        else if (lType == "forge")
            deps["forge"] = !string.IsNullOrWhiteSpace(instance.LoaderVersion) ? instance.LoaderVersion : "latest";
        else if (lType == "neoforge")
            deps["neoforge"] = !string.IsNullOrWhiteSpace(instance.LoaderVersion) ? instance.LoaderVersion : "latest";
        else if (lType == "quilt")
            deps["quilt-loader"] = !string.IsNullOrWhiteSpace(instance.LoaderVersion) ? instance.LoaderVersion : "latest";

        var indexObj = new JsonObject
        {
            ["formatVersion"] = 1,
            ["game"] = "minecraft",
            ["versionId"] = string.IsNullOrWhiteSpace(instance.ModpackVersion) ? "1.0.0" : instance.ModpackVersion,
            ["name"] = instance.Name,
            ["summary"] = $"Exported from Zenith Launcher ({instance.Name})",
            ["files"] = files,
            ["dependencies"] = deps
        };

        var jsonOptions = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var indexEntry = archive.CreateEntry("modrinth.index.json");
        using (var sw = new StreamWriter(indexEntry.Open()))
            sw.Write(indexObj.ToJsonString(jsonOptions));

        CopyFoldersToZip(archive, instance.Path, "overrides", excludedPaths);
    }

    private static string SanitizeIniValue(string? value) =>
        (value ?? string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty);

    private static void ExportPrism(ZipArchive archive, InstanceModel instance)
    {
        var cfgEntry = archive.CreateEntry("instance.cfg");
        using (var sw = new StreamWriter(cfgEntry.Open()))
        {
            sw.WriteLine("[General]");
            sw.WriteLine("ConfigVersion=1.2");
            sw.WriteLine($"name={SanitizeIniValue(instance.Name)}");
            sw.WriteLine("iconKey=default");
            sw.WriteLine("InstanceType=OneSix");
            sw.WriteLine($"IntendedVersion={SanitizeIniValue(instance.Version)}");
            if (instance.RamMb >= 512)
                sw.WriteLine($"MaxMemAlloc={instance.RamMb}");
            if (!string.IsNullOrWhiteSpace(instance.JvmArgs))
                sw.WriteLine($"JvmArgs={SanitizeIniValue(instance.JvmArgs)}");
        }

        var comps = new JsonArray
        {
            new JsonObject
            {
                ["cachedName"] = "Minecraft",
                ["important"] = true,
                ["uid"] = "net.minecraft",
                ["version"] = instance.Version
            }
        };

        var lType = instance.LoaderType?.ToLowerInvariant();
        if (lType == "fabric")
        {
            comps.Add(new JsonObject
            {
                ["cachedName"] = "Fabric Loader",
                ["uid"] = "net.fabricmc.fabric-loader",
                ["version"] = !string.IsNullOrWhiteSpace(instance.LoaderVersion) ? instance.LoaderVersion : "0.16.9"
            });
        }
        else if (lType == "forge")
        {
            comps.Add(new JsonObject
            {
                ["cachedName"] = "Forge",
                ["uid"] = "net.minecraftforge",
                ["version"] = !string.IsNullOrWhiteSpace(instance.LoaderVersion) ? instance.LoaderVersion : "latest"
            });
        }
        else if (lType == "neoforge")
        {
            comps.Add(new JsonObject
            {
                ["cachedName"] = "NeoForge",
                ["uid"] = "net.neoforged",
                ["version"] = !string.IsNullOrWhiteSpace(instance.LoaderVersion) ? instance.LoaderVersion : "latest"
            });
        }
        else if (lType == "quilt")
        {
            comps.Add(new JsonObject
            {
                ["cachedName"] = "Quilt Loader",
                ["uid"] = "org.quiltmc.quilt-loader",
                ["version"] = !string.IsNullOrWhiteSpace(instance.LoaderVersion) ? instance.LoaderVersion : "latest"
            });
        }

        var packObj = new JsonObject
        {
            ["components"] = comps,
            ["formatVersion"] = 1
        };

        var jsonOptions = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var packEntry = archive.CreateEntry("mmc-pack.json");
        using (var sw = new StreamWriter(packEntry.Open()))
            sw.Write(packObj.ToJsonString(jsonOptions));

        CopyFoldersToZip(archive, instance.Path, ".minecraft", excludedPaths: null);
    }

    private static void ExportGeneric(ZipArchive archive, InstanceModel instance) =>
        CopyFoldersToZip(archive, instance.Path, "", excludedPaths: null);

    private static void CopyFoldersToZip(ZipArchive archive, string instancePath, string prefix, HashSet<string>? excludedPaths)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(instancePath))
        {
            var name = Path.GetFileName(path);
            var entry = string.IsNullOrEmpty(prefix) ? name : $"{prefix}/{name}";
            if (Array.Exists(RelevantFolders, folder => folder.Equals(name, StringComparison.OrdinalIgnoreCase)))
                AddDirectoryToZip(archive, path, entry, excludedPaths);
            else if (Array.Exists(RelevantFiles, file => file.Equals(name, StringComparison.OrdinalIgnoreCase)) &&
                     !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                archive.CreateEntryFromFile(path, entry);
        }
    }

    private static void AddDirectoryToZip(ZipArchive archive, string sourceDir, string entryPrefix, HashSet<string>? excludedPaths)
    {
        foreach (var file in EnumerateFilesNoReparsePoints(sourceDir))
        {
            if (file.Name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) continue;
            if (excludedPaths != null && excludedPaths.Contains(Path.GetFullPath(file.FullName))) continue;

            var rel = Path.GetRelativePath(sourceDir, file.FullName).Replace('\\', '/');
            var entryName = $"{entryPrefix}/{rel}";
            archive.CreateEntryFromFile(file.FullName, entryName);
        }
    }
}

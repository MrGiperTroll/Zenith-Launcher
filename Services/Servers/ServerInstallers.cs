using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services.Servers;

/// <summary>
/// Downloads, validates, and runs installers for Minecraft server cores
/// (Vanilla, Paper, Purpur, Spigot, Fabric, Forge, NeoForge).
/// </summary>
public static class ServerInstallers
{
    public static async Task InstallServerCoreAsync(
        string software,
        string version,
        string serverJarPath,
        IProgress<(string Status, double Percent)>? progress,
        CancellationToken ct,
        string? loaderBuild = null)
    {
        switch (software.ToLowerInvariant())
        {
            case "paper":
                await DownloadPaperServerAsync(version, serverJarPath, progress, ct);
                break;
            case "purpur":
                await DownloadPurpurServerAsync(version, serverJarPath, progress, ct);
                break;
            case "spigot":
                await DownloadSpigotServerAsync(version, serverJarPath, progress, ct);
                break;
            case "fabric":
                await DownloadFabricServerAsync(version, serverJarPath, progress, ct, loaderBuild);
                break;
            case "forge":
                await DownloadForgeServerAsync(version, serverJarPath, progress, ct, loaderBuild);
                break;
            case "neoforge":
                await DownloadNeoForgeServerAsync(version, serverJarPath, progress, ct, loaderBuild);
                break;
            case "vanilla":
            default:
                await DownloadVanillaServerAsync(version, serverJarPath, progress, ct);
                break;
        }
    }

    public static async Task DownloadVanillaServerAsync(string version, string targetJar, IProgress<(string Status, double Percent)>? progress, CancellationToken ct)
    {
        progress?.Report(($"Fetching Vanilla {version} manifest...", 20));
        var manifestJson = await ServerSoftwareCatalog.Http.GetStringAsync(ServerSoftwareCatalog.MojangManifestUrl, ct);
        using var manifestDoc = JsonDocument.Parse(manifestJson);

        string? versionUrl = null;
        if (manifestDoc.RootElement.TryGetProperty("versions", out var arr))
        {
            foreach (var item in arr.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var id) && id.GetString() == version)
                {
                    if (item.TryGetProperty("url", out var u))
                        versionUrl = u.GetString();
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(versionUrl))
            throw new InvalidOperationException($"Could not find Vanilla version manifest for {version}.");

        progress?.Report(($"Resolving Vanilla {version} server jar...", 35));
        var versionDetailsJson = await ServerSoftwareCatalog.Http.GetStringAsync(versionUrl, ct);
        using var versionDoc = JsonDocument.Parse(versionDetailsJson);

        string? downloadUrl = null;
        if (versionDoc.RootElement.TryGetProperty("downloads", out var downloads) &&
            downloads.TryGetProperty("server", out var serverObj) &&
            serverObj.TryGetProperty("url", out var dlUrl))
        {
            downloadUrl = dlUrl.GetString();
        }

        if (string.IsNullOrWhiteSpace(downloadUrl))
        {
            // Very old builds (e.g. 1.0) have no official server file in the
            // Mojang manifest. Fall back to community archives instead of failing.
            await DownloadLegacyServerAsync(version, targetJar, progress, ct);
            return;
        }

        await DownloadFileWithProgressAsync(downloadUrl, targetJar, $"Downloading Vanilla {version} server.jar...", progress, 40, 85, ct);
    }

    /// <summary>
    /// Last-resort download for versions Mojang no longer ships (pre-1.2 era).
    /// Searches well-known community archives for a preserved server.jar and
    /// validates the file before accepting it.
    /// </summary>
    private static async Task DownloadLegacyServerAsync(string version, string targetJar, IProgress<(string Status, double Percent)>? progress, CancellationToken ct)
    {
        var tried = new List<string> { "Mojang manifest (no server file)" };
        var candidates = new List<string>();

        // 1. mcversions.net keeps download pages (often own mirrors) for old builds.
        try
        {
            progress?.Report(($"Searching archives for {version} server.jar...", 30));
            var pageUrl = $"https://mcversions.net/download/{Uri.EscapeDataString(version)}";
            tried.Add(pageUrl);
            var html = await ServerSoftwareCatalog.Http.GetStringAsync(pageUrl, ct);
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(html, @"href\s*=\s*[""']([^""']+\.jar(?:\?[^""']*)?)[""']", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                var href = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value);
                if (!href.Contains("server", StringComparison.OrdinalIgnoreCase)) continue;
                var absolute = href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? href
                    : new Uri(new Uri("https://mcversions.net/"), href).ToString();
                if (!candidates.Contains(absolute))
                    candidates.Add(absolute);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Archive index lookup failed for {version}: {ex.Message}");
        }

        foreach (var url in candidates)
        {
            try
            {
                await DownloadFileWithProgressAsync(url, targetJar, $"Downloading archived {version} server.jar...", progress, 35, 85, ct);
                if (IsValidServerJar(targetJar))
                    return;
                tried.Add($"{url} (invalid jar)");
                try { File.Delete(targetJar); } catch { }
            }
            catch (Exception ex)
            {
                tried.Add($"{url} ({ex.Message})");
            }
        }

        throw new InvalidOperationException(
            $"Mojang does not provide an official server download for version {version}, " +
            $"and no working copy was found in community archives. Tried: {string.Join("; ", tried)}");
    }

    public static bool IsValidServerJar(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            if (new FileInfo(path).Length < 100 * 1024) return false;
            using var zip = ZipFile.OpenRead(path);
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.EndsWith(".class", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
        catch { return false; }
    }

    public static async Task DownloadPaperServerAsync(string version, string targetJar, IProgress<(string Status, double Percent)>? progress, CancellationToken ct)
    {
        progress?.Report(($"Checking Paper builds for {version}...", 20));
        try
        {
            var buildsUrlV3 = $"https://fill.papermc.io/v3/projects/paper/versions/{version}/builds";
            var buildsJsonV3 = await ServerSoftwareCatalog.Http.GetStringAsync(buildsUrlV3, ct);
            using var docV3 = JsonDocument.Parse(buildsJsonV3);

            if (docV3.RootElement.ValueKind == JsonValueKind.Array && docV3.RootElement.GetArrayLength() > 0)
            {
                var latestBuild = docV3.RootElement[0];
                int buildId = latestBuild.TryGetProperty("id", out var idProp) ? idProp.GetInt32() : 0;
                string? downloadUrl = null;

                if (latestBuild.TryGetProperty("downloads", out var downloads) && downloads.ValueKind == JsonValueKind.Object)
                {
                    if (downloads.TryGetProperty("server:default", out var srvDefault) && srvDefault.TryGetProperty("url", out var u1))
                    {
                        downloadUrl = u1.GetString();
                    }
                    else if (downloads.TryGetProperty("server:mojang", out var srvMojang) && srvMojang.TryGetProperty("url", out var u2))
                    {
                        downloadUrl = u2.GetString();
                    }
                    else
                    {
                        foreach (var prop in downloads.EnumerateObject())
                        {
                            if (prop.Value.TryGetProperty("url", out var anyUrl))
                            {
                                downloadUrl = anyUrl.GetString();
                                break;
                            }
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(downloadUrl))
                {
                    await DownloadFileWithProgressAsync(downloadUrl, targetJar, $"Downloading Paper {version} (build #{buildId})...", progress, 30, 85, ct);
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Paper v3 fetch notice for {version} ({ex.Message}), trying legacy fallback...");
        }

        try
        {
            var buildsUrl = $"https://api.papermc.io/v2/projects/paper/versions/{version}/builds";
            var buildsJson = await ServerSoftwareCatalog.Http.GetStringAsync(buildsUrl, ct);
            using var doc = JsonDocument.Parse(buildsJson);

            if (doc.RootElement.TryGetProperty("builds", out var buildsArr) && buildsArr.ValueKind == JsonValueKind.Array)
            {
                var builds = buildsArr.EnumerateArray().ToList();
                if (builds.Count > 0)
                {
                    var latestBuild = builds[^1];
                    var buildNum = latestBuild.GetProperty("build").GetInt32();
                    var fileName = latestBuild.GetProperty("downloads").GetProperty("application").GetProperty("name").GetString()
                                   ?? $"paper-{version}-{buildNum}.jar";

                    var downloadUrl = $"https://api.papermc.io/v2/projects/paper/versions/{version}/builds/{buildNum}/downloads/{fileName}";
                    await DownloadFileWithProgressAsync(downloadUrl, targetJar, $"Downloading Paper {version} (build #{buildNum})...", progress, 30, 85, ct);
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Paper not available for {version} ({ex.Message}), falling back to Vanilla server.");
        }

        // Fallback to Vanilla if Paper doesn't support this version (e.g. snapshots)
        await DownloadVanillaServerAsync(version, targetJar, progress, ct);
    }

    public static async Task DownloadFabricServerAsync(string version, string targetJar, IProgress<(string Status, double Percent)>? progress, CancellationToken ct, string? loaderBuild = null)
    {
        progress?.Report(($"Checking Fabric loader for {version}...", 20));
        try
        {
            string latestLoader = "0.16.10";
            if (!string.IsNullOrWhiteSpace(loaderBuild) && loaderBuild != "Latest (Auto)")
            {
                latestLoader = loaderBuild.Trim();
            }
            else
            {
                var loadersUrl = "https://meta.fabricmc.net/v2/versions/loader";
                var loadersJson = await ServerSoftwareCatalog.Http.GetStringAsync(loadersUrl, ct);
                using var doc = JsonDocument.Parse(loadersJson);
                latestLoader = doc.RootElement.EnumerateArray().FirstOrDefault().GetProperty("version").GetString() ?? "0.16.10";
            }

            var installerUrl = "https://meta.fabricmc.net/v2/versions/installer";
            var installerJson = await ServerSoftwareCatalog.Http.GetStringAsync(installerUrl, ct);
            using var instDoc = JsonDocument.Parse(installerJson);
            var latestInstaller = instDoc.RootElement.EnumerateArray().FirstOrDefault().GetProperty("version").GetString() ?? "1.0.1";

            var serverDownloadUrl = $"https://meta.fabricmc.net/v2/versions/loader/{version}/{latestLoader}/{latestInstaller}/server/jar";
            await DownloadFileWithProgressAsync(serverDownloadUrl, targetJar, $"Downloading Fabric {version} server ({latestLoader})...", progress, 30, 85, ct);
            return;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Fabric server fetch failed for {version} ({ex.Message}), falling back to Vanilla.");
        }

        await DownloadVanillaServerAsync(version, targetJar, progress, ct);
    }

    public static async Task DownloadPurpurServerAsync(string version, string targetJar, IProgress<(string Status, double Percent)>? progress, CancellationToken ct)
    {
        progress?.Report(($"Checking Purpur {version} server...", 20));
        try
        {
            var purpurUrl = $"https://api.purpurmc.org/v2/purpur/{version}/latest/download";
            await DownloadFileWithProgressAsync(purpurUrl, targetJar, $"Downloading Purpur {version}...", progress, 25, 85, ct);
            return;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Purpur download failed for {version} ({ex.Message}), falling back to Paper.");
        }

        await DownloadPaperServerAsync(version, targetJar, progress, ct);
    }

    public static async Task DownloadSpigotServerAsync(string version, string targetJar, IProgress<(string Status, double Percent)>? progress, CancellationToken ct)
    {
        progress?.Report(($"Checking Spigot {version} server...", 20));
        try
        {
            var spigotUrl = $"https://download.getbukkit.org/spigot/spigot-{version}.jar";
            await DownloadFileWithProgressAsync(spigotUrl, targetJar, $"Downloading Spigot {version}...", progress, 25, 85, ct);
            return;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Direct Spigot download failed for {version} ({ex.Message}), falling back to Paper.");
        }

        await DownloadPaperServerAsync(version, targetJar, progress, ct);
    }

    public static async Task DownloadForgeServerAsync(string version, string targetJar, IProgress<(string Status, double Percent)>? progress, CancellationToken ct, string? loaderBuild = null)
    {
        progress?.Report(($"Resolving Forge server for {version}...", 20));
        try
        {
            string? forgeVer = null;
            if (!string.IsNullOrWhiteSpace(loaderBuild) && loaderBuild != "Latest (Auto)")
            {
                forgeVer = loaderBuild.Trim();
            }
            else
            {
                var modLoaderService = new ModLoaderService();
                var builds = await modLoaderService.GetLoaderBuildsAsync(version, "Forge");
                forgeVer = builds.FirstOrDefault(b => !string.IsNullOrWhiteSpace(b) && b != "Latest (Auto)");
            }

            if (!string.IsNullOrEmpty(forgeVer))
            {
                var url = $"https://maven.minecraftforge.net/net/minecraftforge/forge/{version}-{forgeVer}/forge-{version}-{forgeVer}-installer.jar";
                await DownloadFileWithProgressAsync(url, targetJar, $"Downloading Forge {version}-{forgeVer}...", progress, 25, 85, ct);
                await RunServerInstallerAsync(Path.GetDirectoryName(targetJar)!, targetJar, progress, ct);
                return;
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Forge fetch failed for {version} ({ex.Message}), falling back to Vanilla.");
        }

        await DownloadVanillaServerAsync(version, targetJar, progress, ct);
    }

    public static async Task DownloadNeoForgeServerAsync(string version, string targetJar, IProgress<(string Status, double Percent)>? progress, CancellationToken ct, string? loaderBuild = null)
    {
        progress?.Report(($"Resolving NeoForge server for {version}...", 20));
        try
        {
            string? neoVer = null;
            if (!string.IsNullOrWhiteSpace(loaderBuild) && loaderBuild != "Latest (Auto)")
            {
                neoVer = loaderBuild.Trim();
            }
            else
            {
                var modLoaderService = new ModLoaderService();
                var builds = await modLoaderService.GetLoaderBuildsAsync(version, "NeoForge");
                neoVer = builds.FirstOrDefault(b => !string.IsNullOrWhiteSpace(b) && b != "Latest (Auto)");
            }

            if (!string.IsNullOrEmpty(neoVer))
            {
                var url = $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{neoVer}/neoforge-{neoVer}-installer.jar";
                await DownloadFileWithProgressAsync(url, targetJar, $"Downloading NeoForge {neoVer}...", progress, 25, 85, ct);
                await RunServerInstallerAsync(Path.GetDirectoryName(targetJar)!, targetJar, progress, ct);
                return;
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"NeoForge fetch failed for {version} ({ex.Message}), falling back to Vanilla.");
        }

        await DownloadVanillaServerAsync(version, targetJar, progress, ct);
    }

    private static async Task RunServerInstallerAsync(string serverDir, string installerJar, IProgress<(string Status, double Percent)>? progress, CancellationToken ct)
    {
        progress?.Report(("Running server installer...", 80));
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "java",
                Arguments = $"-jar \"{installerJar}\" --installServer",
                WorkingDirectory = serverDir,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc != null)
            {
                await proc.WaitForExitAsync(ct);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Server installer execution notice: {ex.Message}");
        }
    }

    private static async Task DownloadFileWithProgressAsync(
        string url,
        string destinationPath,
        string statusPrefix,
        IProgress<(string Status, double Percent)>? progress,
        double minPercent,
        double maxPercent,
        CancellationToken ct)
    {
        using var response = await ServerSoftwareCatalog.Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? -1L;
        await using var sourceStream = await response.Content.ReadAsStreamAsync(ct);
        await using var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 8192, true);

        var buffer = new byte[16384];
        long totalRead = 0;
        int bytesRead;

        while ((bytesRead = await sourceStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
        {
            await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
            totalRead += bytesRead;

            if (totalBytes > 0 && progress != null)
            {
                var ratio = (double)totalRead / totalBytes;
                var currentPercent = minPercent + ratio * (maxPercent - minPercent);
                var mbRead = (double)totalRead / (1024 * 1024);
                var mbTotal = (double)totalBytes / (1024 * 1024);
                progress.Report(($"{statusPrefix} ({mbRead:F1} / {mbTotal:F1} MB)", currentPercent));
            }
        }
    }
}

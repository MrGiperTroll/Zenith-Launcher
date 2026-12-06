using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Launch;

internal static partial class JavaRuntimeService
{
    private sealed record AdoptiumReleaseInfo(string ReleaseName, string ComparableVersion, string DownloadUrl, string? Sha256);
    private static readonly ConcurrentDictionary<int, (DateTime CheckedUtc, AdoptiumReleaseInfo? Info)> AdoptiumLatestCache = new();
    private static readonly TimeSpan AdoptiumCheckCooldown = TimeSpan.FromHours(6);

    private static async Task<string?> ResolveJavaAsync(int major, string zenithRoot, Action<string>? log, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var found = await FindLocalJavaAsync(major, zenithRoot, cancellationToken).ConfigureAwait(false);
        if (found != null)
        {
            var cfgLocal = LauncherConfigData.Load();
            bool autoManage = cfgLocal == null || cfgLocal.AutoManageJava;

            if (JavaVersionHelper.IsVulnerableToJava4Shell(found, out _, out var cVer, out var minSafe))
            {
                if (autoManage)
                {
                    log?.Invoke($"[SECURITY] Local Java {major} ({cVer}) is vulnerable to CVE-2026-114938 (Java4Shell). Enforcing update to patched build ({minSafe})...");
                    var updated = await DownloadAdoptiumRuntimeAsync(major, zenithRoot, log, forceRedownload: true, cancellationToken: cancellationToken).ConfigureAwait(false);
                    if (updated != null) return updated;
                }
            }
            else if (autoManage)
            {
                var updated = await TryAutoUpdateJavaIfOutdatedAsync(major, found, zenithRoot, log, cancellationToken).ConfigureAwait(false);
                if (updated != null) return updated;
            }

            return found;
        }

        // Automatic download is a user-visible setting; explicit downloads
        // (the "+" button in Settings) bypass this gate.
        var cfg = LauncherConfigData.Load();
        if (cfg != null && !cfg.AutoManageJava)
        {
            log?.Invoke($"Java {major} not found locally and automatic Java download is disabled (Settings).");
            return null;
        }

        return await DownloadAdoptiumRuntimeAsync(major, zenithRoot, log, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string?> TryAutoUpdateJavaIfOutdatedAsync(
        int major,
        string localJavaExe,
        string zenithRoot,
        Action<string>? log,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var latest = await GetLatestAdoptiumReleaseCachedAsync(major, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (latest == null) return null;

            var localReleaseInfo = ReadLocalReleaseMarker(localJavaExe);
            if (!string.IsNullOrEmpty(localReleaseInfo.ReleaseName) &&
                string.Equals(localReleaseInfo.ReleaseName, latest.ReleaseName, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var localVer = !string.IsNullOrEmpty(localReleaseInfo.ComparableVersion)
                ? localReleaseInfo.ComparableVersion
                : ExtractComparableJavaVersion(major, localJavaExe);

            if (!string.IsNullOrEmpty(localVer) &&
                JavaVersionHelper.CompareVersions(localVer, latest.ComparableVersion) >= 0)
            {
                return null;
            }

            log?.Invoke($"New Java {major} security/maintenance release available on Adoptium ({latest.ReleaseName}, local: {(string.IsNullOrEmpty(localVer) ? "older" : localVer)}). Updating...");
            return await DownloadAdoptiumRuntimeAsync(major, zenithRoot, log, forceRedownload: true, prefetchedRelease: latest, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Explicit one-click install from the Settings "+" button. Runs regardless
    /// of the AutoManageJava toggle. Returns true when the runtime is usable.
    /// </summary>
    public static async Task<bool> DownloadJavaRuntimeAsync(
        int major,
        string zenithRoot,
        Action<string>? log,
        bool forceRedownload = false,
        IProgress<double>? progress = null)
    {
        AdoptiumReleaseInfo? latest = null;
        if (!forceRedownload)
        {
            var found = await FindLocalJavaAsync(major, zenithRoot).ConfigureAwait(false);
            if (found != null)
            {
                if (JavaVersionHelper.IsVulnerableToJava4Shell(found, out _, out var cVer, out var minSafe))
                {
                    log?.Invoke($"[SECURITY] Local Java {major} ({cVer}) is vulnerable to CVE-2026-114938 (Java4Shell). Enforcing update to patched build ({minSafe})...");
                    forceRedownload = true;
                }
                else
                {
                    latest = await GetLatestAdoptiumReleaseCachedAsync(major, bypassCache: true).ConfigureAwait(false);
                    var localMarker = ReadLocalReleaseMarker(found);
                    var localVer = !string.IsNullOrEmpty(localMarker.ComparableVersion)
                        ? localMarker.ComparableVersion
                        : ExtractComparableJavaVersion(major, found);

                    bool hasNewer = latest != null &&
                        !string.Equals(localMarker.ReleaseName, latest.ReleaseName, StringComparison.OrdinalIgnoreCase) &&
                        (string.IsNullOrEmpty(localVer) || JavaVersionHelper.CompareVersions(localVer, latest.ComparableVersion) < 0);

                    if (hasNewer)
                    {
                        log?.Invoke($"Updating Java {major} to latest Adoptium release ({latest!.ReleaseName})...");
                        forceRedownload = true;
                    }
                    else
                    {
                        log?.Invoke($"Java {major} is already up to date: {found}");
                        return true;
                    }
                }
            }
        }

        var downloaded = await DownloadAdoptiumRuntimeAsync(major, zenithRoot, log, forceRedownload, progress, latest).ConfigureAwait(false);
        if (downloaded == null)
            log?.Invoke($"Failed to install Java {major}. See the log above for details.");
        else
            log?.Invoke($"Java {major} installed successfully.");
        return downloaded != null;
    }

    private static async Task<string?> DownloadAdoptiumRuntimeAsync(
        int major,
        string zenithRoot,
        Action<string>? log,
        bool forceRedownload = false,
        IProgress<double>? progress = null,
        AdoptiumReleaseInfo? prefetchedRelease = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var javaDir = Path.Combine(zenithRoot, "runtime");
        Directory.CreateDirectory(javaDir);

        log?.Invoke(forceRedownload ? $"Updating Java {major}..." : $"Java {major} not found locally. Downloading...");
        try
        {
            var runtimeDir = Path.Combine(javaDir, GetRuntimeFolderName(major));
            var existingPatterns = RuntimeDirPatterns(major);
            var existingDirsBefore = forceRedownload
                ? existingPatterns.SelectMany(p => Directory.GetDirectories(javaDir, p, SearchOption.TopDirectoryOnly)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                : new List<string>();

            if (forceRedownload ||
                (!Directory.Exists(runtimeDir) &&
                 !existingPatterns.Any(p => Directory.GetDirectories(javaDir, p, SearchOption.TopDirectoryOnly).Any())))
            {
                var release = prefetchedRelease ?? await GetLatestAdoptiumReleaseCachedAsync(major, bypassCache: true, cancellationToken).ConfigureAwait(false);
                string? link = release?.DownloadUrl;
                string? expectedSha256 = release?.Sha256;
                string? releaseName = release?.ReleaseName;
                string? comparableVer = release?.ComparableVersion;

                if (string.IsNullOrEmpty(link))
                    (link, expectedSha256) = await FindTemurinGitHubReleaseAsync(major, cancellationToken).ConfigureAwait(false);

                if (string.IsNullOrEmpty(link))
                    throw new Exception($"No Adoptium build found for Java {major}");

                var temp = Path.Combine(Path.GetTempPath(), $"adoptium-jdk{major}.zip");
                try
                {
                    log?.Invoke($"Downloading Java {major} from Adoptium...");
                    await ResilientDownloadService.DownloadFileAsync(new[] { link! }, temp, expectedSha256, ct: cancellationToken, progress: progress).ConfigureAwait(false);

                    cancellationToken.ThrowIfCancellationRequested();
                    log?.Invoke($"Extracting Java {major}...");
                    ZipHelper.SafeExtractZip(temp, javaDir, overwriteFiles: true);
                }
                finally
                {
                    try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                }

                var extractedDirs = RuntimeDirPatterns(major)
                    .SelectMany(p => Directory.GetDirectories(javaDir, p, SearchOption.TopDirectoryOnly))
                    .ToList();

                var newestDir = SelectBestRuntimeDir(extractedDirs, releaseName);

                if (newestDir != null && JavaVersionHelper.IsValidJavaHome(newestDir))
                {
                    if (!string.IsNullOrEmpty(releaseName) && !string.IsNullOrEmpty(comparableVer))
                    {
                        WriteLocalReleaseMarker(newestDir, releaseName, comparableVer);
                    }

                    foreach (var oldDir in existingDirsBefore)
                    {
                        if (string.Equals(oldDir, newestDir, StringComparison.OrdinalIgnoreCase)) continue;
                        try { Directory.Delete(oldDir, recursive: true); } catch { }
                    }
                }
            }

            var allMatchingDirs = RuntimeDirPatterns(major)
                .SelectMany(p => Directory.GetDirectories(javaDir, p, SearchOption.TopDirectoryOnly));
            var extracted = SelectBestRuntimeDir(allMatchingDirs) ?? runtimeDir;

            if (!JavaVersionHelper.IsValidJavaHome(extracted))
                throw new Exception($"Downloaded Java {major} is incomplete (missing lib/jvm.cfg). Delete '{extracted}' and try again.");

            var javaw = Path.Combine(extracted, "bin", "javaw.exe");
            if (File.Exists(javaw)) return javaw;
            var javaExe = Path.Combine(extracted, "bin", "java.exe");
            if (File.Exists(javaExe)) return javaExe;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Failed to download Java {major}: {ex.Message}");
        }

        return null;
    }

    private static async Task<AdoptiumReleaseInfo?> GetLatestAdoptiumReleaseCachedAsync(int major, bool bypassCache = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!bypassCache && AdoptiumLatestCache.TryGetValue(major, out var cached) &&
            (DateTime.UtcNow - cached.CheckedUtc) < AdoptiumCheckCooldown)
        {
            return cached.Info;
        }

        var adoptiumUrls = new[]
        {
            $"https://api.adoptium.net/v3/assets/feature_releases/{major}/ga?release_type=ga&jvm_impl=hotspot&os=windows&arch=x64&image_type=jre&page_size=1",
            $"https://api.adoptium.net/v3/assets/feature_releases/{major}/ga?release_type=ga&jvm_impl=hotspot&os=windows&arch=x64&image_type=jdk&page_size=1",
            $"https://api.adoptium.net/v3/assets/feature_releases/{major}/ea?release_type=ea&jvm_impl=hotspot&os=windows&arch=x64&image_type=jre&page_size=1",
        };

        AdoptiumReleaseInfo? result = null;
        foreach (var url in adoptiumUrls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (result != null) break;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                var json = await LaunchService.SharedHttp.GetStringAsync(url, cts.Token).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                foreach (var release in doc.RootElement.EnumerateArray())
                {
                    if (!release.TryGetProperty("binaries", out var binaries)) continue;
                    string? pkgLink = null;
                    string? checksum = null;
                    foreach (var binary in binaries.EnumerateArray())
                    {
                        if (!binary.TryGetProperty("package", out var pkg)) continue;
                        var candidateLink = pkg.TryGetProperty("link", out var l) ? l.GetString() : null;
                        if (string.IsNullOrEmpty(candidateLink) ||
                            !candidateLink.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                            continue;
                        pkgLink = candidateLink;
                        checksum = pkg.TryGetProperty("checksum", out var c) ? c.GetString() : null;
                        break;
                    }
                    if (string.IsNullOrEmpty(pkgLink)) continue;

                    var releaseName = release.TryGetProperty("release_name", out var rn) ? (rn.GetString() ?? "") : "";
                    var comparable = "";
                    if (release.TryGetProperty("version_data", out var vd))
                    {
                        int vMaj = vd.TryGetProperty("major", out var jm) && jm.TryGetInt32(out var vmj) ? vmj : major;
                        int vMin = vd.TryGetProperty("minor", out var jn) && jn.TryGetInt32(out var vmn) ? vmn : 0;
                        int vSec = vd.TryGetProperty("security", out var js) && js.TryGetInt32(out var vsc) ? vsc : 0;
                        int vPatch = vd.TryGetProperty("patch", out var jp) && jp.TryGetInt32(out var vpt) ? vpt : 0;
                        comparable = vPatch > 0 ? $"{vMaj}.{vMin}.{vSec}.{vPatch}" : $"{vMaj}.{vMin}.{vSec}";
                    }
                    if (string.IsNullOrEmpty(comparable))
                        comparable = NormalizeReleaseVersion(major, releaseName);

                    result = new AdoptiumReleaseInfo(releaseName, comparable, pkgLink, checksum);
                    break;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch { }
        }

        if (result != null)
            AdoptiumLatestCache[major] = (DateTime.UtcNow, result);

        return result;
    }

    private static (string ReleaseName, string ComparableVersion) ReadLocalReleaseMarker(string javaExePath)
    {
        try
        {
            var binDir = Path.GetDirectoryName(javaExePath);
            var homeDir = string.IsNullOrEmpty(binDir) ? null : Path.GetDirectoryName(binDir);
            if (string.IsNullOrEmpty(homeDir)) return ("", "");
            var marker = Path.Combine(homeDir, ".zenith-release");
            if (File.Exists(marker))
            {
                var lines = File.ReadAllLines(marker);
                if (lines.Length >= 2)
                    return (lines[0].Trim(), lines[1].Trim());
                if (lines.Length == 1)
                    return (lines[0].Trim(), "");
            }
        }
        catch { }
        return ("", "");
    }

    private static void WriteLocalReleaseMarker(string javaHomeDir, string releaseName, string comparableVer)
    {
        try
        {
            File.WriteAllLines(Path.Combine(javaHomeDir, ".zenith-release"), new[] { releaseName, comparableVer });
        }
        catch { }
    }

    private static string ExtractComparableJavaVersion(int major, string javaExePath)
    {
        try
        {
            var homeDir = Path.GetDirectoryName(Path.GetDirectoryName(javaExePath));
            var folderName = string.IsNullOrEmpty(homeDir) ? "" : Path.GetFileName(homeDir);
            var normalizedFromFolder = NormalizeReleaseVersion(major, folderName);
            if (!string.IsNullOrEmpty(normalizedFromFolder))
                return normalizedFromFolder;
        }
        catch { }

        var raw = JavaVersionHelper.GetJavaFileVersion(javaExePath);
        if (major == 8 && !string.IsNullOrEmpty(raw))
        {
            var m8 = Regex.Match(raw, @"^(?:1\.8\.0[._]|8\.0\.)(\d+)");
            if (m8.Success && int.TryParse(m8.Groups[1].Value, out int updateNum))
            {
                if (updateNum >= 1000 && updateNum % 10 == 0) updateNum /= 10;
                return $"8.0.{updateNum}";
            }
        }
        return raw;
    }

    private static string NormalizeReleaseVersion(int major, string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return "";
        if (major == 8)
        {
            var m8 = Regex.Match(tag, @"(?:jdk)?8u(\d+)", RegexOptions.IgnoreCase);
            if (m8.Success) return $"8.0.{m8.Groups[1].Value}";
        }
        var m = Regex.Match(tag, @"(\d+\.\d+\.\d+(?:\.\d+)?)");
        return m.Success ? m.Groups[1].Value : "";
    }

    private static async Task<(string? Link, string? Sha256)> FindTemurinGitHubReleaseAsync(int major, CancellationToken cancellationToken = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/adoptium/temurin{major}-binaries/releases?per_page=40");
            req.Headers.UserAgent.ParseAdd("Zenith-Launcher");
            using var resp = await LaunchService.SharedHttp.SendAsync(req, cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            foreach (var release in doc.RootElement.EnumerateArray())
            {
                if (!release.TryGetProperty("assets", out var assets)) continue;

                string? zipUrl = null;
                string? shaUrl = null;
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                    var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url)) continue;

                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                        name.IndexOf("jre_x64_windows_hotspot", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (zipUrl == null || name.Contains("_jre_", StringComparison.OrdinalIgnoreCase))
                        {
                            zipUrl = url;
                        }
                    }
                    else if (shaUrl == null &&
                             name.EndsWith(".zip.sha256.txt", StringComparison.OrdinalIgnoreCase) &&
                             name.IndexOf("jre_x64_windows_hotspot", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        shaUrl = url;
                    }
                }

                if (string.IsNullOrEmpty(zipUrl)) continue;

                string? sha = null;
                if (!string.IsNullOrEmpty(shaUrl))
                {
                    try
                    {
                        var txt = await LaunchService.SharedHttp.GetStringAsync(shaUrl, cancellationToken).ConfigureAwait(false);
                        sha = txt.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)[0].Trim();
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch { }
                }
                return (zipUrl, sha);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch { }
        return (null, null);
    }
}

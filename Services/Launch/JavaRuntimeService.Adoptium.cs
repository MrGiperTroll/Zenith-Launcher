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
        if (Preparation.Current?.Offline == true)
            return found ?? throw new FileNotFoundException($"Java {major}");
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
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AdoptiumReleaseInfo? latest = null;
        if (!forceRedownload)
        {
            var found = await FindLocalJavaAsync(major, zenithRoot, cancellationToken).ConfigureAwait(false);
            if (found != null)
            {
                if (JavaVersionHelper.IsVulnerableToJava4Shell(found, out _, out var cVer, out var minSafe))
                {
                    log?.Invoke($"[SECURITY] Local Java {major} ({cVer}) is vulnerable to CVE-2026-114938 (Java4Shell). Enforcing update to patched build ({minSafe})...");
                    forceRedownload = true;
                }
                else
                {
                    latest = await GetLatestAdoptiumReleaseCachedAsync(major, bypassCache: true, cancellationToken).ConfigureAwait(false);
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

        var downloaded = await DownloadAdoptiumRuntimeAsync(major, zenithRoot, log, forceRedownload, progress, latest, cancellationToken).ConfigureAwait(false);
        if (downloaded == null)
            log?.Invoke($"Failed to install Java {major}. See the log above for details.");
        else
            log?.Invoke($"Java {major} installed successfully.");
        return downloaded != null;
    }

    private static readonly ConcurrentDictionary<int, SemaphoreSlim> InstallGates = new();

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

        var gate = InstallGates.GetOrAdd(major, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var staging = Path.Combine(javaDir, $".install-java{major}");
        var temp = Path.Combine(staging, "adoptium.zip");
        bool preservePartialDownload = false;
        try
        {
            Directory.CreateDirectory(staging);
            if (!forceRedownload)
            {
                var existing = SelectBestRuntimeDir(RuntimeDirPatterns(major)
                    .SelectMany(pattern => Directory.EnumerateDirectories(javaDir, pattern))
                    .Where(JavaVersionHelper.IsValidJavaHome));
                if (existing != null && RuntimeExecutable(existing) is { } executable) return executable;
            }

            var release = prefetchedRelease ?? await GetLatestAdoptiumReleaseCachedAsync(major, bypassCache: true, cancellationToken).ConfigureAwait(false);
            string? link = release?.DownloadUrl;
            string? expectedSha256 = release?.Sha256;
            string? releaseName = release?.ReleaseName;
            string? comparableVer = release?.ComparableVersion;

            if (string.IsNullOrEmpty(link) || !IsHttpsUrl(link) || !IsValidSha256Hex(expectedSha256))
            {
                releaseName = null;
                comparableVer = null;
                (link, expectedSha256) = await FindTemurinGitHubReleaseAsync(major, cancellationToken).ConfigureAwait(false);
            }

            if (string.IsNullOrEmpty(link) || !IsHttpsUrl(link))
                throw new Exception($"No Adoptium build found for Java {major}");

            if (!IsValidSha256Hex(expectedSha256))
                throw new InvalidDataException($"Missing or invalid SHA-256 checksum for Java {major} archive.");

            var normalizedSha256 = expectedSha256!.Replace("-", "").Trim().ToLowerInvariant();
            if (File.Exists(temp))
            {
                try { File.Delete(temp); }
                catch (IOException ex) { LauncherLog.Warn($"Failed to remove stale Java archive '{temp}': {ex.Message}"); }
            }

            log?.Invoke($"Downloading Java {major} from Adoptium...");
            preservePartialDownload = true;
            await ResilientDownloadService.DownloadFileAsync(new[] { link }, temp, normalizedSha256,
                ct: cancellationToken, progress: progress).ConfigureAwait(false);
            preservePartialDownload = false;

            log?.Invoke($"Extracting Java {major}...");
            var installed = await InstallArchiveAsync(temp, major, javaDir, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(releaseName) && !string.IsNullOrEmpty(comparableVer))
                WriteLocalReleaseMarker(installed, releaseName, comparableVer);
            return RuntimeExecutable(installed);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (ex is InvalidDataException)
                preservePartialDownload = false;
            else if (preservePartialDownload && !File.Exists(temp + ".part"))
                preservePartialDownload = false;
            log?.Invoke($"Failed to download Java {major}: {ex.Message}");
            return null;
        }
        finally
        {
            gate.Release();
            if (!preservePartialDownload)
                CleanupStaging(staging);
        }
    }

    private static string? RuntimeExecutable(string home) => new[] { "javaw.exe", "java.exe" }
        .Select(name => Path.Combine(home, "bin", name)).FirstOrDefault(File.Exists);

    private static void CleanupStaging(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception ex) { LauncherLog.Warn($"Java staging cleanup failed: {ex.Message}"); }
    }

    internal static async Task<string> InstallArchiveAsync(string archive, int major, string javaDir, CancellationToken token)
    {
        var staging = Path.Combine(javaDir, $".extract-{Guid.NewGuid():N}");
        try
        {
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(staging);
            ZipHelper.SafeExtractZip(archive, staging, overwriteFiles: false);
            token.ThrowIfCancellationRequested();
            var home = RuntimeDirPatterns(major).SelectMany(pattern => Directory.EnumerateDirectories(staging, pattern))
                .Distinct(StringComparer.OrdinalIgnoreCase).SingleOrDefault();
            if (home == null || !JavaVersionHelper.IsValidJavaHome(home) ||
                !await CheckJavaVersionAsync(Path.Combine(home, "bin", "java.exe"), major, token).ConfigureAwait(false))
                throw new InvalidDataException($"Incomplete Java {major} archive");

            // Publish only complete directories. Never move a runtime in use by a game.
            var destination = Path.Combine(javaDir, Path.GetFileName(home));
            if (Directory.Exists(destination)) destination += $"-{Guid.NewGuid():N}";
            token.ThrowIfCancellationRequested();
            Directory.Move(home, destination);
            return destination;
        }
        finally { CleanupStaging(staging); }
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
                var json = await LaunchService.GetStringSafeAsync(url, cts.Token).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                foreach (var release in doc.RootElement.EnumerateArray())
                {
                    if (release.TryGetProperty("release_type", out var rt) &&
                        rt.ValueKind == JsonValueKind.String &&
                        !string.Equals(rt.GetString(), "ga", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!release.TryGetProperty("binaries", out var binaries)) continue;
                    string? pkgLink = null;
                    string? checksum = null;
                    foreach (var binary in binaries.EnumerateArray())
                    {
                        if (!binary.TryGetProperty("package", out var pkg)) continue;
                        var candidateLink = pkg.TryGetProperty("link", out var l) ? l.GetString() : null;
                        var candidateChecksum = pkg.TryGetProperty("checksum", out var c) ? c.GetString() : null;
                        if (string.IsNullOrEmpty(candidateLink) ||
                            !IsHttpsUrl(candidateLink) ||
                            !candidateLink.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                            !IsValidSha256Hex(candidateChecksum))
                            continue;
                        pkgLink = candidateLink;
                        checksum = candidateChecksum!.Replace("-", "").Trim().ToLowerInvariant();
                        break;
                    }
                    if (string.IsNullOrEmpty(pkgLink) || string.IsNullOrEmpty(checksum)) continue;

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
            catch (Exception ex) { LauncherLog.Error("Adoptium Java release lookup failed", ex); }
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
        catch (Exception ex) { LauncherLog.Error("Failed to read Java release marker", ex); }
        return ("", "");
    }

    private static void WriteLocalReleaseMarker(string javaHomeDir, string releaseName, string comparableVer)
    {
        try
        {
            File.WriteAllLines(Path.Combine(javaHomeDir, ".zenith-release"), new[] { releaseName, comparableVer });
        }
        catch (Exception ex) { LauncherLog.Error("Failed to save Java release marker", ex); }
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
            var json = await LaunchService.GetStringSafeAsync(
                $"https://api.github.com/repos/adoptium/temurin{major}-binaries/releases?per_page=40",
                cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            foreach (var release in doc.RootElement.EnumerateArray())
            {
                if (release.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True)
                    continue;
                if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
                    continue;
                var tagName = release.TryGetProperty("tag_name", out var tn) && tn.ValueKind == JsonValueKind.String
                    ? tn.GetString() ?? ""
                    : "";
                if (IsEarlyAccessTag(tagName))
                    continue;
                if (!release.TryGetProperty("assets", out var assets)) continue;

                string? zipName = null;
                string? zipUrl = null;
                var shaUrlsByZipName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                    var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url) || !IsHttpsUrl(url)) continue;

                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                        name.IndexOf("jre_x64_windows_hotspot", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (zipUrl == null || name.Contains("_jre_", StringComparison.OrdinalIgnoreCase))
                        {
                            zipName = name;
                            zipUrl = url;
                        }
                    }
                    else if (name.EndsWith(".zip.sha256.txt", StringComparison.OrdinalIgnoreCase) &&
                             name.IndexOf("jre_x64_windows_hotspot", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        shaUrlsByZipName[name[..^".sha256.txt".Length]] = url;
                    }
                }

                if (string.IsNullOrEmpty(zipUrl) || string.IsNullOrEmpty(zipName)) continue;
                if (!shaUrlsByZipName.TryGetValue(zipName, out var shaUrl)) continue;

                string? sha = null;
                try
                {
                    var txt = await LaunchService.GetStringSafeAsync(shaUrl, cancellationToken).ConfigureAwait(false);
                    var parts = txt.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0)
                        sha = parts[0].Trim();
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) { LauncherLog.Error("Failed to retrieve Java archive checksum", ex); }

                if (!IsValidSha256Hex(sha))
                    continue;

                return (zipUrl, sha!.Replace("-", "").Trim().ToLowerInvariant());
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) { LauncherLog.Error("Java release fallback lookup failed", ex); }
        return (null, null);
    }

    internal static bool IsEarlyAccessTag(string? tagName) =>
        !string.IsNullOrWhiteSpace(tagName) &&
        Regex.IsMatch(tagName, @"(?:^|[-_+])ea(?:$|[-_+.]|\d)", RegexOptions.IgnoreCase);

    internal static bool IsHttpsUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    internal static bool IsValidSha256Hex(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var clean = value.Replace("-", "").Trim();
        if (clean.Length != 64) return false;
        foreach (var ch in clean)
        {
            if (!Uri.IsHexDigit(ch))
                return false;
        }
        return true;
    }
}

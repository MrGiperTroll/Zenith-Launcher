using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services;

/// <summary>
/// Result of a successful update check.
/// </summary>
public sealed record UpdateCheckResult(
    string Version,
    string DownloadUrl,
    string ReleaseNotes,
    bool IsNewerThanCurrent);

/// <summary>Download progress snapshot (percent is 0-100).</summary>
public sealed record DownloadProgress(
    double Percent,
    long DownloadedBytes,
    long TotalBytes);

public enum UpdateCheckStatus { Available, UpToDate, NetworkError, HttpError, Timeout, InvalidResponse }

public enum UpdateFailureKind { None, UntrustedUrl, ChecksumUnavailable, ChecksumMismatch, NetworkError, LaunchFailed, ManualUpdateRequired, PublisherNotVerified }

public sealed record UpdateCheckOutcome(UpdateCheckStatus Status, UpdateCheckResult? Release = null);

public interface IUpdateService
{
    bool RequiresManualInstall => false;

    /// <summary>Only a valid release response can establish that the app is up to date.</summary>
    Task<UpdateCheckOutcome> CheckForUpdatesAsync(CancellationToken ct = default);

    /// <summary>Downloads, verifies, and launches the silent update installer.</summary>
    Task<bool> DownloadAndApplyAsync(UpdateCheckResult update, CancellationToken ct = default, IProgress<DownloadProgress>? progress = null);

    /// <summary>Classifies the last failure returned by <see cref="DownloadAndApplyAsync"/>.</summary>
    UpdateFailureKind LastFailureKind => UpdateFailureKind.None;
}

/// <summary>
/// GitHub Releases implementation of <see cref="IUpdateService"/>.
/// </summary>
public sealed class GitHubUpdateService : IUpdateService
{
    private const string Owner = "MrGiperTroll";
    private const string Repo = "Zenith-Launcher";
    private const string Releases = $"https://github.com/{Owner}/{Repo}/releases";

    private const int MaxRedirects = 5;
    private const long MaxChecksumsBytes = 64 * 1024;
    private const long MaxInstallerBytes = 512L * 1024 * 1024;

    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    private static readonly HttpClient DownloadHttp = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromMinutes(10)
    };

    private readonly HttpClient _http;
    private readonly HttpClient _downloadHttp;
    private readonly Action<ProcessStartInfo> _startProcess;

    private readonly Func<bool> _isInstalled;
    private readonly Func<string, CancellationToken, Task<bool>> _verifyPublisher;
    private readonly Func<string, CancellationToken, Task<bool>> _bothGenuinelyUnsigned;
    private readonly byte[] _projectUpdatePublicKey;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly TimeSpan _downloadDeadline;
    public bool RequiresManualInstall => !_isInstalled();
    public UpdateFailureKind LastFailureKind { get; private set; }

    public GitHubUpdateService() : this(SharedHttp, DownloadHttp, StartProcessOrThrow) { }
    internal GitHubUpdateService(HttpClient http) : this(http, http, StartProcessOrThrow) { }
    internal GitHubUpdateService(HttpClient http, HttpClient downloadHttp, Action<ProcessStartInfo> startProcess,
        Func<bool>? isInstalled = null, Func<string, CancellationToken, Task<bool>>? verifyPublisher = null,
        TimeSpan? downloadDeadline = null, byte[]? projectUpdatePublicKey = null,
        Func<string, CancellationToken, Task<bool>>? bothGenuinelyUnsigned = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _isInstalled = isInstalled ?? WindowsUpdateTrust.IsInstalledDistribution;
        _verifyPublisher = verifyPublisher ?? WindowsUpdateTrust.HasTrustedPublisherAsync;
        _bothGenuinelyUnsigned = bothGenuinelyUnsigned ?? WindowsUpdateTrust.AreBothGenuinelyUnsignedAsync;
        // Empty means not provisioned. No key from network, configuration, or installer is accepted.
        _projectUpdatePublicKey = (byte[])(projectUpdatePublicKey ?? SignedUpdateManifest.ProductionPublicKey).Clone();
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _downloadDeadline = downloadDeadline ?? TimeSpan.FromMinutes(10);
        _http = http;
        _downloadHttp = downloadHttp;
        _startProcess = startProcess;
    }

    private static void StartProcessOrThrow(ProcessStartInfo psi)
    {
        using var proc = Process.Start(psi);
        if (proc is null)
            throw new InvalidOperationException($"Failed to start process '{psi.FileName}'.");
        // If PowerShell fails immediately (e.g. ExecutionPolicy blocked by GPO), surface the error before exiting.
        if (proc.WaitForExit(250) && proc.ExitCode != 0)
            throw new InvalidOperationException($"Updater script exited immediately with code {proc.ExitCode}.");
    }

    public static string GetReleasePageUrl(string? version)
    {
        var clean = (version ?? string.Empty).Trim().TrimStart('v', 'V');
        return IsStrictReleaseVersion(clean) ? $"{Releases}/tag/v{clean}" : $"{Releases}/latest";
    }

    public async Task<UpdateCheckOutcome> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest");
            req.Headers.UserAgent.ParseAdd("ZenithLauncher");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };

            using var deadline = BoundedHttpText.CreateDeadline(_http, ct);
            using var response = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LauncherLog.Warn($"Update check returned HTTP {response.StatusCode}");
                if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                    return await CheckReleasePageAsync(ct).ConfigureAwait(false);
                return new(UpdateCheckStatus.HttpError);
            }

            await response.Content.LoadIntoBufferAsync(1024 * 1024, deadline.Token).ConfigureAwait(false);
            var json = await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tagName = root.TryGetProperty("tag_name", out var tag) ? tag.GetString() : null;
            var cleanTagVer = tagName?.Trim().TrimStart('v', 'V') ?? string.Empty;
            if (!IsStrictReleaseVersion(cleanTagVer))
                return new(UpdateCheckStatus.InvalidResponse);

            string? assetUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                // Priority 1: .exe asset with Setup or Installer in name
                foreach (var asset in assets.EnumerateArray())
                {
                    if (asset.TryGetProperty("name", out var nameEl) &&
                        asset.TryGetProperty("browser_download_url", out var url))
                    {
                        var name = nameEl.GetString() ?? "";
                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                            (name.Contains("Setup", StringComparison.OrdinalIgnoreCase) ||
                             name.Contains("Installer", StringComparison.OrdinalIgnoreCase)))
                        {
                            assetUrl = url.GetString();
                            break;
                        }
                    }
                }

                // Priority 2: any .exe asset
                if (assetUrl == null)
                {
                    foreach (var asset in assets.EnumerateArray())
                    {
                        if (asset.TryGetProperty("name", out var nameEl) &&
                            asset.TryGetProperty("browser_download_url", out var url))
                        {
                            var name = nameEl.GetString() ?? "";
                            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            {
                                assetUrl = url.GetString();
                                break;
                            }
                        }
                    }
                }
            }

            return CreateOutcome(cleanTagVer, assetUrl, root.TryGetProperty("body", out var body) ? body.GetString() : null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return new(UpdateCheckStatus.Timeout); }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            LauncherLog.Warn($"Update request failed: {ex.Message}");
            return new(UpdateCheckStatus.NetworkError);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            LauncherLog.Warn($"Invalid update response: {ex.Message}");
            return new(UpdateCheckStatus.InvalidResponse);
        }
    }

    private async Task<UpdateCheckOutcome> CheckReleasePageAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Releases}/latest");
        request.Headers.UserAgent.ParseAdd("ZenithLauncher");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return new(UpdateCheckStatus.HttpError);

        // HttpClient follows GitHub's redirect. Only accept a stable tag from this repository.
        const string prefix = Releases + "/tag/v";
        var url = response.RequestMessage?.RequestUri?.GetLeftPart(UriPartial.Path).TrimEnd('/');
        if (url == null || !url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !Version.TryParse(url[prefix.Length..], out var version) || version.Build < 0 ||
            version.Revision >= 0 || url[prefix.Length..] != version.ToString())
            return new(UpdateCheckStatus.InvalidResponse);

        return CreateOutcome($"v{version}", null, null);
    }

    private static UpdateCheckOutcome CreateOutcome(string tagName, string? assetUrl, string? notes)
    {
        var current = typeof(GitHubUpdateService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        var cleanVer = tagName.Trim().TrimStart('v', 'V');
        if (!IsStrictReleaseVersion(cleanVer))
            return new(UpdateCheckStatus.InvalidResponse);

        var normalizedTag = "v" + cleanVer;
        var isNewer = CompareVersions(cleanVer, current) > 0;
        var download = assetUrl ?? $"{Releases}/download/{normalizedTag}/ZenithLauncher_Setup_{normalizedTag}.exe";
        if (isNewer && (!IsTrustedDownloadUrl(download) || !DownloadUrlMatchesVersion(download, cleanVer)))
        {
            LauncherLog.Warn($"Ignoring update '{normalizedTag}' with untrusted or mismatched asset URL: '{download}'.");
            return new(UpdateCheckStatus.InvalidResponse);
        }
        return new(isNewer ? UpdateCheckStatus.Available : UpdateCheckStatus.UpToDate,
            new UpdateCheckResult(normalizedTag, download, notes ?? "", isNewer));
    }

    public async Task<bool> DownloadAndApplyAsync(UpdateCheckResult update, CancellationToken ct = default, IProgress<DownloadProgress>? progress = null)
    {
        LastFailureKind = UpdateFailureKind.None;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_downloadDeadline);
        var callerToken = ct;
        ct = deadline.Token;
        string? tempFile = null;
        string? helperScript = null;
        try
        {
            if (!IsTrustedDownloadUrl(update.DownloadUrl))
            {
                LastFailureKind = UpdateFailureKind.UntrustedUrl;
                LauncherLog.Error($"Rejected untrusted update download URL: '{update.DownloadUrl}'.");
                return false;
            }

            var currentVersion = typeof(GitHubUpdateService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
            var cleanTargetVer = (update.Version ?? string.Empty).Trim().TrimStart('v', 'V');
            if (!IsStrictReleaseVersion(cleanTargetVer) || CompareVersions(cleanTargetVer, currentVersion) <= 0)
            {
                LastFailureKind = UpdateFailureKind.UntrustedUrl;
                LauncherLog.Error($"Rejected update downgrade or invalid version '{update.Version}' (current: '{currentVersion}').");
                return false;
            }

            if (!DownloadUrlMatchesVersion(update.DownloadUrl, cleanTargetVer))
            {
                LastFailureKind = UpdateFailureKind.UntrustedUrl;
                LauncherLog.Error($"Rejected update URL tag mismatch for version '{cleanTargetVer}': '{update.DownloadUrl}'.");
                return false;
            }

            if (RequiresManualInstall)
            {
                LastFailureKind = UpdateFailureKind.ManualUpdateRequired;
                return false;
            }

            var (sumsUrl, expectedAssetName) = ResolveChecksumSource(update.DownloadUrl, cleanTargetVer);
            if (string.IsNullOrEmpty(sumsUrl) || !IsTrustedDownloadUrl(sumsUrl) || string.IsNullOrEmpty(expectedAssetName))
            {
                LastFailureKind = UpdateFailureKind.ChecksumUnavailable;
                LauncherLog.Error($"Could not resolve trusted SHA256SUMS.txt URL for update '{update.Version}'.");
                return false;
            }

            var expectedSha256 = await FetchExpectedSha256Async(sumsUrl, expectedAssetName, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(expectedSha256))
            {
                LastFailureKind = UpdateFailureKind.ChecksumUnavailable;
                LauncherLog.Error($"Missing or invalid SHA-256 entry for '{expectedAssetName}' in '{sumsUrl}'.");
                return false;
            }

            var cleanVersion = SanitizeVersionToken(cleanTargetVer);
            tempFile = Path.Combine(Path.GetTempPath(), $"Zenith_Setup_{cleanVersion}_{Guid.NewGuid():N}.exe");

            using (var response = await SendTrustedGetAsync(update.DownloadUrl, ct).ConfigureAwait(false))
            {
                if (response == null)
                {
                    LastFailureKind = UpdateFailureKind.UntrustedUrl;
                    return false;
                }

                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? -1L;
                if (total > MaxInstallerBytes)
                {
                    LastFailureKind = UpdateFailureKind.NetworkError;
                    LauncherLog.Error($"Update installer exceeds maximum allowed size ({MaxInstallerBytes} bytes).");
                    return false;
                }
                await using (var fs = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.None))
                await using (var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                {
                    var buffer = new byte[81920];
                    long downloaded = 0;
                    int read;
                    while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                    {
                        if (downloaded + read > MaxInstallerBytes)
                            throw new InvalidDataException($"Update installer exceeds maximum allowed size ({MaxInstallerBytes} bytes).");
                        await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        downloaded += read;
                        if (progress != null && total > 0)
                            progress.Report(new DownloadProgress(100.0 * downloaded / total, downloaded, total));
                    }
                    if (progress != null)
                        progress.Report(new DownloadProgress(100, downloaded, total > 0 ? total : downloaded));
                }
            }

            if (!File.Exists(tempFile) || new FileInfo(tempFile).Length == 0)
            {
                TryDeleteFile(tempFile);
                LastFailureKind = UpdateFailureKind.NetworkError;
                LauncherLog.Error("Downloaded setup file is missing or empty.");
                return false;
            }

            string actualSha256;
            bool publisherVerified;
            // Both checks must inspect the same immutable bytes. The helper later rechecks this digest.
            await using (var installerLease = new FileStream(tempFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                actualSha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(installerLease, ct).ConfigureAwait(false));
                publisherVerified = string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase)
                    && (await _verifyPublisher(tempFile, ct).ConfigureAwait(false) ||
                        await VerifyPinnedProjectPublisherAsync(update.DownloadUrl, currentVersion, cleanTargetVer,
                            expectedAssetName, actualSha256, installerLease.Length, tempFile, ct).ConfigureAwait(false));
            }
            if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(tempFile);
                LastFailureKind = UpdateFailureKind.ChecksumMismatch;
                LauncherLog.Error($"Update installer SHA-256 mismatch for '{expectedAssetName}'. Expected {expectedSha256}, got {actualSha256}.");
                return false;
            }
            if (!publisherVerified)
            {
                TryDeleteFile(tempFile);
                LastFailureKind = UpdateFailureKind.PublisherNotVerified;
                LauncherLog.Warn("Automatic update refused: no trusted publisher verification.");
                return false;
            }
            ct.ThrowIfCancellationRequested();

            LauncherLog.Info($"Update downloaded and verified (SHA-256: {actualSha256[..12]}...) to {tempFile}. Preparing silent installer runner...");

            var currentPid = Environment.ProcessId;
            var rawBaseDir = AppContext.BaseDirectory;
            var baseRoot = Path.GetPathRoot(rawBaseDir);
            var appDir = !string.IsNullOrEmpty(baseRoot) &&
                         string.Equals(Path.GetFullPath(rawBaseDir), baseRoot, StringComparison.OrdinalIgnoreCase)
                ? baseRoot
                : rawBaseDir.TrimEnd('\\', '/');
            var exeName = Path.GetFileName(Environment.ProcessPath ?? "Zenith Launcher.exe");
            var exePath = Path.Combine(appDir, exeName);
            if (!File.Exists(exePath))
            {
                exePath = Path.Combine(appDir, "Zenith Launcher.exe");
            }

            helperScript = Path.Combine(Path.GetTempPath(), $"zenith_updater_{Guid.NewGuid():N}.ps1");
            await File.WriteAllTextAsync(helperScript, UpdaterHelperScriptBody, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct).ConfigureAwait(false);

            var psi = BuildUpdaterProcessStartInfo(helperScript, currentPid, tempFile, appDir, exePath, actualSha256);
            _startProcess(psi);

            return true;
        }
        catch (OperationCanceledException) when (!callerToken.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            TryDeleteFile(tempFile);
            TryDeleteFile(helperScript);
            LastFailureKind = UpdateFailureKind.NetworkError;
            LauncherLog.Warn("Update download or verification exceeded its deadline.");
            return false;
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempFile);
            TryDeleteFile(helperScript);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempFile);
            TryDeleteFile(helperScript);
            LastFailureKind = helperScript is not null
                ? UpdateFailureKind.LaunchFailed
                : UpdateFailureKind.NetworkError;
            LauncherLog.Error("Update download/launch failed.", ex);
            return false;
        }
    }

    internal const string UpdaterHelperScriptBody = """"
        param(
            [Parameter(Mandatory=$true)][int]$WaitPid,
            [Parameter(Mandatory=$true)][string]$InstallerPath,
            [Parameter(Mandatory=$true)][string]$InstallDir,
            [Parameter(Mandatory=$true)][string]$RelaunchExePath,
            [Parameter(Mandatory=$true)][string]$ExpectedSha256,
            [Parameter(Mandatory=$true)][string]$LogPath
        )
        $ErrorActionPreference = 'Stop'
        function Write-UpdateLog([string]$msg) {
            try {
                $dir = Split-Path -Parent $logPath
                if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
                $line = "[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] [Updater] $msg"
                Add-Content -LiteralPath $logPath -Value $line -Encoding UTF8
            } catch {}
        }
        try {
            try {
                $proc = Get-Process -Id $WaitPid -ErrorAction SilentlyContinue
                if ($null -ne $proc) {
                    $null = $proc.WaitForExit(30000)
                }
            } catch {}
            Start-Sleep -Milliseconds 500
            if ([string]::IsNullOrWhiteSpace($ExpectedSha256) -or $ExpectedSha256 -notmatch '^[0-9a-fA-F]{64}$') {
                Write-UpdateLog 'Missing or invalid expected SHA-256 hash; aborting update.'
                Remove-Item -LiteralPath $InstallerPath -Force -ErrorAction SilentlyContinue
                Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue
                exit 2
            }
            $lease = [System.IO.File]::Open($InstallerPath, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
            try {
                $sha = [System.Security.Cryptography.SHA256]::Create()
                try {
                    $actualHash = [BitConverter]::ToString($sha.ComputeHash($lease)).Replace('-', '').ToLowerInvariant()
                } finally {
                    $sha.Dispose()
                }
                if ($actualHash -ne $ExpectedSha256.ToLowerInvariant()) {
                    Write-UpdateLog "SHA-256 mismatch before install (expected $ExpectedSha256, got $actualHash); aborting update."
                    exit 2
                }
                $installArgs = @(
                    '/VERYSILENT',
                    '/SUPPRESSMSGBOXES',
                    '/SP-',
                    '/NORESTART',
                    "/DIR=""$InstallDir"""
                )
                $p = Start-Process -FilePath $InstallerPath -ArgumentList $installArgs -Wait -PassThru
            } finally {
                $lease.Dispose()
            }
            if ($null -eq $p) {
                Write-UpdateLog 'Failed to launch installer process.'
                exit 1
            }
            if ($p.ExitCode -ne 0) {
                Write-UpdateLog "Installer exited with non-zero code $($p.ExitCode)."
                exit $p.ExitCode
            }
            if (Test-Path -LiteralPath $RelaunchExePath) {
                Start-Sleep -Milliseconds 500
                Start-Process -FilePath $RelaunchExePath -WorkingDirectory $InstallDir
            } else {
                Write-UpdateLog "Relaunch executable not found at '$RelaunchExePath'."
            }
        } catch {
            Write-UpdateLog "Updater failed: $($_.Exception.Message)"
            exit 1
        } finally {
            Start-Sleep -Seconds 2
            Remove-Item -LiteralPath $InstallerPath -Force -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue
        }
        """";

    internal static ProcessStartInfo BuildUpdaterProcessStartInfo(
        string helperScriptPath,
        int waitPid,
        string installerPath,
        string installDir,
        string relaunchExePath,
        string? expectedSha256 = null)
    {
        var powerShellPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");

        var psi = new ProcessStartInfo
        {
            FileName = powerShellPath,
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-WindowStyle");
        psi.ArgumentList.Add("Hidden");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(helperScriptPath);
        psi.ArgumentList.Add("-WaitPid");
        psi.ArgumentList.Add(waitPid.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-InstallerPath");
        psi.ArgumentList.Add(installerPath);
        psi.ArgumentList.Add("-InstallDir");
        psi.ArgumentList.Add(installDir);
        psi.ArgumentList.Add("-RelaunchExePath");
        psi.ArgumentList.Add(relaunchExePath);
        if (!string.IsNullOrEmpty(expectedSha256))
        {
            psi.ArgumentList.Add("-ExpectedSha256");
            psi.ArgumentList.Add(expectedSha256);
        }
        psi.ArgumentList.Add("-LogPath");
        psi.ArgumentList.Add(Path.Combine(ZenithPaths.AppDataDir, "launcher.log"));
        return psi;
    }

    internal static bool IsTrustedDownloadUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return false;

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !uri.IsDefaultPort)
        {
            return false;
        }

        var path = uri.AbsolutePath;
        if (path.Contains("..", StringComparison.Ordinal) || path.Contains('\\'))
            return false;

        if (string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            const string allowedPrefix = $"/{Owner}/{Repo}/releases/download/";
            return path.StartsWith(allowedPrefix, StringComparison.OrdinalIgnoreCase) && path.Length > allowedPrefix.Length;
        }

        return (string.Equals(uri.Host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(uri.Host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(uri.Host, "github-releases.githubusercontent.com", StringComparison.OrdinalIgnoreCase)) &&
               path.Length > 1;
    }

    private static (string? SumsUrl, string? AssetFileName) ResolveChecksumSource(string downloadUrl, string version)
    {
        if (!Uri.TryCreate(downloadUrl.Trim(), UriKind.Absolute, out var uri))
            return (null, null);

        var assetName = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
        if (string.IsNullOrWhiteSpace(assetName))
            return (null, null);

        if (string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            var lastSlash = uri.AbsolutePath.LastIndexOf('/');
            if (lastSlash <= 0)
                return (null, null);

            var dirPath = uri.AbsolutePath[..(lastSlash + 1)];
            return ($"https://github.com{dirPath}SHA256SUMS.txt", assetName);
        }

        var cleanTag = version.Trim();
        if (string.IsNullOrEmpty(cleanTag))
            return (null, null);
        if (!cleanTag.StartsWith('v') && !cleanTag.StartsWith('V'))
            cleanTag = "v" + cleanTag;

        return ($"{Releases}/download/{cleanTag}/SHA256SUMS.txt", assetName);
    }

    private async Task<HttpResponseMessage?> SendTrustedGetAsync(string startUrl, CancellationToken ct)
    {
        var currentUri = new Uri(startUrl, UriKind.Absolute);
        for (var hop = 0; ; hop++)
        {
            if (!IsTrustedDownloadUrl(currentUri.AbsoluteUri))
            {
                LauncherLog.Error($"Rejected untrusted update URL: '{currentUri.AbsoluteUri}'.");
                return null;
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, currentUri);
            req.Headers.UserAgent.ParseAdd("ZenithLauncher");
            req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };

            var response = await _downloadHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var finalUri = response.RequestMessage?.RequestUri?.AbsoluteUri;
            if (!string.IsNullOrEmpty(finalUri) && !IsTrustedDownloadUrl(finalUri))
            {
                response.Dispose();
                LauncherLog.Error($"Rejected untrusted redirect URL during update download: '{finalUri}'.");
                return null;
            }

            if (response.StatusCode is HttpStatusCode.MovedPermanently
                or HttpStatusCode.Found
                or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location == null || hop >= MaxRedirects)
                {
                    LauncherLog.Error("Update download redirect missing Location or exceeded redirect limit.");
                    return null;
                }
                currentUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                continue;
            }

            return response;
        }
    }

    private async Task<bool> VerifyPinnedProjectPublisherAsync(string installerUrl, string currentVersion,
        string targetVersion, string assetName, string sha256, long assetLength, string installerPath, CancellationToken ct)
    {
        // Never attempt the project path without an independently provisioned immutable pin.
        if (_projectUpdatePublicKey.Length == 0 ||
            !string.Equals(installerUrl, $"{Releases}/download/v{targetVersion}/{assetName}", StringComparison.Ordinal) ||
            !await _bothGenuinelyUnsigned(installerPath, ct).ConfigureAwait(false))
            return false;

        var release = $"{Releases}/download/v{targetVersion}";
        var manifest = await FetchBoundedUpdateBytesAsync($"{release}/UpdateManifest.json",
            SignedUpdateManifest.MaxManifestBytes, ct).ConfigureAwait(false);
        if (manifest == null) return false;
        var signature = await FetchBoundedUpdateBytesAsync($"{release}/UpdateManifest.sig",
            SignedUpdateManifest.SignatureBytes, ct).ConfigureAwait(false);
        return signature != null && SignedUpdateManifest.Verify(manifest, signature, _projectUpdatePublicKey,
            currentVersion, targetVersion, assetName, assetLength, sha256, _utcNow());
    }

    private async Task<byte[]?> FetchBoundedUpdateBytesAsync(string url, int limit, CancellationToken ct)
    {
        using var response = await SendTrustedGetAsync(url, ct).ConfigureAwait(false);
        if (response == null || !response.IsSuccessStatusCode || response.Content.Headers.ContentLength > limit)
            return null;
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var bytes = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (bytes.Length + read > limit) return null;
            bytes.Write(buffer, 0, read);
        }
        return bytes.ToArray();
    }

    private async Task<string?> FetchExpectedSha256Async(string sumsUrl, string expectedAssetName, CancellationToken ct)
    {
        using var response = await SendTrustedGetAsync(sumsUrl, ct).ConfigureAwait(false);
        if (response == null || !response.IsSuccessStatusCode)
            return null;

        var contentLength = response.Content.Headers.ContentLength;
        if (contentLength.HasValue && contentLength.Value > MaxChecksumsBytes)
            return null;

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + read > MaxChecksumsBytes)
                return null;
            ms.Write(buffer, 0, read);
        }

        var text = DecodeChecksumText(ms.ToArray());
        return TryParseExpectedSha256(text, expectedAssetName);
    }

    internal static string DecodeChecksumText(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        return Encoding.UTF8.GetString(bytes);
    }

    internal static string? TryParseExpectedSha256(string content, string expectedAssetName)
    {
        if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(expectedAssetName))
            return null;

        foreach (var rawLine in content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim().TrimStart('\uFEFF').Trim();
            if (line.Length < 65 || line.StartsWith('#'))
                continue;

            var firstSep = line.IndexOfAny([' ', '\t']);
            if (firstSep != 64)
                continue;

            var hash = line[..64];
            if (!IsHex64(hash))
                continue;

            var fileToken = line[64..].Trim().TrimStart('*');
            var candidateName = Path.GetFileName(fileToken.Replace('\\', '/'));
            if (string.Equals(candidateName, expectedAssetName, StringComparison.OrdinalIgnoreCase))
                return hash.ToLowerInvariant();
        }

        return null;
    }

    private static bool IsHex64(string value)
    {
        if (value.Length != 64)
            return false;
        foreach (var c in value)
        {
            if (!Uri.IsHexDigit(c))
                return false;
        }
        return true;
    }

    private static string SanitizeVersionToken(string version)
    {
        var sb = new StringBuilder();
        foreach (var ch in (version ?? string.Empty).Trim().TrimStart('v', 'V'))
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_')
                sb.Append(ch);
        }
        return sb.Length > 0 ? sb.ToString() : "update";
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Failed to delete temporary update file '{path}': {ex.Message}");
        }
    }

    internal static bool IsSafeReleasePageUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;
        var trimmed = url.Trim();
        foreach (var ch in trimmed)
        {
            if (ch < 0x20 || ch == 0x7F)
                return false;
        }
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !uri.IsDefaultPort)
        {
            return false;
        }
        var path = uri.AbsolutePath;
        if (path.Contains("..", StringComparison.Ordinal) || path.Contains('\\'))
            return false;
        return path.StartsWith($"/{Owner}/{Repo}/releases/", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsStrictReleaseVersion(string version)
    {
        if (string.IsNullOrWhiteSpace(version)) return false;
        var parts = version.Split('.');
        if (parts.Length != 3) return false;
        foreach (var part in parts)
        {
            if (part.Length == 0 || !int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                return false;
        }
        return true;
    }

    private static bool DownloadUrlMatchesVersion(string downloadUrl, string cleanTargetVer)
    {
        if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri))
            return false;
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var dlIdx = Array.FindIndex(segments, s => string.Equals(s, "download", StringComparison.OrdinalIgnoreCase));
        if (dlIdx < 0 || dlIdx + 2 >= segments.Length)
            return false;
        var tag = segments[dlIdx + 1].TrimStart('v', 'V');
        var fileName = segments[^1];
        return string.Equals(tag, cleanTargetVer, StringComparison.Ordinal) &&
               string.Equals(fileName, $"ZenithLauncher_Setup_v{cleanTargetVer}.exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Semantic-ish comparison: "1.10" > "1.9".</summary>
    private static int CompareVersions(string left, string right)
    {
        var lParts = left.Split('.');
        var rParts = right.Split('.');
        for (var i = 0; i < Math.Max(lParts.Length, rParts.Length); i++)
        {
            int.TryParse(i < lParts.Length ? lParts[i] : "0", out var l);
            int.TryParse(i < rParts.Length ? rParts[i] : "0", out var r);
            if (l != r) return l.CompareTo(r);
        }
        return 0;
    }
}

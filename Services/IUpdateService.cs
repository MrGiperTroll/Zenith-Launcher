using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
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

public sealed record UpdateCheckOutcome(UpdateCheckStatus Status, UpdateCheckResult? Release = null);

public interface IUpdateService
{
    /// <summary>Only a valid release response can establish that the app is up to date.</summary>
    Task<UpdateCheckOutcome> CheckForUpdatesAsync(CancellationToken ct = default);

    /// <summary>Reserved for the future auto-update flow (not activated).</summary>
    Task<bool> DownloadAndApplyAsync(UpdateCheckResult update, CancellationToken ct = default, IProgress<DownloadProgress>? progress = null);
}

/// <summary>
/// GitHub Releases implementation of <see cref="IUpdateService"/>.
/// </summary>
public sealed class GitHubUpdateService : IUpdateService
{
    private const string Owner = "MrGiperTroll";
    private const string Repo = "Zenith-Launcher";
    private const string Releases = $"https://github.com/{Owner}/{Repo}/releases";

    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    private static readonly HttpClient DownloadHttp = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = true,
        AutomaticDecompression = System.Net.DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromMinutes(10)
    };

    private readonly HttpClient _http;
    public GitHubUpdateService() : this(SharedHttp) { }
    internal GitHubUpdateService(HttpClient http) => _http = http;

    public async Task<UpdateCheckOutcome> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest");
            req.Headers.UserAgent.ParseAdd("ZenithLauncher");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };

            using var response = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LauncherLog.Warn($"Update check returned HTTP {response.StatusCode}");
                if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                    return await CheckReleasePageAsync(ct).ConfigureAwait(false);
                return new(UpdateCheckStatus.HttpError);
            }

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tagName = root.TryGetProperty("tag_name", out var tag) ? tag.GetString() : null;
            if (string.IsNullOrWhiteSpace(tagName) || !Version.TryParse(tagName.TrimStart('v', 'V'), out _))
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

            return CreateOutcome(tagName, assetUrl, root.TryGetProperty("body", out var body) ? body.GetString() : null);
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
        var url = response.RequestMessage?.RequestUri?.AbsoluteUri;
        if (url == null || !url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !Version.TryParse(url[prefix.Length..], out var version) || version.Build < 0 ||
            version.Revision >= 0 || url[prefix.Length..] != version.ToString())
            return new(UpdateCheckStatus.InvalidResponse);

        return CreateOutcome($"v{version}", null, null);
    }

    private static UpdateCheckOutcome CreateOutcome(string tagName, string? assetUrl, string? notes)
    {
        var current = typeof(GitHubUpdateService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        var isNewer = CompareVersions(tagName.TrimStart('v', 'V'), current) > 0;
        var download = assetUrl ?? $"{Releases}/download/{tagName}/ZenithLauncher_Setup_{tagName}.exe";
        return new(isNewer ? UpdateCheckStatus.Available : UpdateCheckStatus.UpToDate,
            new UpdateCheckResult(tagName, download, notes ?? "", isNewer));
    }

    public async Task<bool> DownloadAndApplyAsync(UpdateCheckResult update, CancellationToken ct = default, IProgress<DownloadProgress>? progress = null)
    {
        try
        {
            var cleanVersion = update.Version.Trim().TrimStart('v', 'V');
            var tempFile = Path.Combine(Path.GetTempPath(), $"Zenith_Setup_{cleanVersion}_{Guid.NewGuid():N}.exe");

            using var dlReq = new HttpRequestMessage(HttpMethod.Get, update.DownloadUrl);
            dlReq.Headers.UserAgent.ParseAdd("ZenithLauncher");
            dlReq.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };

            using (var response = await DownloadHttp.SendAsync(dlReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? -1L;
                await using (var fs = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.None))
                await using (var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                {
                    var buffer = new byte[81920];
                    long downloaded = 0;
                    int read;
                    while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                    {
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
                LauncherLog.Error("Downloaded setup file is missing or empty.");
                return false;
            }

            LauncherLog.Info($"Update downloaded successfully to {tempFile}. Preparing silent installer runner...");

            var currentPid = Environment.ProcessId;
            var appDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
            var exeName = Path.GetFileName(Environment.ProcessPath ?? "Zenith Launcher.exe");
            var exePath = Path.Combine(appDir, exeName);
            if (!File.Exists(exePath))
            {
                exePath = Path.Combine(appDir, "Zenith Launcher.exe");
            }

            var helperScript = Path.Combine(Path.GetTempPath(), $"zenith_updater_{Guid.NewGuid():N}.cmd");
            var scriptContent = $@"@echo off
chcp 65001 >nul
timeout /t 1 /nobreak >nul
:wait_proc
tasklist /fi ""PID eq {currentPid}"" 2>nul | find ""{currentPid}"" >nul
if not errorlevel 1 (
    timeout /t 1 /nobreak >nul
    goto wait_proc
)
start """" /wait ""{tempFile}"" /VERYSILENT /SUPPRESSMSGBOXES /SP- /NORESTART /DIR=""{appDir}""
timeout /t 1 /nobreak >nul
start """" ""{exePath}""
timeout /t 2 /nobreak >nul
del /f /q ""{tempFile}"" 2>nul
del /f /q ""%~f0"" 2>nul
";

            await File.WriteAllTextAsync(helperScript, scriptContent, new UTF8Encoding(false), ct).ConfigureAwait(false);

            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"\"{helperScript}\"\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
            };
            System.Diagnostics.Process.Start(psi);

            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            LauncherLog.Error("Update download/launch failed.", ex);
            return false;
        }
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

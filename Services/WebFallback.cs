using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services;

/// <summary>
/// Multi-source download helper. Tries each candidate mirror in order and returns the first
/// successful (non-empty) response, so a dead, slow or geo-blocked host never breaks the launcher.
/// </summary>
public static class WebFallback
{
    private static readonly HttpClient Http = CreateHttpClient();

    private const int StringAttemptTimeoutMs = 6000;
    private const int BytesAttemptTimeoutMs = 30000;

    private static HttpClient CreateHttpClient()
    {
        var handler = NetworkUrlSafety.CreateSafeSocketsHttpHandler(
            allowLoopbackProvider: () => false,
            pooledConnectionLifetime: TimeSpan.FromMinutes(2));
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ZenithLauncher");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        return client;
    }

    public static Task<string?> GetStringFirstAsync(params string[] urls)
        => GetStringFirstAsync((IEnumerable<string>)urls, CancellationToken.None);

    public static Task<string?> GetStringFirstAsync(IEnumerable<string> urls)
        => GetStringFirstAsync(urls, CancellationToken.None);

    public static async Task<string?> GetStringFirstAsync(IEnumerable<string> urls, CancellationToken cancellationToken)
    {
        foreach (var url in urls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(url)) continue;
            if (!NetworkUrlSafety.IsSafePublicHttpsUrl(url, out var uri, allowLoopback: false) || uri == null)
            {
                LauncherLog.Warn($"Mirror {url} rejected by HTTPS/SSRF policy - trying next");
                continue;
            }

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(StringAttemptTimeoutMs);
                using var response = await NetworkUrlSafety.SendWithHttpsRedirectsAsync(
                    Http, uri, allowLoopback: false, NetworkUrlSafety.DefaultMaxRedirects,
                    HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var res = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(res)) return res;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                LauncherLog.Info($"Mirror {url} timed out - trying next");
            }
            catch (Exception ex)
            {
                LauncherLog.Error($"Mirror {url} failed - trying next", ex);
            }
        }
        return null;
    }

    public static Task<byte[]?> GetBytesFirstAsync(params string[] urls)
        => GetBytesFirstAsync((IEnumerable<string>)urls, CancellationToken.None);

    public static Task<byte[]?> GetBytesFirstAsync(IEnumerable<string> urls)
        => GetBytesFirstAsync(urls, CancellationToken.None);

    public static async Task<byte[]?> GetBytesFirstAsync(IEnumerable<string> urls, CancellationToken cancellationToken)
    {
        foreach (var url in urls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(url)) continue;
            if (!NetworkUrlSafety.IsSafePublicHttpsUrl(url, out var uri, allowLoopback: false) || uri == null)
            {
                LauncherLog.Warn($"Download from {url} rejected by HTTPS/SSRF policy - trying next");
                continue;
            }

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(BytesAttemptTimeoutMs);
                using var response = await NetworkUrlSafety.SendWithHttpsRedirectsAsync(
                    Http, uri, allowLoopback: false, NetworkUrlSafety.DefaultMaxRedirects,
                    HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var res = await response.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
                if (res.Length > 0) return res;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                LauncherLog.Info($"Download from {url} timed out - trying next");
            }
            catch (Exception ex)
            {
                LauncherLog.Error($"Download from {url} failed - trying next", ex);
            }
        }
        return null;
    }
}
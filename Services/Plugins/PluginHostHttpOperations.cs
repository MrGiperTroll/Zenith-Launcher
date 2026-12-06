using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

internal static class PluginHostHttpOperations
{
    public const int MaxNetworkResponseBytes = 2 * 1024 * 1024; // 2 MB

    private static readonly HttpClient SharedHttp = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = true };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(70) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ZenithLauncher-PluginHost/1.0");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        return client;
    }

    public static string HttpGetText(string url)
    {
        var uri = ValidateHttpUrl(url);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = SharedHttp.Send(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        response.EnsureSuccessStatusCode();
        return ReadBoundedResponseString(response);
    }

    public static string HttpPostJson(string url, string jsonBody)
    {
        var uri = ValidateHttpUrl(url);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(jsonBody ?? "{}", Encoding.UTF8, "application/json")
        };
        using var response = SharedHttp.Send(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        response.EnsureSuccessStatusCode();
        return ReadBoundedResponseString(response);
    }

    public static async Task<PluginHttpResponse> SendHttpAsync(PluginHttpRequestOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var uri = ValidateHttpUrl(options.Url);
        var methodName = string.IsNullOrWhiteSpace(options.Method) ? "GET" : options.Method.Trim().ToUpperInvariant();
        var method = HttpMethod.Parse(methodName);
        var clampedTimeoutMs = Math.Clamp(options.TimeoutMs <= 0 ? 15000 : options.TimeoutMs, 500, 60000);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(clampedTimeoutMs);

        using var request = new HttpRequestMessage(method, uri);
        string? explicitContentType = null;
        var deferredContentHeaders = new List<KeyValuePair<string, string>>();

        if (options.Headers != null)
        {
            foreach (var (rawKey, rawVal) in options.Headers)
            {
                if (string.IsNullOrWhiteSpace(rawKey))
                    continue;

                var key = rawKey.Trim();
                var val = rawVal ?? string.Empty;
                if (string.Equals(key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    explicitContentType = val;
                    continue;
                }

                if (!request.Headers.TryAddWithoutValidation(key, val))
                    deferredContentHeaders.Add(new KeyValuePair<string, string>(key, val));
            }
        }

        if (options.Body != null)
        {
            var trimmed = options.Body.TrimStart();
            var mediaType = "text/plain";
            if (!string.IsNullOrWhiteSpace(explicitContentType) &&
                MediaTypeHeaderValue.TryParse(explicitContentType, out var parsedMediaType) &&
                !string.IsNullOrWhiteSpace(parsedMediaType.MediaType))
            {
                mediaType = parsedMediaType.MediaType;
            }
            else if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
            {
                mediaType = "application/json";
            }

            request.Content = new StringContent(options.Body, Encoding.UTF8, mediaType);
            foreach (var (hk, hv) in deferredContentHeaders)
                request.Content.Headers.TryAddWithoutValidation(hk, hv);
        }

        using var response = await SharedHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        var body = await ReadBoundedResponseStringAsync(response, cts.Token).ConfigureAwait(false);
        return new PluginHttpResponse
        {
            Ok = response.IsSuccessStatusCode,
            Status = (int)response.StatusCode,
            Body = body
        };
    }

    public static async Task DownloadFileAsync(string url, string destPath, CancellationToken ct = default)
    {
        var uri = ValidateHttpUrl(url);
        if (string.IsNullOrWhiteSpace(destPath))
            throw new ArgumentException("Destination path cannot be empty.", nameof(destPath));

        var fullDest = Path.GetFullPath(destPath.Trim());
        await ResilientDownloadService.DownloadFileAsync([uri.ToString()], fullDest, ct: ct).ConfigureAwait(false);
    }

    public static Uri ValidateHttpUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Only http:// and https:// URLs are supported.", nameof(url));
        }
        return uri;
    }

    private static string ReadBoundedResponseString(HttpResponseMessage response)
    {
        var contentLength = response.Content.Headers.ContentLength;
        if (contentLength.HasValue && contentLength.Value > MaxNetworkResponseBytes)
            throw new InvalidOperationException($"HTTP response exceeds the {MaxNetworkResponseBytes / (1024 * 1024)} MB limit.");

        using var stream = response.Content.ReadAsStream();
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int totalRead = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            totalRead += read;
            if (totalRead > MaxNetworkResponseBytes)
                throw new InvalidOperationException($"HTTP response exceeds the {MaxNetworkResponseBytes / (1024 * 1024)} MB limit.");
            ms.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    private static async Task<string> ReadBoundedResponseStringAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var contentLength = response.Content.Headers.ContentLength;
        if (contentLength.HasValue && contentLength.Value > MaxNetworkResponseBytes)
            throw new InvalidOperationException($"HTTP response exceeds the {MaxNetworkResponseBytes / (1024 * 1024)} MB limit.");

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int totalRead = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            totalRead += read;
            if (totalRead > MaxNetworkResponseBytes)
                throw new InvalidOperationException($"HTTP response exceeds the {MaxNetworkResponseBytes / (1024 * 1024)} MB limit.");
            ms.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }
}

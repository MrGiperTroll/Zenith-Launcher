using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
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
    public const long MaxDownloadBytes = 256L * 1024 * 1024; // 256 MB
    private const int MaxRedirects = 5;

    private static readonly HashSet<string> SensitiveRedirectHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization",
        "Cookie",
        "x-api-key",
        "Proxy-Authorization"
    };

    // Disabled by default in production so plugins cannot reach localhost services (SSRF).
    // Individual loopback unit tests opt in strictly inside a try/finally scope.
    internal static bool AllowLoopbackForTests { get; set; } = false;

    private static readonly HttpClient SharedHttp = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = NetworkUrlSafety.CreateSafeSocketsHttpHandler(
            allowLoopbackProvider: () => AllowLoopbackForTests,
            decompression: DecompressionMethods.None,
            useCookies: false);
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ZenithLauncher-PluginHost/1.0");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        return client;
    }

    public static string HttpGetText(string url) => HttpGetText(url, CancellationToken.None);

    internal static string HttpGetText(string url, CancellationToken ct)
    {
        var uri = ValidateHttpUrl(url);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = SendWithSafeRedirects(HttpMethod.Get, uri, null, null, null, cts.Token);
        response.EnsureSuccessStatusCode();
        return ReadBoundedResponseString(response, cts.Token);
    }

    public static string HttpPostJson(string url, string jsonBody) => HttpPostJson(url, jsonBody, CancellationToken.None);

    internal static string HttpPostJson(string url, string jsonBody, CancellationToken ct)
    {
        var uri = ValidateHttpUrl(url);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        var payloadBytes = Encoding.UTF8.GetBytes(jsonBody ?? "{}");
        using var response = SendWithSafeRedirects(HttpMethod.Post, uri, payloadBytes, "application/json", null, cts.Token);
        response.EnsureSuccessStatusCode();
        return ReadBoundedResponseString(response, cts.Token);
    }

    public static async Task<PluginHttpResponse> SendHttpAsync(PluginHttpRequestOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var uri = ValidateHttpUrl(options.Url);
        var methodName = string.IsNullOrWhiteSpace(options.Method) ? "GET" : options.Method.Trim().ToUpperInvariant();
        if (methodName is "TRACE" or "CONNECT")
            throw new ArgumentException($"HTTP method '{methodName}' is not permitted.", nameof(options));

        var method = HttpMethod.Parse(methodName);
        var clampedTimeoutMs = Math.Clamp(options.TimeoutMs <= 0 ? 15000 : options.TimeoutMs, 500, 60000);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(clampedTimeoutMs);

        string? explicitContentType = null;
        var extraHeaders = new List<KeyValuePair<string, string>>();
        if (options.Headers != null)
        {
            foreach (var (rawKey, rawVal) in options.Headers)
            {
                if (string.IsNullOrWhiteSpace(rawKey))
                    continue;

                var key = rawKey.Trim();
                var val = rawVal ?? string.Empty;
                if (key.IndexOfAny(['\r', '\n']) >= 0 || val.IndexOfAny(['\r', '\n']) >= 0)
                    throw new ArgumentException("HTTP header names and values must not contain CR/LF characters.", nameof(options));

                if (string.Equals(key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    explicitContentType = val;
                    continue;
                }

                extraHeaders.Add(new KeyValuePair<string, string>(key, val));
            }
        }

        byte[]? bodyBytes = null;
        string? mediaType = null;
        if (options.Body != null)
        {
            var trimmed = options.Body.TrimStart();
            mediaType = "text/plain";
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

            bodyBytes = Encoding.UTF8.GetBytes(options.Body);
        }

        using var response = await SendWithSafeRedirectsAsync(SharedHttp, method, uri, bodyBytes, mediaType, extraHeaders, cts.Token)
            .ConfigureAwait(false);
        var body = await ReadBoundedResponseStringAsync(response, cts.Token).ConfigureAwait(false);
        return new PluginHttpResponse
        {
            Ok = response.IsSuccessStatusCode,
            Status = (int)response.StatusCode,
            Body = body
        };
    }

    public static Task DownloadFileAsync(string url, string destPath, CancellationToken ct = default) =>
        DownloadFileAsync(SharedHttp, url, destPath, TimeSpan.FromSeconds(70), TimeSpan.FromSeconds(60),
            TimeSpan.FromMinutes(30), ct);

    internal static async Task DownloadFileAsync(HttpClient client, string url, string destPath,
        TimeSpan headerBudget, TimeSpan readIdleBudget, TimeSpan totalBudget, CancellationToken ct)
    {
        using var total = CancellationTokenSource.CreateLinkedTokenSource(ct);
        total.CancelAfter(totalBudget);
        var token = total.Token;
        var uri = ValidateHttpUrl(url);
        if (string.IsNullOrWhiteSpace(destPath))
            throw new ArgumentException("Destination path cannot be empty.", nameof(destPath));

        var fullDest = Path.GetFullPath(destPath.Trim());
        var parentDir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);

        // ResponseHeadersRead leaves body reads outside the header deadline.
        using var headers = CancellationTokenSource.CreateLinkedTokenSource(token);
        headers.CancelAfter(headerBudget);
        using var response = await SendWithSafeRedirectsAsync(client, HttpMethod.Get, uri, null, null, null, headers.Token).ConfigureAwait(false);
        headers.CancelAfter(Timeout.InfiniteTimeSpan);
        response.EnsureSuccessStatusCode();

        var contentLength = response.Content.Headers.ContentLength;
        if (contentLength.HasValue && contentLength.Value > MaxDownloadBytes)
            throw new InvalidOperationException($"Download exceeds the {MaxDownloadBytes / (1024 * 1024)} MB limit.");

        var partPath = $"{fullDest}.{Guid.NewGuid():N}.part";
        try
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
            idle.CancelAfter(readIdleBudget);
            await using (var source = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false))
            await using (var target = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long totalRead = 0;
                int read;
                while (true)
                {
                    idle.CancelAfter(readIdleBudget);
                    read = await source.ReadAsync(buffer.AsMemory(), idle.Token).ConfigureAwait(false);
                    idle.CancelAfter(Timeout.InfiniteTimeSpan);
                    if (read == 0) break;
                    totalRead += read;
                    if (totalRead > MaxDownloadBytes)
                        throw new InvalidOperationException($"Download exceeds the {MaxDownloadBytes / (1024 * 1024)} MB limit.");
                    await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                }

                if (totalRead == 0)
                    throw new InvalidDataException("Downloaded file is empty.");
                if (contentLength.HasValue && totalRead != contentLength.Value)
                    throw new EndOfStreamException("Incomplete HTTP download.");
            }

            token.ThrowIfCancellationRequested();
            FileRetry.MoveFile(partPath, fullDest, overwrite: true);
        }
        finally
        {
            if (File.Exists(partPath))
            {
                try { File.Delete(partPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    public static Uri ValidateHttpUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            throw new ArgumentException("Only http:// and https:// URLs are supported.", nameof(url));

        var trimmed = url.Trim();
        foreach (var ch in trimmed)
        {
            if (ch < 0x20 || ch == 0x7F)
                throw new ArgumentException("URL must not contain control characters.", nameof(url));
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Only http:// and https:// URLs are supported.", nameof(url));
        }

        if (uri.IsUnc || !string.IsNullOrEmpty(uri.UserInfo))
            throw new ArgumentException("URL must not contain credentials or UNC components.", nameof(url));

        NetworkUrlSafety.ValidateHostNotBlocked(uri, disallowLoopback: !AllowLoopbackForTests);
        return uri;
    }

    internal static void ValidateRedirectTarget(Uri initialUri, Uri currentUri, Uri nextUri) =>
        NetworkUrlSafety.ValidateRedirectTarget(
            initialUri,
            currentUri,
            nextUri,
            requireHttps: false,
            allowLoopback: AllowLoopbackForTests);

    internal static bool IsSameOrigin(Uri a, Uri b) => NetworkUrlSafety.IsSameOrigin(a, b);

    internal static bool IsRedirectStatus(HttpStatusCode statusCode) => NetworkUrlSafety.IsRedirectStatus(statusCode);

    private static HttpRequestMessage BuildRequest(
        HttpMethod method,
        Uri uri,
        byte[]? bodyBytes,
        string? mediaType,
        IReadOnlyList<KeyValuePair<string, string>>? headers,
        bool stripSensitive)
    {
        var request = new HttpRequestMessage(method, uri);
        var deferredContentHeaders = new List<KeyValuePair<string, string>>();
        if (headers != null)
        {
            foreach (var (k, v) in headers)
            {
                if (stripSensitive && SensitiveRedirectHeaders.Contains(k))
                    continue;
                if (!request.Headers.TryAddWithoutValidation(k, v))
                    deferredContentHeaders.Add(new KeyValuePair<string, string>(k, v));
            }
        }

        if (bodyBytes != null && method != HttpMethod.Get && method != HttpMethod.Head)
        {
            var content = new ByteArrayContent(bodyBytes);
            content.Headers.ContentType = new MediaTypeHeaderValue(string.IsNullOrWhiteSpace(mediaType) ? "text/plain" : mediaType)
            {
                CharSet = Encoding.UTF8.WebName
            };
            foreach (var (k, v) in deferredContentHeaders)
                content.Headers.TryAddWithoutValidation(k, v);
            request.Content = content;
        }

        return request;
    }

    private static HttpResponseMessage SendWithSafeRedirects(
        HttpMethod method,
        Uri initialUri,
        byte[]? bodyBytes,
        string? mediaType,
        IReadOnlyList<KeyValuePair<string, string>>? headers,
        CancellationToken ct)
    {
        var chain = new RedirectChain(method, initialUri, bodyBytes, mediaType, headers);
        while (true)
        {
            using var request = chain.CreateRequest();
            var response = SharedHttp.Send(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!chain.FollowRedirect(response)) return response;
        }
    }

    private static async Task<HttpResponseMessage> SendWithSafeRedirectsAsync(
        HttpClient client, HttpMethod method, Uri initialUri, byte[]? bodyBytes, string? mediaType,
        IReadOnlyList<KeyValuePair<string, string>>? headers, CancellationToken ct)
    {
        var chain = new RedirectChain(method, initialUri, bodyBytes, mediaType, headers);
        while (true)
        {
            using var request = chain.CreateRequest();
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!chain.FollowRedirect(response)) return response;
        }
    }

    // Both public protocol shapes use exactly the same redirect and credential policy.
    private sealed class RedirectChain(HttpMethod method, Uri initialUri, byte[]? body, string? mediaType,
        IReadOnlyList<KeyValuePair<string, string>>? headers)
    {
        private readonly Uri _initialUri = initialUri;
        private Uri _uri = initialUri;
        private HttpMethod _method = method;
        private byte[]? _body = body;
        private bool _stripSensitive;
        private int _count;

        public HttpRequestMessage CreateRequest() => BuildRequest(_method, _uri, _body, mediaType, headers, _stripSensitive);

        // A redirect response belongs to the chain; a terminal response belongs to the caller.
        public bool FollowRedirect(HttpResponseMessage response)
        {
            var status = response.StatusCode;
            if (!IsRedirectStatus(status) || response.Headers.Location is not { } location) return false;
            using (response)
            {
                if (++_count > MaxRedirects)
                    throw new HttpRequestException($"Exceeded maximum redirect count ({MaxRedirects}).");

                var next = location.IsAbsoluteUri ? location : new Uri(_uri, location);
                ValidateRedirectTarget(_initialUri, _uri, next);
                _stripSensitive |= !IsSameOrigin(_initialUri, next);

                if (status == HttpStatusCode.SeeOther ||
                    ((status == HttpStatusCode.MovedPermanently || status == HttpStatusCode.Found) &&
                     _method != HttpMethod.Get && _method != HttpMethod.Head))
                {
                    _method = HttpMethod.Get;
                    _body = null;
                }
                _uri = next;
                return true;
            }
        }
    }

    private static void CheckTextLength(long? length)
    {
        if (length > MaxNetworkResponseBytes)
            throw new InvalidOperationException($"HTTP response exceeds the {MaxNetworkResponseBytes / (1024 * 1024)} MB limit.");
    }

    private static void AppendTextChunk(MemoryStream target, byte[] buffer, int read)
    {
        CheckTextLength(target.Length + read);
        target.Write(buffer, 0, read);
    }

    private static string ReadBoundedResponseString(HttpResponseMessage response, CancellationToken ct)
    {
        CheckTextLength(response.Content.Headers.ContentLength);
        using var stream = response.Content.ReadAsStream(ct);
        // The legacy API is synchronous. Disposing its HTTP stream interrupts a blocked
        // network read on timeout/unload without synchronously waiting on an async task.
        using var abort = ct.Register(static s => ((Stream)s!).Dispose(), stream);
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        try
        {
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                AppendTextChunk(ms, buffer, read);
            }
            ct.ThrowIfCancellationRequested();
        }
        catch (Exception ex) when (ct.IsCancellationRequested && ex is IOException or ObjectDisposedException)
        {
            throw new OperationCanceledException("Plugin HTTP read cancelled.", ex, ct);
        }
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    private static async Task<string> ReadBoundedResponseStringAsync(HttpResponseMessage response, CancellationToken ct)
    {
        CheckTextLength(response.Content.Headers.ContentLength);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            AppendTextChunk(ms, buffer, read);
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }
}

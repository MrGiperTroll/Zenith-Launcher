using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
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

    private static readonly HashSet<string> BlockedMetadataHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "metadata.google.internal",
        "metadata.goog",
        "metadata.azure.com"
    };

    // Disabled by default in production so plugins cannot reach localhost services (SSRF).
    // Individual loopback unit tests opt in strictly inside a try/finally scope.
    internal static bool AllowLoopbackForTests { get; set; } = false;

    private static readonly HttpClient SharedHttp = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectCallback = async (context, cancellationToken) =>
            {
                var host = context.DnsEndPoint.Host.Trim().TrimEnd('.');
                var disallowLoopback = !AllowLoopbackForTests;
                if (BlockedMetadataHosts.Contains(host))
                    throw new UnauthorizedAccessException($"Access to metadata host '{host}' is forbidden.");

                var addresses = IPAddress.TryParse(host.Trim('[', ']'), out var literalIp)
                    ? new[] { literalIp }
                    : await System.Net.Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
                if (addresses.Length == 0)
                    throw new HttpRequestException($"Unable to resolve host '{host}'.");

                foreach (var addr in addresses)
                    ValidateIpNotBlocked(addr, disallowLoopback);

                var socket = new System.Net.Sockets.Socket(addresses[0].AddressFamily, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(addresses[0], context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
                    return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(70) };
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
        return ReadBoundedResponseString(response);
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
        return ReadBoundedResponseString(response);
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

        using var response = await SendWithSafeRedirectsAsync(method, uri, bodyBytes, mediaType, extraHeaders, cts.Token)
            .ConfigureAwait(false);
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
        var parentDir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);

        using var response = await SendWithSafeRedirectsAsync(HttpMethod.Get, uri, null, null, null, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var contentLength = response.Content.Headers.ContentLength;
        if (contentLength.HasValue && contentLength.Value > MaxDownloadBytes)
            throw new InvalidOperationException($"Download exceeds the {MaxDownloadBytes / (1024 * 1024)} MB limit.");

        var partPath = $"{fullDest}.{Guid.NewGuid():N}.part";
        try
        {
            await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var target = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long totalRead = 0;
                int read;
                while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                {
                    totalRead += read;
                    if (totalRead > MaxDownloadBytes)
                        throw new InvalidOperationException($"Download exceeds the {MaxDownloadBytes / (1024 * 1024)} MB limit.");
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }

                if (totalRead == 0)
                    throw new InvalidDataException("Downloaded file is empty.");
                if (contentLength.HasValue && totalRead != contentLength.Value)
                    throw new EndOfStreamException("Incomplete HTTP download.");
            }

            ct.ThrowIfCancellationRequested();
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
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Only http:// and https:// URLs are supported.", nameof(url));
        }

        ValidateHostNotBlocked(uri, disallowLoopback: !AllowLoopbackForTests);
        return uri;
    }

    internal static void ValidateRedirectTarget(Uri initialUri, Uri currentUri, Uri nextUri)
    {
        if (nextUri.Scheme != Uri.UriSchemeHttp && nextUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Redirect to a non-HTTP(S) scheme is forbidden.");

        if (string.Equals(currentUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(nextUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("HTTPS to HTTP redirect downgrade is forbidden.");
        }

        bool disallowLoopback = !AllowLoopbackForTests || !IsLoopbackHost(initialUri);
        ValidateHostNotBlocked(nextUri, disallowLoopback);
    }

    internal static bool IsSameOrigin(Uri a, Uri b) =>
        string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) &&
        a.Port == b.Port;

    internal static bool IsRedirectStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static void ValidateHostNotBlocked(Uri uri, bool disallowLoopback)
    {
        var host = uri.Host.Trim().TrimEnd('.');
        if (string.IsNullOrEmpty(host))
            throw new ArgumentException("URL host cannot be empty.", nameof(uri));

        if (BlockedMetadataHosts.Contains(host))
            throw new UnauthorizedAccessException($"Access to metadata host '{host}' is forbidden.");

        if (disallowLoopback && string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Access to loopback host is forbidden.");

        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip))
            ValidateIpNotBlocked(ip, disallowLoopback);
    }

    private static bool IsLoopbackHost(Uri uri)
    {
        var host = uri.Host.Trim().TrimEnd('.');
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            return true;

        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip))
        {
            if (ip.IsIPv4MappedToIPv6)
                ip = ip.MapToIPv4();
            return IPAddress.IsLoopback(ip);
        }

        return false;
    }

    private static void ValidateIpNotBlocked(IPAddress ip, bool disallowLoopback)
    {
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            if (b[0] == 0) // 0.0.0.0/8
                throw new UnauthorizedAccessException($"Access to unspecified address '{ip}' is forbidden.");
            if (b[0] == 169 && b[1] == 254) // 169.254.0.0/16 link-local & cloud metadata
                throw new UnauthorizedAccessException($"Access to link-local/metadata address '{ip}' is forbidden.");
            if (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168))
                throw new UnauthorizedAccessException($"Access to private network address '{ip}' is forbidden.");
            if (disallowLoopback && b[0] == 127)
                throw new UnauthorizedAccessException($"Access to loopback address '{ip}' is forbidden.");
            return;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            if (ip.Equals(IPAddress.IPv6Any))
                throw new UnauthorizedAccessException("Access to unspecified IPv6 address is forbidden.");
            if (ip.IsIPv6LinkLocal || (b[0] == 0xfe && (b[1] & 0xc0) == 0x80))
                throw new UnauthorizedAccessException($"Access to link-local IPv6 address '{ip}' is forbidden.");
            if ((b[0] & 0xfe) == 0xfc) // fc00::/7 includes fd00:ec2::254 AWS metadata
                throw new UnauthorizedAccessException($"Access to private/metadata IPv6 address '{ip}' is forbidden.");
            if (disallowLoopback && IPAddress.IsLoopback(ip))
                throw new UnauthorizedAccessException($"Access to loopback IPv6 address '{ip}' is forbidden.");
        }
    }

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
        var currentUri = initialUri;
        var currentMethod = method;
        var currentBody = bodyBytes;
        bool crossOrigin = false;

        for (int redirectCount = 0; redirectCount <= MaxRedirects; redirectCount++)
        {
            using var request = BuildRequest(currentMethod, currentUri, currentBody, mediaType, headers, crossOrigin);
            var response = SharedHttp.Send(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!IsRedirectStatus(response.StatusCode) || response.Headers.Location == null)
                return response;

            var location = response.Headers.Location;
            var status = response.StatusCode;
            response.Dispose();

            if (redirectCount == MaxRedirects)
                throw new HttpRequestException($"Exceeded maximum redirect count ({MaxRedirects}).");

            var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
            ValidateRedirectTarget(initialUri, currentUri, nextUri);

            if (!IsSameOrigin(initialUri, nextUri))
                crossOrigin = true;

            if (status == HttpStatusCode.SeeOther ||
                ((status == HttpStatusCode.MovedPermanently || status == HttpStatusCode.Found) &&
                 currentMethod != HttpMethod.Get && currentMethod != HttpMethod.Head))
            {
                currentMethod = HttpMethod.Get;
                currentBody = null;
            }

            currentUri = nextUri;
        }

        throw new HttpRequestException($"Exceeded maximum redirect count ({MaxRedirects}).");
    }

    private static async Task<HttpResponseMessage> SendWithSafeRedirectsAsync(
        HttpMethod method,
        Uri initialUri,
        byte[]? bodyBytes,
        string? mediaType,
        IReadOnlyList<KeyValuePair<string, string>>? headers,
        CancellationToken ct)
    {
        var currentUri = initialUri;
        var currentMethod = method;
        var currentBody = bodyBytes;
        bool crossOrigin = false;

        for (int redirectCount = 0; redirectCount <= MaxRedirects; redirectCount++)
        {
            using var request = BuildRequest(currentMethod, currentUri, currentBody, mediaType, headers, crossOrigin);
            var response = await SharedHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!IsRedirectStatus(response.StatusCode) || response.Headers.Location == null)
                return response;

            var location = response.Headers.Location;
            var status = response.StatusCode;
            response.Dispose();

            if (redirectCount == MaxRedirects)
                throw new HttpRequestException($"Exceeded maximum redirect count ({MaxRedirects}).");

            var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
            ValidateRedirectTarget(initialUri, currentUri, nextUri);

            if (!IsSameOrigin(initialUri, nextUri))
                crossOrigin = true;

            if (status == HttpStatusCode.SeeOther ||
                ((status == HttpStatusCode.MovedPermanently || status == HttpStatusCode.Found) &&
                 currentMethod != HttpMethod.Get && currentMethod != HttpMethod.Head))
            {
                currentMethod = HttpMethod.Get;
                currentBody = null;
            }

            currentUri = nextUri;
        }

        throw new HttpRequestException($"Exceeded maximum redirect count ({MaxRedirects}).");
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

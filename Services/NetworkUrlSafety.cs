using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services;

/// <summary>
/// Centralized public-network URL validation, DNS/IP SSRF guards, and
/// redirect-safe <see cref="SocketsHttpHandler"/> factory with validated IP pinning.
/// </summary>
internal static class NetworkUrlSafety
{
    public const int DefaultMaxRedirects = 5;

    private static readonly HashSet<string> BlockedMetadataHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "metadata.google.internal",
        "metadata.goog",
        "metadata.azure.com"
    };

    internal static bool IsSafePublicHttpsUrl(string? url, out Uri? uri, bool allowLoopback = false) =>
        TryValidateHttpUrl(url, requireHttps: true, allowLoopback: allowLoopback, out uri);

    internal static bool IsSafePublicHttpOrHttpsUrl(string? url, out Uri? uri, bool allowLoopback = false) =>
        TryValidateHttpUrl(url, requireHttps: false, allowLoopback: allowLoopback, out uri);

    internal static bool TryValidateHttpUrl(
        string? url,
        bool requireHttps,
        bool allowLoopback,
        out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url))
            return false;

        var trimmed = url.Trim();
        foreach (var ch in trimmed)
        {
            if (ch < 0x20 || ch == 0x7F)
                return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed))
            return false;

        if (requireHttps)
        {
            if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        else if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (parsed.IsUnc || !string.IsNullOrEmpty(parsed.UserInfo))
            return false;

        if (!IsHostAllowed(parsed.DnsSafeHost, disallowLoopback: !allowLoopback))
            return false;

        uri = parsed;
        return true;
    }

    internal static bool IsHostAllowed(string? rawHost, bool disallowLoopback)
    {
        var host = NormalizeHost(rawHost);
        if (string.IsNullOrEmpty(host))
            return false;

        if (BlockedMetadataHosts.Contains(host))
            return false;

        if (disallowLoopback &&
            (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
             host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IPAddress.TryParse(host, out var ip))
            return !IsBlockedIp(ip, disallowLoopback);

        return true;
    }

    internal static bool IsLoopbackHost(Uri uri)
    {
        var host = NormalizeHost(uri.DnsSafeHost);
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IPAddress.TryParse(host, out var ip))
        {
            if (ip.IsIPv4MappedToIPv6)
                ip = ip.MapToIPv4();
            return IPAddress.IsLoopback(ip);
        }

        return false;
    }

    internal static bool IsBlockedIp(IPAddress address, bool disallowLoopback)
    {
        var ip = address;
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            if (b[0] == 0) return true;                                  // 0.0.0.0/8 unspecified
            if (b[0] == 10) return true;                                 // 10.0.0.0/8 RFC 1918
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true;   // 100.64.0.0/10 RFC 6598 / cloud metadata
            if (disallowLoopback && b[0] == 127) return true;            // 127.0.0.0/8 loopback
            if (b[0] == 169 && b[1] == 254) return true;                 // 169.254.0.0/16 link-local & IMDS
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;    // 172.16.0.0/12 RFC 1918
            if (b[0] == 192 && b[1] == 0 && b[2] == 0) return true;      // 192.0.0.0/24 IETF protocol assignments
            if (b[0] == 192 && b[1] == 0 && b[2] == 2) return true;      // 192.0.2.0/24 TEST-NET-1
            if (b[0] == 192 && b[1] == 168) return true;                 // 192.168.0.0/16 RFC 1918
            if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) return true;  // 198.18.0.0/15 benchmarking
            if (b[0] == 198 && b[1] == 51 && b[2] == 100) return true;   // 198.51.100.0/24 TEST-NET-2
            if (b[0] == 203 && b[1] == 0 && b[2] == 113) return true;    // 203.0.113.0/24 TEST-NET-3
            if (b[0] >= 224) return true;                                // 224.0.0.0/4 multicast + 240.0.0.0/4 reserved/broadcast
            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            if (ip.Equals(IPAddress.IPv6Any)) return true;
            if (IPAddress.IsLoopback(ip)) return disallowLoopback;
            if (ip.IsIPv6LinkLocal || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80)) return true; // fe80::/10
            if (ip.IsIPv6SiteLocal || (b[0] == 0xFE && (b[1] & 0xC0) == 0xC0)) return true; // fec0::/10
            if ((b[0] & 0xFE) == 0xFC) return true;                                         // fc00::/7 ULA (incl. fd00:ec2::254)
            if (ip.IsIPv6Multicast || b[0] == 0xFF) return true;                            // ff00::/8

            // Deprecated IPv4-compatible IPv6 (::/96, excluding :: and ::1 already checked)
            bool isIpv4Compatible = true;
            for (int i = 0; i < 12; i++)
            {
                if (b[i] != 0)
                {
                    isIpv4Compatible = false;
                    break;
                }
            }
            if (isIpv4Compatible)
                return true;

            // NAT64 well-known prefix 64:ff9b::/96
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B &&
                b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 &&
                b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0)
            {
                return true;
            }

            // NAT64 local-use prefix 64:ff9b:1::/48
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B &&
                b[4] == 0x00 && b[5] == 0x01)
            {
                return true;
            }

            // Discard prefix 100::/64
            if (b[0] == 0x01 && b[1] == 0x00 &&
                b[2] == 0 && b[3] == 0 && b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0)
            {
                return true;
            }

            // Documentation prefix 2001:db8::/32
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8)
                return true;

            return false;
        }

        return true;
    }

    internal static void ValidateHostNotBlocked(Uri uri, bool disallowLoopback)
    {
        var host = NormalizeHost(uri.DnsSafeHost);
        if (string.IsNullOrEmpty(host))
            throw new ArgumentException("URL host cannot be empty.", nameof(uri));

        if (BlockedMetadataHosts.Contains(host))
            throw new UnauthorizedAccessException($"Access to metadata host '{host}' is forbidden.");

        if (disallowLoopback &&
            (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
             host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)))
        {
            throw new UnauthorizedAccessException("Access to loopback host is forbidden.");
        }

        if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException($"Access to internal host '{host}' is forbidden.");
        }

        if (IPAddress.TryParse(host, out var ip))
            ValidateIpNotBlocked(ip, disallowLoopback);
    }

    internal static void ValidateIpNotBlocked(IPAddress ip, bool disallowLoopback)
    {
        if (IsBlockedIp(ip, disallowLoopback))
            throw new UnauthorizedAccessException($"Access to restricted network address '{ip}' is forbidden.");
    }

    internal static void ValidateRedirectTarget(
        Uri initialUri,
        Uri currentUri,
        Uri nextUri,
        bool requireHttps,
        bool allowLoopback)
    {
        if (nextUri.Scheme != Uri.UriSchemeHttp && nextUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Redirect to a non-HTTP(S) scheme is forbidden.");

        if ((requireHttps || string.Equals(currentUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) &&
            !string.Equals(nextUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("HTTPS to HTTP redirect downgrade is forbidden.");
        }

        if (nextUri.IsUnc || !string.IsNullOrEmpty(nextUri.UserInfo))
            throw new InvalidOperationException("Redirect target contains invalid components.");

        bool disallowLoopback = !allowLoopback || !IsLoopbackHost(initialUri);
        ValidateHostNotBlocked(nextUri, disallowLoopback);
    }

    internal static bool IsRedirectStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    internal static bool IsSameOrigin(Uri a, Uri b) =>
        string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) &&
        a.Port == b.Port;

    internal static async Task<IPAddress[]> ResolveAndValidateAddressesAsync(
        string rawHost,
        bool disallowLoopback,
        CancellationToken cancellationToken)
    {
        var host = NormalizeHost(rawHost);
        if (string.IsNullOrEmpty(host))
            throw new ArgumentException("Host cannot be empty.", nameof(rawHost));

        if (BlockedMetadataHosts.Contains(host))
            throw new UnauthorizedAccessException($"Access to metadata host '{host}' is forbidden.");

        if (disallowLoopback &&
            (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
             host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)))
        {
            throw new UnauthorizedAccessException("Access to loopback host is forbidden.");
        }

        if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException($"Access to internal host '{host}' is forbidden.");
        }

        var addresses = IPAddress.TryParse(host, out var literalIp)
            ? [literalIp]
            : await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);

        if (addresses.Length == 0)
            throw new HttpRequestException($"Unable to resolve host '{host}'.");

        foreach (var addr in addresses)
            ValidateIpNotBlocked(addr, disallowLoopback);

        return addresses;
    }

    internal static SocketsHttpHandler CreateSafeSocketsHttpHandler(
        Func<bool>? allowLoopbackProvider = null,
        DecompressionMethods decompression = DecompressionMethods.None,
        bool useCookies = false,
        TimeSpan? pooledConnectionLifetime = null)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = useCookies,
            AutomaticDecompression = decompression,
            ConnectCallback = (context, cancellationToken) =>
                ConnectValidatedSocketAsync(context, allowLoopbackProvider?.Invoke() ?? false, cancellationToken)
        };
        if (pooledConnectionLifetime.HasValue)
            handler.PooledConnectionLifetime = pooledConnectionLifetime.Value;
        return handler;
    }

    private static async ValueTask<Stream> ConnectValidatedSocketAsync(
        SocketsHttpConnectionContext context,
        bool allowLoopback,
        CancellationToken cancellationToken)
    {
        var addresses = await ResolveAndValidateAddressesAsync(
            context.DnsEndPoint.Host,
            disallowLoopback: !allowLoopback,
            cancellationToken).ConfigureAwait(false);

        Exception? lastError = null;
        foreach (var addr in addresses)
        {
            var socket = new Socket(addr.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(addr, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                socket.Dispose();
                lastError = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw lastError ?? new HttpRequestException($"Unable to connect to '{context.DnsEndPoint.Host}'.");
    }

    internal static async Task<HttpResponseMessage> SendWithHttpsRedirectsAsync(
        HttpClient client,
        Uri initialUri,
        bool allowLoopback,
        int maxRedirects,
        HttpCompletionOption completionOption,
        CancellationToken cancellationToken,
        Func<Uri, Uri>? redirectNormalizer = null)
    {
        var currentUri = initialUri;
        for (int hop = 0; hop <= maxRedirects; hop++)
        {
            var response = await client.GetAsync(currentUri, completionOption, cancellationToken).ConfigureAwait(false);
            if (!IsRedirectStatus(response.StatusCode))
                return response;

            var location = response.Headers.Location;
            response.Dispose();
            if (location == null)
                throw new HttpRequestException("Redirect response missing Location header.");
            if (hop == maxRedirects)
                throw new HttpRequestException($"Exceeded maximum redirect count ({maxRedirects}).");

            var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
            if (redirectNormalizer != null)
                nextUri = redirectNormalizer(nextUri);
            ValidateRedirectTarget(initialUri, currentUri, nextUri, requireHttps: true, allowLoopback: allowLoopback);
            currentUri = nextUri;
        }

        throw new HttpRequestException($"Exceeded maximum redirect count ({maxRedirects}).");
    }

    private static string NormalizeHost(string? rawHost) =>
        (rawHost ?? string.Empty).Trim().TrimEnd('.').Trim('[', ']');
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services;

/// <summary>
/// Minimal loopback HTTP listener built on TcpListener - unlike HttpListener this
/// needs no URL ACL / admin rights to bind 127.0.0.1. Shared by the Microsoft
/// and Ely.by OAuth flows to catch the browser redirect containing the code.
/// </summary>
public static class LoopbackCodeListener
{
    public static Task<Dictionary<string, string>> WaitForCallbackAsync(
        int port, string expectedState, string successHtml, CancellationToken ct) =>
        WaitForCallbackAsync(port, expectedState, successHtml, onListening: null, ct);

    public static async Task<Dictionary<string, string>> WaitForCallbackAsync(
        int port, string expectedState, string successHtml, Action? onListening, CancellationToken ct)
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        try
        {
            listener.Start();
        }
        catch (SocketException ex)
        {
            throw new InvalidOperationException(
                $"Could not listen on localhost:{port}. Is another instance of Zenith running?", ex);
        }

        try
        {
            onListening?.Invoke();

            while (true)
            {
                ct.ThrowIfCancellationRequested();

                using TcpClient client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                var query = await ReadCallbackQueryAsync(client, ct).ConfigureAwait(false);
                if (query == null)
                    continue; // favicon.ico and other noise

                if (!query.TryGetValue("state", out var state) ||
                    !FixedTimeStateEquals(state, expectedState))
                {
                    // Stray HTTP request or stale tab with invalid/missing state — reply 404 and keep waiting.
                    WriteHtmlResponse(client, "<html><body>Not found.</body></html>", 404, "Not Found");
                    continue;
                }

                if (query.TryGetValue("error", out var error))
                {
                    var safeError = SanitizeErrorToken(error);
                    WriteHtmlResponse(client, "<html><body>Sign-in failed.</body></html>", 400, "Bad Request");
                    throw new InvalidOperationException($"OAuth error: {safeError}");
                }

                if (!query.TryGetValue("code", out var code) || string.IsNullOrWhiteSpace(code))
                {
                    WriteHtmlResponse(client, "<html><body>Not found.</body></html>", 404, "Not Found");
                    continue;
                }

                WriteHtmlResponse(client, successHtml);

                return query;
            }
        }
        finally
        {
            try { listener.Stop(); } catch { }
        }
    }

    private static readonly TimeSpan PerClientReadTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Reads one HTTP request from the loopback connection and returns its query parameters.</summary>
    private static async Task<Dictionary<string, string>?> ReadCallbackQueryAsync(TcpClient client, CancellationToken ct)
    {
        client.ReceiveTimeout = (int)PerClientReadTimeout.TotalMilliseconds;
        client.SendTimeout = (int)PerClientReadTimeout.TotalMilliseconds;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(PerClientReadTimeout);

        var stream = client.GetStream();
        var buffer = new byte[8192];
        var sb = new StringBuilder();

        try
        {
            while (!sb.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), timeoutCts.Token).ConfigureAwait(false);
                if (read == 0) return null;
                sb.Append(Encoding.UTF8.GetString(buffer, 0, read));
                if (sb.Length > 65536) return null; // absurd request - give up
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // stalled client - ignore and keep listening for the browser redirect
        }
        catch (Exception ex) when (ex is System.IO.IOException or SocketException)
        {
            return null;
        }

        var request = sb.ToString();
        var lineEnd = request.IndexOf("\r\n", StringComparison.Ordinal);
        if (lineEnd < 0) return null;
        var requestLine = request[..lineEnd]; // GET /auth/callback?code=x&state=y HTTP/1.1

        var parts = requestLine.Split(' ');
        if (parts.Length < 2) return null;
        var rawUrl = parts[1];

        var qIndex = rawUrl.IndexOf('?');
        if (qIndex < 0)
        {
            WriteHtmlResponse(client, "<html><body></body></html>");
            return null;
        }

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var pair in rawUrl[(qIndex + 1)..].Split('&'))
            {
                if (pair.Length == 0) continue;
                var eq = pair.IndexOf('=');
                var key = Unescape(eq < 0 ? pair : pair[..eq]);
                var value = Unescape(eq < 0 ? "" : pair[(eq + 1)..]);
                if (result.ContainsKey(key) &&
                    (key.Equals("state", StringComparison.OrdinalIgnoreCase) ||
                     key.Equals("code", StringComparison.OrdinalIgnoreCase) ||
                     key.Equals("error", StringComparison.OrdinalIgnoreCase)))
                {
                    WriteHtmlResponse(client, "<html><body>Bad request.</body></html>", 400, "Bad Request");
                    return null;
                }
                result[key] = value;
            }
        }
        catch (UriFormatException)
        {
            WriteHtmlResponse(client, "<html><body>Bad request.</body></html>", 400, "Bad Request");
            return null;
        }
        return result;
    }

    internal static bool FixedTimeStateEquals(string actual, string expected)
    {
        var a = Encoding.UTF8.GetBytes(actual);
        var b = Encoding.UTF8.GetBytes(expected);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static string SanitizeErrorToken(string? error)
    {
        var trimmed = (error ?? string.Empty).Trim();
        if (trimmed.Length == 0) return "oauth_error";
        if (trimmed.Length > 64) trimmed = trimmed[..64];
        foreach (var ch in trimmed)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('_' or '-' or '.'))
                return "oauth_error";
        }
        return trimmed;
    }

    private static string Unescape(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '%')
            {
                if (i + 2 >= s.Length || !Uri.IsHexDigit(s[i + 1]) || !Uri.IsHexDigit(s[i + 2]))
                    throw new UriFormatException("Invalid percent-encoding in OAuth callback query.");
                i += 2;
            }
        }
        return Uri.UnescapeDataString(s.Replace("+", " "));
    }

    private static void WriteHtmlResponse(TcpClient client, string html, int statusCode = 200, string reasonPhrase = "OK")
    {
        try
        {
            var body = Encoding.UTF8.GetBytes(html);
            var header = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {statusCode} {reasonPhrase}\r\n" +
                "Content-Type: text/html; charset=utf-8\r\n" +
                "Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" +
                "Connection: close\r\n\r\n");
            var stream = client.GetStream();
            stream.Write(header, 0, header.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }
        catch { }
    }
}

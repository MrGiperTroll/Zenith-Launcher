using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services;

/// <summary>
/// Minecraft sign-in with a Microsoft account through the SYSTEM BROWSER and a
/// local HttpListener loopback redirect (standard OAuth2 authorization-code flow).
///
/// Chain: browser sign-in -> authorization code -> MS access + refresh tokens ->
/// Xbox Live (XBL) -> XSTS -> minecraftservices.com session token -> profile.
///
/// The XBL request MUST carry the access token as RpsTicket with the "d=" prefix.
/// </summary>
public class MicrosoftAuthService : IMicrosoftSignIn
{
    private const string ClientId = "a332a5f6-c4dc-45b6-9fe3-d881490252b2";

    private const string AuthorizeUrl = "https://login.live.com/oauth20_authorize.srf";
    private const string TokenUrl = "https://login.live.com/oauth20_token.srf";

    private const string XblAuthUrl = "https://user.auth.xboxlive.com/user/authenticate";
    private const string XstsAuthUrl = "https://xsts.auth.xboxlive.com/xsts/authorize";
    private const string McLoginUrl = "https://api.minecraftservices.com/authentication/login_with_xbox";
    private const string McProfileUrl = "https://api.minecraftservices.com/minecraft/profile";

    private const string Scope = "XboxLive.signin offline_access";

    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    public sealed record MsAuthResult(string Username, string Uuid, string AccessToken, string RefreshToken, DateTimeOffset? AccessTokenExpiresAtUtc = null);

    public async Task<MsAuthResult> AuthenticateAsync(CancellationToken ct = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(5)); // user has to finish inside the browser

        var tokens = await AcquireTokensViaBrowserAsync(timeoutCts.Token).ConfigureAwait(false);
        LauncherLog.Info("MSOAuth: Microsoft tokens obtained via system browser, authenticating with Xbox Live...");

        return await BuildSessionFromAccessTokenAsync(tokens.AccessToken, tokens.RefreshToken ?? "", timeoutCts.Token)
            .ConfigureAwait(false);
    }

    /// <summary>Silent path: exchange a stored refresh token for a fresh MC session.</summary>
    public async Task<MsAuthResult> RefreshAsync(string refreshToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
            throw new InvalidOperationException("No stored Microsoft refresh token.");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(60));

        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = ClientId,
            ["refresh_token"] = refreshToken,
            ["scope"] = Scope
        };

        var tokens = await PostTokenRequestAsync(form, timeoutCts.Token).ConfigureAwait(false);
        LauncherLog.Info("MSOAuth: refresh OK, rebuilding Minecraft session...");

        return await BuildSessionFromAccessTokenAsync(tokens.AccessToken, tokens.RefreshToken ?? refreshToken, timeoutCts.Token)
            .ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ browser + loopback step

    internal static (string Verifier, string Challenge) CreatePkcePair()
    {
        var verifier = Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return (verifier, challenge);
    }

    internal static string BuildAuthorizeUrl(string redirectUri, string state, string codeChallenge) =>
        AuthorizeUrl +
        "?client_id=" + Uri.EscapeDataString(ClientId) +
        "&response_type=code" +
        "&redirect_uri=" + Uri.EscapeDataString(redirectUri) +
        "&scope=" + Uri.EscapeDataString(Scope) +
        "&prompt=select_account" +
        "&state=" + Uri.EscapeDataString(state) +
        "&code_challenge=" + Uri.EscapeDataString(codeChallenge) +
        "&code_challenge_method=S256";

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private const int MaxAuthResponseBytes = 256 * 1024;

    private static async Task<string> ReadBoundedStringAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        if (content.Headers.ContentLength is > 0 && content.Headers.ContentLength.Value > maxBytes)
            throw new System.IO.InvalidDataException($"Auth response exceeds limit ({maxBytes} bytes).");

        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new System.IO.MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + read > maxBytes)
                throw new System.IO.InvalidDataException($"Auth response exceeds limit ({maxBytes} bytes).");
            ms.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static (HttpListener Listener, string RedirectUri, string ListenerPrefix) StartLoopbackListener()
    {
        const int maxAttempts = 5;
        HttpListenerException? lastEx = null;
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            var port = GetFreePort();
            var redirectUri = $"http://localhost:{port}";
            var listenerPrefix = redirectUri + "/";
            var listener = new HttpListener();
            listener.Prefixes.Add(listenerPrefix);
            try
            {
                listener.Start();
                return (listener, redirectUri, listenerPrefix);
            }
            catch (HttpListenerException ex)
            {
                lastEx = ex;
                try { listener.Close(); } catch { }
            }
        }
        if (lastEx != null)
            throw lastEx;
        throw new InvalidOperationException("Could not bind a local loopback listener for Microsoft sign-in.");
    }

    private static async Task<MsTokens> AcquireTokensViaBrowserAsync(CancellationToken ct)
    {
        // 1-2. Reserve a free localhost port and start listening BEFORE the browser opens
        //      so the very first redirect cannot be missed; retry if the port was raced.
        var (listener, redirectUri, listenerPrefix) = StartLoopbackListener();

        // Watchdog: if the user closes every browser window, abort the wait at
        // once so the launcher UI resets instead of hanging until the timeout.
        using var phaseCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watchdog = BrowserCloseWatchdog.RunAsync(phaseCts);

        try
        {
            var state = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            var (codeVerifier, codeChallenge) = CreatePkcePair();
            var authUrl = BuildAuthorizeUrl(redirectUri, state, codeChallenge);

            LauncherLog.Info($"MSOAuth: opening system browser, loopback waiting on {listenerPrefix} ...");
            using (Process.Start(new ProcessStartInfo { FileName = authUrl, UseShellExecute = true })) { }

            // 3. Wait for the loopback redirect containing ?code=...
            while (true)
            {
                phaseCts.Token.ThrowIfCancellationRequested();

                var ctx = await GetContextAsync(listener, phaseCts.Token).ConfigureAwait(false);
                if (ctx == null)
                    throw new OperationCanceledException("Microsoft sign-in was cancelled.");

                var requestPath = ctx.Request.Url?.AbsolutePath;
                if (!string.IsNullOrEmpty(requestPath) && !string.Equals(requestPath, "/", StringComparison.Ordinal))
                {
                    await WriteLoopbackResponse(ctx.Response, 404,
                        "<html><body style='font-family:sans-serif'>Not found.</body></html>").ConfigureAwait(false);
                    continue;
                }

                var query = ctx.Request.QueryString;
                var stateValues = query.GetValues("state");
                var codeValues = query.GetValues("code");
                var errorValues = query.GetValues("error");

                if (stateValues is not { Length: 1 } ||
                    !string.Equals(stateValues[0], state, StringComparison.Ordinal))
                {
                    // Stray request (favicon.ico etc.) or forged callback - answer and keep waiting.
                    await WriteLoopbackResponse(ctx.Response, 404,
                        "<html><body style='font-family:sans-serif'>Not found.</body></html>").ConfigureAwait(false);
                    continue;
                }

                if (errorValues is { Length: > 0 })
                {
                    var error = errorValues.Length == 1 ? (errorValues[0] ?? "oauth_error") : "oauth_error";
                    await WriteLoopbackResponse(ctx.Response, 400,
                        "<html><body style='font-family:sans-serif'>Sign-in failed.</body></html>").ConfigureAwait(false);
                    throw new InvalidOperationException($"Microsoft sign-in failed: {SanitizeOAuthError(error)}");
                }

                if (codeValues is not { Length: 1 } || string.IsNullOrEmpty(codeValues[0]))
                {
                    await WriteLoopbackResponse(ctx.Response, 404,
                        "<html><body style='font-family:sans-serif'>Not found.</body></html>").ConfigureAwait(false);
                    continue;
                }

                var code = codeValues[0]!;
                await WriteLoopbackResponse(ctx.Response, 200,
                    "<html><body style='font-family:sans-serif;background:#0f1420;color:#e6edf7;" +
                    "text-align:center;padding-top:60px;'>" +
                    "<h2>Sign-in complete</h2>" +
                    "<p>You can close this tab and return to the launcher.</p>" +
                    "</body></html>").ConfigureAwait(false);

                // Stop the browser-close watchdog before exchanging the code so closing
                // the tab immediately after the callback cannot cancel token exchange.
                phaseCts.Cancel();
                await watchdog.ConfigureAwait(false);

                // 4. Exchange the authorization code for tokens.
                var form = new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code",
                    ["code"] = code,
                    ["client_id"] = ClientId,
                    ["redirect_uri"] = redirectUri,
                    ["code_verifier"] = codeVerifier
                };
                return await PostTokenRequestAsync(form, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            if (!phaseCts.IsCancellationRequested)
                phaseCts.Cancel();
            await watchdog.ConfigureAwait(false);
            try { listener.Stop(); } catch { /* already closed */ }
            try { listener.Close(); } catch { /* already disposed */ }
        }
    }

    /// <summary>GetContextAsync that honours cancellation.</summary>
    private static async Task<HttpListenerContext?> GetContextAsync(HttpListener listener, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<HttpListenerContext>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (ct.Register(() => tcs.TrySetCanceled()))
        {
            var ctxTask = listener.GetContextAsync();
            // Observe faults of the abandoned task when we cancel first.
            _ = ctxTask.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);

            var completed = await Task.WhenAny(ctxTask, tcs.Task).ConfigureAwait(false);
            return completed == ctxTask ? await ctxTask.ConfigureAwait(false) : null;
        }
    }

    private static async Task WriteLoopbackResponse(HttpListenerResponse response, int statusCode, string htmlBody)
    {
        try
        {
            response.StatusCode = statusCode;
            response.ContentType = "text/html; charset=utf-8";
            var buffer = Encoding.UTF8.GetBytes(htmlBody);
            response.ContentLength64 = buffer.Length;
            await response.OutputStream.WriteAsync(buffer).ConfigureAwait(false);
        }
        catch { /* the browser tab may already be gone */ }
        finally
        {
            try { response.Close(); } catch { }
        }
    }

    private static string SanitizeOAuthError(string error)
    {
        var trimmed = error.Trim();
        if (trimmed.Length > 64) trimmed = trimmed[..64];
        foreach (var ch in trimmed)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('_' or '-' or '.'))
                return "oauth_error";
        }
        return trimmed;
    }

    private static int GetFreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        try
        {
            return ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        finally
        {
            probe.Stop();
        }
    }

    // ------------------------------------------------------------------ token steps

    private sealed record MsTokens(string AccessToken, string? RefreshToken);

    private static async Task<MsTokens> PostTokenRequestAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(form);

        using var response = await SharedHttp.PostAsync(TokenUrl, content, ct).ConfigureAwait(false);
        var body = await ReadBoundedStringAsync(response.Content, MaxAuthResponseBytes, ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            LauncherLog.Error($"[MSOAuth] Token request failed ({(int)response.StatusCode}): {body.Length} bytes response (contents omitted for security).");
            throw new InvalidOperationException($"Microsoft token request failed (HTTP {(int)response.StatusCode}).");
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var accessToken = root.TryGetProperty("access_token", out var at) ? at.GetString() : null;
        if (string.IsNullOrEmpty(accessToken))
            throw new InvalidOperationException("Microsoft token response did not contain access_token.");

        var refreshToken = root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
        return new MsTokens(accessToken!, refreshToken);
    }

    /// <summary>XBL -> XSTS -> Minecraft session -> profile.</summary>
    private static async Task<MsAuthResult> BuildSessionFromAccessTokenAsync(
        string msAccessToken, string refreshToken, CancellationToken ct)
    {
        var (xblToken, uhs1) = await XboxLiveAuthenticateAsync(msAccessToken, ct).ConfigureAwait(false);
        var (xstsToken, uhs2, xstsError) = await XstsAuthorizeAsync(xblToken, ct).ConfigureAwait(false);
        ThrowIfXstsBlocked(uhs2, xstsError);

        var (mcToken, expiresAtUtc) = await LoginWithXboxAsync(uhs2, xstsToken, ct).ConfigureAwait(false);
        var (username, uuid) = await GetProfileAsync(mcToken, ct).ConfigureAwait(false);

        return new MsAuthResult(username, uuid, mcToken, refreshToken, expiresAtUtc);
    }

    private static async Task<(string Token, string Uhs)> XboxLiveAuthenticateAsync(string msAccessToken, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new
        {
            Properties = new
            {
                AuthMethod = "RPS",
                SiteName = "user.auth.xboxlive.com",
                RpsTicket = "d=" + msAccessToken
            },
            RelyingParty = "http://auth.xboxlive.com",
            TokenType = "JWT"
        });

        var json = await PostJsonAsync(XblAuthUrl, payload, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var token = TryExtractTokenAndUhs(root, out var uhs) ? root.GetProperty("Token").GetString() : null;
        if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(uhs))
            throw new InvalidOperationException("Xbox Live authentication returned an empty token.");
        return (token!, uhs!);
    }

    private static bool TryExtractTokenAndUhs(JsonElement root, out string uhs)
    {
        uhs = string.Empty;
        if (root.ValueKind != JsonValueKind.Object) return false;
        if (!root.TryGetProperty("Token", out var tokEl) || tokEl.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(tokEl.GetString()))
            return false;
        if (!root.TryGetProperty("DisplayClaims", out var claims) || claims.ValueKind != JsonValueKind.Object)
            return false;
        if (!claims.TryGetProperty("xui", out var xui) || xui.ValueKind != JsonValueKind.Array || xui.GetArrayLength() == 0)
            return false;
        var first = xui[0];
        if (first.ValueKind != JsonValueKind.Object || !first.TryGetProperty("uhs", out var uhsEl) || uhsEl.ValueKind != JsonValueKind.String)
            return false;
        var value = uhsEl.GetString();
        if (string.IsNullOrEmpty(value)) return false;
        uhs = value;
        return true;
    }

    private static async Task<(string Token, string Uhs, long ErrorCode)> XstsAuthorizeAsync(string xblToken, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new
        {
            Properties = new
            {
                SandboxId = "RETAIL",
                UserTokens = new[] { xblToken }
            },
            RelyingParty = "rp://api.minecraftservices.com/",
            TokenType = "JWT"
        });

        var (json, statusCode) = await PostJsonWithStatusAsync(XstsAuthUrl, payload, ct, allowErrorStatus: true).ConfigureAwait(false);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException($"XSTS authorization failed (HTTP {(int)statusCode}).");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (TryExtractTokenAndUhs(root, out var uhs))
            {
                var token = root.GetProperty("Token").GetString()!;
                return (token, uhs, 0);
            }

            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("XErr", out var xe) &&
                xe.TryGetInt64(out var xerr))
            {
                return ("", "", xerr);
            }

            if ((int)statusCode >= 400)
                throw new InvalidOperationException($"XSTS authorization failed (HTTP {(int)statusCode}).");

            throw new InvalidOperationException("XSTS authorization returned an incomplete response.");
        }
    }

    private static void ThrowIfXstsBlocked(string uhs, long errorCode)
    {
        if (!string.IsNullOrEmpty(uhs)) return;

        var reason = errorCode switch
        {
            2148916233 => "This Microsoft account has no Xbox profile. Create one at xbox.com first.",
            2148916238 => "This account is a child account and cannot play Minecraft.",
            2148916235 => "Xbox Live is not available in your country.",
            _ => $"Xbox authorization failed (code {errorCode})."
        };
        throw new InvalidOperationException(reason);
    }

    private static async Task<(string Token, DateTimeOffset? ExpiresAtUtc)> LoginWithXboxAsync(string uhs, string xstsToken, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new { identityToken = $"XBL3.0 x={uhs};{xstsToken}" });
        var json = await PostJsonAsync(McLoginUrl, payload, ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(json);
        var token = doc.RootElement.TryGetProperty("access_token", out var at) ? at.GetString() : null;
        if (string.IsNullOrEmpty(token))
            throw new InvalidOperationException("Minecraft session response did not contain access_token.");

        DateTimeOffset? expiresAtUtc = doc.RootElement.TryGetProperty("expires_in", out var exp) && exp.TryGetInt64(out var sec) && sec > 0
            ? DateTimeOffset.UtcNow.AddSeconds(sec)
            : null;
        return (token!, expiresAtUtc);
    }

    private static async Task<(string Username, string Uuid)> GetProfileAsync(string mcToken, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, McProfileUrl);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", mcToken);

        using var response = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        var body = await ReadBoundedStringAsync(response.Content, MaxAuthResponseBytes, ct).ConfigureAwait(false);

        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidOperationException(
                "This Microsoft account does not own Minecraft. Buy the game or use another account.");
        if (!response.IsSuccessStatusCode)
        {
            LauncherLog.Error($"[MSOAuth] Profile fetch failed ({(int)response.StatusCode}): {body.Length} bytes response (contents omitted for security).");
            throw new InvalidOperationException("Could not fetch the Minecraft profile.");
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var name = root.TryGetProperty("name", out var n) ? n.GetString() : null;
        var id = root.TryGetProperty("id", out var i) ? i.GetString() : null;
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(id))
            throw new InvalidOperationException("Minecraft profile response was incomplete.");
        return (name!, id!);
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<string> PostJsonAsync(string url, string payload, CancellationToken ct, bool allowErrorStatus = false)
    {
        var (body, _) = await PostJsonWithStatusAsync(url, payload, ct, allowErrorStatus).ConfigureAwait(false);
        return body;
    }

    private static async Task<(string Body, HttpStatusCode StatusCode)> PostJsonWithStatusAsync(
        string url, string payload, CancellationToken ct, bool allowErrorStatus = false)
    {
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");

        using var response = await SharedHttp.PostAsync(url, content, ct).ConfigureAwait(false);
        var body = await ReadBoundedStringAsync(response.Content, MaxAuthResponseBytes, ct).ConfigureAwait(false);

        if (!allowErrorStatus && !response.IsSuccessStatusCode)
        {
            LauncherLog.Error($"[MSOAuth] POST {url} failed ({(int)response.StatusCode}): {body.Length} bytes response (contents omitted for security).");
            throw new InvalidOperationException($"Request to {new Uri(url).Host} failed (HTTP {(int)response.StatusCode}).");
        }
        return (body, response.StatusCode);
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services;

/// <summary>
/// Ely.by OAuth2 (authorization code) sign-in.
/// Opens the system browser, catches the redirect on a local loopback port, and
/// exchanges/refreshes tokens via the Cloudflare Worker proxy so the OAuth client_secret
/// never ships in the client binary.
/// Docs: https://docs.ely.by/en/oauth.html
/// </summary>
public class ElyAuthService : IElySignIn
{
    public const string ClientId = "zenith-launcher2";
    public const string DefaultWorkerBaseUrl = "https://cf-curseforge-proxy.elijahsydorenko.workers.dev";

    private const string RedirectUri = "http://localhost:7356/auth/callback";
    private const int CallbackPort = 7356;
    private const string Scope = "minecraft_server_session account_info offline_access";

    /// <summary>Base Ely.by OAuth endpoint. prompt=select_account forces the
    /// account picker instead of silently continuing the last session.</summary>
    private const string AuthUrlBase = "https://account.ely.by/oauth2/v1";

    /// <summary>Account info endpoint (user details after token exchange).</summary>
    private const string UserInfoUrl = "https://account.ely.by/api/account/v1/info";

    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private readonly HttpClient _httpClient;
    private readonly string _workerBaseUrl;

    public ElyAuthService()
        : this(handler: null, workerBaseUrl: null)
    {
    }

    internal ElyAuthService(HttpMessageHandler? handler = null, string? workerBaseUrl = null)
    {
        _httpClient = handler != null
            ? new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(30) }
            : SharedHttp;
        _workerBaseUrl = (string.IsNullOrWhiteSpace(workerBaseUrl) ? DefaultWorkerBaseUrl : workerBaseUrl.Trim()).TrimEnd('/');
    }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ClientId) &&
        !string.IsNullOrWhiteSpace(_workerBaseUrl);

    public sealed record ElyOAuthResult(string Username, string Uuid, string AccessToken, string RefreshToken, DateTimeOffset? AccessTokenExpiresAtUtc = null);

    public async Task<ElyOAuthResult> AuthenticateAsync(CancellationToken ct = default)
    {
        if (!IsConfigured)
            throw new InvalidOperationException(
                "Ely.by OAuth is not configured. Configure ClientId and the OAuth proxy worker URL " +
                "(ELY_CLIENT_ID and ELY_CLIENT_SECRET secrets must be set in the Cloudflare Worker).");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(5));

        var state = GenerateState();
        LauncherLog.Info("ElyOAuth: opening browser...");
        var code = await RequestAuthorizationCodeAsync(state, timeoutCts.Token).ConfigureAwait(false);
        LauncherLog.Info("ElyOAuth: authorization code received, exchanging tokens via worker...");
        var token = await ExchangeCodeForTokensAsync(code, timeoutCts.Token).ConfigureAwait(false);
        LauncherLog.Info("ElyOAuth: token exchange OK, fetching account info...");
        var (username, uuid) = await FetchUserInfoAsync(token.AccessToken, timeoutCts.Token).ConfigureAwait(false);
        LauncherLog.Info($"ElyOAuth: signed in as {username}.");

        return new ElyOAuthResult(username, uuid, token.AccessToken, token.RefreshToken ?? "", token.AccessTokenExpiresAtUtc);
    }

    // ---------------------------------------------------------------- auth request

    private static async Task<string> RequestAuthorizationCodeAsync(string state, CancellationToken ct)
    {
        var url = AuthUrlBase +
                  "?client_id=" + Uri.EscapeDataString(ClientId) +
                  "&redirect_uri=" + Uri.EscapeDataString(RedirectUri) +
                  "&response_type=code" +
                  "&scope=" + Uri.EscapeDataString(Scope) +
                  "&prompt=select_account" +
                  "&state=" + Uri.EscapeDataString(state);

        const string successHtml =
            "<html><head><meta charset='utf-8'><title>Zenith Launcher</title></head>" +
            "<body style=\"font-family:'Segoe UI',sans-serif;background:#101319;color:#e5e7eb;" +
            "display:flex;align-items:center;justify-content:center;height:100vh;margin:0\">" +
            "<div style='text-align:center'><h2 style='font-weight:600;margin-bottom:8px'>Login successful</h2>" +
            "<p style='color:#9ca3af'>You can close this tab and return to the launcher.</p></div></body></html>";

        // Watchdog: abort the callback wait as soon as every browser window is
        // closed, so the accounts UI resets instead of hanging until the timeout.
        using var phaseCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watchdog = BrowserCloseWatchdog.RunAsync(phaseCts);

        string code;
        try
        {
            // Start loopback listener BEFORE opening the browser so an immediate redirect is never missed.
            var query = await LoopbackCodeListener.WaitForCallbackAsync(
                CallbackPort,
                state,
                successHtml,
                onListening: () =>
                {
                    try
                    {
                        using var browser = Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException("Could not open the system browser for Ely.by login.", ex);
                    }
                },
                phaseCts.Token).ConfigureAwait(false);
            if (!query.TryGetValue("code", out code!))
                throw new InvalidOperationException("Ely.by OAuth: callback did not contain a code.");
        }
        finally
        {
            if (!phaseCts.IsCancellationRequested)
                phaseCts.Cancel();
            await watchdog.ConfigureAwait(false);
        }
        return code;
    }

    // ------------------------------------------------------------------ token exchange

    /// <summary>Result of token exchange or refresh from Ely.by.</summary>
    public sealed record TokenResponse(string AccessToken, string? RefreshToken, DateTimeOffset? AccessTokenExpiresAtUtc = null);

    internal async Task<TokenResponse> ExchangeCodeForTokensAsync(string code, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new
        {
            code,
            redirect_uri = RedirectUri
        });
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");

        using var response = await BoundedHttpText.PostAsync(_httpClient, $"{_workerBaseUrl}/token", content, BoundedHttpText.AuthLimit, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var safeError = TryExtractSafeOAuthError(body);
            throw new InvalidOperationException(
                safeError != null
                    ? $"Ely.by token exchange failed (HTTP {(int)response.StatusCode}, error: {safeError})."
                    : $"Ely.by token exchange failed (HTTP {(int)response.StatusCode}).");
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var accessToken = root.TryGetProperty("access_token", out var at) ? at.GetString() : null;
        if (string.IsNullOrEmpty(accessToken))
            throw new InvalidOperationException("Ely.by token response did not contain access_token.");

        var refreshToken = root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
        DateTimeOffset? expiresAtUtc = root.TryGetProperty("expires_in", out var exp) && exp.TryGetInt64(out var sec) && sec > 0
            ? DateTimeOffset.UtcNow.AddSeconds(sec)
            : null;
        return new TokenResponse(accessToken!, refreshToken, expiresAtUtc);
    }

    /// <summary>Refresh a stored Ely refresh token via the Cloudflare Worker proxy.</summary>
    public async Task<TokenResponse> RefreshTokensAsync(string refreshToken, CancellationToken ct = default)
    {
        var payload = JsonSerializer.Serialize(new
        {
            refresh_token = refreshToken,
            redirect_uri = RedirectUri
        });
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");

        using var response = await BoundedHttpText.PostAsync(_httpClient, $"{_workerBaseUrl}/refresh", content, BoundedHttpText.AuthLimit, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var safeError = TryExtractSafeOAuthError(body);
            throw new InvalidOperationException(
                safeError != null
                    ? $"Ely.by token refresh failed (HTTP {(int)response.StatusCode}, error: {safeError})."
                    : $"Ely.by token refresh failed (HTTP {(int)response.StatusCode}).");
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var accessToken = root.TryGetProperty("access_token", out var at) ? at.GetString() : null;
        if (string.IsNullOrEmpty(accessToken))
            throw new InvalidOperationException("Ely.by token refresh response did not contain access_token.");

        var newRefreshToken = root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
        DateTimeOffset? expiresAtUtc = root.TryGetProperty("expires_in", out var exp) && exp.TryGetInt64(out var sec) && sec > 0
            ? DateTimeOffset.UtcNow.AddSeconds(sec)
            : null;
        return new TokenResponse(accessToken!, newRefreshToken, expiresAtUtc);
    }

    // --------------------------------------------------------------------- user info

    internal async Task<(string Username, string Uuid)> FetchUserInfoAsync(string accessToken, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, UserInfoUrl);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var response = await BoundedHttpText.SendAsync(_httpClient, req, BoundedHttpText.AuthLimit, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("Ely.by account info request failed.");
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var uuid = root.TryGetProperty("uuid", out var u) ? FormatUuid(u.GetString()) : null;
        var username = root.TryGetProperty("username", out var n) ? n.GetString() : null;

        if (string.IsNullOrEmpty(username))
            throw new InvalidOperationException("Ely.by account info did not contain a username.");
        if (string.IsNullOrEmpty(uuid))
            throw new InvalidOperationException("Ely.by account info did not contain a valid UUID.");

        return (username!, uuid!);
    }

    /// <summary>Ely.by returns dashed UUIDs; Minecraft expects the compact form.</summary>
    private static string? FormatUuid(string? dashedUuid)
    {
        if (string.IsNullOrWhiteSpace(dashedUuid)) return null;
        var compact = dashedUuid.Trim().Replace("-", "").ToLowerInvariant();
        return compact.Length == 32 && compact.All(Uri.IsHexDigit) ? compact : null;
    }

    private static string? TryExtractSafeOAuthError(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("error", out var errEl) || errEl.ValueKind != JsonValueKind.String)
                return null;
            var err = errEl.GetString()?.Trim();
            // Only protocol error codes are safe to display; an arbitrary token can
            // also consist entirely of letters and digits.
            return err is "invalid_request" or "invalid_client" or "invalid_grant" or
                "unauthorized_client" or "unsupported_grant_type" or "invalid_scope" or
                "access_denied" or "server_error" or "temporarily_unavailable" ? err : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string GenerateState()
    {
        var bytes = RandomNumberGenerator.GetBytes(16);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
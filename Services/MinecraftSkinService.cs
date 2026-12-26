using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services;

public sealed record MinecraftCapeInfo(string Id, string Alias, string Url, bool IsActive);
public sealed record MinecraftSkinProfile(string ActiveVariant, string ActiveSkinUrl, IReadOnlyList<MinecraftCapeInfo> Capes);

/// <summary>
/// Manages Microsoft/Mojang Minecraft skins (Classic/Slim PNG upload) and active cape selection.
/// </summary>
public static class MinecraftSkinService
{
    public const string ProfileUrl = "https://api.minecraftservices.com/minecraft/profile";
    public const string SkinsUrl = "https://api.minecraftservices.com/minecraft/profile/skins";
    public const string ActiveCapeUrl = "https://api.minecraftservices.com/minecraft/profile/capes/active";
    public const string ElySkinsUrl = "https://ely.by/skins";
    private const int MaxSkinBytes = 64 * 1024;
    private const int MaxErrorBodyBytes = 4096;
    private const int MaxProfileJsonBytes = 512 * 1024;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly HttpClient SharedHttp = new(NetworkUrlSafety.CreateSafeSocketsHttpHandler(
        pooledConnectionLifetime: TimeSpan.FromMinutes(2)))
    {
        Timeout = TimeSpan.FromSeconds(25)
    };

    public static (bool Valid, string? Error) ValidateSkinPng(byte[] bytes)
    {
        if (bytes == null || bytes.Length < 29)
            return (false, L10n.T("acc_skin_invalid_file"));
        if (bytes.Length > MaxSkinBytes)
            return (false, L10n.T("acc_skin_too_large"));
        for (int i = 0; i < PngSignature.Length; i++)
        {
            if (bytes[i] != PngSignature[i])
                return (false, L10n.T("acc_skin_invalid_file"));
        }

        uint ihdrLength = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(8, 4));
        if (ihdrLength != 13)
            return (false, L10n.T("acc_skin_invalid_file"));

        if (bytes[12] != (byte)'I' || bytes[13] != (byte)'H' || bytes[14] != (byte)'D' || bytes[15] != (byte)'R')
            return (false, L10n.T("acc_skin_invalid_file"));

        uint width = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16, 4));
        uint height = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20, 4));
        if (width != 64 || (height != 64 && height != 32))
            return (false, L10n.T("acc_skin_invalid_size"));

        return (true, null);
    }

    private static async Task<string> ReadBoundedBodyAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        if (content.Headers.ContentLength is > 0 && content.Headers.ContentLength.Value > maxBytes)
            throw new InvalidDataException($"Response body exceeds limit ({maxBytes} bytes).");

        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + read > maxBytes)
                throw new InvalidDataException($"Response body exceeds limit ({maxBytes} bytes).");
            ms.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static async Task ThrowApiErrorAsync(string action, HttpResponseMessage resp, CancellationToken ct)
    {
        string detail = string.Empty;
        try
        {
            var body = await ReadBoundedBodyAsync(resp.Content, MaxErrorBodyBytes, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(body))
                detail = body.Length > 240 ? body[..240] : body;
        }
        catch { }
        LauncherLog.Warn($"[Skins] {action} returned HTTP {(int)resp.StatusCode}: {detail}");
        throw new InvalidOperationException($"{action} failed (HTTP {(int)resp.StatusCode}).");
    }

    public static async Task<MinecraftSkinProfile> GetProfileAsync(
        string accessToken,
        CancellationToken ct = default,
        HttpMessageHandler? handler = null)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
            throw new ArgumentException("Minecraft access token is required.", nameof(accessToken));
        using var client = handler != null ? new HttpClient(handler, disposeHandler: false) : null;
        var http = client ?? SharedHttp;
        using var req = new HttpRequestMessage(HttpMethod.Get, ProfileUrl);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            await ThrowApiErrorAsync("Minecraft profile request", resp, ct).ConfigureAwait(false);

        var body = await ReadBoundedBodyAsync(resp.Content, MaxProfileJsonBytes, ct).ConfigureAwait(false);
        return ParseProfileJson(body);
    }

    internal static MinecraftSkinProfile ParseProfileJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string variant = "classic";
        string skinUrl = string.Empty;

        if (root.TryGetProperty("skins", out var skins) && skins.ValueKind == JsonValueKind.Array)
        {
            foreach (var skin in skins.EnumerateArray())
            {
                var state = skin.TryGetProperty("state", out var st) ? st.GetString() : "";
                if (!string.Equals(state, "ACTIVE", StringComparison.OrdinalIgnoreCase)) continue;
                variant = string.Equals(skin.TryGetProperty("variant", out var v) ? v.GetString() : "CLASSIC", "SLIM", StringComparison.OrdinalIgnoreCase)
                    ? "slim" : "classic";
                skinUrl = skin.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                break;
            }
        }

        var capes = new List<MinecraftCapeInfo>();
        if (root.TryGetProperty("capes", out var capesArr) && capesArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var cape in capesArr.EnumerateArray())
            {
                var id = cape.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(id)) continue;
                var alias = cape.TryGetProperty("alias", out var alEl) ? alEl.GetString() ?? id : id;
                var url = cape.TryGetProperty("url", out var uEl) ? uEl.GetString() ?? "" : "";
                var active = string.Equals(cape.TryGetProperty("state", out var stEl) ? stEl.GetString() : "", "ACTIVE", StringComparison.OrdinalIgnoreCase);
                capes.Add(new MinecraftCapeInfo(id, alias, url, active));
            }
        }

        return new MinecraftSkinProfile(variant, skinUrl, capes);
    }

    public static async Task UploadSkinAsync(
        string accessToken,
        byte[] pngBytes,
        string variant,
        CancellationToken ct = default,
        HttpMessageHandler? handler = null)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
            throw new ArgumentException("Minecraft access token is required.", nameof(accessToken));
        var (valid, error) = ValidateSkinPng(pngBytes);
        if (!valid)
            throw new InvalidDataException(error ?? "Invalid skin PNG.");

        var normalizedVariant = string.Equals(variant, "slim", StringComparison.OrdinalIgnoreCase) ? "slim" : "classic";
        using var client = handler != null ? new HttpClient(handler, disposeHandler: false) : null;
        var http = client ?? SharedHttp;

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(normalizedVariant), "variant");
        var fileContent = new ByteArrayContent(pngBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(fileContent, "file", "skin.png");

        using var req = new HttpRequestMessage(HttpMethod.Post, SkinsUrl) { Content = form };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            await ThrowApiErrorAsync("Skin upload", resp, ct).ConfigureAwait(false);
    }

    public static async Task SetActiveCapeAsync(
        string accessToken,
        string? capeId,
        CancellationToken ct = default,
        HttpMessageHandler? handler = null)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
            throw new ArgumentException("Minecraft access token is required.", nameof(accessToken));
        using var client = handler != null ? new HttpClient(handler, disposeHandler: false) : null;
        var http = client ?? SharedHttp;

        HttpRequestMessage req;
        if (string.IsNullOrWhiteSpace(capeId))
        {
            req = new HttpRequestMessage(HttpMethod.Delete, ActiveCapeUrl);
        }
        else
        {
            var payload = JsonSerializer.Serialize(new { capeId = capeId.Trim() });
            req = new HttpRequestMessage(HttpMethod.Put, ActiveCapeUrl)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        }

        using (req)
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                await ThrowApiErrorAsync("Cape update", resp, ct).ConfigureAwait(false);
        }
    }

    public static async Task ResetSkinAsync(
        string accessToken,
        CancellationToken ct = default,
        HttpMessageHandler? handler = null)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
            throw new ArgumentException("Minecraft access token is required.", nameof(accessToken));
        using var client = handler != null ? new HttpClient(handler, disposeHandler: false) : null;
        var http = client ?? SharedHttp;
        using var req = new HttpRequestMessage(HttpMethod.Delete, $"{SkinsUrl}/active");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            await ThrowApiErrorAsync("Skin reset", resp, ct).ConfigureAwait(false);
    }
}

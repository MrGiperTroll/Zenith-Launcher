using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services;

public sealed class SavedSkinEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Skin";
    public string Variant { get; set; } = "classic";
    public string FileName { get; set; } = string.Empty;
}

/// <summary>
/// Persists a user's local library of Minecraft skins under %AppData%\.zenith\skins\.
/// </summary>
public static class MinecraftSkinLibrary
{
    private static readonly object Gate = new();
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    public static string SkinsDir => Path.Combine(ZenithPaths.AppDataDir, "skins");
    private static string IndexPath => Path.Combine(SkinsDir, "index.json");

    public static List<SavedSkinEntry> LoadAll()
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(IndexPath)) return new List<SavedSkinEntry>();
                var list = JsonSerializer.Deserialize(File.ReadAllText(IndexPath), Models.LauncherJsonContext.Default.ListSavedSkinEntry);
                return list?.Where(e => e != null && File.Exists(GetSkinFilePath(e))).ToList() ?? new List<SavedSkinEntry>();
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"[SkinLibrary] Failed loading index: {ex.Message}");
                return new List<SavedSkinEntry>();
            }
        }
    }

    private static void SaveAll(List<SavedSkinEntry> entries)
    {
        Directory.CreateDirectory(SkinsDir);
        var json = JsonSerializer.Serialize(entries, Models.LauncherJsonContext.Default.ListSavedSkinEntry);
        AtomicFileWriter.WriteAllText(IndexPath, json);
    }

    public static string GetSkinFilePath(SavedSkinEntry entry) => Path.Combine(SkinsDir, entry.FileName);

    public static byte[]? ReadBytes(SavedSkinEntry entry)
    {
        try
        {
            var path = GetSkinFilePath(entry);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch { return null; }
    }

    public static SavedSkinEntry AddFromBytes(byte[] pngBytes, string name, string variant)
    {
        var (valid, error) = MinecraftSkinService.ValidateSkinPng(pngBytes);
        if (!valid)
            throw new InvalidDataException(error ?? "Invalid PNG skin.");

        lock (Gate)
        {
            Directory.CreateDirectory(SkinsDir);
            var id = Guid.NewGuid().ToString("N");
            var cleanName = string.IsNullOrWhiteSpace(name) ? "Skin" : name.Trim();
            var fileName = $"{id}.png";
            File.WriteAllBytes(Path.Combine(SkinsDir, fileName), pngBytes);

            var entry = new SavedSkinEntry
            {
                Id = id,
                Name = cleanName,
                Variant = string.Equals(variant, "slim", StringComparison.OrdinalIgnoreCase) ? "slim" : "classic",
                FileName = fileName
            };
            var entries = LoadAll();
            entries.Insert(0, entry);
            SaveAll(entries);
            return entry;
        }
    }

    public static void Delete(string id)
    {
        lock (Gate)
        {
            var entries = LoadAll();
            var target = entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.Ordinal));
            if (target == null) return;
            entries.Remove(target);
            SaveAll(entries);
            try
            {
                var path = GetSkinFilePath(target);
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }
    }

    internal const int MaxAssetDownloadBytes = 256 * 1024;
    private const int MaxSkinDownloadBytes = 64 * 1024;

    internal static async Task<byte[]> ReadBoundedBytesAsync(HttpClient client, Uri uri, int maxBytes, CancellationToken ct)
    {
        using var resp = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        if (resp.Content.Headers.ContentLength is > 0 && resp.Content.Headers.ContentLength.Value > maxBytes)
            throw new InvalidDataException(L10n.T("acc_skin_too_large"));

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + read > maxBytes)
                throw new InvalidDataException(L10n.T("acc_skin_too_large"));
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    public static async Task<byte[]> DownloadFromUrlAsync(string url, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(L10n.T("imp_url_invalid"));
        }

        var bytes = await ReadBoundedBytesAsync(Http, uri, MaxSkinDownloadBytes, ct).ConfigureAwait(false);
        var (valid, err) = MinecraftSkinService.ValidateSkinPng(bytes);
        if (!valid) throw new InvalidDataException(err ?? L10n.T("acc_skin_invalid_file"));
        return bytes;
    }

    public static async Task<(byte[] Bytes, string Variant)> FetchByUsernameAsync(string username, CancellationToken ct = default)
    {
        var clean = (username ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(clean))
            throw new InvalidOperationException(L10n.T("acc_skin_invalid_file"));

        // 1. Try official Mojang profile -> sessionserver texture URL + model variant.
        try
        {
            var uuidJson = await Http.GetStringAsync($"https://api.mojang.com/users/profiles/minecraft/{Uri.EscapeDataString(clean)}", ct).ConfigureAwait(false);
            using var uuidDoc = JsonDocument.Parse(uuidJson);
            var uuid = uuidDoc.RootElement.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
            if (!string.IsNullOrWhiteSpace(uuid))
            {
                var profJson = await Http.GetStringAsync($"https://sessionserver.mojang.com/session/minecraft/profile/{uuid}", ct).ConfigureAwait(false);
                using var profDoc = JsonDocument.Parse(profJson);
                if (profDoc.RootElement.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in props.EnumerateArray())
                    {
                        if (!p.TryGetProperty("name", out var nameEl) || !string.Equals(nameEl.GetString(), "textures", StringComparison.Ordinal)) continue;
                        var b64 = p.TryGetProperty("value", out var valEl) ? valEl.GetString() ?? "" : "";
                        var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
                        using var texDoc = JsonDocument.Parse(decoded);
                        if (texDoc.RootElement.TryGetProperty("textures", out var textures) &&
                            textures.TryGetProperty("SKIN", out var skin) &&
                            skin.TryGetProperty("url", out var urlEl))
                        {
                            var skinUrl = urlEl.GetString() ?? "";
                            var variant = skin.TryGetProperty("metadata", out var meta) &&
                                          meta.TryGetProperty("model", out var mdl) &&
                                          string.Equals(mdl.GetString(), "slim", StringComparison.OrdinalIgnoreCase)
                                ? "slim" : "classic";
                            if (Uri.TryCreate(skinUrl, UriKind.Absolute, out var skinUri) &&
                                (skinUri.Scheme == Uri.UriSchemeHttp || skinUri.Scheme == Uri.UriSchemeHttps))
                            {
                                var bytes = await ReadBoundedBytesAsync(Http, skinUri, MaxSkinDownloadBytes, ct).ConfigureAwait(false);
                                if (MinecraftSkinService.ValidateSkinPng(bytes).Valid)
                                    return (bytes, variant);
                            }
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { LauncherLog.Warn($"[SkinLibrary] Mojang profile lookup failed for '{clean}': {ex.Message}"); }

        // 2. Fallback to mc-heads.net raw skin endpoint.
        var fallbackUri = new Uri($"https://mc-heads.net/skin/{Uri.EscapeDataString(clean)}");
        var fallbackBytes = await ReadBoundedBytesAsync(Http, fallbackUri, MaxSkinDownloadBytes, ct).ConfigureAwait(false);
        var (valid, err) = MinecraftSkinService.ValidateSkinPng(fallbackBytes);
        if (!valid) throw new InvalidDataException(err ?? L10n.T("acc_skin_invalid_file"));
        return (fallbackBytes, "classic");
    }

    public static void OpenFolder() => FolderOpener.EnsureAndOpen(SkinsDir);
}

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
    private static readonly HttpClient Http = new(NetworkUrlSafety.CreateSafeSocketsHttpHandler(
        pooledConnectionLifetime: TimeSpan.FromMinutes(2)))
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    public static string SkinsDir => Path.Combine(ZenithPaths.AppDataDir, "skins");
    private static string IndexPath => Path.Combine(SkinsDir, "index.json");

    public static List<SavedSkinEntry> LoadAll()
    {
        lock (Gate)
        {
            var (entries, _) = LoadAllInternal();
            return entries.Where(e => TryGetSkinFilePath(e, out var path) && File.Exists(path)).ToList();
        }
    }

    private static (List<SavedSkinEntry> Entries, bool ReadFailed) LoadAllInternal()
    {
        if (!File.Exists(IndexPath))
            return (new List<SavedSkinEntry>(), false);

        try
        {
            var list = JsonSerializer.Deserialize(File.ReadAllText(IndexPath), Models.LauncherJsonContext.Default.ListSavedSkinEntry);
            if (list == null)
                throw new JsonException("Skin library index deserialized to null.");

            return (list.Where(e => e != null && TryGetSkinFilePath(e, out _)).ToList(), false);
        }
        catch (JsonException ex)
        {
            LauncherLog.Warn($"[SkinLibrary] Corrupt index.json; backing up and blocking writes: {ex.Message}");
            TryBackupCorruptIndex();
            return (new List<SavedSkinEntry>(), true);
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[SkinLibrary] Failed loading index: {ex.Message}");
            return (new List<SavedSkinEntry>(), true);
        }
    }

    private static void TryBackupCorruptIndex()
    {
        try
        {
            if (!File.Exists(IndexPath)) return;
            var bakPath = $"{IndexPath}.{DateTime.UtcNow:yyyyMMddHHmmssfff}.bak";
            if (File.Exists(bakPath))
                bakPath = $"{IndexPath}.{Guid.NewGuid():N}.bak";
            File.Copy(IndexPath, bakPath, overwrite: false);
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[SkinLibrary] Failed backing up corrupt index.json: {ex.Message}");
        }
    }

    private static void SaveAll(List<SavedSkinEntry> entries)
    {
        Directory.CreateDirectory(SkinsDir);
        var json = JsonSerializer.Serialize(entries, Models.LauncherJsonContext.Default.ListSavedSkinEntry);
        AtomicFileWriter.WriteAllText(IndexPath, json);
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    private static bool TryGetSkinFilePath(SavedSkinEntry? entry, out string path)
    {
        path = string.Empty;
        if (entry == null || !WindowsPathSafety.IsSinglePathSegment(entry.FileName))
            return false;

        if (Directory.Exists(SkinsDir) && IsReparsePoint(SkinsDir))
            return false;

        var candidate = Path.Combine(SkinsDir, entry.FileName);
        if (!WindowsPathSafety.IsDirectChildOf(candidate, SkinsDir))
            return false;

        if (File.Exists(candidate) && IsReparsePoint(candidate))
            return false;

        path = candidate;
        return true;
    }

    public static string GetSkinFilePath(SavedSkinEntry entry)
    {
        if (!TryGetSkinFilePath(entry, out var path))
            throw new InvalidDataException("Invalid skin file path.");
        return path;
    }

    public static byte[]? ReadBytes(SavedSkinEntry entry)
    {
        if (!TryGetSkinFilePath(entry, out var path))
            return null;
        try
        {
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[SkinLibrary] Failed reading skin file '{path}': {ex.Message}");
            return null;
        }
    }

    public static SavedSkinEntry AddFromBytes(byte[] pngBytes, string name, string variant)
    {
        var (valid, error) = MinecraftSkinService.ValidateSkinPng(pngBytes);
        if (!valid)
            throw new InvalidDataException(error ?? "Invalid PNG skin.");

        lock (Gate)
        {
            var (entries, readFailed) = LoadAllInternal();
            if (readFailed)
                throw new IOException("Skin library index could not be read; refusing to overwrite index.json.");

            Directory.CreateDirectory(SkinsDir);
            if (IsReparsePoint(SkinsDir))
                throw new IOException("Skins directory cannot be a symlink or reparse point.");
            var id = Guid.NewGuid().ToString("N");
            var cleanName = string.IsNullOrWhiteSpace(name) ? "Skin" : name.Trim();
            var fileName = $"{id}.png";
            var skinPath = Path.Combine(SkinsDir, fileName);
            var tempSkinPath = $"{skinPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(tempSkinPath, pngBytes);
                FileRetry.MoveFile(tempSkinPath, skinPath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tempSkinPath)) File.Delete(tempSkinPath); }
                catch (Exception cleanup) { LauncherLog.Warn($"[SkinLibrary] Temp cleanup failed: {cleanup.Message}"); }
                throw;
            }

            var entry = new SavedSkinEntry
            {
                Id = id,
                Name = cleanName,
                Variant = string.Equals(variant, "slim", StringComparison.OrdinalIgnoreCase) ? "slim" : "classic",
                FileName = fileName
            };
            entries.Insert(0, entry);
            try
            {
                SaveAll(entries);
            }
            catch
            {
                try { if (File.Exists(skinPath)) File.Delete(skinPath); }
                catch (Exception cleanup) { LauncherLog.Warn($"[SkinLibrary] Orphan skin cleanup failed: {cleanup.Message}"); }
                throw;
            }
            return entry;
        }
    }

    public static void Delete(string id)
    {
        lock (Gate)
        {
            var (entries, readFailed) = LoadAllInternal();
            if (readFailed)
            {
                LauncherLog.Error("[SkinLibrary] Refusing to delete skin because index.json could not be read.");
                return;
            }
            var target = entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.Ordinal));
            if (target == null) return;
            entries.Remove(target);
            SaveAll(entries);
            if (!TryGetSkinFilePath(target, out var path))
                return;
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"[SkinLibrary] Failed deleting skin file '{path}': {ex.Message}");
            }
        }
    }

    internal const int MaxAssetDownloadBytes = 256 * 1024;
    private const int MaxSkinDownloadBytes = 64 * 1024;
    private const int MaxJsonResponseBytes = 128 * 1024;

    internal static bool TryNormalizeSkinTextureUrl(string? rawUrl, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(rawUrl))
            return false;
        var candidate = rawUrl.Trim();
        if (Uri.TryCreate(candidate, UriKind.Absolute, out var parsed) &&
            string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(parsed.Host, "textures.minecraft.net", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrEmpty(parsed.UserInfo))
        {
            var builder = new UriBuilder(parsed) { Scheme = Uri.UriSchemeHttps, Port = -1 };
            candidate = builder.Uri.AbsoluteUri;
        }
        return NetworkUrlSafety.IsSafePublicHttpsUrl(candidate, out uri);
    }

    internal static async Task<byte[]> ReadBoundedBytesAsync(HttpClient client, Uri uri, int maxBytes, CancellationToken ct)
    {
        using var resp = await NetworkUrlSafety.SendWithHttpsRedirectsAsync(
            client, uri, allowLoopback: false, NetworkUrlSafety.DefaultMaxRedirects,
            HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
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

    internal static async Task<string> ReadBoundedStringAsync(HttpClient client, Uri uri, int maxBytes, CancellationToken ct)
    {
        var bytes = await ReadBoundedBytesAsync(client, uri, maxBytes, ct).ConfigureAwait(false);
        return Encoding.UTF8.GetString(bytes);
    }

    public static async Task<byte[]> DownloadFromUrlAsync(string url, CancellationToken ct = default)
    {
        if (!NetworkUrlSafety.IsSafePublicHttpsUrl(url, out var uri) || uri == null)
        {
            throw new InvalidOperationException(L10n.T("imp_url_invalid"));
        }

        var bytes = await ReadBoundedBytesAsync(Http, uri, MaxSkinDownloadBytes, ct).ConfigureAwait(false);
        var (valid, err) = MinecraftSkinService.ValidateSkinPng(bytes);
        if (!valid) throw new InvalidDataException(err ?? L10n.T("acc_skin_invalid_file"));
        return bytes;
    }

    public static Task<(byte[] Bytes, string Variant)> FetchByUsernameAsync(string username, CancellationToken ct = default) =>
        FetchByUsernameAsync(username, preferElyBy: false, ct);

    public static async Task<(byte[] Bytes, string Variant)> FetchByUsernameAsync(string username, bool preferElyBy, CancellationToken ct = default)
    {
        var clean = (username ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(clean))
            throw new InvalidOperationException(L10n.T("acc_skin_invalid_file"));

        var escaped = Uri.EscapeDataString(clean);

        // 0. For Ely.by accounts, query Ely.by's skin system before falling back.
        if (preferElyBy)
        {
            try
            {
                var texUri = new Uri($"https://skinsystem.ely.by/textures/{escaped}");
                var texJson = await ReadBoundedStringAsync(Http, texUri, MaxJsonResponseBytes, ct).ConfigureAwait(false);
                using var texDoc = JsonDocument.Parse(texJson);
                if (texDoc.RootElement.TryGetProperty("SKIN", out var elySkin) &&
                    elySkin.ValueKind == JsonValueKind.Object &&
                    elySkin.TryGetProperty("url", out var elyUrlEl) &&
                    elyUrlEl.ValueKind == JsonValueKind.String)
                {
                    var elyVariant = elySkin.TryGetProperty("metadata", out var elyMeta) &&
                                     elyMeta.ValueKind == JsonValueKind.Object &&
                                     elyMeta.TryGetProperty("model", out var elyModel) &&
                                     string.Equals(elyModel.GetString(), "slim", StringComparison.OrdinalIgnoreCase)
                        ? "slim" : "classic";
                    if (NetworkUrlSafety.IsSafePublicHttpsUrl(elyUrlEl.GetString(), out var elySkinUri) && elySkinUri != null)
                    {
                        var elyBytes = await ReadBoundedBytesAsync(Http, elySkinUri, MaxSkinDownloadBytes, ct).ConfigureAwait(false);
                        if (MinecraftSkinService.ValidateSkinPng(elyBytes).Valid)
                            return (elyBytes, elyVariant);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { LauncherLog.Warn($"[SkinLibrary] Ely.by textures lookup failed for '{clean}': {ex.Message}"); }

            try
            {
                var directElyUri = new Uri($"https://skinsystem.ely.by/skins/{escaped}.png");
                var elyBytes = await ReadBoundedBytesAsync(Http, directElyUri, MaxSkinDownloadBytes, ct).ConfigureAwait(false);
                if (MinecraftSkinService.ValidateSkinPng(elyBytes).Valid)
                    return (elyBytes, "classic");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { LauncherLog.Warn($"[SkinLibrary] Ely.by direct skin lookup failed for '{clean}': {ex.Message}"); }
        }

        // 1. Try official Mojang profile -> sessionserver texture URL + model variant.
        try
        {
            var uuidUri = new Uri($"https://api.mojang.com/users/profiles/minecraft/{escaped}");
            var uuidJson = await ReadBoundedStringAsync(Http, uuidUri, MaxJsonResponseBytes, ct).ConfigureAwait(false);
            using var uuidDoc = JsonDocument.Parse(uuidJson);
            var uuid = uuidDoc.RootElement.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
            if (!string.IsNullOrWhiteSpace(uuid))
            {
                var profUri = new Uri($"https://sessionserver.mojang.com/session/minecraft/profile/{Uri.EscapeDataString(uuid)}");
                var profJson = await ReadBoundedStringAsync(Http, profUri, MaxJsonResponseBytes, ct).ConfigureAwait(false);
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
                            if (TryNormalizeSkinTextureUrl(skinUrl, out var skinUri) && skinUri != null)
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
        var fallbackUri = new Uri($"https://mc-heads.net/skin/{escaped}");
        var fallbackBytes = await ReadBoundedBytesAsync(Http, fallbackUri, MaxSkinDownloadBytes, ct).ConfigureAwait(false);
        var (valid, err) = MinecraftSkinService.ValidateSkinPng(fallbackBytes);
        if (!valid) throw new InvalidDataException(err ?? L10n.T("acc_skin_invalid_file"));
        return (fallbackBytes, "classic");
    }

    public static void OpenFolder() => FolderOpener.EnsureAndOpen(SkinsDir);
}

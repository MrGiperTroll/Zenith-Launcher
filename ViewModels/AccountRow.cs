using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using ZenithLauncher.Controls;
using ZenithLauncher.Models;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

public partial class AccountRow : ObservableObject, IDisposable
{
    public static void ClearMemoryCache() => MemoryCache.Clear();

    public static void InvalidateCache(string username)
    {
        if (string.IsNullOrWhiteSpace(username)) return;
        foreach (var type in Enum.GetValues<AccountType>())
            InvalidateCache(type, username);
        TryDeleteFile(LegacyDiskPath(username));
    }

    public static void InvalidateCache(AccountType type, string username)
    {
        if (string.IsNullOrWhiteSpace(username)) return;
        MemoryCache.Remove(CacheKey(type, username));
        TryDeleteFile(DiskPath(type, username));
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    private static readonly HttpClient Http = new(NetworkUrlSafety.CreateSafeSocketsHttpHandler(
        pooledConnectionLifetime: TimeSpan.FromMinutes(2)))
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    // Bounded process-wide skin-head cache keyed by "<AccountType>:<username>" -> raw PNG bytes.
    private static readonly ZenithLauncher.Common.Utils.LruCache<string, byte[]> MemoryCache =
        new(32, comparer: StringComparer.OrdinalIgnoreCase);

    private readonly object _loadGate = new();
    private CancellationTokenSource? _loadCts;
    private bool _loadRunning;
    private volatile bool _disposed;

    private static string DiskCacheDir => Path.Combine(ZenithPaths.AppDataDir, "avatars");

    internal static string CacheKey(AccountType type, string username) => $"{type}:{username}";

    public AccountModel Model { get; }

    public string Username => Model.Username;

    public string TypeDisplay => Model.Type switch
    {
        AccountType.Microsoft => "Microsoft",
        AccountType.ElyBy => "Ely.by",
        _ => "Offline"
    };

    public string Initial => string.IsNullOrWhiteSpace(Username) ? "?" : Username[..1].ToUpperInvariant();

    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private bool _isDragging;
    [ObservableProperty] private Bitmap? _headImage;

    public bool HasHead => HeadImage != null;

    public AccountRow(AccountModel model)
    {
        Model = model;
        // Restore from cache synchronously so the avatar is visible the moment
        // the row appears — no placeholder flash, no network wait.
        if (!string.IsNullOrWhiteSpace(Username) && TryGetCachedBytes(Model.Type, Username, out var cached))
        {
            try
            {
                using var ms = new MemoryStream(cached);
                _headImage = Bitmap.DecodeToWidth(ms, 64, BitmapInterpolationMode.MediumQuality);
            }
            catch
            {
                // Corrupted cache entry - drop memory and disk copies and fall back to placeholder.
                InvalidateCache(Model.Type, Username);
            }
        }
    }

    partial void OnHeadImageChanged(Bitmap? value) => OnPropertyChanged(nameof(HasHead));

    /// <summary>Loads the Minecraft skin head (32px face) for this account.
    /// Uses the type-scoped memory/disk caches first; queries Ely.by for Ely.by accounts
    /// and falls back across multiple avatar sources on misses or transient errors.</summary>
    public async Task LoadHeadAsync()
    {
        if (_disposed || string.IsNullOrWhiteSpace(Username)) return;
        var key = CacheKey(Model.Type, Username);
        if (HeadImage != null && MemoryCache.TryGet(key, out _)) return;
        if (MemoryCache.TryGet(key, out var mem) && MinecraftSkinLibrary.IsPngBytes(mem))
        {
            SetFromBytes(mem);
            return;
        }

        CancellationTokenSource cts;
        lock (_loadGate)
        {
            if (_disposed || _loadRunning) return;
            _loadRunning = true;
            cts = new CancellationTokenSource();
            _loadCts = cts;
        }

        try
        {
            var bytes = await FetchHeadAvatarBytesAsync(
                Model.Type, Username, Http, cts.Token, RenderHeadOnUiThreadAsync).ConfigureAwait(false);
            if (_disposed || cts.IsCancellationRequested || bytes == null || !MinecraftSkinLibrary.IsPngBytes(bytes))
                return;

            MemoryCache.Set(key, bytes);
            WriteCachedBytes(Model.Type, Username, bytes);
            SetFromBytes(bytes);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested || _disposed) { }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Avatars] Failed loading head for '{Username}' ({Model.Type}): {ex.Message}");
        }
        finally
        {
            lock (_loadGate)
            {
                _loadRunning = false;
                if (ReferenceEquals(_loadCts, cts))
                    _loadCts = null;
            }
            cts.Dispose();
        }
    }

    private static async Task<byte[]?> RenderHeadOnUiThreadAsync(byte[] skinBytes)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return MinecraftSkin3DControl.RenderHeadAvatarPng(skinBytes);
        return await Dispatcher.UIThread.InvokeAsync(() => MinecraftSkin3DControl.RenderHeadAvatarPng(skinBytes));
    }

    internal static async Task<byte[]?> FetchHeadAvatarBytesAsync(
        AccountType type,
        string username,
        HttpClient http,
        CancellationToken ct,
        Func<byte[], Task<byte[]?>>? renderHeadAsync = null)
    {
        var clean = (username ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(clean))
            return null;

        var render = renderHeadAsync ?? (static b => Task.FromResult(MinecraftSkin3DControl.RenderHeadAvatarPng(b)));

        if (type == AccountType.ElyBy)
        {
            var elySkin = await MinecraftSkinLibrary.TryFetchElyBySkinAsync(clean, http, ct).ConfigureAwait(false);
            if (elySkin.HasValue)
            {
                var head = await render(elySkin.Value.Bytes).ConfigureAwait(false);
                if (MinecraftSkinLibrary.IsPngBytes(head))
                    return head;
            }
        }

        var escaped = Uri.EscapeDataString(clean);
        foreach (var url in new[]
        {
            $"https://mc-heads.net/avatar/{escaped}/32",
            $"https://minotar.net/helm/{escaped}/32.png"
        })
        {
            try
            {
                if (!NetworkUrlSafety.IsSafePublicHttpsUrl(url, out var avatarUri) || avatarUri == null)
                    continue;
                var (_, bytes) = await MinecraftSkinLibrary.TryReadBoundedBytesAsync(
                    http, avatarUri, MinecraftSkinLibrary.MaxAssetDownloadBytes, ct, MinecraftSkinLibrary.NormalizeSkinRedirectUri).ConfigureAwait(false);
                if (MinecraftSkinLibrary.IsPngBytes(bytes))
                    return bytes;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                LauncherLog.Warn($"[Avatars] Avatar source '{url}' failed for '{clean}': {ex.Message}");
            }
        }

        var mojangSkin = await MinecraftSkinLibrary.TryFetchMojangSkinAsync(clean, http, ct).ConfigureAwait(false);
        if (mojangSkin.HasValue)
        {
            var head = await render(mojangSkin.Value.Bytes).ConfigureAwait(false);
            if (MinecraftSkinLibrary.IsPngBytes(head))
                return head;
        }

        return null;
    }

    private void SetFromBytes(byte[] bytes)
    {
        if (_disposed) return;
        _ = Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_disposed) return;
            try
            {
                using var ms = new MemoryStream(bytes);
                var next = Bitmap.DecodeToWidth(ms, 64, BitmapInterpolationMode.MediumQuality);
                var old = HeadImage;
                HeadImage = next;
                try { old?.Dispose(); } catch { }
            }
            catch { }
        });
    }

    private static bool TryGetCachedBytes(AccountType type, string username, out byte[] bytes)
    {
        var key = CacheKey(type, username);
        if (MemoryCache.TryGet(key, out bytes!) && MinecraftSkinLibrary.IsPngBytes(bytes))
            return true;
        MemoryCache.Remove(key);
        try
        {
            var path = DiskPath(type, username);
            if (File.Exists(path))
            {
                bytes = File.ReadAllBytes(path);
                if (MinecraftSkinLibrary.IsPngBytes(bytes))
                {
                    MemoryCache.Set(key, bytes);
                    return true;
                }
                TryDeleteFile(path);
            }
        }
        catch { }
        bytes = [];
        return false;
    }

    private static void WriteCachedBytes(AccountType type, string username, byte[] bytes)
    {
        string? tmp = null;
        try
        {
            Directory.CreateDirectory(DiskCacheDir);
            var path = DiskPath(type, username);
            tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(tmp, bytes);
            FileRetry.MoveFile(tmp, path, overwrite: true);
        }
        catch
        {
            if (tmp != null) TryDeleteFile(tmp);
        }
    }

    internal static string DiskPath(AccountType type, string username) =>
        Path.Combine(DiskCacheDir, $"{type.ToString().ToLowerInvariant()}_{SanitizedFileStem(username)}.png");

    private static string LegacyDiskPath(string username) =>
        Path.Combine(DiskCacheDir, $"{SanitizedFileStem(username)}.png");

    private static string SanitizedFileStem(string username)
    {
        var sb = new StringBuilder();
        foreach (var c in username)
            sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(username));
        return $"{sb}_{Convert.ToHexString(hash)[..8].ToLowerInvariant()}";
    }

    public void Dispose()
    {
        _disposed = true;
        CancellationTokenSource? cts;
        lock (_loadGate)
        {
            cts = _loadCts;
        }
        if (cts != null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        try
        {
            var old = HeadImage;
            HeadImage = null;
            old?.Dispose();
        }
        catch { }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services.Plugins;

public sealed record AiCrashModEntry(string? Id, string? Name, string? Version, bool Enabled = true);

public sealed record AiCrashDiagnosisRequest(
    string? Locale,
    string? MinecraftVersion,
    string? Loader,
    string? LoaderVersion,
    int? JavaMajor,
    int? RamMb,
    int? ExitCode,
    string? SignalName,
    string? CrashSummary,
    string? LogTail,
    IReadOnlyList<AiCrashModEntry>? Mods);

public sealed record AiCrashAction(
    string Type,
    string? ModId,
    string? VersionRange,
    string? Loader,
    string? MinVersion,
    int? JavaMajor,
    int? RamMb,
    string? Label,
    string? Reason);

public sealed record AiCrashDiagnosisPayload(
    string Summary,
    string Confidence,
    IReadOnlyList<AiCrashAction> Actions);

public sealed record AiCrashDiagnosisResult(
    bool Available,
    bool Success,
    AiCrashDiagnosisPayload? Diagnosis,
    string? Error = null);

/// <summary>
/// Client-side proxy client for AI Crash Doctor. Performs local PII/branding sanitization,
/// caches worker /ai/status availability for 5 minutes, enforces strict timeouts, and
/// validates returned AI actions against a strict client whitelist.
/// </summary>
public sealed partial class AiCrashDoctorService : IDisposable
{
    public const string DefaultWorkerBaseUrl = "https://cf-curseforge-proxy.elijahsydorenko.workers.dev";
    public const int MaxLogTailBytes = 8192;
    public const int MaxRequestBytes = 64 * 1024;
    public const int MaxResponseBytes = 64 * 1024;
    public const int MaxModEntries = 400;
    public const int MaxActionCount = 6;

    private static readonly TimeSpan DefaultStatusCacheDuration = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DefaultNegativeStatusCacheDuration = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DefaultStatusTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DefaultDiagnoseTimeout = TimeSpan.FromSeconds(75);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly HashSet<string> SupportedLocales = new(StringComparer.OrdinalIgnoreCase)
    {
        "en", "ru", "uk", "tr", "de", "fr"
    };

    private static readonly HashSet<string> AllowedActionTypes = new(StringComparer.Ordinal)
    {
        "install_mod", "update_mod", "disable_mod", "update_loader", "change_java", "change_ram"
    };

    private static readonly HashSet<string> AllowedLoaders = new(StringComparer.Ordinal)
    {
        "vanilla", "fabric", "forge", "neoforge", "quilt"
    };

    /// <summary>
    /// Set by headless test harness initialization so unit tests running without an explicit mock
    /// handler do not perform real network calls against the production worker.
    /// </summary>
    internal static bool DisableDefaultNetworkForTests { get; set; }

    private static readonly HttpClient SharedHttp = CreateSharedHttpClient();

    private static HttpClient CreateSharedHttpClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Minecraft-Crash-Helper/1.0");
        return client;
    }

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly string _baseUrl;
    private readonly TimeSpan _statusCacheDuration;
    private readonly TimeSpan _statusTimeout;
    private readonly TimeSpan _diagnoseTimeout;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly bool _usesDefaultProductionNetwork;
    private readonly SemaphoreSlim _statusGate = new(1, 1);
    private readonly object _cacheLock = new();
    private bool? _cachedAvailable;
    private DateTimeOffset _cachedAtUtc;
    private bool _disposed;
    private int _pendingConsentState; // 0 = none, 1 = disabled, 2 = enabled
    private long _consentVersion;

    internal Func<bool>? IsConsentAsked { get; set; }
    internal Func<bool>? IsConsentEnabled { get; set; }
    internal Action<bool>? SaveConsentDecision { get; set; }

    internal long ConsentVersion => Interlocked.Read(ref _consentVersion);

    public (bool Asked, bool Enabled) GetConsentState()
    {
        if (IsConsentAsked == null && IsConsentEnabled == null)
            return (false, false);
        int pending = Volatile.Read(ref _pendingConsentState);
        if (pending != 0)
            return (true, pending == 2);
        return (IsConsentAsked?.Invoke() ?? false, IsConsentEnabled?.Invoke() ?? false);
    }

    public void SetConsent(bool enabled)
    {
        Interlocked.Increment(ref _consentVersion);
        Volatile.Write(ref _pendingConsentState, enabled ? 2 : 1);
        SaveConsentDecision?.Invoke(enabled);
        InvalidateStatusCache();
    }

    internal void ClearPendingConsent(long expectedVersion)
    {
        if (Interlocked.Read(ref _consentVersion) == expectedVersion)
            Volatile.Write(ref _pendingConsentState, 0);
    }

    internal void NotifySettingsConsentChanged()
    {
        Interlocked.Increment(ref _consentVersion);
        Volatile.Write(ref _pendingConsentState, 0);
        InvalidateStatusCache();
    }

    public AiCrashDoctorService()
        : this(handler: null, baseUrl: null)
    {
    }

    internal AiCrashDoctorService(
        HttpMessageHandler? handler = null,
        string? baseUrl = null,
        TimeSpan? statusCacheDuration = null,
        TimeSpan? requestTimeout = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _usesDefaultProductionNetwork = handler == null && string.IsNullOrWhiteSpace(baseUrl);
        _baseUrl = (string.IsNullOrWhiteSpace(baseUrl) ? DefaultWorkerBaseUrl : baseUrl.Trim()).TrimEnd('/');
        _statusCacheDuration = statusCacheDuration ?? DefaultStatusCacheDuration;
        _statusTimeout = requestTimeout ?? DefaultStatusTimeout;
        _diagnoseTimeout = requestTimeout ?? DefaultDiagnoseTimeout;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);

        if (handler != null)
        {
            _httpClient = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            _httpClient.DefaultRequestHeaders.UserAgent.Clear();
            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Minecraft-Crash-Helper/1.0");
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = SharedHttp;
            _ownsHttpClient = false;
        }
    }

    /// <summary>
    /// Returns the cached AI availability if still within the 5-minute TTL, otherwise null.
    /// </summary>
    public bool? GetCachedAvailable()
    {
        if (_usesDefaultProductionNetwork && DisableDefaultNetworkForTests)
            return false;

        lock (_cacheLock)
        {
            if (!_cachedAvailable.HasValue)
                return null;
            var ttl = _cachedAvailable.Value
                ? _statusCacheDuration
                : (_statusCacheDuration < DefaultNegativeStatusCacheDuration
                    ? _statusCacheDuration
                    : DefaultNegativeStatusCacheDuration);
            if (_utcNow() - _cachedAtUtc >= ttl)
                return null;
            return _cachedAvailable.Value;
        }
    }

    public void InvalidateStatusCache()
    {
        lock (_cacheLock)
        {
            _cachedAvailable = null;
            _cachedAtUtc = default;
        }
    }

    public async Task<bool> CheckStatusAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (_disposed)
            return false;
        if (_usesDefaultProductionNetwork && DisableDefaultNetworkForTests)
            return false;
        if (!GetConsentState().Enabled)
            return false;

        if (!forceRefresh)
        {
            var cached = GetCachedAvailable();
            if (cached.HasValue)
                return cached.Value;
        }

        await _statusGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!forceRefresh)
            {
                var cached = GetCachedAvailable();
                if (cached.HasValue)
                    return cached.Value;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_statusTimeout);

            using var req = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/ai/status");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                SetCachedStatus(false);
                return false;
            }

            var json = await ReadBoundedStringAsync(resp.Content, MaxResponseBytes, timeoutCts.Token).ConfigureAwait(false);
            if (json == null)
            {
                LauncherLog.Warn("[AiCrashDoctor] Status response exceeded maximum allowed size.");
                SetCachedStatus(false);
                return false;
            }
            bool available = ParseStatusAvailable(json);
            SetCachedStatus(available);
            return available;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[AiCrashDoctor] Status probe failed: {ex.Message}");
            SetCachedStatus(false);
            return false;
        }
        finally
        {
            _statusGate.Release();
        }
    }

    public async Task<AiCrashDiagnosisResult> DiagnoseAsync(AiCrashDiagnosisRequest request, CancellationToken ct = default)
    {
        if (_disposed || request == null)
            return new AiCrashDiagnosisResult(false, false, null, "unavailable");

        if (_usesDefaultProductionNetwork && DisableDefaultNetworkForTests)
            return new AiCrashDiagnosisResult(false, false, null, "disabled_in_tests");
        if (!GetConsentState().Enabled)
            return new AiCrashDiagnosisResult(false, false, null, "consent_required");

        var cached = GetCachedAvailable();
        if (cached == false)
            return new AiCrashDiagnosisResult(false, false, null, "ai_unavailable");

        var sanitizedPayload = SanitizeRequestPayload(request);
        if (string.IsNullOrWhiteSpace(sanitizedPayload.LogTail)
            && string.IsNullOrWhiteSpace(sanitizedPayload.CrashSummary)
            && !sanitizedPayload.ExitCode.HasValue)
        {
            return new AiCrashDiagnosisResult(cached ?? true, false, null, "missing_input");
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_diagnoseTimeout);

            var serialized = SerializePayloadWithinLimit(sanitizedPayload, MaxRequestBytes);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/ai/diagnose")
            {
                Content = new StringContent(serialized, Encoding.UTF8, "application/json")
            };
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            if (resp.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                SetCachedStatus(false);
                return new AiCrashDiagnosisResult(false, false, null, "service_unavailable");
            }

            if ((int)resp.StatusCode == 429)
            {
                return new AiCrashDiagnosisResult(cached ?? true, false, null, "rate_limited");
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new AiCrashDiagnosisResult(cached ?? true, false, null, $"http_{(int)resp.StatusCode}");
            }

            var body = await ReadBoundedStringAsync(resp.Content, MaxResponseBytes, timeoutCts.Token).ConfigureAwait(false);
            if (body == null)
            {
                LauncherLog.Warn("[AiCrashDoctor] AI diagnosis response exceeded maximum allowed size.");
                return new AiCrashDiagnosisResult(cached ?? true, false, null, "response_too_large");
            }
            var diagnosis = ParseDiagnosisResponse(body);
            if (diagnosis == null)
            {
                return new AiCrashDiagnosisResult(cached ?? true, false, null, "invalid_response");
            }

            SetCachedStatus(true);
            return new AiCrashDiagnosisResult(true, true, diagnosis);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            LauncherLog.Warn("[AiCrashDoctor] AI diagnosis request timed out.");
            return new AiCrashDiagnosisResult(cached ?? true, false, null, "timeout");
        }
        catch (HttpRequestException ex)
        {
            LauncherLog.Warn($"[AiCrashDoctor] AI diagnosis network failure: {ex.Message}");
            SetCachedStatus(false);
            return new AiCrashDiagnosisResult(false, false, null, "network_error");
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[AiCrashDoctor] Unexpected AI diagnosis error: {ex.Message}");
            return new AiCrashDiagnosisResult(cached ?? true, false, null, "error");
        }
    }

    internal static string SerializePayloadWithinLimit(SanitizedDiagnosePayload payload, int maxBytes = MaxRequestBytes)
    {
        var current = payload;
        var json = JsonSerializer.Serialize(current, JsonOptions);
        if (Encoding.UTF8.GetByteCount(json) <= maxBytes)
            return json;

        // First trim logTail progressively down to empty.
        var tail = current.LogTail ?? string.Empty;
        while (tail.Length > 0 && Encoding.UTF8.GetByteCount(json) > maxBytes)
        {
            var excess = Encoding.UTF8.GetByteCount(json) - maxBytes;
            var targetTailBytes = Math.Max(0, Encoding.UTF8.GetByteCount(tail) - Math.Max(excess, 256));
            tail = TrimToUtf8TailBytes(tail, targetTailBytes);
            current = current with { LogTail = tail };
            json = JsonSerializer.Serialize(current, JsonOptions);
        }

        // Next trim trailing mods entries if payload is still over the byte limit.
        if (Encoding.UTF8.GetByteCount(json) > maxBytes && current.Mods.Count > 0)
        {
            var mods = new List<SanitizedModEntry>(current.Mods);
            while (mods.Count > 0 && Encoding.UTF8.GetByteCount(json) > maxBytes)
            {
                int removeCount = Math.Min(mods.Count, Math.Max(1, mods.Count / 4));
                mods.RemoveRange(mods.Count - removeCount, removeCount);
                current = current with { Mods = mods };
                json = JsonSerializer.Serialize(current, JsonOptions);
            }
        }

        // Final safeguard: trim crashSummary if somehow still above the cap.
        if (Encoding.UTF8.GetByteCount(json) > maxBytes && !string.IsNullOrEmpty(current.CrashSummary))
        {
            var summary = current.CrashSummary;
            while (summary.Length > 0 && Encoding.UTF8.GetByteCount(json) > maxBytes)
            {
                summary = summary.Length <= 64 ? string.Empty : summary[..Math.Max(0, summary.Length / 2)];
                current = current with { CrashSummary = string.IsNullOrEmpty(summary) ? null : summary };
                json = JsonSerializer.Serialize(current, JsonOptions);
            }
        }

        return json;
    }

    internal static SanitizedDiagnosePayload SanitizeRequestPayload(AiCrashDiagnosisRequest request)
    {
        string locale = NormalizeLocale(request.Locale);
        string? mcVersion = ClipOptional(SanitizeLogText(request.MinecraftVersion), 32);
        string? loader = ClipOptional(SanitizeLogText(request.Loader)?.ToLowerInvariant(), 24);
        string? loaderVersion = ClipOptional(SanitizeLogText(request.LoaderVersion), 48);
        string? signal = ClipOptional(SanitizeLogText(request.SignalName), 48);
        string? summary = ClipOptional(SanitizeLogText(request.CrashSummary), 1024, allowNewlines: true);

        string scrubbedTail = SanitizeLogText(request.LogTail);
        string tail = TrimToUtf8TailBytes(scrubbedTail, MaxLogTailBytes);

        var mods = new List<SanitizedModEntry>();
        if (request.Mods != null)
        {
            int limit = Math.Min(request.Mods.Count, MaxModEntries);
            for (int i = 0; i < limit; i++)
            {
                var mod = request.Mods[i];
                if (mod == null)
                    continue;
                string? id = ClipOptional(SanitizeLogText(mod.Id), 80);
                string? name = ClipOptional(SanitizeLogText(mod.Name), 96);
                string? version = ClipOptional(SanitizeLogText(mod.Version), 48);
                if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(name))
                    continue;
                mods.Add(new SanitizedModEntry(id, name, version, mod.Enabled));
            }
        }

        return new SanitizedDiagnosePayload(
            locale,
            mcVersion,
            loader,
            loaderVersion,
            request.JavaMajor is >= 1 and <= 99 ? request.JavaMajor : null,
            request.RamMb is >= 128 and <= 131072 ? request.RamMb : null,
            request.ExitCode,
            signal,
            summary,
            tail,
            mods);
    }

    public static string SanitizeLogText(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        string output = raw;
        output = WindowsUsersPathWithSpacesRegex().Replace(output, m => $"{m.Groups[1].Value}{m.Groups[2].Value}Users{m.Groups[2].Value}Player");
        output = WindowsUsersPathRegex().Replace(output, m => $"{m.Groups[1].Value}{m.Groups[2].Value}Users{m.Groups[2].Value}Player");
        output = MacUsersPathRegex().Replace(output, "$1Player");
        output = LinuxHomePathRegex().Replace(output, "$1player");
        output = UncPathRegex().Replace(output, "[REDACTED_UNC]");
        output = UrlBasicAuthRegex().Replace(output, "$1[REDACTED]@");
        output = CliSecretFlagRegex().Replace(output, "$1[REDACTED]");
        output = SecretKeyValueRegex().Replace(output, "$1$2[REDACTED]");
        output = AuthorizationHeaderRegex().Replace(output, "$1[REDACTED]");
        output = BearerTokenRegex().Replace(output, "$1[REDACTED]");
        output = JwtRegex().Replace(output, "[REDACTED_JWT]");
        output = EmailRegex().Replace(output, "[REDACTED_EMAIL]");
        output = Ipv6Regex().Replace(output, "[REDACTED_IP]");
        output = Ipv4Regex().Replace(output, "[REDACTED_IP]");
        output = LauncherBrandRegex().Replace(output, "Minecraft Launcher");
        output = LauncherDataDirRegex().Replace(output, "$1.minecraft");
        return output;
    }

    public static AiCrashDiagnosisPayload? ParseDiagnosisResponse(string? jsonText)
    {
        if (string.IsNullOrWhiteSpace(jsonText))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            if (!root.TryGetProperty("summary", out var summaryEl) || summaryEl.ValueKind != JsonValueKind.String)
                return null;

            string summary = ClipRequired(summaryEl.GetString(), 1500, allowNewlines: true);
            if (string.IsNullOrEmpty(summary))
                return null;

            string confidence = "medium";
            if (root.TryGetProperty("confidence", out var confEl) && confEl.ValueKind == JsonValueKind.String)
            {
                string? rawConf = confEl.GetString()?.Trim().ToLowerInvariant();
                if (rawConf is "high" or "medium" or "low")
                    confidence = rawConf;
            }

            var actions = new List<AiCrashAction>();
            if (root.TryGetProperty("actions", out var actionsEl) && actionsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in actionsEl.EnumerateArray())
                {
                    var validated = ValidateAction(item);
                    if (validated != null)
                    {
                        actions.Add(validated);
                        if (actions.Count >= MaxActionCount)
                            break;
                    }
                }
            }

            return new AiCrashDiagnosisPayload(summary, confidence, actions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static AiCrashAction? ValidateAction(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return null;
        if (!item.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String)
            return null;

        string type = typeEl.GetString()?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!AllowedActionTypes.Contains(type))
            return null;

        string? label = TryGetClippedString(item, "label", 80);
        string? reason = TryGetClippedString(item, "reason", 220);

        switch (type)
        {
            case "install_mod":
            case "update_mod":
            case "disable_mod":
            {
                string? modId = TryGetClippedString(item, "modId", 128);
                if (!IsSafeModId(modId))
                    return null;
                string? versionRange = type == "disable_mod" ? null : TryGetSafeVersionString(item, "versionRange", 64);
                return new AiCrashAction(type, modId, versionRange, null, null, null, null, label, reason);
            }
            case "update_loader":
            {
                string? loader = TryGetClippedString(item, "loader", 24)?.ToLowerInvariant();
                if (!string.IsNullOrEmpty(loader) && (!AllowedLoaders.Contains(loader) || loader == "vanilla"))
                    return null;
                string? minVersion = TryGetSafeVersionString(item, "minVersion", 48);
                if (string.IsNullOrEmpty(loader) && string.IsNullOrEmpty(minVersion))
                    return null;
                return new AiCrashAction(type, null, null, loader, minVersion, null, null, label, reason);
            }
            case "change_java":
            {
                if (!TryGetStrictInt32(item, "javaMajor", out int javaMajor) || javaMajor < 8 || javaMajor > 25)
                    return null;
                return new AiCrashAction(type, null, null, null, null, javaMajor, null, label, reason);
            }
            case "change_ram":
            {
                if (!TryGetStrictInt32(item, "ramMb", out int ramMb) || ramMb < 512 || ramMb > 65536)
                    return null;
                return new AiCrashAction(type, null, null, null, null, null, ramMb, label, reason);
            }
            default:
                return null;
        }
    }

    private static bool ParseStatusAvailable(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            return doc.RootElement.TryGetProperty("available", out var availEl)
                   && availEl.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private void SetCachedStatus(bool available)
    {
        lock (_cacheLock)
        {
            _cachedAvailable = available;
            _cachedAtUtc = _utcNow();
        }
    }

    private static string NormalizeLocale(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
            return "en";
        string code = locale.Trim().ToLowerInvariant();
        int sep = code.IndexOfAny(['-', '_']);
        if (sep > 0)
            code = code[..sep];
        return SupportedLocales.Contains(code) ? code : "en";
    }

    internal static string TrimToUtf8TailBytes(string text, int maxBytes)
    {
        if (string.IsNullOrEmpty(text) || maxBytes <= 0)
            return string.Empty;
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
            return text;

        int index = text.Length;
        int bytes = 0;
        while (index > 0)
        {
            int runeStart = char.IsLowSurrogate(text[index - 1]) && index >= 2 && char.IsHighSurrogate(text[index - 2])
                ? index - 2
                : index - 1;
            int runeBytes = Encoding.UTF8.GetByteCount(text.AsSpan(runeStart, index - runeStart));
            if (bytes + runeBytes > maxBytes)
                break;
            bytes += runeBytes;
            index = runeStart;
        }

        string tail = text[index..];
        int nl = tail.IndexOf('\n');
        if (nl >= 0 && nl < 256 && nl + 1 < tail.Length && tail.Length - (nl + 1) >= tail.Length / 2)
            return tail[(nl + 1)..];
        return tail;
    }

    private static string? TryGetClippedString(JsonElement obj, string prop, int maxLen)
    {
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.String)
            return null;
        return ClipOptional(el.GetString(), maxLen);
    }

    private static string? TryGetSafeVersionString(JsonElement obj, string prop, int maxLen)
    {
        string? raw = TryGetClippedString(obj, prop, maxLen);
        if (string.IsNullOrEmpty(raw))
            return null;
        return SafeVersionRegex().IsMatch(raw) ? raw : null;
    }

    private static bool TryGetStrictInt32(JsonElement obj, string prop, out int value)
    {
        value = 0;
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.Number)
            return false;
        return el.TryGetInt32(out value);
    }

    private static bool IsSafeModId(string? modId)
    {
        if (string.IsNullOrWhiteSpace(modId) || modId.Length > 128)
            return false;
        if (modId.Contains("..", StringComparison.Ordinal))
            return false;
        return SafeModIdRegex().IsMatch(modId);
    }

    private static async Task<string?> ReadBoundedStringAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        if (content.Headers.ContentLength is long len && len > maxBytes)
            return null;

        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream(Math.Min(maxBytes, 4096));
        var buffer = new byte[4096];
        int total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read == 0)
                break;
            total += read;
            if (total > maxBytes)
                return null;
            ms.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static bool IsDisallowedControlOrBidi(char c, bool allowNewlines)
    {
        if (allowNewlines && c is '\n' or '\r' or '\t')
            return false;
        if (char.IsControl(c))
            return true;
        return c is '\u200E' or '\u200F' or >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069';
    }

    private static string CleanText(string value, bool allowNewlines)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (IsDisallowedControlOrBidi(c, allowNewlines))
            {
                if (!allowNewlines && c is '\r' or '\n' or '\t')
                    sb.Append(' ');
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    private static string ClipRequired(string? value, int maxLen, bool allowNewlines = false)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;
        string cleaned = CleanText(value, allowNewlines);
        return cleaned.Length <= maxLen ? cleaned : cleaned[..maxLen];
    }

    private static string? ClipOptional(string? value, int maxLen, bool allowNewlines = false)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        string cleaned = CleanText(value, allowNewlines);
        if (cleaned.Length == 0)
            return null;
        return cleaned.Length <= maxLen ? cleaned : cleaned[..maxLen];
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_ownsHttpClient)
            _httpClient.Dispose();
        _statusGate.Dispose();
    }

    internal sealed record SanitizedModEntry(
        string? Id,
        string? Name,
        string? Version,
        bool Enabled);

    internal sealed record SanitizedDiagnosePayload(
        string Locale,
        string? MinecraftVersion,
        string? Loader,
        string? LoaderVersion,
        int? JavaMajor,
        int? RamMb,
        int? ExitCode,
        string? SignalName,
        string? CrashSummary,
        string LogTail,
        IReadOnlyList<SanitizedModEntry> Mods);

    [GeneratedRegex(@"([A-Za-z]:)([\\/]+)Users[\\/]+[^\\/\s""'`:;,*?<>|]+(?:[ \t]+[^\\/\s""'`:;,*?<>|]+){0,5}?(?=[\\/\r\n""']|$)", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsUsersPathWithSpacesRegex();

    [GeneratedRegex(@"([A-Za-z]:)([\\/]+)Users[\\/]+[^\\/\s""'`:;,*?<>|]+", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsUsersPathRegex();

    [GeneratedRegex(@"(/Users/)[^/\s""'`:;,*?<>|]+")]
    private static partial Regex MacUsersPathRegex();

    [GeneratedRegex(@"(/home/)[^/\s""'`:;,*?<>|]+")]
    private static partial Regex LinuxHomePathRegex();

    [GeneratedRegex(@"(?:^|(?<=[\s""'`()\[{,=;:]))(?:(?:\\){2,}[^\\/\s""'`:;,*?<>|]+(?:\\+[^\\/\s""'`:;,*?<>|]+)+|(?:\/){2,}[^\\/\s""'`:;,*?<>|]+(?:\/+[^\\/\s""'`:;,*?<>|]+)+)")]
    private static partial Regex UncPathRegex();

    [GeneratedRegex(@"([a-zA-Z][a-zA-Z0-9+.-]*://)[^/\s@]+@")]
    private static partial Regex UrlBasicAuthRegex();

    [GeneratedRegex(@"(--(?:accessToken|uuid|username|xuid|clientId)(?:=|\s+))(?:""[^""]*""|'[^']*'|\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex CliSecretFlagRegex();

    [GeneratedRegex(@"\b(accessToken|access_token|refreshToken|refresh_token|client_secret|clientSecret|apiKey|api_key|password|passwd|secret|token)\b(?:[""']?\s*[:=]\s*)(?:""[^""]*""|'[^']*'|\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex SecretKeyValueRegex();

    [GeneratedRegex(@"\b(Authorization[""']?\s*[:=]\s*)(?:(?:Bearer|Basic|Token|Digest|ApiKey|Key)\s+)?(?:""[^""]*""|'[^']*'|\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex AuthorizationHeaderRegex();

    [GeneratedRegex(@"\b(Bearer\s+)[A-Za-z0-9._~+/=-]{12,}", RegexOptions.IgnoreCase)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{3,}\.[A-Za-z0-9_-]{3,}\.[A-Za-z0-9_-]{3,}\b")]
    private static partial Regex JwtRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_:])(?:(?:[0-9A-Fa-f]{1,4}:){1,4}:(?:(?:25[0-5]|2[0-4]\d|[01]?\d\d?)\.){3}(?:25[0-5]|2[0-4]\d|[01]?\d\d?)|::(?:[Ff]{4}:)?(?:(?:25[0-5]|2[0-4]\d|[01]?\d\d?)\.){3}(?:25[0-5]|2[0-4]\d|[01]?\d\d?)|fe80:(?::[0-9A-Fa-f]{0,4}){0,6}%[0-9A-Za-z]{1,}|(?:[0-9A-Fa-f]{1,4}:){7}[0-9A-Fa-f]{1,4}|(?:[0-9A-Fa-f]{1,4}:){2,7}:|(?:[0-9A-Fa-f]{1,4}:){1,6}:[0-9A-Fa-f]{1,4}|(?:[0-9A-Fa-f]{1,4}:){1,5}(?::[0-9A-Fa-f]{1,4}){1,2}|(?:[0-9A-Fa-f]{1,4}:){1,4}(?::[0-9A-Fa-f]{1,4}){1,3}|(?:[0-9A-Fa-f]{1,4}:){1,3}(?::[0-9A-Fa-f]{1,4}){1,4}|(?:[0-9A-Fa-f]{1,4}:){1,2}(?::[0-9A-Fa-f]{1,4}){1,5}|[0-9A-Fa-f]{1,4}:(?::[0-9A-Fa-f]{1,4}){1,6}|:(?::[0-9A-Fa-f]{1,4}){1,7})(?![A-Za-z0-9_:])")]
    private static partial Regex Ipv6Regex();

    [GeneratedRegex(@"\b(?:(?:25[0-5]|2[0-4]\d|[01]?\d\d?)\.){3}(?:25[0-5]|2[0-4]\d|[01]?\d\d?)(?::\d{1,5})?\b")]
    private static partial Regex Ipv4Regex();

    [GeneratedRegex(@"\b(?:Zenith\s*Launcher|ZenithMGT)\b", RegexOptions.IgnoreCase)]
    private static partial Regex LauncherBrandRegex();

    [GeneratedRegex(@"(^|[\\/])\.zenith(?:_backups)?(?=$|[\\/:\s""'])", RegexOptions.IgnoreCase)]
    private static partial Regex LauncherDataDirRegex();

    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9._: -]*[A-Za-z0-9])?$")]
    private static partial Regex SafeModIdRegex();

    [GeneratedRegex(@"^[A-Za-z0-9\s.,+<>=~^()\[\]|*_-]{1,64}$")]
    private static partial Regex SafeVersionRegex();
}

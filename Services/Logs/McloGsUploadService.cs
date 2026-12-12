using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Logs;

public sealed class McloGsApiResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("raw")]
    public string? Raw { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

public sealed record McloGsUploadResult(
    bool Success,
    string? Url,
    string? RawUrl,
    string? Id,
    string? Error);

/// <summary>
/// Uploads sanitized, tail-bounded Minecraft logs to mclo.gs (POST /1/log)
/// using source-generated JSON deserialization and injectable HttpClient/HttpMessageHandler.
/// </summary>
public sealed partial class McloGsUploadService
{
    public const string DefaultEndpoint = "https://api.mclo.gs/1/log";
    public const int DefaultMaxBytes = 2 * 1024 * 1024;
    public const int DefaultMaxLines = 25_000;
    private const string TruncationNotice = "[... older log lines truncated before upload ...]";

    private static readonly HttpClient SharedHttpClient = CreateDefaultClient();

    private readonly HttpClient _httpClient;
    private readonly string _endpoint;

    public McloGsUploadService()
        : this(SharedHttpClient, DefaultEndpoint)
    {
    }

    public McloGsUploadService(HttpMessageHandler handler, string endpoint = DefaultEndpoint)
        : this(CreateClient(handler), endpoint)
    {
    }

    public McloGsUploadService(HttpClient httpClient, string endpoint = DefaultEndpoint)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _endpoint = string.IsNullOrWhiteSpace(endpoint) ? DefaultEndpoint : endpoint;
    }

    private static HttpClient CreateDefaultClient() => CreateClient(new HttpClientHandler());

    private static HttpClient CreateClient(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ZenithLauncher", "1.1"));
        return client;
    }

    [GeneratedRegex(@"(--accessToken(?:=|\s+))(""[^""]*""|'[^']*'|\S+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AccessTokenArgRegex();

    [GeneratedRegex(@"(accessToken\s*[=:]\s*)(""[^""]*""|'[^']*'|\S+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AccessTokenKeyValueRegex();

    [GeneratedRegex(@"(Bearer\s+)([A-Za-z0-9\-._~+/]+=*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerTokenRegex();

    public static string SanitizeAndTrim(string rawLog, int maxBytes = DefaultMaxBytes, int maxLines = DefaultMaxLines)
    {
        if (string.IsNullOrEmpty(rawLog))
            return string.Empty;

        var sanitized = AccessTokenArgRegex().Replace(rawLog, "$1[REDACTED]");
        sanitized = AccessTokenKeyValueRegex().Replace(sanitized, "$1[REDACTED]");
        sanitized = BearerTokenRegex().Replace(sanitized, "$1[REDACTED]");

        bool truncated = false;
        if (maxLines > 0)
        {
            var lines = sanitized.Split('\n');
            if (lines.Length > maxLines)
            {
                var tailLines = new string[maxLines];
                Array.Copy(lines, lines.Length - maxLines, tailLines, 0, maxLines);
                sanitized = string.Join('\n', tailLines);
                truncated = true;
            }
        }

        if (maxBytes > 0)
        {
            var noticePrefix = TruncationNotice + "\n";
            var noticeBytes = Encoding.UTF8.GetByteCount(noticePrefix);
            var bytes = Encoding.UTF8.GetBytes(sanitized);
            if (bytes.Length > maxBytes)
            {
                int budget = Math.Max(64, maxBytes - noticeBytes);
                int start = Math.Max(0, bytes.Length - budget);

                // Advance past UTF-8 continuation bytes (10xxxxxx) to avoid splitting a codepoint
                while (start < bytes.Length && (bytes[start] & 0xC0) == 0x80)
                    start++;

                // Prefer starting cleanly at the next newline when available
                int nextNewline = Array.IndexOf(bytes, (byte)'\n', start);
                if (nextNewline >= start && nextNewline + 1 < bytes.Length)
                    start = nextNewline + 1;

                sanitized = Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
                truncated = true;
            }
        }

        if (truncated)
            sanitized = TruncationNotice + "\n" + sanitized;

        return sanitized;
    }

    public async Task<McloGsUploadResult> UploadAsync(string? logContent, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(logContent))
            return new McloGsUploadResult(false, null, null, null, "Log content is empty.");

        var prepared = SanitizeAndTrim(logContent);
        if (string.IsNullOrWhiteSpace(prepared))
            return new McloGsUploadResult(false, null, null, null, "Log content is empty.");

        try
        {
            using var form = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("content", prepared)
            });
            using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
            {
                Content = form
            };

            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            McloGsApiResponse? parsed = null;
            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    parsed = JsonSerializer.Deserialize(body, LauncherJsonContext.Default.McloGsApiResponse);
                }
                catch (JsonException ex)
                {
                    LauncherLog.Warn($"[mclo.gs] Failed to parse response JSON: {ex.Message}");
                }
            }

            if (!response.IsSuccessStatusCode)
            {
                var err = !string.IsNullOrWhiteSpace(parsed?.Error)
                    ? parsed.Error
                    : $"HTTP {(int)response.StatusCode}";
                return new McloGsUploadResult(false, null, null, null, err);
            }

            if (parsed == null || !parsed.Success || string.IsNullOrWhiteSpace(parsed.Url))
            {
                var err = !string.IsNullOrWhiteSpace(parsed?.Error)
                    ? parsed.Error
                    : "mclo.gs returned an invalid response.";
                return new McloGsUploadResult(false, null, null, null, err);
            }

            return new McloGsUploadResult(true, parsed.Url, parsed.Raw, parsed.Id, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            LauncherLog.Error("[mclo.gs] Upload timed out", ex);
            return new McloGsUploadResult(false, null, null, null, "Upload timed out.");
        }
        catch (Exception ex)
        {
            LauncherLog.Error("[mclo.gs] Upload failed", ex);
            return new McloGsUploadResult(false, null, null, null, ex.Message);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services;

/// <summary>
/// Hardened file downloader used for every launcher-managed artifact
/// (Java runtimes, modloader installers, authlib-injector).
///
/// Features:
///  - mirror failover (tries every URL in order),
///  - automatic retries with growing delay between rounds,
///  - HTTP Range resume of a partial ".part" file after a dropped connection,
///  - SHA-256 integrity validation (optional) with auto-retry on mismatch,
///  - full CancellationToken support (the game launch cancel path).
/// </summary>
public static class ResilientDownloadService
{
    private const int MaxRedirects = 5;
    private const long MaxDownloadBytes = 2L * 1024 * 1024 * 1024; // 2 GB
    internal static bool AllowLoopbackForTests { get; set; } = false;

    private static readonly HttpClient Http = new(
        NetworkUrlSafety.CreateSafeSocketsHttpHandler(
            allowLoopbackProvider: () => AllowLoopbackForTests,
            decompression: DecompressionMethods.None,
            useCookies: false,
            pooledConnectionLifetime: TimeSpan.FromMinutes(2)))
    {
        Timeout = TimeSpan.FromMinutes(10),
    };

    static ResilientDownloadService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("ZenithLauncher");
        Http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
    }

    /// <summary>
    /// Downloads <paramref name="destPath"/> trying each mirror in order.
    /// Throws the last observed exception after all rounds are exhausted.
    /// The ".part" file is kept on network failures so the next attempt resumes.
    /// </summary>
    public static Task DownloadFileAsync(
        IReadOnlyList<string> urls,
        string destPath,
        string? sha256Hex = null,
        CancellationToken ct = default,
        IProgress<double>? progress = null,
        int maxRounds = 3) => DownloadCoreAsync(Http, urls, destPath, sha256Hex, ct, progress, maxRounds);

    internal static async Task DownloadCoreAsync(HttpClient http, IReadOnlyList<string> urls, string destPath,
        string? sha256Hex, CancellationToken ct, IProgress<double>? progress = null, int maxRounds = 3)
    {
        if (urls is null || urls.Count == 0)
            throw new ArgumentException("No download URLs supplied.", nameof(urls));

        var targetDir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(targetDir)) Directory.CreateDirectory(targetDir);

        var partPath = destPath + ".part";
        Exception? lastError = null;

        for (var round = 1; round <= maxRounds; round++)
        {
            foreach (var url in urls)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await DownloadOneAsync(http, url, partPath, ct, progress).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    VerifyOrThrow(partPath, sha256Hex);
                    File.Move(partPath, destPath, overwrite: true);
                    try { File.Delete(partPath + ".validator"); }
                    catch (IOException ex) { LauncherLog.Warn(ex.Message); }
                    catch (UnauthorizedAccessException ex) { LauncherLog.Warn(ex.Message); }
                    return;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    LauncherLog.Error($"Download attempt failed ({url}): {ex.Message}");
                    // Keep partial data on transport errors; checksum failures invalidate it in VerifyOrThrow.
                }
            }

            if (round < maxRounds)
                await Task.Delay(TimeSpan.FromSeconds(round), ct).ConfigureAwait(false);
        }

        throw lastError ?? new InvalidOperationException("Download failed for an unknown reason.");
    }

    private static Uri ValidateInitialDownloadUri(string rawUrl)
    {
        if (NetworkUrlSafety.IsSafePublicHttpsUrl(rawUrl, out var httpsUri, allowLoopback: false) && httpsUri != null)
            return httpsUri;

        if (AllowLoopbackForTests &&
            NetworkUrlSafety.IsSafePublicHttpOrHttpsUrl(rawUrl, out var testUri, allowLoopback: true) &&
            testUri != null &&
            NetworkUrlSafety.IsLoopbackHost(testUri))
        {
            return testUri;
        }

        throw new HttpRequestException($"Blocked unsafe download URL: '{rawUrl}'. Only public https:// URLs are allowed.");
    }

    private static Uri ValidateRedirectUri(Uri initialUri, Uri currentUri, Uri nextUri, bool wasHttps)
    {
        try
        {
            NetworkUrlSafety.ValidateRedirectTarget(
                initialUri,
                currentUri,
                nextUri,
                requireHttps: wasHttps || !AllowLoopbackForTests,
                allowLoopback: AllowLoopbackForTests);
            if (!string.Equals(nextUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                !NetworkUrlSafety.IsLoopbackHost(nextUri))
            {
                throw new HttpRequestException("Blocked non-HTTPS redirect target.");
            }
            return nextUri;
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException)
        {
            throw new HttpRequestException(ex.Message, ex);
        }
    }

    private static async Task DownloadOneAsync(HttpClient http, string url, string partPath, CancellationToken ct, IProgress<double>? progress, bool restart = false)
    {
        var initialUri = ValidateInitialDownloadUri(url);
        var currentUri = initialUri;
        var wasHttps = string.Equals(currentUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

        long existing = !restart && File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        var validatorPath = partPath + ".validator";
        // A strong ETag identifies a representation only within the same resource.
        var sourceKey = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url)));
        EntityTagHeaderValue? resumeTag = null;
        if (existing > 0)
        {
            var saved = File.Exists(validatorPath) ? File.ReadAllLines(validatorPath) : [];
            if (saved.Length == 2 && saved[0] == sourceKey &&
                EntityTagHeaderValue.TryParse(saved[1], out var previous) && !previous.IsWeak)
            {
                resumeTag = previous;
            }
            else existing = 0;
        }

        HttpResponseMessage? response = null;
        try
        {
            for (var hop = 0; ; hop++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
                if (existing > 0 && resumeTag != null)
                {
                    request.Headers.Range = new RangeHeaderValue(existing, null);
                    request.Headers.IfRange = new RangeConditionHeaderValue(resumeTag);
                }

                response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (response.RequestMessage?.RequestUri is { } finalReqUri && finalReqUri != currentUri)
                {
                    ValidateRedirectUri(initialUri, currentUri, finalReqUri, wasHttps);
                    wasHttps |= string.Equals(finalReqUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
                }

                if (NetworkUrlSafety.IsRedirectStatus(response.StatusCode))
                {
                    var location = response.Headers.Location;
                    response.Dispose();
                    response = null;
                    if (location == null)
                        throw new HttpRequestException("Redirect response missing Location header.");
                    if (hop >= MaxRedirects)
                        throw new HttpRequestException("Too many download redirects.");
                    var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                    currentUri = ValidateRedirectUri(initialUri, currentUri, nextUri, wasHttps);
                    wasHttps |= string.Equals(currentUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                break;
            }

            if (existing > 0 && !restart && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                response.Dispose();
                response = null;
                await DownloadOneAsync(http, url, partPath, ct, progress, restart: true).ConfigureAwait(false);
                return;
            }

            response.EnsureSuccessStatusCode();
            var resume = response.StatusCode == HttpStatusCode.PartialContent;
            var range = response.Content.Headers.ContentRange;
            var tag = response.Headers.ETag;
            if (resume && (existing == 0 || range?.From != existing || range.Unit != "bytes" || range.To == null || range.Length == null ||
                range.To != range.Length - 1 ||
                tag == null || tag.IsWeak || resumeTag == null || !resumeTag.Equals(tag)))
            {
                TryDeleteFile(partPath);
                TryDeleteFile(validatorPath);
                if (!restart)
                {
                    response.Dispose();
                    response = null;
                    await DownloadOneAsync(http, url, partPath, ct, progress, restart: true).ConfigureAwait(false);
                    return;
                }
                throw new HttpRequestException("Unexpected range or entity tag");
            }
            if (!resume && response.StatusCode != HttpStatusCode.OK)
                throw new HttpRequestException("Unexpected download status");
            if (!resume) existing = 0;
            var totalLength = resume ? range!.Length!.Value : response.Content.Headers.ContentLength ?? -1;
            if (totalLength > MaxDownloadBytes)
            {
                TryDeleteFile(partPath);
                TryDeleteFile(validatorPath);
                throw new InvalidDataException($"Download exceeds maximum allowed size ({MaxDownloadBytes} bytes).");
            }

            var exceededMax = false;
            await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var target = new FileStream(
                partPath,
                resume ? FileMode.Append : FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true))
            {
                if (!resume)
                {
                    if (tag is { IsWeak: false }) AtomicFileWriter.WriteAllText(validatorPath, $"{sourceKey}\n{tag}");
                    else File.Delete(validatorPath);
                }
                var buffer = new byte[81920];
                long written = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    if (existing + written + read > MaxDownloadBytes)
                    {
                        exceededMax = true;
                        break;
                    }
                    if (totalLength >= 0 && existing + written + read > totalLength)
                        throw new HttpRequestException("Download exceeds advertised size");
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    written += read;
                    if (progress != null && totalLength > 0)
                        progress.Report(Math.Min(1.0, (existing + written) / (double)totalLength));
                }
                if (!exceededMax && totalLength >= 0 && existing + written != totalLength)
                    throw new EndOfStreamException("Incomplete HTTP download");
            }
            if (exceededMax)
            {
                TryDeleteFile(partPath);
                TryDeleteFile(validatorPath);
                throw new InvalidDataException($"Download exceeds maximum allowed size ({MaxDownloadBytes} bytes).");
            }
        }
        finally
        {
            response?.Dispose();
        }
    }

    private static void VerifyOrThrow(string path, string? sha256Hex)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length <= 0)
            throw new InvalidDataException($"Downloaded file '{path}' is empty.");

        if (string.IsNullOrWhiteSpace(sha256Hex))
            return;

        string actual;
        using (var stream = info.OpenRead())
            actual = Convert.ToHexString(SHA256.HashData(stream));
        actual = actual.Replace("-", "");
        var expected = sha256Hex.Replace("-", "").Trim();

        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(path);
            TryDeleteFile(path + ".validator");
            var actualPrefix = actual[..Math.Min(12, actual.Length)];
            var expectedPrefix = expected[..Math.Min(12, expected.Length)];
            throw new InvalidDataException(
                $"SHA-256 checksum mismatch ({actualPrefix}... != expected {expectedPrefix}...).");
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException ex) { LauncherLog.Warn(ex.Message); }
        catch (UnauthorizedAccessException ex) { LauncherLog.Warn(ex.Message); }
    }
}

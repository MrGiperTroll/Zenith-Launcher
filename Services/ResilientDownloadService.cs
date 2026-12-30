using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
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

    internal static Task DownloadGameFileAsync(string url, string path, string? sha1, long size,
        CancellationToken ct, HttpClient? client = null) =>
        DownloadCoreAsync(client ?? Http, [url], path, null, ct, sha1Hex: sha1, expectedSize: size,
            checkJar: string.IsNullOrWhiteSpace(sha1) && path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));

    internal static async Task DownloadCoreAsync(HttpClient http, IReadOnlyList<string> urls, string destPath,
        string? sha256Hex, CancellationToken ct, IProgress<double>? progress = null, int maxRounds = 3,
        string? sha1Hex = null, long expectedSize = 0, bool checkJar = false)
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
                    using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    attempt.CancelAfter(http.Timeout);
                    await DownloadOneAsync(http, url, partPath, attempt.Token, progress).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    VerifyOrThrow(partPath, sha256Hex, sha1Hex, expectedSize);
                    if (checkJar && !IsReadableJar(partPath))
                    {
                        TryDeleteFile(partPath);
                        TryDeleteFile(partPath + ".validator");
                        throw new InvalidDataException($"Invalid JAR archive for '{destPath}'.");
                    }
                    ct.ThrowIfCancellationRequested();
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
                    lastError = ex is HttpRequestException httpError ? new HttpRequestException("Download request failed.", null, httpError.StatusCode) : ex;
                    LauncherLog.Warn($"Download attempt {round} failed ({ex.GetType().Name}).");
                    // Keep partial data on transport errors; checksum failures invalidate it in VerifyOrThrow.
                }
            }

            if (round < maxRounds)
                await Task.Delay(TimeSpan.FromSeconds(round), ct).ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
        if (lastError is OperationCanceledException)
            throw new TimeoutException("Download timed out.");
        throw lastError ?? new InvalidOperationException("Download failed for an unknown reason.");
    }

    // Hash the resource identity, including its query, without storing signed URLs on disk.
    internal static string ResourceKey(Uri uri) => "resource-v2:" +
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(uri.GetLeftPart(UriPartial.Query))));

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
        string? savedResource = null;
        EntityTagHeaderValue? resumeTag = null;
        if (existing > 0)
        {
            var saved = File.Exists(validatorPath) ? File.ReadAllLines(validatorPath) : [];
            if (saved.Length == 2 && saved[0].StartsWith("resource-v2:", StringComparison.Ordinal) &&
                EntityTagHeaderValue.TryParse(saved[1], out var previous) && !previous.IsWeak)
            {
                resumeTag = previous;
                savedResource = saved[0];
            }
            else existing = 0;
        }

        HttpResponseMessage? response = null;
        try
        {
            for (var hop = 0; ; hop++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
                if (existing > 0 && resumeTag != null && savedResource == ResourceKey(currentUri))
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
            var finalResource = ResourceKey(response.RequestMessage?.RequestUri ?? currentUri);
            var resume = response.StatusCode == HttpStatusCode.PartialContent;
            var range = response.Content.Headers.ContentRange;
            var tag = response.Headers.ETag;
            if (resume && (existing == 0 || savedResource != finalResource || range?.From != existing || range.Unit != "bytes" || range.To == null || range.Length == null ||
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
                    if (tag is { IsWeak: false }) AtomicFileWriter.WriteAllText(validatorPath, $"{finalResource}\n{tag}");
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
                    Launch.Preparation.Current?.Receiving(partPath[..^5], read, existing + written);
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

    // Some legacy profiles supply neither a digest nor a length. At least require a
    // readable central directory so an interrupted transfer or HTML error is retried.
    private static readonly uint[] CrcTable = BuildCrcTable();

    internal static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 255] ^ (crc >> 8);
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var result = new uint[256];
        for (uint i = 0; i < result.Length; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++)
                value = (value >> 1) ^ ((value & 1) == 0 ? 0u : 0xedb88320u);
            result[i] = value;
        }
        return result;
    }

    internal static bool IsReadableJar(string path)
    {
        try
        {
            using var jar = ZipFile.OpenRead(path);
            if (jar.Entries.Count > 65536) throw new IOException("JAR verification entry limit exceeded.");
            var buffer = new byte[32768];
            long total = 0;
            bool hasFile = false;
            foreach (var entry in jar.Entries)
            {
                if (entry.Name.Length == 0) continue;
                hasFile = true;
                const long budget = 512L * 1024 * 1024;
                if (entry.Length > budget - total) throw new IOException("JAR verification byte limit exceeded.");
                using var input = entry.Open();
                long length = 0;
                uint crc = uint.MaxValue;
                int count;
                while ((count = input.Read(buffer)) != 0)
                {
                    length += count;
                    total += count;
                    if (length > entry.Length) return false;
                    crc = UpdateCrc(crc, buffer.AsSpan(0, count));
                }
                if (length != entry.Length || ~crc != entry.Crc32) return false;
            }
            return hasFile;
        }
        catch (InvalidDataException) { return false; }
    }

    private static void VerifyOrThrow(string path, string? sha256Hex, string? sha1Hex, long expectedSize)
    {
        var info = new FileInfo(path);
        if (!info.Exists || (info.Length == 0 && string.IsNullOrWhiteSpace(sha1Hex)))
            throw new InvalidDataException($"Downloaded file '{path}' is empty.");

        if (expectedSize > 0 && info.Length != expectedSize)
        {
            TryDeleteFile(path);
            TryDeleteFile(path + ".validator");
            throw new InvalidDataException($"Unexpected size for '{path}' (expected {expectedSize} bytes).");
        }

        var digest = sha256Hex ?? sha1Hex;
        if (string.IsNullOrWhiteSpace(digest))
            return;

        string actual;
        using (var stream = info.OpenRead())
            actual = Convert.ToHexString(sha256Hex != null ? SHA256.HashData(stream) : SHA1.HashData(stream));
        var expected = digest.Replace("-", "").Trim();

        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(path);
            TryDeleteFile(path + ".validator");
            var actualPrefix = actual[..Math.Min(12, actual.Length)];
            var expectedPrefix = expected[..Math.Min(12, expected.Length)];
            throw new InvalidDataException(
                $"{(sha256Hex != null ? "SHA-256" : "SHA-1")} checksum mismatch ({actualPrefix}... != expected {expectedPrefix}...).");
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

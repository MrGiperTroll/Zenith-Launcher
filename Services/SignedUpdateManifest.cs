using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace ZenithLauncher.Services;

/// <summary>
/// Verifies a release manifest against an independently provisioned project public key.
/// This verifier is not an installation authorization by itself. The production updater
/// continues to require Windows publisher verification until an approved trust anchor
/// and release signing lifecycle have been established.
/// </summary>
internal static class SignedUpdateManifest
{
    // Owner-provisioned public SPKI. Never load a replacement from remote metadata or settings.
    // Any future Authenticode-only build must remove this pin; fixture keys are separate.
    private const string ProductionPublicKeySpkiBase64 = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAESzlNaq+FW2va4ruY3JulbMkSJfix2YZ8WCS99duKIMacRD9nA7k8aPDh0UHHWQhKWC6Y1Np4YtasrV1ywoaSXA==";
    internal static byte[] ProductionPublicKey => Convert.FromBase64String(ProductionPublicKeySpkiBase64);
    internal const string Repository = "MrGiperTroll/Zenith-Launcher";
    internal const int MaxManifestBytes = 4096;
    internal const int SignatureBytes = 64; // ECDSA P-256, IEEE P1363 fixed-field concatenation
    internal const int SchemaVersion = 1;
    private const long MaxInstallerBytes = 512L * 1024 * 1024;
    private static readonly TimeSpan MaximumLifetime = TimeSpan.FromDays(30);
    private static readonly TimeSpan MaximumClockSkew = TimeSpan.FromMinutes(5);

    internal static bool Verify(
        ReadOnlySpan<byte> manifest, ReadOnlySpan<byte> signature, ReadOnlySpan<byte> trustedPublicKey,
        string currentVersion, string targetVersion, string assetName, long assetLength,
        string assetSha256, DateTimeOffset now)
    {
        if (manifest.IsEmpty || manifest.Length > MaxManifestBytes || signature.Length != SignatureBytes ||
            trustedPublicKey.IsEmpty || trustedPublicKey.Length > 256 ||
            !TryCanonicalVersion(currentVersion, out var current) ||
            !TryCanonicalVersion(targetVersion, out var target) || target.CompareTo(current) <= 0 ||
            assetLength <= 0 || assetLength > MaxInstallerBytes ||
            !string.Equals(assetName, $"ZenithLauncher_Setup_v{targetVersion}.exe", StringComparison.Ordinal) ||
            !IsSha256(assetSha256))
            return false;

        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(trustedPublicKey, out var consumed);
            if (consumed != trustedPublicKey.Length || key.KeySize != 256 ||
                key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
                !key.VerifyData(manifest, signature, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                return false;

            using var json = JsonDocument.Parse(manifest.ToArray(), new JsonDocumentOptions { MaxDepth = 2 });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;
            var required = new HashSet<string>(StringComparer.Ordinal)
                { "schemaVersion", "repository", "version", "asset", "length", "sha256", "issuedAt", "expiresAt" };
            foreach (var property in root.EnumerateObject())
                if (!required.Remove(property.Name))
                    return false;
            if (required.Count != 0 || !root.GetProperty("schemaVersion").TryGetInt32(out var schema) ||
                schema != SchemaVersion ||
                root.GetProperty("repository").GetString() != Repository ||
                root.GetProperty("version").GetString() != targetVersion ||
                root.GetProperty("asset").GetString() != assetName ||
                !root.GetProperty("length").TryGetInt64(out var length) || length != assetLength)
                return false;
            var digest = root.GetProperty("sha256").GetString();
            if (!IsSha256(digest) ||
                !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(digest!), Convert.FromHexString(assetSha256)))
                return false;
            if (!TryUtc(root.GetProperty("issuedAt").GetString(), out var issued) ||
                !TryUtc(root.GetProperty("expiresAt").GetString(), out var expires))
                return false;
            return issued <= now + MaximumClockSkew && expires > now && expires > issued &&
                expires - issued <= MaximumLifetime;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or InvalidOperationException or
            ArgumentException or FormatException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static bool TryCanonicalVersion(string value, out Version version)
    {
        version = new Version(0, 0, 0);
        if (!Version.TryParse(value, out var parsed) || parsed.Build < 0 || parsed.Revision != -1 ||
            !string.Equals(value, parsed.ToString(3), StringComparison.Ordinal))
            return false;
        version = parsed;
        return true;
    }

    private static bool IsSha256(string? value)
    {
        if (value is null || value.Length != 64)
            return false;
        foreach (var c in value)
            if (!Uri.IsHexDigit(c))
                return false;
        return true;
    }

    private static bool TryUtc(string? value, out DateTimeOffset timestamp) =>
        DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out timestamp);
}
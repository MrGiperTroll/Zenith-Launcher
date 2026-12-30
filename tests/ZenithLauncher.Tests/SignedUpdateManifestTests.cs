using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;
using ZenithLauncher.Services;

namespace ZenithLauncher.Tests;

public class SignedUpdateManifestTests
{
    private const string CurrentVersion = "1.8.5";
    private const string TargetVersion = "1.8.6";
    private const string Asset = "ZenithLauncher_Setup_v1.8.6.exe";
    private static readonly string Digest = Convert.ToHexStringLower(SHA256.HashData("installer fixture"u8));
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 15, 0, 0, TimeSpan.Zero);

    private static byte[] Manifest(string repository = SignedUpdateManifest.Repository, string version = TargetVersion,
        string asset = Asset, long length = 17, string? sha256 = null, string issuedAt = "2026-12-30T14:00:00Z",
        string expiresAt = "2027-01-02T14:00:00Z") =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1, repository, version, asset, length,
            sha256 = sha256 ?? Digest, issuedAt, expiresAt
        });

    private static byte[] Sign(ECDsa key, byte[] manifest) => key.SignData(manifest, HashAlgorithmName.SHA256,
        DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    private static bool Verify(byte[] manifest, byte[] signature, byte[] key, string current = CurrentVersion,
        string target = TargetVersion, string asset = Asset, long length = 17, string? digest = null) =>
        SignedUpdateManifest.Verify(manifest, signature, key, current, target, asset, length, digest ?? Digest, Now);

    [Fact]
    public void ValidMetadataFromPinnedKeyPasses()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var manifest = Manifest();
        Assert.True(Verify(manifest, Sign(key, manifest), key.ExportSubjectPublicKeyInfo()));
    }

    [Fact]
    public void TamperedInstallerOrMetadataAndForeignKeysFail()
    {
        using var trusted = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var foreign = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var manifest = Manifest();
        var pin = trusted.ExportSubjectPublicKeyInfo();
        var signature = Sign(trusted, manifest);
        var differentDigest = new string('0', 64);
        Assert.False(Verify(manifest, signature, pin, digest: differentDigest));
        Assert.False(Verify(Manifest(sha256: differentDigest), signature, pin, digest: differentDigest));
        Assert.False(Verify(manifest, Sign(foreign, manifest), pin));
        Assert.False(Verify(manifest, signature, []));
        Assert.False(Verify(manifest, [], pin));
    }

    [Fact]
    public void EvenCorrectlySignedWrongContextOrTimeFails()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pin = key.ExportSubjectPublicKeyInfo();
        foreach (var manifest in new[]
        {
            Manifest(repository: "Other/Zenith-Launcher"), Manifest(version: "1.8.7"),
            Manifest(asset: "other.exe"), Manifest(length: 18), Manifest(sha256: new string('f', 64)),
            Manifest(expiresAt: "2026-12-30T15:00:00Z"), Manifest(issuedAt: "2026-12-30T15:06:00Z"),
            Manifest(expiresAt: "2027-03-01T14:00:00Z"), Manifest(issuedAt: "2026-12-30T14:00:00+01:00")
        })
            Assert.False(Verify(manifest, Sign(key, manifest), pin));

        var valid = Manifest();
        var signature = Sign(key, valid);
        Assert.False(Verify(valid, signature, pin, current: TargetVersion));
        Assert.False(Verify(valid, signature, pin, current: "1.8.7"));
        Assert.False(Verify(valid, signature, pin, target: "01.8.6"));
        Assert.False(Verify(valid, signature, pin, asset: "other.exe"));
        Assert.False(Verify(valid, signature, pin, length: 18));
    }

    [Fact]
    public void AmbiguousAndMalformedMetadataFailEvenWhenSigned()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pin = key.ExportSubjectPublicKeyInfo();
        var valid = Encoding.UTF8.GetString(Manifest());
        foreach (var manifest in new[]
        {
            Encoding.UTF8.GetBytes(valid.Insert(1, "\"version\":\"1.8.6\",")),
            Encoding.UTF8.GetBytes(valid.Insert(1, "\"extra\":1,")),
            "{}"u8.ToArray(), "[]"u8.ToArray(), "{"u8.ToArray(),
            new byte[SignedUpdateManifest.MaxManifestBytes + 1]
        })
            Assert.False(Verify(manifest, Sign(key, manifest), pin));
    }

    [Fact]
    public void NonP256AndTrailingKeyBytesFail()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var valid = Manifest();
        Assert.False(Verify(valid, Sign(key, valid), [.. key.ExportSubjectPublicKeyInfo(), 0]));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Assert.False(Verify(valid, Sign(key, valid), other.ExportSubjectPublicKeyInfo()));
    }
}
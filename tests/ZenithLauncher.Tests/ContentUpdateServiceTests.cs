using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Models.Catalog;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Tests;

public class ContentUpdateServiceTests
{
    private sealed class MockHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastRequestBody { get; private set; }

        public MockHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            if (request.Content != null)
                LastRequestBody = await request.Content.ReadAsStringAsync(cancellationToken);
            return await _responder(request, cancellationToken);
        }
    }

    private static string Sha512Hex(byte[] data) =>
        Convert.ToHexString(SHA512.HashData(data)).ToLowerInvariant();

    private static InstanceModel CreateInstance(string rootDir, string name = "UpdateTest")
    {
        var instDir = Path.Combine(rootDir, "instances", name);
        Directory.CreateDirectory(Path.Combine(instDir, "mods"));
        return new InstanceModel
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Version = "1.20.1",
            LoaderType = "Fabric",
            Path = instDir
        };
    }

    [Fact]
    public async Task CheckUpdatesAsync_DetectsOutdatedMod_AndSkipsUpToDateMod()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instance = CreateInstance(scope.Dir);
        var modsDir = Path.Combine(instance.Path, "mods");

        var outdatedBytes = Encoding.UTF8.GetBytes("sodium-0.5.3-payload");
        var upToDateBytes = Encoding.UTF8.GetBytes("lithium-0.11.2-payload");
        var newSodiumBytes = Encoding.UTF8.GetBytes("sodium-0.5.8-payload");

        var outdatedPath = Path.Combine(modsDir, "sodium-0.5.3.jar");
        var upToDatePath = Path.Combine(modsDir, "lithium-0.11.2.jar");
        await File.WriteAllBytesAsync(outdatedPath, outdatedBytes, ct);
        await File.WriteAllBytesAsync(upToDatePath, upToDateBytes, ct);

        var outdatedHash = Sha512Hex(outdatedBytes);
        var upToDateHash = Sha512Hex(upToDateBytes);
        var newSodiumHash = Sha512Hex(newSodiumBytes);

        var responseJson = $$"""
        {
          "{{outdatedHash}}": {
            "id": "ver-sodium-new",
            "project_id": "AANobbMI",
            "name": "Sodium 0.5.8",
            "version_number": "mc1.20.1-0.5.8",
            "files": [
              {
                "url": "https://cdn.modrinth.com/data/AANobbMI/versions/ver-sodium-new/sodium-0.5.8.jar",
                "filename": "sodium-0.5.8.jar",
                "primary": true,
                "hashes": { "sha512": "{{newSodiumHash}}" }
              }
            ]
          },
          "{{upToDateHash}}": {
            "id": "ver-lithium-cur",
            "project_id": "gvQqBUqZ",
            "name": "Lithium 0.11.2",
            "version_number": "mc1.20.1-0.11.2",
            "files": [
              {
                "url": "https://cdn.modrinth.com/data/gvQqBUqZ/versions/ver-lithium-cur/lithium-0.11.2.jar",
                "filename": "lithium-0.11.2.jar",
                "primary": true,
                "hashes": { "sha512": "{{upToDateHash}}" }
              }
            ]
          }
        }
        """;

        var handler = new MockHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            }));

        var service = new ContentUpdateService(handler);
        var updates = await service.CheckUpdatesAsync(instance, "mod", cancellationToken: ct);

        var candidate = Assert.Single(updates);
        Assert.Equal(outdatedPath, candidate.CurrentFilePath);
        Assert.False(candidate.IsDisabled);
        Assert.Equal("AANobbMI", candidate.ProjectId);
        Assert.Equal("mc1.20.1-0.5.8", candidate.LatestVersionNumber);
        Assert.Equal("sodium-0.5.8.jar", candidate.NewFileName);
        Assert.Equal(newSodiumHash, candidate.ExpectedSha512);
        Assert.Equal("Modrinth", candidate.Source);
        Assert.Contains("\"fabric\"", handler.LastRequestBody!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"1.20.1\"", handler.LastRequestBody!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyUpdateAsync_DownloadsVerifiesSha512_MovesOldToOffTreeBackup_AndUpdatesRegistry()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instance = CreateInstance(scope.Dir);
        var modsDir = Path.Combine(instance.Path, "mods");

        var oldBytes = Encoding.UTF8.GetBytes("old-mod-v1");
        var newBytes = Encoding.UTF8.GetBytes("new-mod-v2-verified");
        var oldPath = Path.Combine(modsDir, "mod-v1.jar");
        await File.WriteAllBytesAsync(oldPath, oldBytes, ct);

        var candidate = new ContentUpdateCandidate(
            CurrentFilePath: oldPath,
            IsDisabled: false,
            ProjectId: "proj123",
            VersionId: "ver2",
            CurrentVersionName: "mod-v1.jar",
            LatestVersionNumber: "2.0.0",
            DownloadUrl: "https://cdn.modrinth.com/mod-v2.jar",
            NewFileName: "mod-v2.jar",
            ExpectedSha512: Sha512Hex(newBytes),
            Source: "Modrinth");

        var handler = new MockHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(newBytes)
            }));

        var service = new ContentUpdateService(handler);
        var result = await service.ApplyUpdateAsync(instance, "mod", candidate, ct);

        Assert.True(result.Success);
        Assert.NotNull(result.NewFilePath);
        Assert.NotNull(result.BackupFilePath);

        // Inside mods\ only the new file must remain
        var modFiles = Directory.GetFiles(modsDir);
        var remaining = Assert.Single(modFiles);
        Assert.Equal(Path.Combine(modsDir, "mod-v2.jar"), remaining);
        Assert.Equal(newBytes, await File.ReadAllBytesAsync(remaining, ct));

        // Backup must live strictly inside <instancePath>\.zenith_backups\mods\
        var expectedBackupDir = Path.Combine(instance.Path, ".zenith_backups", "mods");
        Assert.Equal(Path.GetFullPath(expectedBackupDir), Path.GetFullPath(Path.GetDirectoryName(result.BackupFilePath!)!));
        Assert.True(File.Exists(result.BackupFilePath));
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(result.BackupFilePath!, ct));

        // Registry updated to new filename
        var reg = ContentInstalledRegistry.LoadMap(instance.Path);
        Assert.True(reg.TryGetValue("proj123", out var registeredFile));
        Assert.Equal("mod-v2.jar", registeredFile);
    }

    [Fact]
    public async Task ApplyUpdateAsync_ForDisabledMod_PreservesDisabledSuffix()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instance = CreateInstance(scope.Dir);
        var modsDir = Path.Combine(instance.Path, "mods");

        var oldPath = Path.Combine(modsDir, "iris-1.6.jar.disabled");
        await File.WriteAllBytesAsync(oldPath, Encoding.UTF8.GetBytes("iris-1.6"), ct);
        var newBytes = Encoding.UTF8.GetBytes("iris-1.7-payload");

        var candidate = new ContentUpdateCandidate(
            CurrentFilePath: oldPath,
            IsDisabled: true,
            ProjectId: "YL57xq9U",
            VersionId: "ver17",
            CurrentVersionName: "iris-1.6.jar",
            LatestVersionNumber: "1.7.0",
            DownloadUrl: "https://cdn.modrinth.com/iris-1.7.jar",
            NewFileName: "iris-1.7.jar",
            ExpectedSha512: Sha512Hex(newBytes),
            Source: "Modrinth");

        var handler = new MockHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(newBytes)
            }));

        var service = new ContentUpdateService(handler);
        var result = await service.ApplyUpdateAsync(instance, "mod", candidate, ct);

        Assert.True(result.Success);
        Assert.EndsWith("iris-1.7.jar.disabled", result.NewFilePath!, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(modsDir, "iris-1.7.jar.disabled")));
        Assert.False(File.Exists(oldPath));
    }

    [Fact]
    public async Task ApplyUpdateAsync_OnSha512MismatchOrDownloadFailure_PreservesOriginalFileUntouched()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instance = CreateInstance(scope.Dir);
        var modsDir = Path.Combine(instance.Path, "mods");

        var originalBytes = Encoding.UTF8.GetBytes("original-stable-mod");
        var originalPath = Path.Combine(modsDir, "stable-1.0.jar");
        await File.WriteAllBytesAsync(originalPath, originalBytes, ct);

        // Case 1: SHA-512 mismatch
        var mismatchCandidate = new ContentUpdateCandidate(
            CurrentFilePath: originalPath,
            IsDisabled: false,
            ProjectId: "proj-bad",
            VersionId: "ver-bad",
            CurrentVersionName: "stable-1.0.jar",
            LatestVersionNumber: "1.1.0",
            DownloadUrl: "https://cdn.modrinth.com/stable-1.1.jar",
            NewFileName: "stable-1.1.jar",
            ExpectedSha512: Sha512Hex(Encoding.UTF8.GetBytes("expected-different-bytes")),
            Source: "Modrinth");

        var mismatchHandler = new MockHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes("corrupted-download-bytes"))
            }));

        var mismatchService = new ContentUpdateService(mismatchHandler);
        var mismatchResult = await mismatchService.ApplyUpdateAsync(instance, "mod", mismatchCandidate, ct);

        Assert.False(mismatchResult.Success);
        Assert.Contains("SHA-512", mismatchResult.Error, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(originalPath));
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(originalPath, ct));
        Assert.Single(Directory.GetFiles(modsDir)); // No leftover .tmp files

        // Case 2: HTTP 500 download failure
        var failHandler = new MockHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        var failService = new ContentUpdateService(failHandler);
        var failResult = await failService.ApplyUpdateAsync(instance, "mod", mismatchCandidate, ct);

        Assert.False(failResult.Success);
        Assert.True(File.Exists(originalPath));
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(originalPath, ct));
        Assert.Single(Directory.GetFiles(modsDir));
    }
}

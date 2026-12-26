using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CmlLib.Core.Auth;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;

namespace ZenithLauncher.Tests;

public sealed class ReviewFixesTests
{
    [Theory]
    [InlineData("Steve", "5627dd98e6be3c21b8a8e92344183641")]
    [InlineData("Alex", "36532b5ec4423dbba24cc7e55d0f979a")]
    [InlineData("Player_123", "592ac8aaa3923300916e00427a650c3b")]
    [InlineData("Игрок", "770c6db4443539fa89079b7f4fb309b1")]
    public void OfflineUuid_UsesDeterministicMinecraftUuidV3_InAccountAndLaunchSession(string username, string expectedUuid)
    {
        using var scope = new TempAppDataScope();
        var actual = AccountService.CreateOfflineUuid(username);

        Assert.Equal(expectedUuid, actual);

        var accounts = new AccountService();
        var added = accounts.AddOfflineAccount(username);
        Assert.Equal(expectedUuid, added.Uuid);

        var session1 = LaunchService.CreateSession(added);
        var session2 = LaunchService.CreateSession(added);
        Assert.Equal(expectedUuid, session1.UUID);
        Assert.Equal(session1.UUID, session2.UUID);
    }

    [Fact]
    public void MicrosoftAuth_CreatePkcePairAndAuthorizeUrl_FollowsRfc7636()
    {
        var (verifier, challenge) = MicrosoftAuthService.CreatePkcePair();

        Assert.InRange(verifier.Length, 43, 128);
        Assert.DoesNotContain("=", verifier);
        Assert.DoesNotContain("+", verifier);
        Assert.DoesNotContain("/", verifier);

        var recomputed = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        Assert.Equal(recomputed, challenge);

        var url = MicrosoftAuthService.BuildAuthorizeUrl("http://localhost:12345", "deadbeef", challenge);
        Assert.Contains("code_challenge=" + Uri.EscapeDataString(challenge), url);
        Assert.Contains("code_challenge_method=S256", url);
        Assert.Contains("state=deadbeef", url);
        Assert.Contains("redirect_uri=" + Uri.EscapeDataString("http://localhost:12345"), url);
    }

    [Fact]
    public async Task AiCrashDoctorService_DefaultAndCustomDisposeSafely()
    {
        var ct = TestContext.Current.CancellationToken;
        using (var first = new AiCrashDoctorService())
        {
            Assert.False(await first.CheckStatusAsync(forceRefresh: true, ct));
        }

        using (var second = new AiCrashDoctorService())
        {
            Assert.False(await second.CheckStatusAsync(forceRefresh: true, ct));
        }

        var handler = new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"available":false}""", Encoding.UTF8, "application/json")
        }));
        using var custom = new AiCrashDoctorService(handler, "https://worker.test");
        Assert.False(await custom.CheckStatusAsync(forceRefresh: true, ct));
    }

    [Fact]
    public void ContentMetadataReader_DirectoryPack_SkipsOversizedFilesSafely()
    {
        using var scope = new TempAppDataScope();
        var packDir = Path.Combine(scope.Dir, "OversizedPack");
        Directory.CreateDirectory(packDir);

        // Create sparse-like files slightly over the reader limits (8 MB icon / 2 MB mcmeta)
        using (var iconFs = File.Create(Path.Combine(packDir, "pack.png")))
            iconFs.SetLength(9L * 1024 * 1024);
        using (var metaFs = File.Create(Path.Combine(packDir, "pack.mcmeta")))
            metaFs.SetLength(3L * 1024 * 1024);

        var entry = new InstanceFileEntry
        {
            Name = "OversizedPack",
            FullPath = packDir,
            Kind = InstanceFileKind.ResourcePack,
            IsDirectory = true
        };

        ContentMetadataReader.Enrich(entry);

        Assert.Equal("OversizedPack", entry.Title);
        Assert.False(entry.HasPreview);
        Assert.True(string.IsNullOrEmpty(entry.Description));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request);
    }
}

using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Launch;

namespace ZenithLauncher.Tests;

public class LoaderDownloadTests
{
    [Theory]
    [InlineData("fabric", "net.fabricmc")]
    [InlineData("quilt", "org.quiltmc")]
    public async Task RejectsBadMirrorsThenReusesMatchingProfile(string loader, string group)
    {
        using var scope = new TempAppDataScope();
        var path = Path.Combine(scope.Dir, "versions", "profile.json");
        var valid = JsonSerializer.Serialize(new
        {
            id = $"{loader}-loader-0.20.1-26.4.1", inheritsFrom = "26.4.1",
            mainClass = "example.KnotClient",
            libraries = new[] { new { name = $"{group}:{loader}-loader:0.20.1" } }
        });
        string[] responses = ["<html>", "{", valid.Replace("26.4.1", "26.3"),
            valid.Replace(":0.20.1", ":0.19.5"), valid];
        int calls = 0;
        Task Ensure() => ModLoaderInstaller.EnsureLoaderProfileAsync(path, loader, "26.4.1", "0.20.1",
            ["a", "b", "c", "d", "e"], (_, _) => Task.FromResult<string?>(responses[calls++]),
            TestContext.Current.CancellationToken);
        await Ensure();
        Assert.Equal(valid, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        await Ensure();
        Assert.Equal(5, calls);
    }

    [Fact]
    public async Task UnavailableMirrorsPreserveExistingFile()
    {
        using var scope = new TempAppDataScope();
        var path = Path.Combine(scope.Dir, "profile.json");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(path, "original", token);
        await Assert.ThrowsAsync<InvalidDataException>(() => ModLoaderInstaller.EnsureLoaderProfileAsync(
            path, "fabric", "26.4.1", "0.20.1", ["a", "b"],
            (url, _) => Task.FromResult<string?>(url == "a" ? null : "{}"), token));
        Assert.Equal("original", await File.ReadAllTextAsync(path, token));
    }

    [Fact]
    public async Task TruncatedDownloadDoesNotRestartInstallation()
    {
        int calls = 0;
        await Assert.ThrowsAsync<EndOfStreamException>(() => LaunchService.WithManifestRetryAsync(() =>
        {
            calls++;
            throw new EndOfStreamException();
        }, TestContext.Current.CancellationToken));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task SharingViolationRetriesManifest()
    {
        int calls = 0;
        await LaunchService.WithManifestRetryAsync(() => ++calls == 1
            ? Task.FromException(new IOException("busy", unchecked((int)0x80070020)))
            : Task.CompletedTask, TestContext.Current.CancellationToken);
        Assert.Equal(2, calls);
    }
}

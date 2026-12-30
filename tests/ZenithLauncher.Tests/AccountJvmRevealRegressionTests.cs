using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CmlLib.Core.ProcessBuilder;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Tests;

public class AccountJvmRevealRegressionTests
{
    [Theory]
    [InlineData(8, false)]
    [InlineData(9, true)]
    [InlineData(11, true)]
    [InlineData(17, true)]
    public void ModuleOptionsAgreeForEditorAndLauncher(int major, bool supported)
    {
        const string flag = "--add-opens";
        const string value = "java.base/java.lang=ALL-UNNAMED";
        const string keep = "-Dkeep=yes";
        var expected = supported ? new[] { flag, value, keep } : [keep];
        Assert.Equal(expected, JvmArgsValidator.SplitArgs(JvmArgsValidator.Validate($"{flag} {value} {keep}", major).CleanedArgs));
        // User CLI input maps each token to a separate CmlLib argument; inherited manifests may group values.
        var split = new[] { new MArgument(flag), new MArgument(value), new MArgument(keep) };
        var grouped = new[] { new MArgument(new[] { flag, value, keep }) };
        foreach (var input in new[] { split, grouped })
            Assert.Equal(expected, LaunchService.SanitizeJvmArgs(input, major).SelectMany(x => x.Values!).ToArray());
    }

    [Theory]
    [InlineData(11, "-XX:+UseZGC", true)]
    [InlineData(8, "-XX:+UseZGC", false)]
    [InlineData(11, "--enable-preview", false)]
    [InlineData(12, "--enable-preview", true)]
    [InlineData(17, "-XX:-UseConcMarkSweepGC", false)]
    [InlineData(11, "-XX:-UseConcMarkSweepGC", true)]
    public void SettingsAndCommandApplyIdenticalCompatibility(int major, string flag, bool keep)
    {
        Assert.Equal(!keep, JvmArgsValidator.Validate(flag, major).HasIncompatibleFlags);
        Assert.Equal(keep, LaunchService.SanitizeJvmArgs([new MArgument(flag)], major).Any());
    }

    [Fact]
    public void RevealTargetsExplorerForFilesAndWorldsAndRejectsOutsidePaths()
    {
        using var scope = new TempAppDataScope();
        var folder = Directory.CreateDirectory(Path.Combine(scope.Dir, "content")).FullName;
        var world = Directory.CreateDirectory(Path.Combine(folder, "World 1")).FullName;
        var mod = Path.Combine(folder, "A mod.jar");
        var image = Path.Combine(folder, "Screen.JPG");
        var outside = Path.Combine(scope.Dir, "outside.png");
        foreach (var p in new[] { mod, image, outside }) File.WriteAllBytes(p, []);
        var reveal = FileListViewModel.BuildRevealRequest(folder, mod)!;
        Assert.False(reveal.UseShellExecute);
        Assert.Equal("explorer.exe", Path.GetFileName(reveal.FileName));
        Assert.Equal($"/select,\"{mod}\"", reveal.Arguments);
        Assert.Equal(world, Assert.Single(FileListViewModel.BuildRevealRequest(folder, world)!.ArgumentList));
        Assert.Null(FileListViewModel.BuildRevealRequest(folder, outside));
        Assert.False(FileListViewModel.CanOpenScreenshot(folder, outside));
        Assert.False(FileListViewModel.CanOpenScreenshot(folder, mod));
        Assert.True(FileListViewModel.CanOpenScreenshot(folder, image));
    }

    private sealed class SignIn : IMicrosoftSignIn
    {
        public Task<MicrosoftAuthService.MsAuthResult> AuthenticateAsync(CancellationToken ct) =>
            Task.FromResult(new MicrosoftAuthService.MsAuthResult("Alex", "test-id", "initial", "refresh-initial", DateTimeOffset.UtcNow.AddHours(2)));
        public Task<MicrosoftAuthService.MsAuthResult> RefreshAsync(string refreshToken, CancellationToken ct) =>
            Task.FromResult(new MicrosoftAuthService.MsAuthResult("Alex", "test-id", "renewed", "refresh-renewed", DateTimeOffset.UtcNow.AddHours(3)));
    }

    [Fact]
    public async Task ReturnedAccountSnapshotsStayIndependentAcrossRefreshAndCallerEdits()
    {
        using var scope = new TempAppDataScope();
        var service = new AccountService(new SignIn());
        var ct = TestContext.Current.CancellationToken;
        var added = await service.AuthenticateMicrosoftAsync(ct);
        var listed = Assert.Single(service.GetAccounts());
        var active = service.GetActiveAccount()!;
        var fresh = await service.EnsureSessionFreshAsync(added.Id, ct: ct);
        Assert.NotNull(fresh);
        added.Username = listed.Username = active.Username = fresh.Username = "not stored";
        Assert.Equal("Alex", service.GetActiveAccount()!.Username);
        var renewed = await service.EnsureSessionFreshAsync(added.Id, forceRefresh: true, ct: ct);
        Assert.NotNull(renewed);
        Assert.Equal("renewed", renewed.AccessToken);
        Assert.Equal("refresh-renewed", renewed.RefreshToken);
        Assert.Equal("initial", active.AccessToken);
        Assert.Equal("refresh-initial", active.RefreshToken);
        renewed.RefreshToken = "not stored";
        Assert.Equal("refresh-renewed", service.GetActiveAccount()!.RefreshToken);
    }
}

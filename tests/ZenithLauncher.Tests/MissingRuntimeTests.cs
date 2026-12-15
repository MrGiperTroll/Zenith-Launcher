using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Launch;

namespace ZenithLauncher.Tests;

public class MissingRuntimeTests
{
    [Fact]
    public async Task NoMatchingJavaAndDownloadsDisabledKeepsExplicitSettings()
    {
        using var scope = new TempAppDataScope();
        const int unavailableMajor = 999;
        const string settings = """{"AutoManageJava":false,"Java21Path":"D:\\Моя Java\\bin\\java.exe"}""";
        File.WriteAllText(ZenithPaths.ConfigFilePath, settings);
        var config = LauncherConfigData.Load();
        var profile = new InstanceModel { JavaMode = "Recommended" };
        var token = TestContext.Current.CancellationToken;
        Assert.Null(await JavaRuntimeService.ResolveInstallerJavaAsync(profile, config, unavailableMajor, scope.Dir, null, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => JavaRuntimeService.ResolveLaunchJavaAsync(
            profile, config, unavailableMajor, scope.Dir, null, token));
        Assert.Equal(settings, File.ReadAllText(ZenithPaths.ConfigFilePath));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(scope.Dir, "runtime")));
    }
}

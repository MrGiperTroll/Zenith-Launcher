using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Shell;

namespace ZenithLauncher.Tests;

public class ConfigRecoveryTests
{
    [Fact]
    public void LockedConfigCannotBeReplacedWithStartupDefaults()
    {
        using var scope = new TempAppDataScope();
        var path = ZenithPaths.ConfigFilePath;
        const string settings = """{"LauncherName":"Мой лаунчер","Java21Path":"D:\\Моя Java\\java.exe"}""";
        File.WriteAllText(path, settings);
        var queue = new LauncherConfigQueue(() => new LauncherConfigData(), () => true, _ => { }, () => true, _ => { });
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            queue.Load();
        queue.SaveLauncherConfig(flushSync: true);
        Assert.Equal(settings, File.ReadAllText(path));
        Assert.Equal("Мой лаунчер", queue.Load()?.LauncherName);
        queue.FlushPendingConfigSave();
        Assert.Equal(settings, File.ReadAllText(path));
    }

    [Fact]
    public void SavingAfterTruncatedConfigPreservesOriginalBytes()
    {
        using var scope = new TempAppDataScope();
        var path = ZenithPaths.ConfigFilePath;
        File.WriteAllText(path, "{\"LauncherName\":\"Мой лаунчер\",");
        var bytes = File.ReadAllBytes(path);
        var queue = new LauncherConfigQueue(() => new LauncherConfigData { LauncherName = "Recovered" },
            () => true, _ => { }, () => true, error => throw error);
        queue.Load();
        queue.SaveLauncherConfig(flushSync: true);
        Assert.Equal(bytes, File.ReadAllBytes(Assert.Single(Directory.GetFiles(scope.Dir, "launcher_config.json.*.bak"))));
        Assert.Equal("Recovered", queue.Load()?.LauncherName);
    }
}

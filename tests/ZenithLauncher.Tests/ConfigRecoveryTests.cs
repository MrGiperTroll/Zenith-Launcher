using System.Text.Json;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.Services.Shell;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Tests;

public class ConfigRecoveryTests
{
    [Fact]
    public void ConfigSaveAfterHookReportsOnlySnapshotsWrittenToDisk()
    {
        using var data = new TempAppDataScope();
        using var scope = new PluginLifecycleScope("config-observer");
        var operations = new PluginOperations();
        var hooks = new PluginOperations.Scoped(operations, scope);
        var completed = new List<string>();
        using var subscription = hooks.After(PluginOperationKind.ConfigSave, op => completed.Add(op.Value), 0);
        var language = "Auto";
        var queue = new LauncherConfigQueue(() => new LauncherConfigData { Language = language },
            () => true, _ => { }, () => true, _ => { }, operations);
        var path = ZenithPaths.ConfigFilePath;
        File.WriteAllText(path, "{}");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Null(queue.Load());
        queue.SaveLauncherConfig(flushSync: true);
        Assert.Empty(completed);

        Assert.NotNull(queue.Load());
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            queue.SaveLauncherConfig(flushSync: true);
        Assert.Empty(completed);
        language = "Deutsch";
        queue.SaveLauncherConfig(flushSync: true);
        Assert.Equal(language, Assert.Single(completed));
        Assert.Equal(language, queue.Load()?.Language);
    }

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

    [AvaloniaFact]
    public void FirstRunWithoutConfigPreservesDetectedOsLanguageAndPersistsIt()
    {
        using var scope = new TempAppDataScope();
        try
        {
            L10n.ApplyDisplay("Русский");
            Assert.False(File.Exists(ZenithPaths.ConfigFilePath));

            using var instances = new InstanceService();
            using var vm = new MainWindowViewModel(new FakeLaunchService(), instances, new FakeAccountService(), initializeDiscordRpc: false);

            Assert.Equal("Русский", vm.SelectedLanguage);
            Assert.Equal("ru", L10n.CurrentLanguage);

            vm.FlushPendingConfigSave();
            Assert.True(File.Exists(ZenithPaths.ConfigFilePath));
            var saved = JsonSerializer.Deserialize(File.ReadAllText(ZenithPaths.ConfigFilePath), LauncherJsonContext.Default.LauncherConfigData);
            Assert.NotNull(saved);
            Assert.Equal("Русский", saved.Language);
        }
        finally
        {
            L10n.ApplyDisplay("English");
        }
    }
}

using System;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Launch;
using ZenithLauncher.ViewModels.Components;

namespace ZenithLauncher.Tests;

public class LaunchResolutionTests
{
    [Theory]
    [InlineData("1.17.1", 16)]
    [InlineData("1.20.4", 17)]
    [InlineData("1.21.4", 21)]
    public void RequiredMajor(string version, int major) =>
        Assert.Equal(major, JavaVersionHelper.InferRequiredJavaMajor(version));

    [Theory]
    [InlineData(11)]
    [InlineData(16)]
    public async Task RecommendedProfileOverridesInvalidCustom(int major)
    {
        using var scope = new TempAppDataScope();
        var path = Path.Combine(scope.Dir, "slot.exe");
        File.WriteAllText(path, "stub");
        var cfg = new LauncherConfigData { JavaMode = "Custom", CustomJavaPath = "missing" };
        if (major == 11) cfg.Java11Path = path; else cfg.Java16Path = path;
        var profile = new InstanceModel { JavaMode = "Recommended" };
        Assert.Equal(path, await JavaRuntimeService.ResolveLaunchJavaAsync(profile, cfg, major, scope.Dir, null, TestContext.Current.CancellationToken));
        Assert.Equal("missing", cfg.CustomJavaPath);
    }

    [Fact]
    public async Task BrokenRuntimeNeverPublished()
    {
        using var scope = new TempAppDataScope();
        var zip = Path.Combine(scope.Dir, "jdk.zip");
        var root = Directory.CreateDirectory(Path.Combine(scope.Dir, "runtime")).FullName;
        var existing = Directory.CreateDirectory(Path.Combine(root, "jdk-21")).FullName;
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            archive.CreateEntry("jdk-21/lib/jvm.cfg");
            archive.CreateEntry("jdk-21/bin/java.exe");
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => JavaRuntimeService.InstallArchiveAsync(zip, 21, root, TestContext.Current.CancellationToken));
        Assert.Equal(existing, Assert.Single(Directory.GetDirectories(root)));
        Assert.Empty(Directory.GetFileSystemEntries(existing));
    }

    [Theory]
    [InlineData("{\"MaxMemoryMb\":6144}", 6144)]
    [InlineData("{\"RamMb\":8192,\"MaxMemoryMb\":6144}", 8192)]
    [InlineData("{\"MaxMemoryMb\":4096}", null)]
    public void LegacyRam(string json, int? ram)
    {
        var model = JsonSerializer.Deserialize(json, LauncherJsonContext.Default.InstanceModel)!;
        Assert.Equal(ram, model.RamMb);
        Assert.DoesNotContain("MaxMemoryMb", JsonSerializer.Serialize(model, LauncherJsonContext.Default.InstanceModel));
    }

    [Fact]
    public void QuotedJvmArguments()
    {
        var tokens = JvmArgsValidator.SplitArgs("-Ddir=\"C:\\Program Files\\jdk\"\t-Dx=\\\"ok\\\" \"\" -XX:+UseG1GC");
        Assert.Equal(new[] { @"-Ddir=C:\Program Files\jdk", "-Dx=\"ok\"", "", "-XX:+UseG1GC" }, tokens);
        Assert.Throws<FormatException>(() => JvmArgsValidator.SplitArgs("-Dx=\"broken"));
    }

    [Theory]
    [InlineData("{\"1.20.1\":[\"1.20.1-47.4.9\",\"1.20.1-47.4.10\",\"1.20.1-47.3.12\"]}", "1.20.1", "47.4.10")]
    [InlineData("{\"versions\":[\"1.21.1-52.0.9\",\"1.21.1-52.0.40\",\"1.21.1-52.0.12\"]}", "1.21.1", "52.0.40")]
    [InlineData("[{\"version\":\"1.20.1-47.4.9\"},{\"version\":\"1.20.1-47.4.10\"}]", "1.20.1", "47.4.10")]
    public void ResolveForgeBuildFromListUsesNumericOrder(string json, string gameVersion, string expected)
    {
        Assert.Equal(expected, ModLoaderInstaller.ResolveForgeBuildFromList(json, gameVersion));
    }

    [Fact]
    public void LockAspectRatioDoesNotCascadeShrinkResolution()
    {
        using var scope = new TempAppDataScope();
        var vm = new LaunchViewModel(new FakeLaunchService(), new FakeAccountService(), new InstanceService(), new ConsoleViewModel());
        vm.IsLockAspectRatio = true;

        vm.GameWidth = 1366;
        Assert.Equal(1366, vm.GameWidth);
        Assert.Equal(768, vm.GameHeight);

        vm.GameWidth = 800;
        Assert.Equal(800, vm.GameWidth);
        Assert.Equal(600, vm.GameHeight);
    }
}

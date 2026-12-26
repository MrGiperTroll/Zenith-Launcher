using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CmlLib.Core.ProcessBuilder;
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
        var cfg = new LauncherConfigData { JavaMode = "Custom", CustomJavaPath = "missing", AutoManageJava = false };
        if (major == 11) cfg.Java11Path = path; else cfg.Java16Path = path;
        var profile = new InstanceModel { JavaMode = "Recommended" };
        // Invalid stub slot.exe must be rejected, and global Custom mode must not be thrown.
        try
        {
            var resolved = await JavaRuntimeService.ResolveLaunchJavaAsync(profile, cfg, major, scope.Dir, null, TestContext.Current.CancellationToken);
            Assert.NotEqual(path, resolved);
        }
        catch (InvalidOperationException ex)
        {
            Assert.DoesNotContain(L10n.T("mw_status_java_invalid"), ex.Message);
        }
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

    [Fact]
    public void SanitizeJvmArgs_FiltersIncompatibleFlagsAndDeduplicatesByValues()
    {
        var modernInput = new[]
        {
            new MArgument("-XX:+UseConcMarkSweepGC"),
            new MArgument("-XX:PermSize=128m"),
            new MArgument("-XX:MaxPermSize=256m"),
            new MArgument("-XX:+UseG1GC"),
            new MArgument("-XX:+UseG1GC"),
            new MArgument("-Dlog4j2.formatMsgNoLookups=true"),
            new MArgument("-Dlog4j2.formatMsgNoLookups=true"),
            new MArgument(["-XX:+AggressiveOpts", "-Dzenith.test=1"]),
            new MArgument("--add-opens=java.base/java.lang=ALL-UNNAMED"),
            new MArgument("   ")
        };

        var modernSanitized = LaunchService.SanitizeJvmArgs(modernInput, 21)
            .SelectMany(a => a.Values ?? Array.Empty<string>())
            .ToArray();

        Assert.Equal(
            new[]
            {
                "-XX:+UseG1GC",
                "-Dlog4j2.formatMsgNoLookups=true",
                "-Dzenith.test=1",
                "--add-opens=java.base/java.lang=ALL-UNNAMED"
            },
            modernSanitized);

        var legacyInput = new[]
        {
            new MArgument(["--add-opens", "java.base/java.lang=ALL-UNNAMED"]),
            new MArgument("-XX:+UseZGC"),
            new MArgument("-XX:+DisableExplicitGC"),
            new MArgument("-XX:+UnlockExperimentalVMOptions"),
            new MArgument("-XX:+UseConcMarkSweepGC"),
            new MArgument("-XX:+UseConcMarkSweepGC")
        };

        var legacySanitized = LaunchService.SanitizeJvmArgs(legacyInput, 8)
            .SelectMany(a => a.Values ?? Array.Empty<string>())
            .ToArray();

        Assert.Equal(new[] { "-XX:+DisableExplicitGC", "-XX:+UnlockExperimentalVMOptions", "-XX:+UseConcMarkSweepGC" }, legacySanitized);
    }

    [Fact]
    public async Task TryFindJavaAsync_AndInstallerResolution_RejectInvalidJavaHomeAndBareJavaFallback()
    {
        using var scope = new TempAppDataScope();
        var prevJavaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        try
        {
            var fakeBin = Path.Combine(scope.Dir, "fake-jdk", "bin");
            Directory.CreateDirectory(fakeBin);
            File.WriteAllText(Path.Combine(fakeBin, "java.exe"), "not-an-exe");
            Environment.SetEnvironmentVariable("JAVA_HOME", Path.Combine(scope.Dir, "fake-jdk"));

            Assert.False(await JavaRuntimeService.TryFindJavaAsync(999, TestContext.Current.CancellationToken));

            var cfg = new LauncherConfigData { AutoManageJava = false, JavaMode = "Recommended" };
            var profile = new InstanceModel { Name = "ForgeTest", Version = "1.21.4", LoaderType = "Forge", JavaMode = "Recommended" };

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                LaunchService.ResolveInstallerJavaExecutableAsync(
                    profile, cfg, 999, scope.Dir, null, TestContext.Current.CancellationToken));
        }
        finally
        {
            Environment.SetEnvironmentVariable("JAVA_HOME", prevJavaHome);
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests;

public class CrashDoctorRegressionTests
{
    private static async Task<(PluginManager Manager, InstanceModel Instance)> SetupCrashDoctorAsync(
        InstanceService instances,
        string name,
        string mcVersion,
        string loader)
    {
        var accounts = new FakeAccountService();
        var inst = await instances.CreateInstanceAsync(name, mcVersion, loader);
        Assert.NotNull(inst);

        var manager = new PluginManager();
        manager.TrustConfirmationHandler = req =>
        {
            req.Completion.TrySetResult(true);
            return req.Completion.Task;
        };
        manager.Initialize(CreateTestHost(instances, accounts), seedBundledPlugins: false);
        manager.SeedBundledPlugins(ResolveBundledPluginsDir());
        manager.ReloadPlugins();
        Assert.True(await manager.SetPluginEnabledAsync("crash-doctor", true));
        return (manager, inst!);
    }

    private static string GetReportPath(string instanceId)
        => Path.Combine(ZenithPaths.PluginsDir, "crash-doctor", $"report-{instanceId}.json");

    private static string[] ReadRuleIds(string reportPath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(reportPath));
        return doc.RootElement
            .GetProperty("causes")
            .EnumerateArray()
            .Select(c => c.GetProperty("ruleId").GetString() ?? "")
            .ToArray();
    }

    [AvaloniaFact]
    public async Task CrashDoctor_Forge1201ExitZeroWithFmlReport_DetectsPonderMissingFlywheel()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var (manager, inst) = await SetupCrashDoctorAsync(instances, "ForgePonder", "1.20.1", "Forge");
        using var _ = manager;

        await manager.InvokeGameLaunchedAsync(inst);

        var crashDir = Directory.CreateDirectory(Path.Combine(inst.Path, "crash-reports"));
        var fmlReportPath = Path.Combine(crashDir.FullName, "crash-2026-12-16_17.09.14-fml.txt");
        await File.WriteAllTextAsync(fmlReportPath, """
            ---- Minecraft Crash Report ----
            Time: 2026-12-16 17:09:14
            Description: Mod loading error has occurred

            java.lang.Exception: Mod Loading has failed
                at net.minecraftforge.logging.CrashReportExtender.dumpModLoadingCrashReport(CrashReportExtender.java:60)

            -- Head --
            Mod ponder requires flywheel 1.0.0 or above, and below 2.0
            Currently, flywheel is not installed
            """, TestContext.Current.CancellationToken);

        await manager.InvokeGameExitedAsync(inst, 0);

        var reportPath = GetReportPath(inst.Id);
        Assert.True(File.Exists(reportPath), "Crash Doctor should generate a diagnostic report on Forge FML exit code 0.");
        var ruleIds = ReadRuleIds(reportPath);
        Assert.Contains("mod_missing_dep:flywheel", ruleIds);
    }

    [AvaloniaFact]
    public async Task CrashDoctor_HealthyExitZero_StaysSilent()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var (manager, inst) = await SetupCrashDoctorAsync(instances, "HealthyExit0", "1.20.1", "Forge");
        using var _ = manager;

        var logsDir = Directory.CreateDirectory(Path.Combine(inst.Path, "logs"));
        await File.WriteAllTextAsync(
            Path.Combine(logsDir.FullName, "latest.log"),
            "[17:00:00] [Render thread/INFO]: Sound engine started\n[17:05:00] [Render thread/INFO]: Stopping!\n",
            TestContext.Current.CancellationToken);

        await manager.InvokeGameLaunchedAsync(inst);
        await manager.InvokeGameExitedAsync(inst, 0);

        Assert.False(File.Exists(GetReportPath(inst.Id)), "Healthy exit code 0 must not trigger Crash Doctor.");
    }

    [AvaloniaFact]
    public async Task CrashDoctor_ExtractsAllDependenciesFromMultiErrorFmlReport()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var (manager, inst) = await SetupCrashDoctorAsync(instances, "MultiFmlDeps", "1.20.1", "Forge");
        using var _ = manager;

        await manager.InvokeGameLaunchedAsync(inst);

        var crashDir = Directory.CreateDirectory(Path.Combine(inst.Path, "crash-reports"));
        await File.WriteAllTextAsync(Path.Combine(crashDir.FullName, "crash-2026-12-16_17.10.00-fml.txt"), """
            ---- Minecraft Crash Report ----
            Description: Mod loading error has occurred

            Missing or unsupported mandatory dependencies:
                Mod ID: 'geckolib', Requested by: 'alexsmobs', Expected range: '[4.4,)', Actual version: '[MISSING]'
                Mod ID: 'citadel', Requested by: 'alexsmobs', Expected range: '[2.5.4,)', Actual version: '2.4.0'

            Mod ponder requires flywheel 1.0.0 or above, and below 2.0
            Currently, flywheel is not installed
            """, TestContext.Current.CancellationToken);

        await manager.InvokeGameExitedAsync(inst, 0);

        var reportPath = GetReportPath(inst.Id);
        Assert.True(File.Exists(reportPath));
        var ruleIds = ReadRuleIds(reportPath);
        Assert.Contains("mod_missing_dep:geckolib", ruleIds);
        Assert.Contains("mod_missing_dep:citadel", ruleIds);
        Assert.Contains("mod_missing_dep:flywheel", ruleIds);
    }

    [AvaloniaFact]
    public async Task CrashDoctor_DetectsFabricIncompatibleMods_Duplicates_AndMixinErrors()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();

        // 1. Fabric Incompatible mods found! (exit 0 via latest.log marker)
        var (manager1, fabricInst) = await SetupCrashDoctorAsync(instances, "FabricIncompat", "1.21.1", "Fabric");
        using (manager1)
        {
            var logsDir = Directory.CreateDirectory(Path.Combine(fabricInst.Path, "logs"));
            await File.WriteAllTextAsync(Path.Combine(logsDir.FullName, "latest.log"), """
                [17:12:00] [main/ERROR]: Incompatible mods found!
                net.fabricmc.loader.impl.FormattedException: Some of your mods are incompatible with the game or each other!
                A potential solution has been determined, this may resolve your problem:
                    - Install cloth-config, version 15.0.128 or later.
                More details:
                    - Mod 'Iris' (iris) 1.7.0 requires version 0.5.8 or later of mod 'Sodium' (sodium), which is missing!
                """, TestContext.Current.CancellationToken);

            await manager1.InvokeGameLaunchedAsync(fabricInst);
            await manager1.InvokeGameExitedAsync(fabricInst, 0);

            var ruleIds = ReadRuleIds(GetReportPath(fabricInst.Id));
            Assert.Contains("mod_missing_dep:sodium", ruleIds);
            Assert.Contains("mod_missing_dep:cloth-config", ruleIds);
        }

        // 2. Duplicate mod + InvalidMixinException / MixinApplyError
        var (manager2, mixinInst) = await SetupCrashDoctorAsync(instances, "DupAndMixin", "1.20.1", "Forge");
        using (manager2)
        {
            await manager2.InvokeGameLaunchedAsync(mixinInst);
            var crashDir = Directory.CreateDirectory(Path.Combine(mixinInst.Path, "crash-reports"));
            await File.WriteAllTextAsync(Path.Combine(crashDir.FullName, "crash-2026-12-16_17.15.00-client.txt"), """
                ---- Minecraft Crash Report ----
                net.minecraftforge.fml.loading.moddiscovery.DuplicateModsFoundException: Found a duplicate mod sodium
                org.spongepowered.asm.mixin.transformer.throwables.InvalidMixinException: Critical injection failure
                org.spongepowered.asm.mixin.transformer.throwables.MixinApplyError: Mixin [example.mixins.json:ClientMixin] failed
                """, TestContext.Current.CancellationToken);

            await manager2.InvokeGameExitedAsync(mixinInst, 1);

            var ruleIds = ReadRuleIds(GetReportPath(mixinInst.Id));
            Assert.Contains("duplicate_mod", ruleIds);
            Assert.Contains("mixin_mod_crash", ruleIds);
        }
    }

    [AvaloniaFact]
    public async Task CrashDoctor_50000GameLogsAndLargeLatestLogAndFmlCrash_DoesNotHitJintMemoryLimit()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();
        var inst = await instances.CreateInstanceAsync("Stress50k", "1.20.1", "Forge");
        Assert.NotNull(inst);

        var logsDir = Directory.CreateDirectory(Path.Combine(inst!.Path, "logs"));
        var latestLogPath = Path.Combine(logsDir.FullName, "latest.log");
        var filler = "[12:00:00] [Render thread/INFO]: " + new string('A', 220) + Environment.NewLine;
        using (var sw = new StreamWriter(latestLogPath))
        {
            // > 5.5 MB latest.log
            for (int i = 0; i < 24_000; i++)
                sw.Write(filler);
            sw.WriteLine("[12:59:59] [main/ERROR]: Mod loading error has occurred");
        }
        Assert.True(new FileInfo(latestLogPath).Length > 5 * 1024 * 1024);

        var runtime = new JsPluginRuntime();
        var crashDoctorPath = Path.Combine(ResolveBundledPluginsDir(), "crash-doctor.js");
        var fileHash = JsPluginRuntime.ComputeFileSha256(crashDoctorPath);
        var host = CreateTestHost(instances, accounts);
        var scopedHost = new PluginScopedHost(
            "crash-doctor",
            host,
            (_, _) => true,
            (_, _, _, _) => { });

        // Populate 350 mods (matching large real-world modpacks like Lucky World Invasion)
        var modsDir = Directory.CreateDirectory(Path.Combine(inst.Path, "mods"));
        for (int i = 0; i < 350; i++)
        {
            await File.WriteAllBytesAsync(Path.Combine(modsDir.FullName, $"sample-content-mod-{i:D3}-1.20.1.jar"), Array.Empty<byte>(), TestContext.Current.CancellationToken);
        }

        Exception? runtimeError = null;
        using var plugin = runtime.Load(crashDoctorPath, fileHash, scopedHost, (_, ex) => runtimeError ??= ex);

        var baseInfo = PluginInstanceMapper.FromModel(inst);
        var info = new ZenithLauncher.PluginApi.PluginInstanceInfo
        {
            Id = baseInfo.Id,
            LaunchSessionId = "stress-50k",
            Name = baseInfo.Name,
            Version = baseInfo.Version,
            LoaderType = baseInfo.LoaderType,
            LoaderVersion = baseInfo.LoaderVersion,
            Path = baseInfo.Path,
            Group = baseInfo.Group,
            IsRunning = true
        };
        await plugin.InvokeGameLaunchedAsync(info);

        var crashDir = Directory.CreateDirectory(Path.Combine(inst.Path, "crash-reports"));
        var fmlPath = Path.Combine(crashDir.FullName, "crash-2026-12-16_17.20.00-fml.txt");
        var stackFrames = string.Join("\n", Enumerable.Range(0, 100).Select(i => $"    at com.example.modpack.feature{i}.subpkg.Handler{i}.run(Handler{i}.java:{10 + i})"));
        await File.WriteAllTextAsync(fmlPath, $"""
            ---- Minecraft Crash Report ----
            Description: Mod loading error has occurred
            java.lang.Exception: Mod Loading has failed
            {stackFrames}
            Mod ponder requires flywheel 1.0.0 or above, and below 2.0
            Currently, flywheel is not installed
            """, TestContext.Current.CancellationToken);

        var longChunk = new string('X', 2500);
        for (int i = 0; i < 50_000; i++)
        {
            var msg = (i % 100 == 0)
                ? $"[12:00:00] [Server thread/INFO]: chunk tick #{i} {longChunk}"
                : $"[12:00:00] [Render thread/INFO]: normal minecraft log line #{i} loaded resource";
            plugin.InvokeGameLog(new ZenithLauncher.PluginApi.PluginLogEntry("stress-50k", inst.Id, DateTimeOffset.UtcNow, "stdout", msg));
            Assert.Null(runtimeError);
        }

        await plugin.InvokeGameExitedAsync(new ZenithLauncher.PluginApi.PluginGameExitInfo
        {
            Instance = info,
            ExitCode = 0,
            LatestLogPath = latestLogPath
        });

        Assert.Null(runtimeError);
        var reportPath = GetReportPath(inst.Id);
        Assert.True(File.Exists(reportPath), "Crash Doctor should still produce a report after 50,000 log lines.");
        var ruleIds = ReadRuleIds(reportPath);
        Assert.Contains("mod_missing_dep:flywheel", ruleIds);
    }

    [AvaloniaFact]
    public async Task CrashDoctor_ForgeOutdatedLoaderVersion_DetectsLoaderVersionMismatch()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var (manager, inst) = await SetupCrashDoctorAsync(instances, "ForgeOutdated", "1.20.1", "Forge");
        using (manager)
        {
            await manager.InvokeGameLaunchedAsync(inst);

            var crashDir = Directory.CreateDirectory(Path.Combine(inst.Path, "crash-reports"));
            await File.WriteAllTextAsync(Path.Combine(crashDir.FullName, "crash-2026-12-16_18.20.22-fml.txt"), """
                ---- Minecraft Crash Report ----
                Description: Mod loading error has occurred

                java.lang.Exception: Mod Loading has failed
                Mod dnvcarriercube requires forge 47.4.18 or above, and below 48
                Currently, forge is 47.4.4

                Mod libertad requires forge 47.4.18 or above, and below 48
                Currently, forge is 47.4.4
                """, TestContext.Current.CancellationToken);

            await manager.InvokeGameExitedAsync(inst, 0);

            var reportPath = GetReportPath(inst.Id);
            Assert.True(File.Exists(reportPath), "Crash Doctor should generate a report for outdated Forge version.");
            var ruleIds = ReadRuleIds(reportPath);
            Assert.Contains("loader_version:forge", ruleIds);
        }
    }
}

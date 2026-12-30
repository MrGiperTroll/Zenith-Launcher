using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Jint;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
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


    [Fact]
    public void LocalDiagnosisDoesNotConsultLegacyReportOrNetworkBeforeShowingFixes()
    {
        var engine = new Jint.Engine();
        var script = File.ReadAllText(Path.Combine(ResolveBundledPluginsDir(), "crash-doctor.js"));
        engine.Execute(script.Replace("export const ", "const ", StringComparison.Ordinal).Replace("export function ", "function ", StringComparison.Ordinal));
        engine.Execute("""
            const calls = [], inst = {id:"fixture", name:"Demo", path:"fixture", version:"1.20.1", loaderType:"Fabric"};
            let exitHook, modal, report, oldReads = 0;
            const unexpected = key => { calls.push(key); throw new Error(key); };
            const api = {
              launcher:{getLanguage:()=>"en"}, onGameLaunched:()=>{}, onGameLog:()=>{},
              onGameExited:fn=>{exitHook=fn;}, onLanguageChanged:()=>{},
              fs:{join:(...a)=>a.join("/"), exists:()=>false, dirExists:()=>false,
                  dataDir:()=>"plugin", readText:()=>{oldReads++; return '{"aiMode":true,"aiDiagnosis":{"summary":"obsolete"}}';},
                  writeText:(_,json)=>{report=JSON.parse(json);}},
              config:{get:(key,d)=>({saveHistory:true,autoModalOnCrash:true}[key] ?? unexpected(key))},
              instances:{getMods:()=>[], getSettings:()=>({effectiveRamMb:4096,systemMemoryMb:8192}), auditMods:()=>null, getById:()=>inst},
              java:{getRecommendedMajor:()=>17, listInstalled:()=>[], download:()=>unexpected("java.download")},
              ui:{showModal:m=>{modal=m; return {result:new Promise(()=>{})};}},
              get ai(){return unexpected("ai");}, get catalog(){return unexpected("catalog");}, get http(){return unexpected("http");}
            };
            register(api);
            exitHook(inst,1,{tailLogs:["Caused by: java.lang.OutOfMemoryError: Java heap space"]});
            """);
        Assert.Equal("[]", engine.Evaluate("JSON.stringify(calls)").AsString());
        Assert.Equal(0d, engine.Evaluate("oldReads").AsNumber());
        Assert.Equal("oom_heap", engine.Evaluate("report.causes[0].ruleId").AsString());
        Assert.True(engine.Evaluate("modal.actions.some(a=>a.id==='fix_all')").AsBoolean());
        Assert.False(engine.Evaluate("modal.actions.some(a=>a.id==='mode_ai' || a.id==='mode_offline')").AsBoolean());
        Assert.False(engine.Evaluate("Object.keys(report).some(k=>/^ai[A-Z]/.test(k))").AsBoolean());
    }

    [AvaloniaFact]
    public async Task OfflineDoctor_IgnoresPreviousLaunchAndJvmFlags()
    {
        using var scope = new TempAppDataScope();
        var (manager, inst) = await SetupCrashDoctorAsync(new InstanceService(), "OldLog", "1.16.5", "Forge");
        using var lifetime = manager;
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(inst.Path, "logs")).FullName, "latest.log");
        await File.WriteAllTextAsync(path, "Mod Loading has failed", TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-1));
        await manager.InvokeGameLaunchedAsync(inst, "clean");
        await manager.InvokeGameExitedAsync(inst, 0, "clean", []);
        Assert.False(File.Exists(GetReportPath(inst.Id)));

        await manager.InvokeGameLaunchedAsync(inst, "failed");
        await manager.InvokeGameExitedAsync(inst, 137, "failed", ["JVM flags: -XX:+HeapDumpOnOutOfMemoryError"]);
        Assert.Equal(["unknown_crash"], ReadRuleIds(GetReportPath(inst.Id)));
    }

    [AvaloniaFact]
    public async Task OfflineDoctor_DistinguishesRuntimeFailuresAndKeepsRootCause()
    {
        using var scope = new TempAppDataScope();
        var (manager, inst) = await SetupCrashDoctorAsync(new InstanceService(), "Runtime", "1.16.5", "Fabric");
        using var lifetime = manager;
        foreach (var (rule, line) in new[]
        {
            ("oom_native", "There is insufficient memory for the Java Runtime Environment to continue."),
            ("oom_native", "java.lang.OutOfMemoryError: unable to create native thread"),
            ("oom_direct", "java.lang.OutOfMemoryError: Cannot reserve 8192 bytes of direct buffer memory"),
            ("disk_full", "Caused by: java.io.IOException: No space left on device"),
            ("broken_archive", "Caused by: java.util.zip.ZipException: zip END header not found"),
            ("native_library", "java.lang.UnsatisfiedLinkError: no lwjgl64 in java.library.path"),
            ("java_too_old", "Mod 'Example' (example) 1.0 requires version 17 or later of 'OpenJDK 64-Bit Server VM' (java), but only the wrong version is present: 8!"),
            ("oom_heap", "Caused by: java.lang.OutOfMemoryError: Java heap space")
        })
        {
            await manager.InvokeGameLaunchedAsync(inst, rule);
            var tail = Enumerable.Range(0, 20).Select(i => $"[main/ERROR]: Texture {i} missing").Append(line).ToArray();
            await manager.InvokeGameExitedAsync(inst, 1, rule, tail);
            using var doc = JsonDocument.Parse(File.ReadAllText(GetReportPath(inst.Id)));
            var first = doc.RootElement.GetProperty("causes")[0];
            Assert.Equal(rule, first.GetProperty("ruleId").GetString());
            Assert.Equal(line, doc.RootElement.GetProperty("keyLines")[0].GetString());
            if (rule != "oom_heap")
                Assert.DoesNotContain(first.GetProperty("fixes").EnumerateArray(), f => f.GetProperty("kind").GetString() == "set_ram");
        }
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
            using var doc = JsonDocument.Parse(File.ReadAllText(GetReportPath(fabricInst.Id)));
            var installs = doc.RootElement.GetProperty("causes").EnumerateArray()
                .SelectMany(c => c.GetProperty("fixes").EnumerateArray())
                .Where(f => f.GetProperty("kind").GetString() == "install_dependency")
                .ToDictionary(f => f.GetProperty("depModId").GetString()!, f => f.GetProperty("versionRange").GetString());
            Assert.Equal(">=0.5.8", installs["sodium"]);
            Assert.Equal(">=15.0.128", installs["cloth-config"]);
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

    private static byte[] BuildForgeModJarBytes(string modId, string version)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("META-INF/mods.toml");
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write($"""
                modLoader="javafml"
                loaderVersion="[47,)"
                license="MIT"
                [[mods]]
                modId="{modId}"
                version="{version}"
                displayName="{modId}"
                """);
        }
        return ms.ToArray();
    }

    private sealed class FakeCatalogDownloadHttpClient : ICatalogHttpClient
    {
        private readonly Dictionary<string, byte[]> _downloads = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(Func<HttpMethod, string, bool> Match, Func<string, (int StatusCode, string Body)> Handler)> _routes = new();

        public void RegisterDownload(string url, byte[] bytes) => _downloads[url] = bytes;

        public void RegisterRoute(Func<HttpMethod, string, bool> match, Func<string, (int StatusCode, string Body)> handler) =>
            _routes.Add((match, handler));

        public Task<(int StatusCode, string Body)> SendAsync(
            HttpMethod method,
            string url,
            string? jsonBody = null,
            IReadOnlyDictionary<string, string>? headers = null,
            CancellationToken ct = default)
        {
            foreach (var (match, handler) in _routes)
            {
                if (match(method, url))
                    return Task.FromResult(handler(url));
            }
            return Task.FromResult((404, string.Empty));
        }

        public async Task DownloadToStreamAsync(
            string url,
            Stream destination,
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            var bytes = _downloads[url];
            await destination.WriteAsync(bytes, ct);
            progress?.Report(1d);
        }
    }

    [AvaloniaFact]
    public async Task CatalogModResolver_InstallResolvedModAsync_DeduplicatesModIdJarsAndValidatesRange()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var inst = await instances.CreateInstanceAsync("TaczDedupe", "1.20.1", "Forge");
        Assert.NotNull(inst);

        var modsDir = Directory.CreateDirectory(Path.Combine(inst!.Path, "mods"));
        await File.WriteAllBytesAsync(
            Path.Combine(modsDir.FullName, "tacz-forge-1.20.1-1.2.0-hotfix2.jar"),
            BuildForgeModJarBytes("tacz", "1.2.0"),
            TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(
            Path.Combine(modsDir.FullName, "tacz-1.20.1-1.1.7-hotfix2.jar"),
            BuildForgeModJarBytes("tacz", "1.1.7"),
            TestContext.Current.CancellationToken);

        var http = new FakeCatalogDownloadHttpClient();
        const string validUrl = "https://example.test/tacz-1.20.1-1.1.6-hotfix.jar";
        http.RegisterDownload(validUrl, BuildForgeModJarBytes("tacz", "1.1.6-hotfix"));

        var resolver = new CatalogModResolverService(http);
        var result = await resolver.InstallResolvedModAsync(
            inst,
            new PluginCatalogInstallRequest
            {
                InstanceId = inst.Id,
                ModId = "tacz",
                VersionRange = "[1.1.4, 1.1.7)",
                FileName = "tacz-1.20.1-1.1.6-hotfix.jar",
                DownloadUrl = validUrl
            },
            ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.Error);
        var remainingJars = Directory.GetFiles(modsDir.FullName, "*.jar")
            .Select(Path.GetFileName)
            .ToArray();
        Assert.Equal(new[] { "tacz-1.20.1-1.1.6-hotfix.jar" }, remainingJars);

        var backupDir = Path.Combine(inst.Path, ".zenith_backups", "mods");
        Assert.True(Directory.Exists(backupDir));
        var backupNames = Directory.GetFiles(backupDir).Select(Path.GetFileName).ToArray();
        Assert.Contains(backupNames, n => n != null && n.EndsWith("_tacz-forge-1.20.1-1.2.0-hotfix2.jar", StringComparison.Ordinal));
        Assert.Contains(backupNames, n => n != null && n.EndsWith("_tacz-1.20.1-1.1.7-hotfix2.jar", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task CrashDoctor_AggregatesMultipleRequirementsForSameModId_SelectsStrictestRange()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var (manager, inst) = await SetupCrashDoctorAsync(instances, "StrictestRange", "1.20.1", "Forge");
        using var _ = manager;

        await manager.InvokeGameLaunchedAsync(inst);

        var crashDir = Directory.CreateDirectory(Path.Combine(inst.Path, "crash-reports"));
        await File.WriteAllTextAsync(Path.Combine(crashDir.FullName, "crash-2026-12-17_17.30.12-fml.txt"), """
            ---- Minecraft Crash Report ----
            Description: Mod loading error has occurred

            java.lang.Exception: Mod Loading has failed
            Mod ID: 'twilightforest', Requested by: 'tfthreadsafetyaddon', Expected range: '*', Actual version: '[MISSING]'
            Mod ID: 'twilightforest', Requested by: 'twilightdelight', Expected range: '4.3.2145', Actual version: '[MISSING]'
            Mod ID: 'twilightforest', Requested by: 'twilighttweaks', Expected range: '[4.3.1735,)', Actual version: '[MISSING]'
            Mod ID: 'twilightforest', Requested by: 'twilightcompat', Expected range: '[4.3.2145,)', Actual version: '[MISSING]'
            """, TestContext.Current.CancellationToken);

        await manager.InvokeGameExitedAsync(inst, 0);

        var reportPath = GetReportPath(inst.Id);
        Assert.True(File.Exists(reportPath));
        using var doc = JsonDocument.Parse(File.ReadAllText(reportPath));
        var tfCause = doc.RootElement.GetProperty("causes").EnumerateArray()
            .First(c => c.GetProperty("ruleId").GetString() == "mod_missing_dep:twilightforest");
        var installFix = tfCause.GetProperty("fixes").EnumerateArray()
            .First(f => f.GetProperty("kind").GetString() == "install_dependency");
        Assert.Equal("4.3.2145", installFix.GetProperty("versionRange").GetString());
    }

    [AvaloniaFact]
    public async Task CatalogModResolver_FindAndInstallCompatibleModAsync_RejectsWrongModIdAddonAndFallsBackToCurseForge()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var inst = await instances.CreateInstanceAsync("TwilightCrossProvider", "1.20.1", "Forge");
        Assert.NotNull(inst);

        var http = new FakeCatalogDownloadHttpClient();
        const string addonUrl = "https://cdn.modrinth.test/tfthreadsafetyaddon-forge-1.20.1-1.1.0.jar";
        const string realTfUrl = "https://edge.forgecdn.test/files/1234/567/twilightforest-1.20.1-4.3.2145-universal.jar";

        http.RegisterDownload(addonUrl, BuildForgeModJarBytes("tfthreadsafetyaddon", "1.1.0"));
        http.RegisterDownload(realTfUrl, BuildForgeModJarBytes("twilightforest", "4.3.2145"));

        // Modrinth search returns only an addon whose jar has modId=tfthreadsafetyaddon
        http.RegisterRoute(
            (m, u) => m == HttpMethod.Get && u.StartsWith("https://api.modrinth.com/v2/search", StringComparison.OrdinalIgnoreCase),
            _ => (200, JsonSerializer.Serialize(new
            {
                hits = new[]
                {
                    new { project_id = "mr_addon", slug = "tfthreadsafetyaddon", title = "TF Thread Safety Addon", downloads = 50000L, categories = new[] { "forge" } }
                }
            })));
        http.RegisterRoute(
            (m, u) => m == HttpMethod.Get && u.Contains("/project/mr_addon/version", StringComparison.OrdinalIgnoreCase),
            _ => (200, JsonSerializer.Serialize(new[]
            {
                new
                {
                    id = "mr_v1",
                    version_number = "1.1.0",
                    version_type = "release",
                    game_versions = new[] { "1.20.1" },
                    loaders = new[] { "forge" },
                    files = new[] { new { primary = true, filename = "tfthreadsafetyaddon-forge-1.20.1-1.1.0.jar", url = addonUrl, size = 1024 } }
                }
            })));

        // CurseForge returns The Twilight Forest (the-twilight-forest)
        http.RegisterRoute(
            (m, u) => m == HttpMethod.Get && u.Contains("/mods/search", StringComparison.OrdinalIgnoreCase),
            _ => (200, JsonSerializer.Serialize(new
            {
                data = new[]
                {
                    new { id = 227639L, slug = "the-twilight-forest", name = "The Twilight Forest", downloadCount = 150000000.0 }
                }
            })));
        http.RegisterRoute(
            (m, u) => m == HttpMethod.Get && u.Contains("/mods/227639/files", StringComparison.OrdinalIgnoreCase),
            _ => (200, JsonSerializer.Serialize(new
            {
                data = new[]
                {
                    new
                    {
                        id = 5123456L,
                        fileName = "twilightforest-1.20.1-4.3.2145-universal.jar",
                        displayName = "twilightforest-1.20.1-4.3.2145-universal.jar",
                        downloadUrl = realTfUrl,
                        fileLength = 1024L,
                        gameVersions = new[] { "1.20.1", "Forge" }
                    }
                }
            })));

        var resolver = new CatalogModResolverService(http, curseForgeApiKey: "test-key");
        var res = await resolver.FindAndInstallCompatibleModAsync(
            inst!,
            new PluginCatalogFindRequest
            {
                ModId = "twilightforest",
                Query = "Twilight Forest",
                VersionRange = "4.3.2145",
                GameVersion = "1.20.1",
                Loader = "Forge"
            },
            ct: TestContext.Current.CancellationToken);

        Assert.True(res.Success, res.Error);
        Assert.Equal("twilightforest-1.20.1-4.3.2145-universal.jar", res.InstalledFileName);

        var modsDir = Path.Combine(inst.Path, "mods");
        var jars = Directory.GetFiles(modsDir, "*.jar").Select(Path.GetFileName).ToArray();
        Assert.Equal(new[] { "twilightforest-1.20.1-4.3.2145-universal.jar" }, jars);
    }

    [AvaloniaFact]
    public async Task CatalogModResolver_InstallResolvedModAsync_AllowsContainerJarWithoutModId_WhenProjectMatches()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var inst = await instances.CreateInstanceAsync("EssentialContainer", "1.20.1", "Forge");
        Assert.NotNull(inst);

        var modsDir = Directory.CreateDirectory(Path.Combine(inst!.Path, "mods"));
        await File.WriteAllBytesAsync(
            Path.Combine(modsDir.FullName, "Essential_1-3-8-4_forge_1-20-1.jar"),
            BuildContainerJarBytes(),
            TestContext.Current.CancellationToken);

        var http = new FakeCatalogDownloadHttpClient();
        const string essentialUrl = "https://cdn.modrinth.test/Essential_1-5-3_forge_1-20-1.jar";
        const string unrelatedUrl = "https://cdn.modrinth.test/unrelated-bootstrap.jar";
        http.RegisterDownload(essentialUrl, BuildContainerJarBytes());
        http.RegisterDownload(unrelatedUrl, BuildContainerJarBytes());

        var resolver = new CatalogModResolverService(http);

        // Unrelated container jar without mods.toml must still be rejected
        var rejected = await resolver.InstallResolvedModAsync(
            inst,
            new PluginCatalogInstallRequest
            {
                InstanceId = inst.Id,
                ModId = "Essential_1-3-8-4_forge_1-20-1",
                ReplaceFileName = "Essential_1-3-8-4_forge_1-20-1.jar",
                Version = new PluginCatalogVersionInfo
                {
                    Source = "modrinth",
                    ProjectId = "other",
                    ProjectTitle = "Unrelated Bootstrap",
                    VersionId = "v1",
                    VersionNumber = "1.0.0",
                    FileName = "unrelated-bootstrap.jar",
                    DownloadUrl = unrelatedUrl
                }
            },
            ct: TestContext.Current.CancellationToken);
        Assert.False(rejected.Success);
        Assert.Contains("does not contain mod", rejected.Error, StringComparison.OrdinalIgnoreCase);

        // Matching container jar (Essential) without mods.toml must succeed and back up the old jar
        var ok = await resolver.InstallResolvedModAsync(
            inst,
            new PluginCatalogInstallRequest
            {
                InstanceId = inst.Id,
                ModId = "Essential_1-3-8-4_forge_1-20-1",
                ReplaceFileName = "Essential_1-3-8-4_forge_1-20-1.jar",
                Version = new PluginCatalogVersionInfo
                {
                    Source = "modrinth",
                    ProjectId = "k2ZPuTBm",
                    ProjectTitle = "Essential",
                    VersionId = "v153",
                    VersionNumber = "1.5.3",
                    FileName = "Essential_1-5-3_forge_1-20-1.jar",
                    DownloadUrl = essentialUrl
                }
            },
            ct: TestContext.Current.CancellationToken);

        Assert.True(ok.Success, ok.Error);
        var remaining = Directory.GetFiles(modsDir.FullName, "*.jar").Select(Path.GetFileName).ToArray();
        Assert.Equal(new[] { "Essential_1-5-3_forge_1-20-1.jar" }, remaining);
        var backupDir = Path.Combine(inst.Path, ".zenith_backups", "mods");
        Assert.True(Directory.Exists(backupDir));
        Assert.Contains(
            Directory.GetFiles(backupDir).Select(Path.GetFileName),
            n => n != null && n.EndsWith("_Essential_1-3-8-4_forge_1-20-1.jar", StringComparison.Ordinal));
    }

    private static byte[] BuildContainerJarBytes()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("META-INF/MANIFEST.MF");
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write("Manifest-Version: 1.0\r\n");
        }
        return ms.ToArray();
    }
}

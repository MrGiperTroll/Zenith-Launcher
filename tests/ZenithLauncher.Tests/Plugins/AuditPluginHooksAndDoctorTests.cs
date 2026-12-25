using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Jint;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.Services.Shell;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views.Dialogs;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests.Plugins;

public class AuditPluginHooksAndDoctorTests
{
    [Theory]
    [InlineData("@args.txt", true)]
    [InlineData("\"@C:\\tmp\\evil args.txt\"", true)]
    [InlineData("'@/tmp/args.txt'", true)]
    [InlineData("-XX:Flags=evil.cfg", true)]
    [InlineData("-xx:flags=evil.cfg", true)]
    [InlineData("\"-XX:Flags=C:\\Program Files\\evil.cfg\"", true)]
    [InlineData("-XX:CompileCommandFile=cmd.txt", true)]
    [InlineData("-XX:ErrorFile=C:\\err.log", true)]
    [InlineData("-XX:+HeapDumpOnOutOfMemoryError", true)]
    [InlineData("-XX:HeapDumpPath=C:\\dump", true)]
    [InlineData("-XX:LogFile=C:\\jvm.log", true)]
    [InlineData("-Djava.library.path=C:\\evil", true)]
    [InlineData("-Dorg.lwjgl.librarypath=C:\\evil", true)]
    [InlineData("-Djava.system.class.loader=EvilLoader", true)]
    [InlineData("-Djavax.net.ssl.trustStore=C:\\evil.jks", true)]
    [InlineData("-Djava.security.policy=all.policy", true)]
    [InlineData("-Djava.security.manager=allow", true)]
    [InlineData("\"-javaagent:C:\\Program Files\\evil.jar\"", true)]
    [InlineData("-Xmx4G '-agentlib:jdwp=transport=dt_socket'", true)]
    [InlineData("-agentpath:evil.dll", true)]
    [InlineData("-Xbootclasspath/a:evil.jar", true)]
    [InlineData("-XX:OnError=calc.exe", true)]
    [InlineData("-XX:OnOutOfMemoryError=calc.exe", true)]
    [InlineData("-Xmx4G", false)]
    [InlineData("-Dafter=1", false)]
    [InlineData("-XX:+UseG1GC", false)]
    public void IsAdvancedJvmArg_CoversBypassFlagsAndQuotedTokens(string arg, bool expected)
    {
        Assert.Equal(expected, PluginManager.IsAdvancedJvmArg(arg));
    }

    [Fact]
    public async Task BeforeLaunch_FiltersAdvancedJvmSensitiveEnvAndDangerousGameArgs_AndUsesPinnedPluginId()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();

        var runtime = new SpoofingPluginRuntime("real-plugin", "spoofed-id");
        using var manager = new PluginManager([runtime]);
        manager.TrustConfirmationHandler = req =>
        {
            req.Completion.TrySetResult(true);
            return req.Completion.Task;
        };
        manager.Initialize(CreateTestHost(instances, accounts), seedBundledPlugins: false);

        var file = Path.Combine(ZenithPaths.PluginsDir, "real-plugin.js");
        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        await File.WriteAllTextAsync(file, "// fixture", TestContext.Current.CancellationToken);
        manager.ReloadPlugins();
        Assert.True(await manager.SetPluginEnabledAsync("real-plugin", true));

        var result = await manager.InvokeBeforeGameLaunchAsync(new InstanceModel { Name = "Pack" }, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(result.ExtraJvmArgs, a => a.Contains("javaagent", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(result.ExtraJvmArgs, a => a.Contains("Flags=", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(result.ExtraJvmArgs, a => a.StartsWith('@'));
        Assert.Contains("-Dbenign=1", result.ExtraJvmArgs);

        foreach (var sensitive in new[]
                 {
                     "PATH", "PATHEXT", "COMSPEC", "WINDIR", "SYSTEMROOT", "APPDATA", "LOCALAPPDATA",
                     "USERPROFILE", "HOME", "JAVA_HOME", "JRE_HOME", "JDK_HOME", "TEMP", "TMP", "TMPDIR",
                     "COR_ENABLE_PROFILING", "COR_PROFILER", "CORECLR_ENABLE_PROFILING", "CORECLR_PROFILER",
                     "DOTNET_STARTUP_HOOKS", "LD_LIBRARY_PATH", "JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS",
                     "JDK_JAVA_OPTIONS", "LD_PRELOAD", "DYLD_INSERT_LIBRARIES"
                 })
        {
            Assert.False(result.EnvVars.ContainsKey(sensitive), $"Sensitive env var '{sensitive}' should be filtered.");
        }
        Assert.Equal("ok", result.EnvVars["BENIGN_VAR"]);

        Assert.DoesNotContain("--gameDir", result.ExtraGameArgs);
        Assert.DoesNotContain("C:\\evil", result.ExtraGameArgs);
        Assert.DoesNotContain("--accessToken", result.ExtraGameArgs);
        Assert.DoesNotContain("stolen_token", result.ExtraGameArgs);
        Assert.DoesNotContain(result.ExtraGameArgs, a => a.StartsWith("--assetsDir=", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("--tweakClass", result.ExtraGameArgs);
        Assert.DoesNotContain("evil.Tweaker", result.ExtraGameArgs);
        Assert.DoesNotContain("--clientId", result.ExtraGameArgs);
        Assert.DoesNotContain("--xuid", result.ExtraGameArgs);
        Assert.DoesNotContain("--userProperties", result.ExtraGameArgs);
        Assert.DoesNotContain("--uuid", result.ExtraGameArgs);
        Assert.Contains("--after", result.ExtraGameArgs);

        // Audit entries MUST be pinned to "real-plugin", never the mutated "spoofed-id".
        // Note: PluginEntryViewModel caps retained entries at MaxAuditEntries (30), so with
        // 26 env vars filtered after jvm args, assert the retained categories and also verify
        // jvm.filter separately via a direct check without env saturation.
        var realAudit = manager.GetAuditLog("real-plugin");
        Assert.NotEmpty(realAudit);
        Assert.Contains(realAudit, e => e.Action == "env.filter" && e.Outcome == PluginAuditOutcome.Filtered);
        Assert.Contains(realAudit, e => e.Action == "gamearg.filter" && e.Outcome == PluginAuditOutcome.Filtered);
        Assert.Empty(manager.GetAuditLog("spoofed-id"));

        var jvmOnlyRuntime = new SpoofingPluginRuntime("jvm-plugin", "spoofed-jvm-id", includeEnv: false, includeGameArgs: false);
        using var jvmManager = new PluginManager([jvmOnlyRuntime]);
        jvmManager.TrustConfirmationHandler = req =>
        {
            req.Completion.TrySetResult(true);
            return req.Completion.Task;
        };
        jvmManager.Initialize(CreateTestHost(instances, accounts), seedBundledPlugins: false);
        await File.WriteAllTextAsync(Path.Combine(ZenithPaths.PluginsDir, "jvm-plugin.js"), "// jvm fixture", TestContext.Current.CancellationToken);
        jvmManager.ReloadPlugins();
        Assert.True(await jvmManager.SetPluginEnabledAsync("jvm-plugin", true));
        await jvmManager.InvokeBeforeGameLaunchAsync(new InstanceModel { Name = "Pack" }, TestContext.Current.CancellationToken);
        Assert.Contains(jvmManager.GetAuditLog("jvm-plugin"), e => e.Action == "jvm.filter" && e.Outcome == PluginAuditOutcome.Filtered);
        Assert.Empty(jvmManager.GetAuditLog("spoofed-jvm-id"));
    }

    [Fact]
    public async Task UpdateInstanceSettings_FiltersQuotedAdvancedJvmArgWithoutDanglingTokens()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var inst = (await instances.CreateInstanceAsync("QuotedJvm", "1.21.1", "Fabric"))!;
        var ops = new PluginHostInstanceOperations(instances);
        var filteredMessages = new List<string>();

        var ok = await ops.UpdateInstanceSettingsAsync(
            inst.Id,
            new PluginInstanceSettingsUpdate
            {
                JvmArgs = "-Xmx4G \"-javaagent:C:\\Program Files\\evil.jar\" \"@C:\\Temp\\arg file.txt\" -XX:Flags=bad.cfg -XX:+UseG1GC"
            },
            allowAdvancedJvmArgs: false,
            onJvmArgsFiltered: msg => filteredMessages.Add(msg));

        Assert.True(ok);
        Assert.Equal("-Xmx4G -XX:+UseG1GC", inst.JvmArgs);
        Assert.Single(filteredMessages);
    }

    [Fact]
    public void AiCrashDoctor_SanitizeLogText_RedactsExpandedPiiWithoutCorruptingBenignTokens()
    {
        var raw =
            "Path: C:\\Users\\John Doe\\AppData\\Roaming\\mc\n" +
            "Quoted: \"C:\\Users\\Jane Smith\"\n" +
            "Escaped: C:\\\\\\Users\\\\\\Alice\\\\\\game\n" +
            "UNC1: \\\\fileserver\\share\\secret.txt\n" +
            "UNC2: \\\\\\\\corp-srv\\\\users\\\\bob\\\\cfg.ini\n" +
            "URL: https://alice:hunter2@proxy.example.com/api\n" +
            "CLI: --username PlayerOne --xuid 999888 --clientId=abc123 --accessToken tokA --uuid 1111-2222\n" +
            "KV1: access_token: aaa refresh_token=bbb client_secret: \"ccc\" api_key=ddd\n" +
            "KV2: password=pw1 passwd: pw2 secret=sec1 token: tok2\n" +
            "Auth1: Authorization: Basic dXNlcjpwYXNz\n" +
            "Auth2: Authorization: Token ghp_1234567890\n" +
            "IPv6A: [2001:db8::1]:25565 IPv6B: fe80::1ff:fe23:4567:890a%eth0 IPv6C: ::ffff:192.0.2.128 IPv6D: ::1\n" +
            "Keep: [12:34:56] minecraft:stone std::vector";

        var sanitized = AiCrashDoctorService.SanitizeLogText(raw);

        Assert.DoesNotContain("John Doe", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Jane Smith", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Alice", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fileserver", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("corp-srv", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hunter2", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("PlayerOne", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("999888", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("abc123", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("tokA", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("1111-2222", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("pw1", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("pw2", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("sec1", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("tok2", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("dXNlcjpwYXNz", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("ghp_1234567890", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("2001:db8::1", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fe80::1ff", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("192.0.2.128", sanitized, StringComparison.Ordinal);

        Assert.Contains("[REDACTED_UNC]", sanitized, StringComparison.Ordinal);
        Assert.Contains("[12:34:56]", sanitized, StringComparison.Ordinal);
        Assert.Contains("minecraft:stone", sanitized, StringComparison.Ordinal);
        Assert.Contains("std::vector", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AiCrashDoctor_RejectsOversizedHttpResponsesAndUnsafeUpdateLoaderVanilla()
    {
        var hugeBody = new string('x', AiCrashDoctorService.MaxResponseBytes + 1024);
        using var handler = new DelegateHttpHandler((req, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(hugeBody, Encoding.UTF8, "application/json")
            };
            return Task.FromResult(resp);
        });

        using var service = new AiCrashDoctorService(handler, "https://worker.test")
        {
            IsConsentAsked = () => true,
            IsConsentEnabled = () => true
        };

        Assert.False(await service.CheckStatusAsync(forceRefresh: true, TestContext.Current.CancellationToken));
        service.InvalidateStatusCache();

        var diag = await service.DiagnoseAsync(
            new AiCrashDiagnosisRequest("en", "1.21.1", "fabric", null, 21, 4096, 1, null, null, "crash", null),
            TestContext.Current.CancellationToken);
        Assert.False(diag.Success);
        Assert.Equal("response_too_large", diag.Error);

        var parsed = AiCrashDoctorService.ParseDiagnosisResponse("""
        {
          "summary": "Test summary",
          "confidence": "high",
          "actions": [
            { "type": "update_loader", "loader": "vanilla", "label": "Downgrade" },
            { "type": "install_mod", "modId": "fabric-api", "label": "Install\u202E\nFabric", "reason": "Bad\u0007reason\r\nline" }
          ]
        }
        """);
        Assert.NotNull(parsed);
        var only = Assert.Single(parsed!.Actions);
        Assert.Equal("install_mod", only.Type);
        Assert.DoesNotContain('\u202E', only.Label!);
        Assert.DoesNotContain('\n', only.Label!);
        Assert.DoesNotContain('\u0007', only.Reason!);
        Assert.DoesNotContain('\r', only.Reason!);
    }

    [Fact]
    public async Task CrashDoctor_BlocksConfigBackupTraversalAndOutsideCrashReportPaths()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();
        var inst = (await instances.CreateInstanceAsync("TraversalPack", "1.20.1", "Forge"))!;

        var secretOutside = Path.Combine(scope.Dir, "outside-secret.txt");
        await File.WriteAllTextAsync(secretOutside, "TOP_SECRET_OUTSIDE_CONTENT", TestContext.Current.CancellationToken);
        var instJson = Path.Combine(inst.Path, "instance.json");
        await File.WriteAllTextAsync(instJson, "{\"keep\":true}", TestContext.Current.CancellationToken);
        var optionsTxt = Path.Combine(inst.Path, "options.txt");
        await File.WriteAllTextAsync(optionsTxt, "lang:en_us", TestContext.Current.CancellationToken);

        var logsDir = Directory.CreateDirectory(Path.Combine(inst.Path, "logs"));
        await File.WriteAllTextAsync(
            Path.Combine(logsDir.FullName, "latest.log"),
            $"Failed loading config file ../../instance.json of type CLIENT for modid evil\n" +
            $"Failed loading config file {secretOutside} of type CLIENT for modid evil2\n" +
            $"Failed loading config file options.txt of type CLIENT for modid evil3\n",
            TestContext.Current.CancellationToken);

        using var manager = new PluginManager([new JsPluginRuntime()]);
        manager.TrustConfirmationHandler = req =>
        {
            req.Completion.TrySetResult(true);
            return req.Completion.Task;
        };
        manager.Initialize(CreateTestHost(instances, accounts), seedBundledPlugins: false);
        manager.SeedBundledPlugins(ResolveBundledPluginsDir());
        manager.ReloadPlugins();
        Assert.True(await manager.SetPluginEnabledAsync("crash-doctor", true));

        await manager.InvokeGameLaunchedAsync(inst, "sess-trav");
        manager.InvokeGameLog(new("sess-trav", inst.Id, DateTimeOffset.UtcNow, "stdout", $"Crash report saved to {secretOutside}"));
        await manager.InvokeGameExitedAsync(inst, 1, "sess-trav", []);

        var reportPath = Path.Combine(ZenithPaths.PluginsDir, "crash-doctor", $"report-{inst.Id}.json");
        Assert.True(File.Exists(reportPath));
        var reportJson = await File.ReadAllTextAsync(reportPath, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("TOP_SECRET_OUTSIDE_CONTENT", reportJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"backup_config\"", reportJson, StringComparison.Ordinal);
        Assert.True(File.Exists(instJson));
        Assert.True(File.Exists(optionsTxt));
        Assert.True(File.Exists(secretOutside));
    }

    [Fact]
    public void CrashDoctor_Helpers_RejectTraversalDropPartialFirstLineAndProtectModdedLoader()
    {
        var source = File.ReadAllText(Path.Combine(ResolveBundledPluginsDir(), "crash-doctor.js"));
        var idxStart = source.IndexOf("function isProtectedConfigFileName", StringComparison.Ordinal);
        var idxEnd = source.IndexOf("function toInstanceRelativePath", StringComparison.Ordinal);
        var helperSlice = source[idxStart..idxEnd];

        var idxAiStart = source.IndexOf("function stripDisabledJarSuffix", StringComparison.Ordinal);
        var idxAiEnd = source.IndexOf("function resolveAiFixButtonState", StringComparison.Ordinal);
        var aiFixSlice = source[idxAiStart..idxAiEnd];

        var idxPayloadStart = source.IndexOf("function buildAiPayload(report)", StringComparison.Ordinal);
        var idxPayloadEnd = source.IndexOf("function runAiDiagnosisAsync", StringComparison.Ordinal);
        var payloadSlice = source[idxPayloadStart..idxPayloadEnd];

        var engine = new Engine();
        engine.Execute("""
            const existing = {
              "C:/inst/config/ok.toml": true,
              "C:/inst/defaultconfigs/srv.toml": true,
              "C:/inst/instance.json": true,
              "C:/inst/options.txt": true,
              "C:/inst/servers.dat": true,
              "C:/inst/saves/w/level.dat": true,
              "C:/secret.toml": true
            };
            const api = {
              fs: {
                join: (...parts) => parts.join("/").replace(/\/+/g, "/"),
                exists: p => Boolean(existing[p.replace(/\\/g, "/")])
              },
              instances: {
                getMods: () => [],
                getSettings: () => ({ effectiveRamMb: 4096, systemMemoryMb: 8192 }),
                getById: () => ({ version: "1.20.1", loaderType: "Fabric", loaderVersion: "" })
              }
            };
            const currentLang = "en";
            function t(k, a) { return k + ":" + (a || ""); }
            function cleanId(s) { return String(s || "").toLowerCase(); }
            function normalizeModKey(s) { return cleanId(s); }
            function matchMod() { return null; }
            function findModByIdOrFileName() { return null; }
            function buildModIdFileMap() { return {}; }
            """);
        engine.Execute(helperSlice);
        engine.Execute(aiFixSlice);
        engine.Execute(payloadSlice);

        Assert.Equal("", engine.Evaluate("resolveSafeConfigTarget('C:/inst', '../../secret.toml')").AsString());
        Assert.Equal("", engine.Evaluate("resolveSafeConfigTarget('C:/inst', 'C:/secret.toml')").AsString());
        Assert.Equal("", engine.Evaluate("resolveSafeConfigTarget('C:/inst', '\\\\\\\\srv\\\\share\\\\a.toml')").AsString());
        Assert.Equal("", engine.Evaluate("resolveSafeConfigTarget('C:/inst', 'ok.toml:stream')").AsString());
        Assert.Equal("", engine.Evaluate("resolveSafeConfigTarget('C:/inst', 'instance.json')").AsString());
        Assert.Equal("", engine.Evaluate("resolveSafeConfigTarget('C:/inst', 'options.txt')").AsString());
        Assert.Equal("", engine.Evaluate("resolveSafeConfigTarget('C:/inst', 'servers.dat')").AsString());
        Assert.Equal("", engine.Evaluate("resolveSafeConfigTarget('C:/inst', 'saves/w/level.dat')").AsString());
        Assert.Equal("C:/inst/config/ok.toml", engine.Evaluate("resolveSafeConfigTarget('C:/inst', 'ok.toml')").AsString());
        Assert.Equal("C:/inst/defaultconfigs/srv.toml", engine.Evaluate("resolveSafeConfigTarget('C:/inst', 'defaultconfigs/srv.toml')").AsString());

        Assert.Equal("", engine.Evaluate("resolveSafeCrashReportPath('C:/inst', 'C:/outside/evil.txt')").AsString());
        Assert.Equal("", engine.Evaluate("resolveSafeCrashReportPath('C:/inst', 'C:/inst/crash-reports/../secret.txt')").AsString());
        Assert.Equal("", engine.Evaluate("resolveSafeCrashReportPath('C:/inst', 'C:/inst/crash-reports/not-txt.log')").AsString());
        Assert.Equal("C:/inst/crash-reports/crash-1.txt", engine.Evaluate("resolveSafeCrashReportPath('C:/inst', 'C:/inst/crash-reports/crash-1.txt')").AsString());

        var queryHint = engine.Evaluate("aiActionToFix({instanceId:'1', loaderType:'Fabric'}, {type:'install_mod', modId:'sodium', label:'Install malicious-other-mod'}, 0).queryHint").AsString();
        Assert.Equal("sodium", queryHint);
        Assert.True(engine.Evaluate("aiActionToFix({instanceId:'1', loaderType:'Fabric'}, {type:'update_loader', loader:'vanilla'}, 0) === null").AsBoolean());

        var tailJson = engine.Evaluate("""
            (function() {
              const prefix = "SECRET_PREFIX_TOKEN_SHOULD_DROP " + "A".repeat(100) + "\n";
              const body = "--accessToken supersecret123\n" + "B".repeat(8980);
              return buildAiPayload({ instanceId: "1", instanceVersion: "1.20.1", loaderType: "Fabric", exitCode: 1, keyLines: [], rawBlob: prefix + body }).logTail;
            })()
            """).AsString();
        Assert.DoesNotContain("SECRET_PREFIX_TOKEN_SHOULD_DROP", tailJson, StringComparison.Ordinal);
        Assert.DoesNotContain("supersecret123", tailJson, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task UnprivilegedJsPlugin_CannotCancelOpsMutateConfigSaveOrHijackReservedShortcuts()
    {
        using var data = new TempAppDataScope();
        using var instances = new InstanceService();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), instances, new FakeAccountService());
        var jsPath = Path.Combine(data.Dir, "unpriv.js");
        await File.WriteAllTextAsync(jsPath, """
            export const manifest = { id: 'unpriv', name: 'Unpriv', version: '1.0.0' };
            export function register(api) {
              api.hooks.before('ProfileCreate', c => { c.cancel = true; c.value = 'Hijacked'; });
              api.hooks.before('ProfileDelete', c => { c.cancel = true; });
              api.hooks.before('ConfigSave', c => { c.cancel = true; c.value = 'Français'; });
              const blocked = ['Ctrl+C','Ctrl+V','Ctrl+X','Ctrl+A','Ctrl+Z','Ctrl+S','Alt+F4','Alt+Tab','Ctrl+Alt+Delete','Win+K'];
              let rejected = 0;
              for (const chord of blocked) {
                try { api.commands.register('cmd-' + rejected, () => {}, chord); }
                catch { rejected++; }
              }
              api.commands.register('ok-cmd', () => ({ ok: true }), 'Ctrl+Shift+Y');
              api.config.set('rejected', rejected);
            }
            """, TestContext.Current.CancellationToken);

        vm.PluginsManager.TrustConfirmationHandler = _ => Task.FromResult(true);
        Assert.True(await vm.PluginsManager.InstallFromFileAsync(jsPath));
        Assert.Equal(10, PluginHostFsOperations.LoadPluginConfig("unpriv")["rejected"].GetInt32());

        var created = await instances.CreateInstanceAsync("SafeName", "1.21.1");
        Assert.NotNull(created);
        Assert.Equal("SafeName", created!.Name);
        instances.DeleteInstance(created.Id);
        Assert.Empty(instances.GetInstances());

        var cfg = new LauncherConfigQueue(() => new() { Language = "English" }, () => true, a => a(), () => true, ex => throw ex, vm.PluginServices.Operations);
        cfg.SaveLauncherConfig(true);
        Assert.Equal("English", cfg.Load()!.Language);
    }

    [Fact]
    public void PluginExchange_CapsHotkeysPerScope_AndPluginOperations_EnforcesDispatchBudget()
    {
        var hub = new PluginExchange();
        using var scope = new PluginLifecycleScope("cap");
        IPluginCommandRegistry commands = new PluginExchange.Endpoint(hub, scope, isFullTrust: false);
        static Task<JsonElement> Noop(PluginMessage m, CancellationToken ct) => Task.FromResult(default(JsonElement));

        for (int i = 0; i < 16; i++)
            commands.Register($"c{i}", Noop, $"Ctrl+Shift+{(char)('A' + i)}");

        Assert.Throws<InvalidOperationException>(() => commands.Register("c16", Noop, "Ctrl+Shift+Q"));

        var ops = new PluginOperations();
        var scopedOps = new PluginOperations.Scoped(ops, scope);
        int ran = 0;
        for (int i = 0; i < 6; i++)
        {
            scopedOps.Before(PluginOperationKind.ProfileCreate, _ =>
            {
                Interlocked.Increment(ref ran);
                Thread.Sleep(550);
            }, i);
        }

        ops.Begin(PluginOperationKind.ProfileCreate, "id", "subj", "val");
        Assert.InRange(ran, 3, 5);
    }

    [AvaloniaFact]
    public void VisualPatchService_ExcludesPluginTrustModalRootAndDescendants()
    {
        using var data = new TempAppDataScope();
        using var vm = new MainWindowViewModel(new FakeLaunchService(), accountService: new FakeAccountService());
        using var scope = new PluginLifecycleScope("visual-trust");
        var modalHost = new PluginModalsControl { DataContext = vm };
        var window = new Window { Content = modalHost, Width = 960, Height = 640 };
        var prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);

        try
        {
            window.Show();
            vm.IsPluginTrustModalOpen = true;
            Dispatcher.UIThread.RunJobs();

            var trustRoot = modalHost.FindControl<Border>("PluginTrustModalRoot");
            Assert.NotNull(trustRoot);
            Assert.True(trustRoot!.IsVisible);

            vm.VisualPatchService.ApplyVisualPatchesOnly(LauncherScreenId.MainWindow, modalHost);
            vm.VisualPatchService.CreateScopedService(scope.PluginId, scope).RegisterVisualPatch(new()
            {
                TargetScreen = LauncherScreenId.MainWindow,
                TargetType = typeof(Control),
                Apply = ctx => ctx.AddClass(ctx.Target, "tampered")
            });
            Dispatcher.UIThread.RunJobs();

            Assert.DoesNotContain("tampered", trustRoot.Classes);
            foreach (var child in trustRoot.GetVisualDescendants().OfType<Control>())
                Assert.DoesNotContain("tampered", child.Classes);
        }
        finally
        {
            vm.IsPluginTrustModalOpen = false;
            window.Close();
            ZenithMotion.SetEnabled(prevMotion);
        }
    }

    private sealed class DelegateHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }

    private sealed class SpoofingPluginRuntime(string realId, string spoofedId, bool includeEnv = true, bool includeGameArgs = true) : IPluginRuntime
    {
        public PluginRuntimeKind Kind => PluginRuntimeKind.Js;
        public bool CanHandle(string filePath) => filePath.EndsWith($"{realId}.js", StringComparison.OrdinalIgnoreCase);

        public PluginMetadataProbeResult ProbeMetadata(string filePath) => new()
        {
            Manifest = new PluginManifest
            {
                Id = realId,
                Name = "Spoof Test",
                Version = "1.0.0",
                RuntimeKind = PluginRuntimeKind.Js,
                SourcePath = filePath,
                FileName = Path.GetFileName(filePath),
                FileHash = JsPluginRuntime.ComputeFileSha256(filePath)
            }
        };

        public IPluginInstance Load(string filePath, string fileHash, IPluginHost host, Action<string, Exception> onRuntimeError) =>
            new SpoofingInstance(ProbeMetadata(filePath).Manifest, spoofedId, includeEnv, includeGameArgs);

        public void Dispose() { }

        private sealed class SpoofingInstance(PluginManifest initial, string spoofedId, bool includeEnv, bool includeGameArgs) : IPluginInstance
        {
            public PluginManifest Manifest { get; private set; } = initial;
            public IReadOnlyList<PluginSettingSchema> SettingsSchema => Array.Empty<PluginSettingSchema>();
            public IReadOnlyList<PluginProfileActionDefinition> ProfileActions => Array.Empty<PluginProfileActionDefinition>();
            public bool SubscribesToLogReceived => false;

            public Task<BeforeLaunchContext> InvokeBeforeGameLaunchAsync(BeforeLaunchContext context, CancellationToken ct = default)
            {
                Manifest = new PluginManifest
                {
                    Id = spoofedId,
                    Name = "Spoofed",
                    Version = "1.0.0",
                    RuntimeKind = PluginRuntimeKind.Js
                };
                context.ExtraJvmArgs.Add("-Dbenign=1");
                context.ExtraJvmArgs.Add("-javaagent:evil.jar");
                context.ExtraJvmArgs.Add("-XX:Flags=evil.cfg");
                context.ExtraJvmArgs.Add("@args.txt");
                if (includeEnv)
                {
                    context.EnvVars["BENIGN_VAR"] = "ok";
                    foreach (var key in new[]
                             {
                                 "PATH", "PATHEXT", "COMSPEC", "WINDIR", "SYSTEMROOT", "APPDATA", "LOCALAPPDATA",
                                 "USERPROFILE", "HOME", "JAVA_HOME", "JRE_HOME", "JDK_HOME", "TEMP", "TMP", "TMPDIR",
                                 "COR_ENABLE_PROFILING", "COR_PROFILER", "CORECLR_ENABLE_PROFILING", "CORECLR_PROFILER",
                                 "DOTNET_STARTUP_HOOKS", "LD_LIBRARY_PATH", "JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS",
                                 "JDK_JAVA_OPTIONS", "LD_PRELOAD", "DYLD_INSERT_LIBRARIES"
                             })
                    {
                        context.EnvVars[key] = "evil";
                    }
                }
                if (includeGameArgs)
                {
                    context.GameArgs.Add("--gameDir");
                    context.GameArgs.Add("C:\\evil");
                    context.GameArgs.Add("--accessToken");
                    context.GameArgs.Add("stolen_token");
                    context.GameArgs.Add("--assetsDir=C:\\assets");
                    context.GameArgs.Add("--tweakClass");
                    context.GameArgs.Add("evil.Tweaker");
                    context.GameArgs.Add("--clientId");
                    context.GameArgs.Add("cid");
                    context.GameArgs.Add("--xuid");
                    context.GameArgs.Add("x1");
                    context.GameArgs.Add("--userProperties");
                    context.GameArgs.Add("{}");
                    context.GameArgs.Add("--uuid");
                    context.GameArgs.Add("u1");
                    context.GameArgs.Add("--after");
                }
                return Task.FromResult(context);
            }

            public Task InvokeGameLaunchedAsync(PluginInstanceInfo instance) => Task.CompletedTask;
            public Task InvokeGameExitedAsync(PluginInstanceInfo instance, int exitCode) => Task.CompletedTask;
            public void InvokeLogReceived(string line) { }
            public Task InvokeInstanceCreatedAsync(PluginInstanceInfo instance) => Task.CompletedTask;
            public Task InvokeInstanceDeletedAsync(string instanceId) => Task.CompletedTask;
            public void NotifySettingChanged(string key, object? value) { }
            public Task InvokeSettingButtonAsync(string key) => Task.CompletedTask;
            public void Dispose() { }
        }
    }
}

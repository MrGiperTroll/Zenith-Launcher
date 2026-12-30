using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    private sealed class HookBudgetClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan delta) => _ticks += delta.Ticks;
    }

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PluginSettings_PreserveLaunchTokensAndHonorPermission(bool advanced)
    {
        using var scope = new TempAppDataScope();
        var service = new InstanceService();
        var instance = (await service.CreateInstanceAsync("JvmTokens", "1.21.1", "Fabric"))!;
        var host = new PluginHostInstanceOperations(service);
        const string harmless = "-Dlabel=\"two words\" -Dauthor=O'Brien";
        const string restricted = "-p=placeholder";

        Assert.True(await host.UpdateInstanceSettingsAsync(instance.Id,
            new PluginInstanceSettingsUpdate { JvmArgs = $"{harmless} {restricted}" }, advanced));
        var actual = JvmArgsValidator.SplitArgs(instance.JvmArgs!);
        Assert.Equal(advanced ? new[] { "-Dlabel=two words", "-Dauthor=O'Brien", restricted } : new[] { "-Dlabel=two words", "-Dauthor=O'Brien" }, actual);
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
    public void CrashDoctor_Helpers_RejectUnsafeConfigAndReportPaths()
    {
        var source = File.ReadAllText(Path.Combine(ResolveBundledPluginsDir(), "crash-doctor.js"));
        var idxStart = source.IndexOf("function isProtectedConfigFileName", StringComparison.Ordinal);
        var idxEnd = source.IndexOf("function toInstanceRelativePath", StringComparison.Ordinal);
        var helperSlice = source[idxStart..idxEnd];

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
            };
            """);
        engine.Execute(helperSlice);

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

        var clock = new HookBudgetClock();
        var ops = new PluginOperations(clock);
        var scopedOps = new PluginOperations.Scoped(ops, scope);
        int ran = 0;
        for (int i = 0; i < 6; i++)
        {
            scopedOps.Before(PluginOperationKind.ProfileCreate, _ =>
            {
                Interlocked.Increment(ref ran);
                clock.Advance(TimeSpan.FromMilliseconds(550));
            }, i);
        }

        ops.Begin(PluginOperationKind.ProfileCreate, "id", "subj", "val");
        Assert.Equal(4, ran);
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

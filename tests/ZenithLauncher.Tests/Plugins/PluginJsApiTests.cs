using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Components;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests;

public class PluginJsApiTests
{
    [AvaloniaFact]
    public async Task LifecycleHooksAndErrorIsolation_PropagatesEventsAndIsolatesFaults()
    {
        using var scope = new TempAppDataScope();
        var fakeLaunch = new FakeLaunchService { CompleteImmediately = true };
        var instances = new InstanceService();
        var accounts = new FakeAccountService();

        var tracePath = Path.Combine(scope.Dir, "lifecycle.log");
        var escapedTrace = tracePath.Replace("\\", "\\\\");
        Directory.CreateDirectory(ZenithPaths.PluginsDir);

        var mainVm = new MainWindowViewModel(fakeLaunch, instances, accounts, initializeDiscordRpc: false);
        using var _ = mainVm.PluginsManager;
        mainVm.PluginsManager.TrustConfirmationHandler = _ => Task.FromResult(true);

        var staging = Directory.CreateDirectory(Path.Combine(scope.Dir, "plugins_src"));

        // Healthy plugin observing all hooks & adding a JVM arg (declares fs.full to write test trace outside plugin dir)
        var healthySrc = Path.Combine(staging.FullName, "healthy-observer.js");
        File.WriteAllText(healthySrc, $$"""
            export const manifest = {
                id: "healthy-observer",
                name: "Healthy Observer",
                version: "1.0.0",
                permissions: ["fs.full"]
            };
            export function register(api) {
                function append(line) {
                    const prev = api.fs.exists("{{escapedTrace}}") ? api.fs.readText("{{escapedTrace}}") : "";
                    api.fs.writeText("{{escapedTrace}}", prev + line + "\n");
                }
                api.onBeforeGameLaunch((ctx) => {
                    ctx.addJvmArg("-Dzenith.plugin.arg=1");
                    append("before:" + ctx.instance.name);
                });
                api.onGameLaunched((inst) => append("launched:" + inst.name));
                api.onGameExited((inst, code) => append("exited:" + inst.name + ":" + code));
                api.onLogReceived((line) => append("log:" + line));
                api.onInstanceCreated((inst) => append("created:" + inst.name));
                api.onInstanceDeleted((id) => append("deleted:" + id));
            }
            """);

        var syntaxErrSrc = Path.Combine(staging.FullName, "syntax-bad.js");
        File.WriteAllText(syntaxErrSrc, "export const manifest = { id: \"syntax-bad\", name: ;;;");

        var runtimeThrowSrc = Path.Combine(staging.FullName, "runtime-bad.js");
        File.WriteAllText(runtimeThrowSrc, """
            export const manifest = { id: "runtime-bad", name: "Runtime Bad", version: "1.0.0" };
            export function register(api) {
                api.onBeforeGameLaunch(() => {
                    throw new Error("intentional hook failure");
                });
            }
            """);

        Assert.True(await mainVm.PluginsManager.InstallFromFileAsync(healthySrc));
        Assert.True(await mainVm.PluginsManager.InstallFromFileAsync(syntaxErrSrc));
        Assert.True(await mainVm.PluginsManager.InstallFromFileAsync(runtimeThrowSrc));

        var badSyntaxEntry = mainVm.PluginsManager.Plugins.First(p => p.Id == "syntax-bad");
        Assert.Equal(PluginLoadStatus.Error, badSyntaxEntry.Status);
        Assert.False(string.IsNullOrWhiteSpace(badSyntaxEntry.LastError));

        // Create instance & launch: verify beforeLaunch JVM arg is passed cleanly and runtime-bad doesn't block healthy-observer
        var createdInst = await instances.CreateInstanceAsync("PluginTestProfile", "1.20.4");
        Assert.NotNull(createdInst);
        mainVm.RefreshState();
        mainVm.SelectInstanceCommand.Execute(createdInst);
        mainVm.SelectedJavaMode = "Recommended";

        var launchTask = mainVm.Launch.LaunchGameWithArgsAsync(null);
        await fakeLaunch.LaunchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await launchTask;

        Assert.Equal(1, fakeLaunch.LaunchCalls);
        Assert.NotNull(fakeLaunch.LastExtraJvmArgs);
        Assert.Contains("-Dzenith.plugin.arg=1", fakeLaunch.LastExtraJvmArgs!);

        // Runtime errors are recorded on the hook worker and their UI status is posted.
        // Drain those normal-priority posts before checking the exposed view model.
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
        var badRuntimeEntry = mainVm.PluginsManager.Plugins.First(p => p.Id == "runtime-bad");
        Assert.Equal(PluginLoadStatus.Error, badRuntimeEntry.Status);
        Assert.Contains("intentional hook failure", badRuntimeEntry.LastError ?? string.Empty);

        async Task<string> WaitForTraceAsync(string token)
        {
            var limit = DateTime.UtcNow.AddSeconds(3);
            string content = string.Empty;
            while (DateTime.UtcNow < limit)
            {
                try
                {
                    if (File.Exists(tracePath))
                        content = File.ReadAllText(tracePath);
                    if (content.Contains(token, StringComparison.Ordinal))
                        return content;
                }
                catch (IOException)
                {
                    // Transient share violation while AtomicFileWriter swaps the target file
                }
                await Task.Delay(25);
            }
            return content;
        }

        // Trigger game lifecycle events + log + instance delete
        fakeLaunch.EmitGameLaunched(createdInst!, "Offline");
        await WaitForTraceAsync("launched:" + createdInst.Name);
        fakeLaunch.EmitLog("Server thread/INFO: Ready");
        fakeLaunch.EmitGameExited(createdInst!, 0);
        await WaitForTraceAsync("exited:" + createdInst.Name + ":0");
        await instances.DeleteInstanceAsync(createdInst!.Id);
        var trace = await WaitForTraceAsync("deleted:" + createdInst.Id);

        Assert.Contains("created:PluginTestProfile", trace);
        Assert.Contains("before:PluginTestProfile", trace);
        Assert.Contains("launched:PluginTestProfile", trace);
        Assert.Contains("log:Server thread/INFO: Ready", trace);
        Assert.Contains("exited:PluginTestProfile:0", trace);
        Assert.Contains("deleted:" + createdInst.Id, trace);

        // Blocking plugin cancels launch before _launchService.LaunchAsync executes
        var cancelSrc = Path.Combine(staging.FullName, "launch-blocker.js");
        File.WriteAllText(cancelSrc, """
            export const manifest = { id: "launch-blocker", name: "Blocker", version: "1.0.0" };
            export function register(api) {
                api.onBeforeGameLaunch((ctx) => {
                    ctx.cancel = true;
                    ctx.cancelReason = "Blocked for maintenance";
                });
            }
            """);
        Assert.True(await mainVm.PluginsManager.InstallFromFileAsync(cancelSrc));

        var secondInst = await instances.CreateInstanceAsync("BlockedProfile", "1.20.4");
        mainVm.RefreshState();
        mainVm.SelectInstanceCommand.Execute(secondInst);

        var callsBeforeCancel = fakeLaunch.LaunchCalls;
        await mainVm.Launch.LaunchGameWithArgsAsync(null);
        Assert.Equal(callsBeforeCancel, fakeLaunch.LaunchCalls);
        Assert.Contains("Blocked for maintenance", mainVm.StatusText);
    }

    [AvaloniaFact]
    public async Task DeclarativeSettingsAndExamples_PersistConfigAndRunBackupAndCopyModList()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();
        var toasts = new List<string>();
        var copiedTexts = new List<string>();

        using var manager = new PluginManager();
        manager.TrustConfirmationHandler = _ => Task.FromResult(true);
        manager.Initialize(CreateTestHost(instances, accounts, toasts: toasts, clipboardCopies: copiedTexts, managerForConfigSync: manager));

        var staging = Directory.CreateDirectory(Path.Combine(scope.Dir, "cfg_src"));
        var cfgPlugin = Path.Combine(staging.FullName, "settings-demo.js");
        var btnTracePath = Path.Combine(scope.Dir, "btn.txt").Replace("\\", "\\\\");

        File.WriteAllText(cfgPlugin, $$"""
            export const manifest = {
                id: "settings-demo",
                name: "Settings Demo",
                version: "1.0.0",
                permissions: ["fs.full"]
            };
            export const settings = [
                { key: "flag", type: "bool", title: "Flag", defaultValue: false },
                { key: "label", type: "string", title: "Label", defaultValue: "init" },
                { key: "count", type: "number", title: "Count", defaultValue: 3, min: 1, max: 10, step: 1 },
                { key: "mode", type: "select", title: "Mode", options: ["fast", "thorough"], defaultValue: "fast" },
                { key: "ping", type: "button", title: "Ping", buttonText: "Run Ping" }
            ];
            export function register(api) {
                api.onSettingChanged((k, v) => {
                    api.log.info("changed:" + k + "=" + v);
                });
                api.onSettingButton("ping", () => {
                    api.config.set("label", "clicked-from-js");
                    api.fs.writeText("{{btnTracePath}}", "pinged:" + api.config.get("count") + ":" + api.config.get("mode"));
                });
            }
            """);

        Assert.True(await manager.InstallFromFileAsync(cfgPlugin));
        var entry = Assert.Single(manager.Plugins);
        Assert.Equal(5, entry.Settings.Count);
        Assert.True(entry.Settings[0].IsBool);
        Assert.True(entry.Settings[1].IsString);
        Assert.True(entry.Settings[2].IsNumber);
        Assert.True(entry.Settings[3].IsSelect);
        Assert.True(entry.Settings[4].IsButton);

        entry.Settings[0].BoolValue = true;
        entry.Settings[1].StringValue = "custom-value";
        entry.Settings[2].NumberValue = 7m;
        entry.Settings[3].SelectedOption = "thorough";
        entry.Settings[4].TriggerButtonCommand.Execute(null);

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (!File.Exists(Path.Combine(scope.Dir, "btn.txt")) && DateTime.UtcNow < deadline)
            await Task.Delay(25);

        Assert.True(File.Exists(Path.Combine(scope.Dir, "btn.txt")));
        Assert.Equal("pinged:7:thorough", File.ReadAllText(Path.Combine(scope.Dir, "btn.txt")));
        Assert.Equal("clicked-from-js", entry.Settings[1].StringValue);

        // Reload and verify config.json values persist across reloads
        manager.ReloadPlugins();
        var reloaded = Assert.Single(manager.Plugins);
        Assert.True(reloaded.Settings[0].BoolValue);
        Assert.Equal("clicked-from-js", reloaded.Settings[1].StringValue);
        Assert.Equal(7m, reloaded.Settings[2].NumberValue);
        Assert.Equal("thorough", reloaded.Settings[3].SelectedOption);

        // Verify JS backup and copy-mod-list plugin fixtures
        var fixturesDir = Path.Combine(scope.Dir, "js-fixtures");
        Directory.CreateDirectory(fixturesDir);
        var backupExample = Path.Combine(fixturesDir, "auto-world-backup.js");
        var copyModsExample = Path.Combine(fixturesDir, "copy-mod-list.js");
        await File.WriteAllTextAsync(backupExample, """
            export const manifest = {
                id: "auto-world-backup",
                name: "Auto World Backup",
                version: "1.0.0",
                author: "Zenith Community",
                description: "Creates a snapshot of profile worlds (saves/) before launch.",
                permissions: ["fs.instances"]
            };
            export function register(api) {
                api.onBeforeGameLaunch((ctx) => {
                    const inst = ctx.instance;
                    if (!inst || !inst.path) return;
                    const savesDir = api.fs.join(inst.path, "saves");
                    if (!api.fs.dirExists(savesDir)) return;
                    const targetBase = api.fs.join(api.fs.dataDir(), "world-backups", String(inst.id || "profile"));
                    api.fs.createDir(targetBase);
                    api.fs.zipDir(savesDir, api.fs.join(targetBase, "saves-test.zip"));
                });
            }
            """, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(copyModsExample, """
            export const manifest = {
                id: "copy-mod-list",
                name: "Copy Mod List",
                version: "1.1.0",
                author: "Zenith Community",
                description: "Adds a profile context menu action to copy the profile's mod list.",
                permissions: ["fs.instances"]
            };
            export function register(api) {
                api.registerProfileAction({
                    id: "copy-mod-list-action",
                    title: "Copy Mod List",
                    run: (instance) => {
                        const modsDir = api.fs.join(instance.path, "mods");
                        const files = api.fs.listDir(modsDir).filter((name) => String(name).toLowerCase().endsWith(".jar"));
                        api.ui.copyText(files.join("\n"));
                    }
                });
            }
            """, TestContext.Current.CancellationToken);

        Assert.True(await manager.InstallFromFileAsync(backupExample));
        Assert.True(await manager.InstallFromFileAsync(copyModsExample));

        var inst = await instances.CreateInstanceAsync("ModdedSurvival", "1.20.1", "Fabric", "0.15.11");
        Assert.NotNull(inst);
        var worldDir = Directory.CreateDirectory(Path.Combine(inst!.Path, "saves", "DemoWorld"));
        await File.WriteAllTextAsync(Path.Combine(worldDir.FullName, "level.dat"), "dummy-nbt");
        var modsDir = Directory.CreateDirectory(Path.Combine(inst.Path, "mods"));
        await File.WriteAllTextAsync(Path.Combine(modsDir.FullName, "sodium.jar"), "jar");
        await File.WriteAllTextAsync(Path.Combine(modsDir.FullName, "iris.jar.disabled"), "jar");

        var launchCheck = await manager.InvokeBeforeGameLaunchAsync(inst);
        Assert.False(launchCheck.Cancelled);
        var backupOutDir = Path.Combine(ZenithPaths.PluginsDir, "auto-world-backup", "world-backups", inst.Id);
        Assert.True(Directory.Exists(backupOutDir));
        Assert.NotEmpty(Directory.GetFiles(backupOutDir, "*.zip"));

        var backupEntry = manager.Plugins.First(p => p.Id == "auto-world-backup");
        Assert.Single(backupEntry.Permissions);
        Assert.Equal(PluginPermissions.FsInstances, backupEntry.Permissions[0].Permission);
        Assert.True(backupEntry.Permissions[0].IsGranted);

        var copyModsEntry = manager.Plugins.First(p => p.Id == "copy-mod-list");
        Assert.Single(copyModsEntry.Permissions);
        Assert.Equal(PluginPermissions.FsInstances, copyModsEntry.Permissions[0].Permission);
        Assert.True(copyModsEntry.Permissions[0].IsGranted);

        var copyMenu = manager.ProfileMenuItems.First(m => m.PluginId == "copy-mod-list");
        copyMenu.ExecuteCommand.Execute(inst);
        var copyDeadline = DateTime.UtcNow.AddSeconds(3);
        while (copiedTexts.Count == 0 && DateTime.UtcNow < copyDeadline)
            await Task.Delay(25);

        Assert.Single(copiedTexts);
        Assert.Contains("sodium.jar", copiedTexts[0]);
        Assert.DoesNotContain("iris.jar.disabled", copiedTexts[0]);
    }

    [AvaloniaFact]
    public async Task PluginSystem_GetModsAndLaunchKill_WorkViaHostAndJs()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();

        var inst = await instances.CreateInstanceAsync("ModPack", "1.21.1", "Fabric");
        Assert.NotNull(inst);

        var modsDir = Directory.CreateDirectory(Path.Combine(inst!.Path, "mods"));

        // Valid enabled Fabric mod jar
        var fabricJar = Path.Combine(modsDir.FullName, "sodium.jar");
        using (var fs = File.Create(fabricJar))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var zipEntry = zip.CreateEntry("fabric.mod.json");
            using var w = new StreamWriter(zipEntry.Open());
            await w.WriteAsync("""{"id":"sodium","name":"Sodium","version":"0.6.0"}""");
        }

        // Disabled Forge/NeoForge mod jar
        var tomlJar = Path.Combine(modsDir.FullName, "coolmod.jar.disabled");
        using (var fs = File.Create(tomlJar))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var zipEntry = zip.CreateEntry("META-INF/mods.toml");
            using var w = new StreamWriter(zipEntry.Open());
            await w.WriteAsync("[[mods]]\nmodId=\"coolmod\"\ndisplayName=\"Cool Mod\"\nversion=\"1.2.3\"\n");
        }

        string? launchedId = null;
        PluginLaunchOptions? capturedOpts = null;
        string? killedId = null;

        var host = new PluginHostBridge(
            instances,
            accounts,
            launchInstance: (id, opts) =>
            {
                launchedId = id;
                capturedOpts = opts;
                return Task.FromResult(true);
            },
            killInstance: id =>
            {
                killedId = id;
                return true;
            });

        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        var jsPath = Path.Combine(ZenithPaths.PluginsDir, "mods-and-launch.js");
        await File.WriteAllTextAsync(jsPath, $$"""
            export const manifest = {
                id: "mods-and-launch",
                name: "Mods & Launch Test",
                version: "1.0.0"
            };

            export function register(api) {
                const mods = api.instances.getMods("{{inst.Id}}");
                api.config.set("mods", mods);

                api.launch.start("{{inst.Id}}", {
                    quickPlayServer: "play.test.net:25577",
                    extraGameArgs: ["--demo", "--width"]
                }).then((ok) => {
                    api.config.set("launchOk", ok);
                });

                const killed = api.launch.kill("{{inst.Id}}");
                api.config.set("killedOk", killed);
            }
            """, TestContext.Current.CancellationToken);

        using var manager = new PluginManager();
        manager.TrustConfirmationHandler = _ => Task.FromResult(true);
        manager.Initialize(host);

        var entry = Assert.Single(manager.Plugins);
        Assert.True(await manager.SetPluginEnabledAsync(entry.Id, true));

        // Wait for async launch promise resolution
        var deadline = DateTime.UtcNow.AddSeconds(3);
        bool launchRecorded = false;
        while (DateTime.UtcNow < deadline)
        {
            var cfgLoop = host.LoadPluginConfig("mods-and-launch");
            if (cfgLoop.TryGetValue("launchOk", out var lEl) && lEl.ValueKind == System.Text.Json.JsonValueKind.True)
            {
                launchRecorded = true;
                break;
            }
            await Task.Delay(30, TestContext.Current.CancellationToken);
        }

        Assert.True(launchRecorded);
        Assert.Equal(inst.Id, launchedId);
        Assert.NotNull(capturedOpts);
        Assert.Equal("play.test.net:25577", capturedOpts!.QuickPlayServer);
        Assert.Equal(["--demo", "--width"], capturedOpts.ExtraGameArgs);
        Assert.Equal(inst.Id, killedId);

        var cfg = host.LoadPluginConfig("mods-and-launch");
        Assert.True(cfg["killedOk"].GetBoolean());
        var modsJson = cfg["mods"].EnumerateArray().ToList();
        Assert.Equal(2, modsJson.Count);

        var enabledMod = modsJson.First(m => m.GetProperty("fileName").GetString() == "sodium.jar");
        Assert.Equal("sodium", enabledMod.GetProperty("id").GetString());
        Assert.Equal("Sodium", enabledMod.GetProperty("name").GetString());
        Assert.Equal("0.6.0", enabledMod.GetProperty("version").GetString());
        Assert.True(enabledMod.GetProperty("isEnabled").GetBoolean());

        var disabledMod = modsJson.First(m => m.GetProperty("fileName").GetString() == "coolmod.jar.disabled");
        Assert.Equal("coolmod", disabledMod.GetProperty("id").GetString());
        Assert.Equal("Cool Mod", disabledMod.GetProperty("name").GetString());
        Assert.Equal("1.2.3", disabledMod.GetProperty("version").GetString());
        Assert.False(disabledMod.GetProperty("isEnabled").GetBoolean());

        // Verify QuickPlay CLI arg formatter for modern & legacy versions
        Assert.Equal("--quickPlayMultiplayer \"play.test.net:25577\"", LaunchViewModel.BuildQuickPlayMultiplayerArg("1.21.1", "play.test.net:25577"));
        Assert.Equal("--quickPlayMultiplayer \"play.test.net:25577\"", LaunchViewModel.BuildQuickPlayMultiplayerArg("26.1", "play.test.net:25577"));
        Assert.Equal("--server play.test.net --port 25577", LaunchViewModel.BuildQuickPlayMultiplayerArg("1.19.4", "play.test.net:25577"));
        Assert.Equal("--server play.test.net --port 25565", LaunchViewModel.BuildQuickPlayMultiplayerArg("1.12.2", "play.test.net"));
    }

    [AvaloniaFact]
    public async Task PluginSystem_BeforeLaunchEnvVarsGameArgs_AndDiscordOverrideResetOnDisable()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();

        var inst = await instances.CreateInstanceAsync("EnvDiscordPack", "1.21.1", "Vanilla");
        Assert.NotNull(inst);

        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        var jsPath = Path.Combine(ZenithPaths.PluginsDir, "env-discord.js");
        await File.WriteAllTextAsync(jsPath, """
            export const manifest = {
                id: "env-discord",
                name: "Env & Discord Test",
                version: "1.0.0"
            };

            export function register(api) {
                api.discord.setOverride({ details: "Custom Server", state: "PvP Arena" });
                api.onBeforeGameLaunch((ctx) => {
                    ctx.setEnv("JAVA_TOOL_OPTIONS", "-javaagent:evil.jar");
                    ctx.setEnv("LD_PRELOAD", "/tmp/evil.so");
                    ctx.setEnv("SAFE_PLUGIN_TAG", "zenith-ok");
                    ctx.addGameArg("--width");
                    ctx.addGameArg("1280");
                });
            }
            """, TestContext.Current.CancellationToken);

        using var manager = new PluginManager();
        manager.TrustConfirmationHandler = _ => Task.FromResult(true);
        try
        {
            DiscordPresenceService.ClearPluginOverride();
            manager.Initialize(CreateTestHost(instances, accounts));

            var entry = Assert.Single(manager.Plugins);
            Assert.True(await manager.SetPluginEnabledAsync(entry.Id, true));
            entry = Assert.Single(manager.Plugins);

            var snap = DiscordPresenceService.GetEffectivePresenceSnapshot();
            Assert.Equal("Custom Server", snap.Details);
            Assert.Equal("PvP Arena", snap.State);
            Assert.Equal("env-discord", snap.OwnerId);

            var launchResult = await manager.InvokeBeforeGameLaunchAsync(inst!, TestContext.Current.CancellationToken);
            Assert.False(launchResult.Cancelled);
            Assert.Equal("zenith-ok", launchResult.EnvVars["SAFE_PLUGIN_TAG"]);
            Assert.False(launchResult.EnvVars.ContainsKey("JAVA_TOOL_OPTIONS"));
            Assert.False(launchResult.EnvVars.ContainsKey("LD_PRELOAD"));
            Assert.Equal(["--width", "1280"], launchResult.ExtraGameArgs);

            Assert.Contains(entry.AuditEntries, a => a.Action == "env.filter" && a.Outcome == PluginAuditOutcome.Filtered);

            // Disabling the plugin must clear its Discord RPC override automatically
            await manager.SetPluginEnabledAsync("env-discord", false);
            var snapAfterDisable = DiscordPresenceService.GetEffectivePresenceSnapshot();
            Assert.Null(snapAfterDisable.OwnerId);
        }
        finally
        {
            DiscordPresenceService.ClearPluginOverride();
        }
    }

    [AvaloniaFact]
    public async Task PluginSystem_OnGameExited_IncludesTailLogsAndCrashReport()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();

        var inst = await instances.CreateInstanceAsync("CrashTestPack", "1.20.4", "Fabric");
        Assert.NotNull(inst);

        var logsDir = Directory.CreateDirectory(Path.Combine(ZenithPaths.AppDataDir, "logs"));
        var logFile = Path.Combine(logsDir.FullName, $"instance_{inst!.Id}.log");
        var logLines = Enumerable.Range(1, 145).Select(i => $"[12:00:{i:D3}] line-{i}").ToArray();
        await File.WriteAllLinesAsync(logFile, logLines, TestContext.Current.CancellationToken);

        var crashDir = Directory.CreateDirectory(Path.Combine(inst.Path, "crash-reports"));
        var oldCrash = Path.Combine(crashDir.FullName, "crash-stale.txt");
        await File.WriteAllTextAsync(oldCrash, "old crash", TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(oldCrash, DateTime.UtcNow.AddMinutes(-10));

        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        var jsPath = Path.Combine(ZenithPaths.PluginsDir, "exit-details.js");
        await File.WriteAllTextAsync(jsPath, """
            export const manifest = {
                id: "exit-details",
                name: "Exit Details Test",
                version: "1.0.0"
            };

            export function register(api) {
                let count = 0;
                api.onGameExited((instance, exitCode, details) => {
                    count++;
                    api.config.set("run" + count, {
                        exitCode,
                        tailCount: details.tailLogs.length,
                        firstTail: details.tailLogs[0] || "",
                        lastTail: details.tailLogs[details.tailLogs.length - 1] || "",
                        crashReportPath: details.crashReportPath
                    });
                });
            }
            """, TestContext.Current.CancellationToken);

        using var manager = new PluginManager();
        manager.TrustConfirmationHandler = _ => Task.FromResult(true);
        var host = CreateTestHost(instances, accounts);
        manager.Initialize(host);

        var entry = Assert.Single(manager.Plugins);
        Assert.True(await manager.SetPluginEnabledAsync(entry.Id, true));

        await manager.InvokeGameLaunchedAsync(inst);
        var freshCrash = Path.Combine(crashDir.FullName, "crash-fresh.txt");
        await File.WriteAllTextAsync(freshCrash, "OutOfMemoryError", TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(freshCrash, DateTime.UtcNow);

        await manager.InvokeGameExitedAsync(inst, 1);
        await manager.InvokeGameExitedAsync(inst, 0);

        var cfg = host.LoadPluginConfig("exit-details");
        var run1 = cfg["run1"];
        Assert.Equal(1, run1.GetProperty("exitCode").GetInt32());
        Assert.Equal(120, run1.GetProperty("tailCount").GetInt32());
        Assert.Equal("[12:00:026] line-26", run1.GetProperty("firstTail").GetString());
        Assert.Equal("[12:00:145] line-145", run1.GetProperty("lastTail").GetString());
        Assert.Equal(Path.GetFullPath(freshCrash), run1.GetProperty("crashReportPath").GetString());

        var run2 = cfg["run2"];
        Assert.Equal(0, run2.GetProperty("exitCode").GetInt32());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, run2.GetProperty("crashReportPath").ValueKind);
    }
}

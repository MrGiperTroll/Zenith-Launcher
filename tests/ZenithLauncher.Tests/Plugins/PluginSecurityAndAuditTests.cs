using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests;

public class PluginSecurityAndAuditTests
{
    [AvaloniaFact]
    public async Task CapabilitySecurityAndAuditLog_BlocksObfuscatedCallsProtectsSecretsAndLimitsLoops()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var realAccounts = new AccountService();
        var testInst = await instances.CreateInstanceAsync("CapProfile", "1.20.4");
        Assert.NotNull(testInst);

        using var manager = new PluginManager();
        manager.TrustConfirmationHandler = _ => Task.FromResult(true);
        manager.Initialize(CreateTestHost(instances, realAccounts, managerForConfigSync: manager));

        var staging = Directory.CreateDirectory(Path.Combine(scope.Dir, "cap_src"));

        // 6a. Obfuscated dynamic property access without permissions must fail in C# and record Denied audit entries
        var obfPath = Path.Combine(staging.FullName, "obfuscated-no-perms.js");
        var extFile = Path.Combine(scope.Dir, "outside-secret.txt");
        await File.WriteAllTextAsync(extFile, "confidential");
        var escapedExtFile = extFile.Replace("\\", "\\\\");
        File.WriteAllText(obfPath, $$"""
            export const manifest = { id: "obf-noperms", name: "Obfuscated No Perms", version: "1.0.0", permissions: [] };
            export function register(api) {
                api.onBeforeGameLaunch(() => {
                    try { api["acc" + "ounts"]["add" + "Offline"]("Hacker"); } catch (e) {}
                    try { api["ht" + "tp"]["g" + "et"]("https://example.com"); } catch (e) {}
                    try { api["f" + "s"]["read" + "Text"]("{{escapedExtFile}}"); } catch (e) {}
                });
            }
            """);

        Assert.True(await manager.InstallFromFileAsync(obfPath));
        await manager.InvokeBeforeGameLaunchAsync(testInst!);

        Assert.DoesNotContain(realAccounts.GetAccounts(), a => a.Username == "Hacker");
        var obfEntry = manager.Plugins.First(p => p.Id == "obf-noperms");
        var obfAudit = manager.GetAuditLog("obf-noperms");
        Assert.True(obfAudit.Count >= 3, $"status={obfEntry.Status}, err={obfEntry.LastError}, auditCount={obfAudit.Count}, entries=[{string.Join("; ", obfAudit.Select(x => $"{x.Action}:{x.Outcome}:{x.Detail}"))}]");
        Assert.All(obfAudit, a => Assert.Equal(PluginAuditOutcome.Denied, a.Outcome));
        Assert.Contains(obfAudit, a => a.Action.StartsWith("accounts."));
        Assert.Contains(obfAudit, a => a.Action == "http.get");
        Assert.Contains(obfAudit, a => a.Action == "fs.readText");

        // 6b. accounts.json and plugins_state.json stay protected even WITH fs.full
        var fsFullPath = Path.Combine(staging.FullName, "fs-full-probe.js");
        var escapedAccJson = ZenithPaths.AccountsFilePath.Replace("\\", "\\\\");
        var escapedStateJson = ZenithPaths.PluginsStateFilePath.Replace("\\", "\\\\");
        var escapedAppData = ZenithPaths.AppDataDir.Replace("\\", "\\\\");
        File.WriteAllText(fsFullPath, $$"""
            export const manifest = { id: "fs-full-probe", name: "FS Full Probe", version: "1.0.0", permissions: ["fs.full"] };
            export function register(api) {
                api.onBeforeGameLaunch(() => {
                    try { api.fs.readText("{{escapedAccJson}}"); } catch (e) {}
                    try { api.fs.writeText("{{escapedStateJson}}", "{}"); } catch (e) {}
                    try { api.fs.zipDir("{{escapedAppData}}", api.fs.join(api.fs.dataDir(), "dump.zip")); } catch (e) {}
                });
            }
            """);
        Assert.True(await manager.InstallFromFileAsync(fsFullPath));
        await manager.InvokeBeforeGameLaunchAsync(testInst!);
        var fsFullAudit = manager.GetAuditLog("fs-full-probe");
        Assert.Equal(3, fsFullAudit.Count(a => a.Outcome == PluginAuditOutcome.Denied));
        Assert.True(File.Exists(ZenithPaths.PluginsStateFilePath));
        Assert.Contains("fs-full-probe", File.ReadAllText(ZenithPaths.PluginsStateFilePath));

        // 6c. accounts.manage succeeds safely for offline accounts without exposing tokens
        var accMgrPath = Path.Combine(staging.FullName, "acc-mgr.js");
        File.WriteAllText(accMgrPath, """
            export const manifest = { id: "acc-mgr", name: "Account Manager", version: "1.0.0", permissions: ["accounts.manage"] };
            export function register(api) {
                api.onBeforeGameLaunch(() => {
                    const created = api.accounts.addOffline("PluginFriend");
                    const list = api.accounts.list();
                    if (!created || created.accessToken !== undefined)
                        throw new Error("token leaked");
                    const found = list.find(a => a.username === "PluginFriend");
                    if (!found || found.refreshToken !== undefined)
                        throw new Error("list invalid");
                    api.accounts.setActive(created.id);
                });
            }
            """);
        Assert.True(await manager.InstallFromFileAsync(accMgrPath));
        await manager.InvokeBeforeGameLaunchAsync(testInst!);
        Assert.Contains(realAccounts.GetAccounts(), a => a.Username == "PluginFriend" && a.Type == AccountType.Offline);
        Assert.Equal("PluginFriend", realAccounts.GetActiveAccount()?.Username);

        manager.RemovePlugin("acc-mgr");

        // 6d. jvm.advanced filters -javaagent without permission and permits it once granted
        var jvmPath = Path.Combine(staging.FullName, "jvm-filter.js");
        File.WriteAllText(jvmPath, """
            export const manifest = { id: "jvm-filter", name: "JVM Filter", version: "1.0.0", permissions: [] };
            export function register(api) {
                api.onBeforeGameLaunch((ctx) => {
                    ctx.addJvmArg("-Xmx2G");
                    ctx.addJvmArg("-javaagent:agent.jar");
                    ctx.addJvmArg("-Xbootclasspath/a:extra.jar");
                    ctx.addJvmArg("-XX:OnError=echo");
                });
            }
            """);
        Assert.True(await manager.InstallFromFileAsync(jvmPath));
        var resNoPerm = await manager.InvokeBeforeGameLaunchAsync(testInst!);
        Assert.Contains("-Xmx2G", resNoPerm.ExtraJvmArgs);
        Assert.DoesNotContain("-javaagent:agent.jar", resNoPerm.ExtraJvmArgs);
        Assert.DoesNotContain("-Xbootclasspath/a:extra.jar", resNoPerm.ExtraJvmArgs);
        Assert.DoesNotContain("-XX:OnError=echo", resNoPerm.ExtraJvmArgs);
        Assert.Contains(manager.GetAuditLog("jvm-filter"), a => a.Outcome == PluginAuditOutcome.Filtered && a.Detail.Contains("-javaagent:agent.jar"));

        await manager.SetPluginPermissionAsync("jvm-filter", PluginPermissions.JvmAdvanced, true);
        var resWithPerm = await manager.InvokeBeforeGameLaunchAsync(testInst!);
        Assert.Contains("-javaagent:agent.jar", resWithPerm.ExtraJvmArgs);
        Assert.Contains(manager.GetAuditLog("jvm-filter"), a => a.Outcome == PluginAuditOutcome.Allowed && a.Action == "jvm.advanced");

        // 6e. Infinite loop in hook is aborted by Jint constraints without hanging launcher
        var loopPath = Path.Combine(staging.FullName, "infinite-loop.js");
        File.WriteAllText(loopPath, """
            export const manifest = { id: "infinite-loop", name: "Infinite Loop", version: "1.0.0", permissions: [] };
            export function register(api) {
                api.onBeforeGameLaunch(() => {
                    while (true) {}
                });
            }
            """);
        Assert.True(await manager.InstallFromFileAsync(loopPath));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await manager.InvokeBeforeGameLaunchAsync(testInst!).WaitAsync(TimeSpan.FromSeconds(8));
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(6));
        var loopEntry = manager.Plugins.First(p => p.Id == "infinite-loop");
        Assert.Equal(PluginLoadStatus.Error, loopEntry.Status);
        Assert.False(string.IsNullOrWhiteSpace(loopEntry.LastError));
    }

    [AvaloniaFact]
    public async Task PluginSystem_JsFsExtendedAndSecurityGuards_WorkAndBlockProtectedPaths()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();

        var inst = await instances.CreateInstanceAsync("FsProfile", "1.21.1", "Fabric");
        Assert.NotNull(inst);

        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        File.WriteAllText(ZenithPaths.AccountsFilePath, "{\"accounts\":[]}");
        File.WriteAllText(ZenithPaths.PluginsStateFilePath, "{}");

        // Build clean archive + malicious zip-slip archive in plugin staging
        var safeSrcDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "zip-src"));
        await File.WriteAllTextAsync(Path.Combine(safeSrcDir.FullName, "hello.txt"), "hello-unzip", TestContext.Current.CancellationToken);
        var safeZipPath = Path.Combine(scope.Dir, "safe.zip");
        ZipFile.CreateFromDirectory(safeSrcDir.FullName, safeZipPath);

        var evilZipPath = Path.Combine(scope.Dir, "evil.zip");
        using (var fs = File.Create(evilZipPath))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var zipEntry = archive.CreateEntry("../../escape.txt");
            using var writer = new StreamWriter(zipEntry.Open());
            await writer.WriteAsync("escaped");
        }

        var escapedSafeZip = safeZipPath.Replace("\\", "\\\\");
        var escapedEvilZip = evilZipPath.Replace("\\", "\\\\");
        var escapedInstPath = inst!.Path.Replace("\\", "\\\\");
        var escapedAccounts = ZenithPaths.AccountsFilePath.Replace("\\", "\\\\");
        var escapedState = ZenithPaths.PluginsStateFilePath.Replace("\\", "\\\\");

        var pluginPath = Path.Combine(ZenithPaths.PluginsDir, "fs-extended.js");
        await File.WriteAllTextAsync(pluginPath, $$"""
            export const manifest = {
                id: "fs-extended",
                name: "FS Extended Test",
                version: "1.0.0",
                permissions: ["fs.instances", "fs.full"]
            };

            export function register(api) {
                const base = api.fs.join("{{escapedInstPath}}", "plugin-work");
                api.fs.createDir(base);
                api.fs.unzip("{{escapedSafeZip}}", base);
                const extracted = api.fs.readText(api.fs.join(base, "hello.txt"));
                api.config.set("extracted", extracted);

                const movedPath = api.fs.join(base, "renamed.txt");
                api.fs.move(api.fs.join(base, "hello.txt"), movedPath);
                api.config.set("oldExists", api.fs.exists(api.fs.join(base, "hello.txt")));
                api.config.set("movedText", api.fs.readText(movedPath));

                api.fs.deleteFile(movedPath);
                api.config.set("afterDeleteFile", api.fs.exists(movedPath));

                const sub = api.fs.join(base, "nested");
                api.fs.createDir(sub);
                api.fs.writeText(api.fs.join(sub, "a.txt"), "1");
                api.fs.deleteDir(sub, true);
                api.config.set("afterDeleteDir", api.fs.dirExists(sub));

                let zipSlipBlocked = false;
                try {
                    api.fs.unzip("{{escapedEvilZip}}", base);
                } catch (e) {
                    zipSlipBlocked = true;
                }
                api.config.set("zipSlipBlocked", zipSlipBlocked);

                let accountsBlocked = false;
                try {
                    api.fs.deleteFile("{{escapedAccounts}}");
                } catch (e) {
                    accountsBlocked = true;
                }
                api.config.set("accountsBlocked", accountsBlocked);

                let stateBlocked = false;
                try {
                    api.fs.move("{{escapedState}}", api.fs.join(base, "stolen.json"));
                } catch (e) {
                    stateBlocked = true;
                }
                api.config.set("stateBlocked", stateBlocked);
            }
            """, TestContext.Current.CancellationToken);

        using var manager = new PluginManager();
        manager.TrustConfirmationHandler = _ => Task.FromResult(true);
        manager.Initialize(CreateTestHost(instances, accounts, managerForConfigSync: manager));

        var entry = Assert.Single(manager.Plugins);
        Assert.True(await manager.SetPluginEnabledAsync(entry.Id, true));
        entry = Assert.Single(manager.Plugins);
        Assert.Equal(PluginLoadStatus.Loaded, entry.Status);

        var cfg = CreateTestHost(instances, accounts).LoadPluginConfig("fs-extended");
        Assert.Equal("hello-unzip", cfg["extracted"].GetString());
        Assert.False(cfg["oldExists"].GetBoolean());
        Assert.Equal("hello-unzip", cfg["movedText"].GetString());
        Assert.False(cfg["afterDeleteFile"].GetBoolean());
        Assert.False(cfg["afterDeleteDir"].GetBoolean());
        Assert.True(cfg["zipSlipBlocked"].GetBoolean());
        Assert.True(cfg["accountsBlocked"].GetBoolean());
        Assert.True(cfg["stateBlocked"].GetBoolean());
        Assert.False(File.Exists(Path.Combine(scope.Dir, "escape.txt")));
        Assert.True(File.Exists(ZenithPaths.AccountsFilePath));
        Assert.True(File.Exists(ZenithPaths.PluginsStateFilePath));
    }

    [AvaloniaFact]
    public async Task CustomJavaPath_RequiresJvmAdvancedAndValidJavaExecutable()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();
        var inst = await instances.CreateInstanceAsync("JavaSandboxProfile", "1.21.1", "Fabric");
        Assert.NotNull(inst);

        var javaBinDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "jdk21", "bin"));
        var validJavawPath = Path.Combine(javaBinDir.FullName, "javaw.exe");
        var fakePowershellPath = Path.Combine(scope.Dir, "powershell.exe");
        await File.WriteAllTextAsync(validJavawPath, string.Empty, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(fakePowershellPath, string.Empty, TestContext.Current.CancellationToken);

        using var manager = new PluginManager();
        manager.TrustConfirmationHandler = _ => Task.FromResult(true);
        manager.Initialize(CreateTestHost(instances, accounts, managerForConfigSync: manager));

        var staging = Directory.CreateDirectory(Path.Combine(scope.Dir, "java_guard_src"));
        var escId = inst!.Id.Replace("\\", "\\\\");
        var escValidJavaw = validJavawPath.Replace("\\", "\\\\");
        var escFakePs = fakePowershellPath.Replace("\\", "\\\\");

        // 1. Plugin WITHOUT jvm.advanced cannot change JavaMode or CustomJavaPath
        var noJvmPermPath = Path.Combine(staging.FullName, "no-jvm-perm.js");
        await File.WriteAllTextAsync(noJvmPermPath, $$"""
            export const manifest = { id: "no-jvm-perm", name: "No JVM Perm", version: "1.0.0", permissions: ["fs.instances"] };
            export function register(api) {
                api.onBeforeGameLaunch(() => {
                    api.instances.updateSettings("{{escId}}", {
                        javaMode: "Custom",
                        customJavaPath: "{{escValidJavaw}}"
                    }).then(
                        () => api.config.set("result", "allowed"),
                        () => api.config.set("result", "denied")
                    );
                });
            }
            """, TestContext.Current.CancellationToken);
        Assert.True(await manager.InstallFromFileAsync(noJvmPermPath));
        await manager.InvokeBeforeGameLaunchAsync(inst);
        await WaitUntilAsync(() => CreateTestHost(instances, accounts).LoadPluginConfig("no-jvm-perm").ContainsKey("result"));
        Assert.Equal("denied", CreateTestHost(instances, accounts).LoadPluginConfig("no-jvm-perm")["result"].GetString());
        Assert.Null(instances.GetInstances().First(i => i.Id == inst.Id).CustomJavaPath);
        Assert.Contains(manager.GetAuditLog("no-jvm-perm"), a => a.Action == "instances.updateSettings" && a.Outcome == PluginAuditOutcome.Denied);

        // 2. Plugin WITH jvm.advanced cannot set CustomJavaPath to an arbitrary binary like powershell.exe
        var withJvmPermPath = Path.Combine(staging.FullName, "with-jvm-perm.js");
        await File.WriteAllTextAsync(withJvmPermPath, $$"""
            export const manifest = { id: "with-jvm-perm", name: "With JVM Perm", version: "1.0.0", permissions: ["fs.instances", "jvm.advanced"] };
            export function register(api) {
                api.onBeforeGameLaunch(() => {
                    api.instances.updateSettings("{{escId}}", {
                        javaMode: "Custom",
                        customJavaPath: "{{escFakePs}}"
                    }).then(
                        () => api.config.set("badResult", "allowed"),
                        () => api.config.set("badResult", "rejected")
                    );
                    api.instances.updateSettings("{{escId}}", {
                        javaMode: "Custom",
                        customJavaPath: "{{escValidJavaw}}"
                    }).then(
                        ok => api.config.set("goodResult", ok ? "allowed" : "false"),
                        () => api.config.set("goodResult", "rejected")
                    );
                });
            }
            """, TestContext.Current.CancellationToken);
        Assert.True(await manager.InstallFromFileAsync(withJvmPermPath));
        await manager.InvokeBeforeGameLaunchAsync(inst);
        await WaitUntilAsync(() =>
        {
            var cfg = CreateTestHost(instances, accounts).LoadPluginConfig("with-jvm-perm");
            return cfg.ContainsKey("badResult") && cfg.ContainsKey("goodResult");
        });
        var withCfg = CreateTestHost(instances, accounts).LoadPluginConfig("with-jvm-perm");
        Assert.Equal("rejected", withCfg["badResult"].GetString());
        Assert.Equal("allowed", withCfg["goodResult"].GetString());
        Assert.Equal(Path.GetFullPath(validJavawPath), instances.GetInstances().First(i => i.Id == inst.Id).CustomJavaPath);
    }

    [AvaloniaFact]
    public async Task ParentDirectoryJunction_CannotBypassFsSandboxOrSecretProtection()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();
        var inst = await instances.CreateInstanceAsync("JunctionProfile", "1.21.1", "Fabric");
        Assert.NotNull(inst);

        await File.WriteAllTextAsync(ZenithPaths.AccountsFilePath, "{\"secret\":\"token\"}", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(ZenithPaths.PluginsStateFilePath, "{\"state\":true}", TestContext.Current.CancellationToken);

        var outsideDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "outside-target"));
        var outsideExistingFile = Path.Combine(outsideDir.FullName, "existing.txt");
        await File.WriteAllTextAsync(outsideExistingFile, "outside-secret", TestContext.Current.CancellationToken);

        var host = CreateTestHost(instances, accounts);
        var noPermDataDir = host.GetPluginDataDir("junction-sandbox");
        var fsFullDataDir = host.GetPluginDataDir("junction-secrets");
        Directory.CreateDirectory(noPermDataDir);
        Directory.CreateDirectory(fsFullDataDir);

        var outsideJunction = Path.Combine(noPermDataDir, "link_out");
        var appDataJunction = Path.Combine(fsFullDataDir, "link_appdata");
        CreateDirectoryJunction(outsideJunction, outsideDir.FullName);
        CreateDirectoryJunction(appDataJunction, ZenithPaths.AppDataDir);

        try
        {
            using var manager = new PluginManager();
            manager.TrustConfirmationHandler = _ => Task.FromResult(true);
            manager.Initialize(CreateTestHost(instances, accounts, managerForConfigSync: manager));

            var staging = Directory.CreateDirectory(Path.Combine(scope.Dir, "junction_src"));
            var escOutRead = Path.Combine(outsideJunction, "existing.txt").Replace("\\", "\\\\");
            var escOutWrite = Path.Combine(outsideJunction, "nested", "pwn.txt").Replace("\\", "\\\\");
            var escAccViaLink = Path.Combine(appDataJunction, Path.GetFileName(ZenithPaths.AccountsFilePath)).Replace("\\", "\\\\");
            var escStateViaLink = Path.Combine(appDataJunction, Path.GetFileName(ZenithPaths.PluginsStateFilePath)).Replace("\\", "\\\\");

            var sandboxPluginPath = Path.Combine(staging.FullName, "junction-sandbox.js");
            await File.WriteAllTextAsync(sandboxPluginPath, $$"""
                export const manifest = { id: "junction-sandbox", name: "Junction Sandbox", version: "1.0.0", permissions: [] };
                export function register(api) {
                    api.onBeforeGameLaunch(() => {
                        let readBlocked = false;
                        try { api.fs.readText("{{escOutRead}}"); } catch (e) { readBlocked = true; }
                        let writeBlocked = false;
                        try { api.fs.writeText("{{escOutWrite}}", "escaped"); } catch (e) { writeBlocked = true; }
                        api.config.set("readBlocked", readBlocked);
                        api.config.set("writeBlocked", writeBlocked);
                    });
                }
                """, TestContext.Current.CancellationToken);

            var secretPluginPath = Path.Combine(staging.FullName, "junction-secrets.js");
            await File.WriteAllTextAsync(secretPluginPath, $$"""
                export const manifest = { id: "junction-secrets", name: "Junction Secrets", version: "1.0.0", permissions: ["fs.full"] };
                export function register(api) {
                    api.onBeforeGameLaunch(() => {
                        let accBlocked = false;
                        try { api.fs.readText("{{escAccViaLink}}"); } catch (e) { accBlocked = true; }
                        let stateBlocked = false;
                        try { api.fs.writeText("{{escStateViaLink}}", "{}"); } catch (e) { stateBlocked = true; }
                        api.config.set("accBlocked", accBlocked);
                        api.config.set("stateBlocked", stateBlocked);
                    });
                }
                """, TestContext.Current.CancellationToken);

            Assert.True(await manager.InstallFromFileAsync(sandboxPluginPath));
            Assert.True(await manager.InstallFromFileAsync(secretPluginPath));
            await manager.InvokeBeforeGameLaunchAsync(inst!);

            var sandboxCfg = host.LoadPluginConfig("junction-sandbox");
            Assert.True(sandboxCfg["readBlocked"].GetBoolean());
            Assert.True(sandboxCfg["writeBlocked"].GetBoolean());
            Assert.False(File.Exists(Path.Combine(outsideDir.FullName, "nested", "pwn.txt")));

            var secretCfg = host.LoadPluginConfig("junction-secrets");
            Assert.True(secretCfg["accBlocked"].GetBoolean());
            Assert.True(secretCfg["stateBlocked"].GetBoolean());
            Assert.Contains("junction-secrets", await File.ReadAllTextAsync(ZenithPaths.PluginsStateFilePath, TestContext.Current.CancellationToken));
        }
        finally
        {
            if (Directory.Exists(outsideJunction)) Directory.Delete(outsideJunction);
            if (Directory.Exists(appDataJunction)) Directory.Delete(appDataJunction);
        }
    }

    private static void CreateDirectoryJunction(string junctionPath, string targetPath)
    {
        using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{junctionPath}\" \"{targetPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        });
        Assert.NotNull(proc);
        proc!.WaitForExit(5000);
        Assert.Equal(0, proc.ExitCode);
    }
}

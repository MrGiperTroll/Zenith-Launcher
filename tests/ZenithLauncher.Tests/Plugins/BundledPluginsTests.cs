using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views.Dialogs;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests;

public class BundledPluginsTests
{
    [AvaloniaFact]
    public void BlockedBundledPlugin_DoesNotAbortStartupAndRetriesAfterWriteAccessReturns()
    {
        using var scope = new TempAppDataScope();
        var destination = Path.Combine(ZenithPaths.PluginsDir, "crash-doctor.js");
        Directory.CreateDirectory(destination);
        using var manager = new PluginManager();
        manager.PrepareStartup();
        Assert.True(Directory.Exists(destination));
        Directory.Delete(destination);
        Assert.Equal(1, manager.SeedBundledPlugins(ResolveBundledPluginsDir()));
        Assert.True(File.Exists(destination));
        Assert.Equal(0, manager.SeedBundledPlugins(ResolveBundledPluginsDir()));
    }

    [AvaloniaFact]
    public void BundledPlugins_SeedingAndNonResurrection_RespectsUserDeletion()
    {
        using var scope = new TempAppDataScope();
        var bundledDir = ResolveBundledPluginsDir();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();

        using var manager = new PluginManager();
        manager.Initialize(CreateTestHost(instances, accounts), seedBundledPlugins: false);
        Assert.Empty(manager.Plugins);

        int seeded = manager.SeedBundledPlugins(bundledDir);
        Assert.Equal(2, seeded);
        manager.ReloadPlugins();

        Assert.Equal(2, manager.Plugins.Count);
        Assert.Contains(manager.Plugins, p => p.Id == "crash-doctor" && p.RuntimeKind == PluginRuntimeKind.Js);
        Assert.Contains(manager.Plugins, p => p.Id == "background-particles" && p.RuntimeKind == PluginRuntimeKind.ManagedDll);

        var crashDoctor = Assert.Single(manager.Plugins, p => p.Id == "crash-doctor");
        Assert.Equal("MrGiperTroll", crashDoctor.Author);
        Assert.False(crashDoctor.IsEnabled);
        Assert.False(crashDoctor.NeedsTrust);
        Assert.Equal(PluginLoadStatus.Disabled, crashDoctor.Status);

        var particles = Assert.Single(manager.Plugins, p => p.Id == "background-particles");
        Assert.Equal("MrGiperTroll", particles.Author);
        Assert.True(particles.IsEnabled);
        Assert.False(particles.NeedsTrust);
        Assert.Equal(PluginLoadStatus.Loaded, particles.Status);

        Assert.True(File.Exists(Path.Combine(ZenithPaths.PluginsDir, "crash-doctor.js")));
        Assert.False(File.Exists(Path.Combine(ZenithPaths.PluginsDir, "launch-guard.js")));
        Assert.False(File.Exists(Path.Combine(ZenithPaths.PluginsDir, "modpack-pulse.js")));
        Assert.False(Directory.Exists(Path.Combine(ZenithPaths.PluginsDir, "save-guard")));

        // Removing bundled plugin must delete it cleanly and prevent resurrection on future launches
        manager.RemovePlugin("crash-doctor");
        Assert.False(File.Exists(Path.Combine(ZenithPaths.PluginsDir, "crash-doctor.js")));

        using var manager2 = new PluginManager();
        manager2.Initialize(CreateTestHost(instances, accounts), seedBundledPlugins: false);
        int secondSeedCount = manager2.SeedBundledPlugins(bundledDir);
        Assert.Equal(0, secondSeedCount);
        manager2.ReloadPlugins();

        Assert.DoesNotContain(manager2.Plugins, p => p.Id == "crash-doctor");
        Assert.Contains(manager2.Plugins, p => p.Id == "background-particles");
    }

    [AvaloniaFact]
    public async Task CrashDoctor_AnalyzesCrashesAndAppliesMultipleOneClickFixes()
    {
        var prevLang = L10n.CurrentLanguage;
        L10n.ApplyDisplay("en");
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);
        try
        {
            using var scope = new TempAppDataScope();
            var bundledDir = ResolveBundledPluginsDir();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();

            // Synthetic JDK 21 in isolated Zenith runtime cache so CI runners without JDK 21
            // deterministically show "Use Recommended Java" instead of "Download Java 21 (Adoptium)".
            var fakeJdk21 = Path.Combine(scope.Dir, "runtime", "jdk-21.0.5");
            Directory.CreateDirectory(Path.Combine(fakeJdk21, "bin"));
            Directory.CreateDirectory(Path.Combine(fakeJdk21, "lib"));
            await File.WriteAllTextAsync(Path.Combine(fakeJdk21, "bin", "javaw.exe"), string.Empty, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(fakeJdk21, "lib", "jvm.cfg"), "-server KNOWN\n", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(fakeJdk21, "release"), "JAVA_VERSION=\"21.0.5\"\nOS_ARCH=\"amd64\"\n", TestContext.Current.CancellationToken);

            var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
            var modalHost = new PluginModalsControl { DataContext = mainVm };
            var window = new Window { Width = 1100, Height = 760, Content = modalHost };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            try
            {
                using var manager = mainVm.PluginsManager;
                manager.TrustConfirmationHandler = req =>
                {
                    req.Completion.TrySetResult(true);
                    return req.Completion.Task;
                };
                manager.SeedBundledPlugins(bundledDir);
                manager.ReloadPlugins();
                Assert.True(await manager.SetPluginEnabledAsync("crash-doctor", true));

                // Crash Doctor must be strictly reactive (no permanent sidebar page, tab, or profile menu item)
                Assert.DoesNotContain(manager.SidebarPages, s => s.PluginId == "crash-doctor");
                Assert.DoesNotContain(manager.GetInstanceTabs(), t => t.PluginId == "crash-doctor");
                Assert.DoesNotContain(manager.ProfileMenuItems, m => m.PluginId == "crash-doctor");

                // 1. UnsupportedClassVersionError -> Recommended Java one-click switch in centered modal
                var javaInst = await instances.CreateInstanceAsync("JavaBrokenPack", "1.20.4", "Fabric");
                Assert.NotNull(javaInst);
                javaInst!.JavaMode = "Custom";
                javaInst.CustomJavaPath = @"C:\fake\jdk8\bin\javaw.exe";
                await instances.SaveInstanceAsync(javaInst);

                Directory.CreateDirectory(Path.Combine(javaInst.Path, "logs"));
                await File.WriteAllTextAsync(
                    Path.Combine(javaInst.Path, "logs", "latest.log"),
                    "[main/ERROR]: java.lang.UnsupportedClassVersionError: net/minecraft/class_310 has been compiled by a more recent version of the Java Runtime (class file version 65.0), this version of the Java Runtime only recognizes class file versions up to 61.0",
                    TestContext.Current.CancellationToken);

                await manager.InvokeGameExitedAsync(javaInst, 1);
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return mainVm.PluginModals.IsOpen && mainVm.PluginModals.ActiveContent != null &&
                           ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!).Any(t => t.Contains("requires Java 21", StringComparison.Ordinal)) &&
                           FindControls<Button>(mainVm.PluginModals.ActiveContent!).Any(b => ReadButtonText(b) == "Use Recommended Java");
                });

                AssertModalThemeAndActionDiscipline(mainVm);

                var resetJavaBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                    .First(b => ReadButtonText(b) == "Use Recommended Java");
                TriggerButtonClick(resetJavaBtn);

                await WaitUntilAsync(() =>
                    string.Equals(instances.GetInstances().FirstOrDefault(i => i.Id == javaInst.Id)?.JavaMode, "Recommended", StringComparison.Ordinal));

                var reloadedJavaInst = instances.GetInstances().Single(i => i.Id == javaInst.Id);
                Assert.Equal("Recommended", reloadedJavaInst.JavaMode);
                Assert.True(string.IsNullOrEmpty(reloadedJavaInst.CustomJavaPath));

                // 2. OutOfMemoryError -> RAM upgrade fix
                var oomInst = await instances.CreateInstanceAsync("OomPack", "1.20.4", "Fabric");
                Assert.NotNull(oomInst);
                oomInst!.RamMb = 2048;
                await instances.SaveInstanceAsync(oomInst);

                var oomCrashDir = Directory.CreateDirectory(Path.Combine(oomInst.Path, "crash-reports"));
                await File.WriteAllTextAsync(
                    Path.Combine(oomCrashDir.FullName, "crash-oom.txt"),
                    "---- Minecraft Crash Report ----\njava.lang.OutOfMemoryError: Java heap space",
                    TestContext.Current.CancellationToken);

                await manager.InvokeGameExitedAsync(oomInst, 1);
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return mainVm.PluginModals.IsOpen && mainVm.PluginModals.ActiveContent != null &&
                           ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!).Any(t => t.Contains("Java Heap Space", StringComparison.Ordinal));
                });

                var increaseRamBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                    .First(b => ReadButtonText(b).StartsWith("Increase RAM to ", StringComparison.Ordinal)
                             || ReadButtonText(b).StartsWith("Set RAM to ", StringComparison.Ordinal));
                TriggerButtonClick(increaseRamBtn);

                await WaitUntilAsync(() => (instances.GetInstances().FirstOrDefault(i => i.Id == oomInst.Id)?.RamMb ?? 0) > 2048);

                // 3. Mod conflict & Mixin + noisy [main/WARN] log filtering -> clean Key Log Lines
                var conflictInst = await instances.CreateInstanceAsync("ConflictPack", "1.20.1", "Fabric");
                Assert.NotNull(conflictInst);
                var conflictModsDir = Path.Combine(conflictInst!.Path, "mods");
                await CreateFakeFabricModJarAsync(conflictModsDir, "sodium-mc1.20.1.jar", "sodium", "Sodium", "0.5.8");
                await CreateFakeFabricModJarAsync(conflictModsDir, "optifine-mc1.20.1.jar", "optifine", "OptiFine", "HD_U_I6");

                Directory.CreateDirectory(Path.Combine(conflictInst.Path, "logs"));
                await File.WriteAllTextAsync(
                    Path.Combine(conflictInst.Path, "logs", "latest.log"),
                    """
                    [12:00:01] [main/WARN] [os.sh.u.p.w.PerfCounterQuery/]: Win32_PerfRawData_PerfOS_PagingFile failed to read
                    [12:00:02] [Realms Notification Availability checker #1/WARN] [mo.re.RealmsAvailability/]: Failed to fetch Realms availability
                    java.lang.NullPointerException: Cannot invoke "java.lang.Boolean.booleanValue()"
                        at com.mojang.realmsclient.client.RealmsClient.hasParentalConsent(RealmsClient.java:10)
                    [12:00:03] [main/WARN] [patreon/]: patreon: Read timed out
                    java.net.SocketTimeoutException: Read timed out
                    [12:00:04] [main/ERROR]: Found conflicting mods: sodium conflicts with optifine
                    org.spongepowered.asm.mixin.transformer.throwables.MixinApplyError: Mixin failed from optifine-mc1.20.1.jar
                    """,
                    TestContext.Current.CancellationToken);

                await manager.InvokeGameExitedAsync(conflictInst, 1);
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return mainVm.PluginModals.IsOpen && mainVm.PluginModals.ActiveContent != null &&
                           FindControls<Button>(mainVm.PluginModals.ActiveContent!).Any(b => ReadButtonText(b) == "Disable Sodium") &&
                           FindControls<Button>(mainVm.PluginModals.ActiveContent!).Any(b => ReadButtonText(b) == "Disable OptiFine");
                });

                Assert.Empty(FindControls<SelectableTextBlock>(mainVm.PluginModals.ActiveContent!));
                var conflictReportPath = Path.Combine(
                    ZenithPaths.PluginsDir, "crash-doctor", $"report-{conflictInst.Id}.json");
                var conflictReportJson = await File.ReadAllTextAsync(conflictReportPath, TestContext.Current.CancellationToken);
                Assert.DoesNotContain("Win32_PerfRawData_PerfOS_PagingFile", conflictReportJson, StringComparison.Ordinal);
                Assert.DoesNotContain("Realms", conflictReportJson, StringComparison.Ordinal);
                Assert.DoesNotContain("NullPointerException", conflictReportJson, StringComparison.Ordinal);
                Assert.DoesNotContain("patreon", conflictReportJson, StringComparison.Ordinal);
                Assert.Contains("Found conflicting mods", conflictReportJson, StringComparison.Ordinal);

                var disableOptifineBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                    .First(b => ReadButtonText(b) == "Disable OptiFine");
                TriggerButtonClick(disableOptifineBtn);

                await WaitUntilAsync(() =>
                    File.Exists(Path.Combine(conflictModsDir, "optifine-mc1.20.1.jar.disabled")) &&
                    !File.Exists(Path.Combine(conflictModsDir, "optifine-mc1.20.1.jar")));

                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return FindControls<Button>(mainVm.PluginModals.ActiveContent!).Any(b => ReadButtonText(b) == "Re-enable OptiFine");
                });
                var enableOptifineBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                    .First(b => ReadButtonText(b) == "Re-enable OptiFine");
                TriggerButtonClick(enableOptifineBtn);

                await WaitUntilAsync(() =>
                    File.Exists(Path.Combine(conflictModsDir, "optifine-mc1.20.1.jar")) &&
                    !File.Exists(Path.Combine(conflictModsDir, "optifine-mc1.20.1.jar.disabled")));

                // 4. Missing dependency, corrupted TOML config, unrecognized JVM flag, and GLFW 65542 / GPU crash
                var complexInst = await instances.CreateInstanceAsync("ComplexPack", "1.20.1", "Forge");
                Assert.NotNull(complexInst);
                complexInst!.JvmArgs = "-XX:+UseG1GC -XX:UnknownBadFlag";
                await instances.SaveInstanceAsync(complexInst);

                var cfgFile = Path.Combine(Directory.CreateDirectory(Path.Combine(complexInst.Path, "config")).FullName, "brokenmod-client.toml");
                await File.WriteAllTextAsync(cfgFile, "broken = [", TestContext.Current.CancellationToken);

                var complexCrashDir = Directory.CreateDirectory(Path.Combine(complexInst.Path, "crash-reports"));
                await File.WriteAllTextAsync(
                    Path.Combine(complexCrashDir.FullName, "crash-complex.txt"),
                    """
                    Error occurred during startup
                    Unrecognized option: -XX:UnknownBadFlag
                    Could not find required mod: brokenmod requires {fabric-api @ [>=0.90.0]}
                    Failed loading config file brokenmod-client.toml of type CLIENT for modid brokenmod
                    GLFW error 65542: WGL: The driver does not appear to support OpenGL
                    """,
                    TestContext.Current.CancellationToken);

                await manager.InvokeGameExitedAsync(complexInst, -1073740791);
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    if (!mainVm.PluginModals.IsOpen || mainVm.PluginModals.ActiveContent == null)
                        return false;
                    var texts = ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!).ToList();
                    return texts.Any(t => t.Contains("Missing or incompatible mod dependency", StringComparison.Ordinal))
                        && texts.Any(t => t.Contains("Corrupted mod config file", StringComparison.Ordinal))
                        && texts.Any(t => t.Contains("Unrecognized JVM flag", StringComparison.Ordinal))
                        && texts.Any(t => t.Contains("OpenGL / Graphics driver", StringComparison.Ordinal));
                });

                AssertModalThemeAndActionDiscipline(mainVm);

                var resetCfgBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                    .First(b => ReadButtonText(b) == "Reset broken config (brokenmod-client.toml)");
                TriggerButtonClick(resetCfgBtn);

                await WaitUntilAsync(() => File.Exists(cfgFile + ".bak") && !File.Exists(cfgFile));

                var removeFlagBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                    .First(b => ReadButtonText(b) == "Remove -XX:UnknownBadFlag");
                TriggerButtonClick(removeFlagBtn);

                await WaitUntilAsync(() =>
                    !(instances.GetInstances().FirstOrDefault(i => i.Id == complexInst.Id)?.JvmArgs ?? string.Empty).Contains("-XX:UnknownBadFlag", StringComparison.Ordinal));
            }
            finally
            {
                window.Close();
                mainVm.PluginThemeService.Dispose();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            L10n.ApplyDisplay(prevLang);
        }
    }

    private static void AssertModalThemeAndActionDiscipline(MainWindowViewModel mainVm)
    {
        Assert.InRange(mainVm.PluginModals.RightActions.Count, 2, 4);
        var content = mainVm.PluginModals.ActiveContent!;

        // Disallow yellow, amber, or red surface/border/text leaks inside Crash Doctor modal
        var bannedColors = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "#FCD34D", "#FBBF24", "#3A3320", "#2D2612", "#221A12",
            "#F87171", "#EF4444", "#E5534B", "#35161B", "#3B191D", "#221316"
        };

        foreach (var b in FindControls<Border>(content))
        {
            if (b.Background is ISolidColorBrush bg)
                Assert.DoesNotContain($"#{bg.Color.R:X2}{bg.Color.G:X2}{bg.Color.B:X2}", bannedColors);
            if (b.BorderBrush is ISolidColorBrush bd)
                Assert.DoesNotContain($"#{bd.Color.R:X2}{bd.Color.G:X2}{bd.Color.B:X2}", bannedColors);
        }

        foreach (var tb in FindControls<TextBlock>(content))
        {
            if (tb is SelectableTextBlock)
                continue;
            if (tb.Foreground is ISolidColorBrush fg)
                Assert.DoesNotContain($"#{fg.Color.R:X2}{fg.Color.G:X2}{fg.Color.B:X2}", bannedColors);
        }

        // Every rendered card must have <= 2 action buttons in its button row
        if (content is StackPanel rootStack)
        {
            foreach (var cardBorder in rootStack.Children.OfType<Border>())
            {
                var cardButtons = FindControls<Button>(cardBorder).Count();
                Assert.True(cardButtons <= 2, $"Crash Doctor card exceeded 2-button budget (found {cardButtons}).");
            }
        }
    }

    [AvaloniaFact]
    public async Task CrashDoctorV2_OpensCenteredModalOnCrash_AndSeparatesModpackMismatchFromFalseConflict()
    {
        var prevLang = L10n.CurrentLanguage;
        L10n.ApplyDisplay("en");
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);
        try
        {
            using var scope = new TempAppDataScope();
            var bundledDir = ResolveBundledPluginsDir();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();

            var mockHttp = new BundledMockCatalogHttpClient();

            var switchInst = await instances.CreateInstanceAsync("SwitchMismatchPack", "1.21.1", "Fabric");
            var bulkInst = await instances.CreateInstanceAsync("BulkMismatchPack", "1.21.1", "Fabric");
            Assert.NotNull(switchInst);
            Assert.NotNull(bulkInst);

            // 10 mods built for 1.20.1 inside a 1.21.1 Fabric profile
            for (int i = 1; i <= 10; i++)
            {
                await CreateVersionedJarAsync(Path.Combine(switchInst!.Path, "mods"), $"mod{i}-1.20.1.jar", $"mod{i}", $"Sample Mod {i}", "1.0.0", "1.20.1", forge: true);

                var jarName = $"mod{i}-1.20.1.jar";
                var jarFull = await CreateVersionedJarAsync(Path.Combine(bulkInst!.Path, "mods"), jarName, $"mod{i}", $"Mod {i}", "1.0.0", "~1.20.1", forge: false);
                if (i <= 7)
                {
                    var bytes = BuildJarBytes($"mod{i}", $"Mod {i}", "2.0.0", "~1.21.1");
                    var sha512 = Convert.ToHexStringLower(SHA512.HashData(bytes));
                    var dlUrl = $"https://cdn.modrinth.com/data/proj{i}/v2/mod{i}-1.21.1.jar";
                    mockHttp.MapDownload(dlUrl, bytes);
                    mockHttp.MapProject($"proj{i}", $"mod{i}", $"Mod {i}", $"mod{i}-1.21.1.jar", dlUrl, "2.0.0", sha512, jarFull);
                }
                else
                {
                    mockHttp.MapUnresolvableProject($"projno{i}", $"mod{i}", $"Mod {i}", jarFull);
                }
            }

            Directory.CreateDirectory(Path.Combine(switchInst!.Path, "logs"));
            await File.WriteAllTextAsync(
                Path.Combine(switchInst.Path, "logs", "latest.log"),
                "Incompatible mods found!\nMod 'Sample Mod 1' (mod1) requires version 1.20.1 of 'minecraft'!",
                TestContext.Current.CancellationToken);

            Directory.CreateDirectory(Path.Combine(bulkInst!.Path, "logs"));
            await File.WriteAllTextAsync(
                Path.Combine(bulkInst.Path, "logs", "latest.log"),
                "Incompatible mods found!\nMod 'Mod 1' (mod1) requires version ~1.20.1 of 'minecraft', which is missing!",
                TestContext.Current.CancellationToken);

            var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
            var modalHost = new PluginModalsControl { DataContext = mainVm };
            var window = new Window { Width = 1100, Height = 760, Content = modalHost };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            try
            {
                var bridge = (PluginHostBridge)mainVm.PluginServices.GetService(typeof(IPluginHost))!;
                bridge.AttachCatalogServices(new CatalogModResolverService(mockHttp), null);
                mainVm.PluginsManager.TrustConfirmationHandler = req =>
                {
                    req.Completion.TrySetResult(true);
                    return req.Completion.Task;
                };
                mainVm.PluginsManager.SeedBundledPlugins(bundledDir);
                mainVm.PluginsManager.ReloadPlugins();
                Assert.True(await mainVm.PluginsManager.SetPluginEnabledAsync("crash-doctor", true));

                // 1. Centered modal opens automatically on crash for SwitchMismatchPack (zero false mod_conflict)
                await mainVm.PluginsManager.InvokeGameExitedAsync(switchInst, 1);
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return mainVm.PluginModals.IsOpen && mainVm.PluginModals.ActiveContent != null;
                });

                Assert.True(string.IsNullOrEmpty(mainVm.PluginModals.Title));
                Assert.False(mainVm.PluginModals.HasHeaderText);
                var modalTexts = ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!).ToArray();
                Assert.Contains(modalTexts, t => t.Contains("10 of 10 mods incompatible", StringComparison.Ordinal));
                Assert.DoesNotContain(modalTexts, t => t.Contains("Conflicting mods detected", StringComparison.Ordinal));
                AssertModalThemeAndActionDiscipline(mainVm);

                var switchBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                    .First(b => ReadButtonText(b) == "Switch profile to 1.20.1 Forge");
                TriggerButtonClick(switchBtn);

                await WaitUntilAsync(() =>
                    switchInst.Version == "1.20.1" && switchInst.LoaderType == "Forge");

                // 2. Bulk update flow on BulkMismatchPack: dry-run preview -> live confirm -> backups outside mods/
                await mainVm.PluginsManager.InvokeGameExitedAsync(bulkInst, 1);
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return mainVm.PluginModals.IsOpen && mainVm.PluginModals.ActiveContent != null &&
                           FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                               .Any(b => ReadButtonText(b) == "Update mods for 1.21.1 Fabric");
                });

                var previewBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                    .First(b => ReadButtonText(b) == "Update mods for 1.21.1 Fabric");
                TriggerButtonClick(previewBtn);

                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                        .Any(b => ReadButtonText(b) == "Update 7 mod(s) & disable 3");
                }, timeoutMs: 8000);

                var confirmBulkBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                    .First(b => ReadButtonText(b) == "Update 7 mod(s) & disable 3");
                TriggerButtonClick(confirmBulkBtn);

                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return File.Exists(Path.Combine(bulkInst.Path, "mods", "mod7-1.21.1.jar")) &&
                           File.Exists(Path.Combine(bulkInst.Path, "mods", "mod10-1.20.1.jar.disabled"));
                }, timeoutMs: 8000);

                var backupDir = Path.Combine(bulkInst.Path, ".zenith_backups", "mods");
                Assert.True(Directory.Exists(backupDir));
                Assert.Equal(7, Directory.EnumerateFiles(backupDir, "*_mod*-1.20.1.jar").Count());
                Assert.Empty(ModConflictAudit.AnalyzeDirectory(Path.Combine(bulkInst.Path, "mods")));
            }
            finally
            {
                window.Close();
                mainVm.PluginsManager.Dispose();
                mainVm.PluginThemeService.Dispose();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            L10n.ApplyDisplay(prevLang);
        }
    }

    [AvaloniaFact]
    public async Task CrashDoctorV2_FixesSingleIncompatibleMod_InstallsMissingDep_SelectsJava_AndOpensCrashFile()
    {
        var prevLang = L10n.CurrentLanguage;
        L10n.ApplyDisplay("en");
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);
        try
        {
            using var scope = new TempAppDataScope();
            var bundledDir = ResolveBundledPluginsDir();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();

            // Synthetic JDK 21 in isolated Zenith runtime cache
            var fakeJdk21 = Path.Combine(scope.Dir, "runtime", "jdk-21.0.5");
            Directory.CreateDirectory(Path.Combine(fakeJdk21, "bin"));
            Directory.CreateDirectory(Path.Combine(fakeJdk21, "lib"));
            var fakeJavaw = Path.Combine(fakeJdk21, "bin", "javaw.exe");
            await File.WriteAllTextAsync(fakeJavaw, string.Empty, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(fakeJdk21, "lib", "jvm.cfg"), "-server KNOWN\n", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(fakeJdk21, "release"), "JAVA_VERSION=\"21.0.5\"\nOS_ARCH=\"amd64\"\n", TestContext.Current.CancellationToken);

            var inst = await instances.CreateInstanceAsync("SingleAndJavaPack", "1.21.1", "Fabric");
            Assert.NotNull(inst);
            var modsDir = Path.Combine(inst!.Path, "mods");
            for (int i = 1; i <= 4; i++)
                await CreateVersionedJarAsync(modsDir, $"good{i}.jar", $"good{i}", $"Good Mod {i}", "1.0.0", "1.21.1");
            await CreateVersionedJarAsync(modsDir, "needdep.jar", "needdep", "Need Dep Mod", "1.0.0", "1.21.1", requiredDepId: "cloth-config");
            var outdatedPath = await CreateVersionedJarAsync(modsDir, "sodium-old.jar", "sodium", "Sodium", "0.5.8", "1.20.1");

            var mockHttp = new BundledMockCatalogHttpClient();
            var sodiumBytes = BuildJarBytes("sodium", "Sodium", "0.6.5+mc1.21.1", "~1.21.1");
            var sodiumUrl = "https://cdn.modrinth.com/data/AANobbMI/sodium-0.6.5+mc1.21.1.jar";
            mockHttp.MapDownload(sodiumUrl, sodiumBytes);
            mockHttp.MapProject("AANobbMI", "sodium", "Sodium", "sodium-0.6.5+mc1.21.1.jar", sodiumUrl, "0.6.5+mc1.21.1",
                Convert.ToHexStringLower(SHA512.HashData(sodiumBytes)), outdatedPath);

            var clothBytes = BuildJarBytes("cloth-config", "Cloth Config", "15.0.140", "~1.21.1");
            var clothUrl = "https://cdn.modrinth.com/data/9s6osm5g/cloth-config-15.0.140-fabric.jar";
            mockHttp.MapDownload(clothUrl, clothBytes);
            mockHttp.MapProject("9s6osm5g", "cloth-config", "Cloth Config", "cloth-config-15.0.140-fabric.jar", clothUrl, "15.0.140",
                Convert.ToHexStringLower(SHA512.HashData(clothBytes)), existingJarPath: null);

            var crashDir = Directory.CreateDirectory(Path.Combine(inst.Path, "crash-reports"));
            var crashReportFile = Path.Combine(crashDir.FullName, "crash-2026-12-12.txt");
            await File.WriteAllTextAsync(
                crashReportFile,
                "---- Minecraft Crash Report ----\njava.lang.UnsupportedClassVersionError: net/minecraft/class_310 has been compiled by a more recent version of the Java Runtime (class file version 65.0), this version of the Java Runtime only recognizes class file versions up to 61.0",
                TestContext.Current.CancellationToken);

            var openedPaths = new List<string>();
            var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
            var modalHost = new PluginModalsControl { DataContext = mainVm };
            var window = new Window { Width = 1100, Height = 760, Content = modalHost };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            try
            {
                using var manager = mainVm.PluginsManager;
                var testHost = new PluginHostBridge(
                    instances,
                    accounts,
                    openFile: p => { openedPaths.Add(p); return true; },
                    catalogHttpClient: mockHttp,
                    javaInventory: new JavaInventoryService(scope.Dir),
                    onInstanceMutated: id => Dispatcher.UIThread.Post(() => mainVm.RefreshState()));
                testHost.AttachV2Services(mainVm.PluginServices, mainVm.PluginModals, mainVm.PluginThemeService, mainVm.VisualPatchService);

                manager.TrustConfirmationHandler = req =>
                {
                    req.Completion.TrySetResult(true);
                    return req.Completion.Task;
                };
                manager.Initialize(testHost, seedBundledPlugins: false);
                manager.SeedBundledPlugins(bundledDir);
                manager.ReloadPlugins();
                Assert.True(await manager.SetPluginEnabledAsync("crash-doctor", true));

                await manager.InvokeGameExitedAsync(inst, 1);
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return mainVm.PluginModals.IsOpen && mainVm.PluginModals.ActiveContent != null;
                });

                var content = mainVm.PluginModals.ActiveContent!;
                var texts = ExtractAllTextBlocks(content).ToArray();
                Assert.DoesNotContain(texts, t => t.Contains("Modpack built for", StringComparison.Ordinal));
                Assert.Contains(texts, t => t.Contains("Sodium", StringComparison.Ordinal));
                Assert.Contains(texts, t => t.Contains("requires Java 21", StringComparison.Ordinal));
                AssertModalThemeAndActionDiscipline(mainVm);

                // 1. Wait for Java ComboBox population containing fakeJavaw, select it explicitly, then click Apply selected Java
                var expectedJavaFullPath = Path.GetFullPath(fakeJavaw);
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    var active = mainVm.PluginModals.ActiveContent;
                    if (active == null)
                        return false;
                    var combo = FindControls<ComboBox>(active).FirstOrDefault();
                    var hasBtn = FindControls<Button>(active).Any(b => ReadButtonText(b) == "Apply selected Java");
                    return hasBtn && combo?.ItemsSource is System.Collections.IEnumerable items &&
                           items.Cast<object>().Any(o => (o?.ToString() ?? string.Empty).Contains(expectedJavaFullPath, StringComparison.OrdinalIgnoreCase));
                });

                var javaCombo = FindControls<ComboBox>(mainVm.PluginModals.ActiveContent!).First();
                var matchingJavaOption = javaCombo.ItemsSource!.Cast<object>()
                    .First(o => (o?.ToString() ?? string.Empty).Contains(expectedJavaFullPath, StringComparison.OrdinalIgnoreCase));
                javaCombo.SelectedItem = matchingJavaOption;
                Dispatcher.UIThread.RunJobs();

                var applyJavaBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                    .First(b => ReadButtonText(b) == "Apply selected Java");
                TriggerButtonClick(applyJavaBtn);

                await WaitUntilAsync(() =>
                    string.Equals(inst.JavaMode, "Custom", StringComparison.Ordinal) &&
                    string.Equals(inst.CustomJavaPath, expectedJavaFullPath, StringComparison.OrdinalIgnoreCase));

                // 2. Reinstall single incompatible Sodium mod with backup in .zenith_backups/mods/
                var reinstallBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                    .First(b => ReadButtonText(b) == "Find & reinstall for 1.21.1 Fabric");
                TriggerButtonClick(reinstallBtn);

                await WaitUntilAsync(() =>
                    File.Exists(Path.Combine(modsDir, "sodium-0.6.5+mc1.21.1.jar")) &&
                    !File.Exists(outdatedPath), timeoutMs: 6000);
                var modBackups = Path.Combine(inst.Path, ".zenith_backups", "mods");
                Assert.Single(Directory.EnumerateFiles(modBackups, "*_sodium-old.jar"));

                // 3. Install missing dependency cloth-config
                var installDepBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                    .First(b => ReadButtonText(b) == "Install cloth-config");
                TriggerButtonClick(installDepBtn);

                await WaitUntilAsync(() =>
                    File.Exists(Path.Combine(modsDir, "cloth-config-15.0.140-fabric.jar")), timeoutMs: 6000);

                // 4. Open crash report footer button safely calls openFile
                var openReportBtn = modalHost.GetVisualDescendants().OfType<Button>()
                    .First(b => ReadButtonText(b) == "Open crash report");
                Assert.NotNull(openReportBtn.Command);
                openReportBtn.Command!.Execute(openReportBtn.CommandParameter);

                await WaitUntilAsync(() => openedPaths.Count > 0);
                Assert.Equal(Path.GetFullPath(crashReportFile), Path.GetFullPath(openedPaths[0]), ignoreCase: true);
            }
            finally
            {
                window.Close();
                mainVm.PluginThemeService.Dispose();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            L10n.ApplyDisplay(prevLang);
        }
    }

    [AvaloniaFact]
    public async Task BundledPlugins_UpgradesInstalledVersionAndPromptsNewPermissions_WithoutResurrectingDeleted()
    {
        using var scope = new TempAppDataScope();
        var v1Stage = Path.Combine(scope.Dir, "bundled-v1");
        var v2Stage = Path.Combine(scope.Dir, "bundled-v2");
        Directory.CreateDirectory(v1Stage);
        Directory.CreateDirectory(v2Stage);

        await File.WriteAllTextAsync(Path.Combine(v1Stage, "crash-doctor.js"), """
            export const manifest = { id: "crash-doctor", name: "Crash Doctor", version: "1.0.0", permissions: ["fs.instances"] };
            export function register(api) {}
            """, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(v1Stage, "sample-addon.js"), """
            export const manifest = { id: "sample-addon", name: "Sample Addon", version: "1.0.0", permissions: ["fs.instances"] };
            export function register(api) {}
            """, TestContext.Current.CancellationToken);

        await File.WriteAllTextAsync(Path.Combine(v2Stage, "crash-doctor.js"), """
            export const manifest = { id: "crash-doctor", name: "Crash Doctor", version: "2.0.0", permissions: ["fs.instances", "network"] };
            export function register(api) {}
            """, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(v2Stage, "sample-addon.js"), """
            export const manifest = { id: "sample-addon", name: "Sample Addon", version: "2.0.0", permissions: ["fs.instances"] };
            export function register(api) {}
            """, TestContext.Current.CancellationToken);

        var instances = new InstanceService();
        var accounts = new FakeAccountService();

        // Seed v1, enable crash-doctor, delete sample-addon
        using (var mgr1 = new PluginManager())
        {
            mgr1.TrustConfirmationHandler = _ => Task.FromResult(true);
            mgr1.Initialize(CreateTestHost(instances, accounts), seedBundledPlugins: false);
            Assert.Equal(2, mgr1.SeedBundledPlugins(v1Stage));
            mgr1.ReloadPlugins();
            Assert.True(await mgr1.SetPluginEnabledAsync("crash-doctor", true));
            mgr1.RemovePlugin("sample-addon");
            Assert.False(File.Exists(Path.Combine(ZenithPaths.PluginsDir, "sample-addon.js")));
        }

        // Restart with v2 bundled plugins: crash-doctor upgrades & prompts new permission; deleted sample-addon is NOT resurrected
        var upgradePrompts = new List<PluginTrustRequest>();
        using (var mgr2 = new PluginManager())
        {
            mgr2.TrustConfirmationHandler = req =>
            {
                upgradePrompts.Add(req);
                req.Completion.TrySetResult(true);
                return req.Completion.Task;
            };
            mgr2.Initialize(CreateTestHost(instances, accounts), seedBundledPlugins: false);
            Assert.Equal(1, mgr2.SeedBundledPlugins(v2Stage));
            mgr2.ReloadPlugins();

            Assert.DoesNotContain(mgr2.Plugins, p => p.Id == "sample-addon");
            Assert.False(File.Exists(Path.Combine(ZenithPaths.PluginsDir, "sample-addon.js")));

            var cdEntry = Assert.Single(mgr2.Plugins);
            Assert.Equal("crash-doctor", cdEntry.Id);
            Assert.Equal("2.0.0", cdEntry.Version);
            Assert.True(cdEntry.NeedsTrust);
            Assert.Equal(PluginLoadStatus.NeedsTrustConfirmation, cdEntry.Status);

            await mgr2.PromptUpgradedBundledPluginsAsync();

            var prompt = Assert.Single(upgradePrompts);
            Assert.Equal("crash-doctor", prompt.PluginId);
            Assert.True(prompt.IsHashChanged);
            Assert.True(prompt.HasNewPermissions);
            Assert.Contains("network", prompt.RequestedPermissions);

            var activeCd = Assert.Single(mgr2.Plugins);
            Assert.Equal(PluginLoadStatus.Loaded, activeCd.Status);
            Assert.True(activeCd.IsEnabled);
        }
    }

    [Fact]
    public async Task BundledPlugins_SameVersionDifferentSha256_OverwritesStaleFileAndPassesBundledHashCheck()
    {
        using var scope = new TempAppDataScope();
        var bundledDir = ResolveBundledPluginsDir();
        var bundledCrashDoctor = Path.Combine(bundledDir, "crash-doctor.js");
        var bundledHash = JsPluginRuntime.ComputeFileSha256(bundledCrashDoctor);
        var bundledText = await File.ReadAllTextAsync(bundledCrashDoctor, TestContext.Current.CancellationToken);

        var instances = new InstanceService();
        var accounts = new FakeAccountService();

        var staleStage = Path.Combine(Path.GetTempPath(), "zenith-stale-cd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staleStage);
        try
        {
            var staleText = bundledText + "\n// stale-build-marker\n";
            var staleStageFile = Path.Combine(staleStage, "crash-doctor.js");
            await File.WriteAllTextAsync(staleStageFile, staleText, TestContext.Current.CancellationToken);
            var staleHash = JsPluginRuntime.ComputeFileSha256(staleStageFile);
            Assert.NotEqual(bundledHash, staleHash);
            Assert.False(PluginManager.IsAuthenticBundledCrashDoctorHash("crash-doctor", PluginRuntimeKind.Js, staleHash));

            using (var mgr1 = new PluginManager())
            {
                mgr1.TrustConfirmationHandler = req =>
                {
                    req.Completion.TrySetResult(true);
                    return req.Completion.Task;
                };
                mgr1.Initialize(CreateTestHost(instances, accounts), seedBundledPlugins: false);
                Assert.Equal(1, mgr1.SeedBundledPlugins(staleStage));
                mgr1.ReloadPlugins();
                Assert.True(await mgr1.SetPluginEnabledAsync("crash-doctor", true));
            }

            var installedCrashDoctor = Path.Combine(ZenithPaths.PluginsDir, "crash-doctor.js");
            Assert.Equal(staleHash, JsPluginRuntime.ComputeFileSha256(installedCrashDoctor));

            using (var mgr2 = new PluginManager())
            {
                mgr2.TrustConfirmationHandler = req =>
                {
                    req.Completion.TrySetResult(true);
                    return req.Completion.Task;
                };
                mgr2.Initialize(CreateTestHost(instances, accounts), seedBundledPlugins: false);
                Assert.Equal(2, mgr2.SeedBundledPlugins(bundledDir));
                mgr2.ReloadPlugins();
                await mgr2.PromptUpgradedBundledPluginsAsync();

                var syncedHash = JsPluginRuntime.ComputeFileSha256(installedCrashDoctor);
                Assert.Equal(bundledHash, syncedHash);
                Assert.True(PluginManager.IsAuthenticBundledCrashDoctorHash("crash-doctor", PluginRuntimeKind.Js, syncedHash));

                var cdEntry = Assert.Single(mgr2.Plugins, p => p.Id == "crash-doctor");
                Assert.Equal(PluginLoadStatus.Loaded, cdEntry.Status);
                Assert.True(cdEntry.IsEnabled);
            }
        }
        finally
        {
            if (Directory.Exists(staleStage))
                Directory.Delete(staleStage, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task CrashDoctorV2_DetectsLiveForgeModErrorsBeforeExit_AndKillsBeforeRelaunch()
    {
        var prevLang = L10n.CurrentLanguage;
        L10n.ApplyDisplay("en");
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);
        try
        {
            using var scope = new TempAppDataScope();
            var bundledDir = ResolveBundledPluginsDir();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();
            var fakeLaunch = new FakeLaunchService { CompleteImmediately = true };

            var inst = await instances.CreateInstanceAsync("LiveForgePack", "1.20.1", "Forge");
            Assert.NotNull(inst);
            var modsDir = Path.Combine(inst!.Path, "mods");
            await CreateVersionedJarAsync(modsDir, "modernfix.jar", "modernfix", "ModernFix", "5.28.8", "1.20.1", forge: true);
            await CreateVersionedJarAsync(modsDir, "entityculling-fabric.jar", "entityculling", "EntityCulling", "1.9.5", "1.20.1", forge: false);
            await CreateVersionedJarAsync(modsDir, "jei-1.19.2.jar", "jei", "Just Enough Items", "11.8.0", "1.19.2", forge: true, requiredDepId: "mezz_config");
            await CreateVersionedJarAsync(modsDir, "waystones.jar", "waystones", "Waystones", "14.1.21", "1.20.1", forge: true, requiredDepId: "balm");

            var launchEvents = new List<string>();
            var mainVm = new MainWindowViewModel(fakeLaunch, instances, accounts, initializeDiscordRpc: false);
            var modalHost = new PluginModalsControl { DataContext = mainVm };
            var window = new Window { Width = 1100, Height = 760, Content = modalHost };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            try
            {
                using var manager = mainVm.PluginsManager;
                var testHost = new PluginHostBridge(
                    instances,
                    accounts,
                    launchInstance: (id, _) =>
                    {
                        launchEvents.Add("start:" + id);
                        return Task.FromResult(true);
                    },
                    killInstance: id =>
                    {
                        fakeLaunch.KillProcess(id);
                        launchEvents.Add("kill:" + id);
                        inst.IsRunning = false;
                        return true;
                    });
                testHost.AttachV2Services(mainVm.PluginServices, mainVm.PluginModals, mainVm.PluginThemeService, mainVm.VisualPatchService);

                manager.TrustConfirmationHandler = req =>
                {
                    req.Completion.TrySetResult(true);
                    return req.Completion.Task;
                };
                manager.Initialize(testHost, seedBundledPlugins: false);
                manager.SeedBundledPlugins(bundledDir);
                manager.ReloadPlugins();
                Assert.True(await manager.SetPluginEnabledAsync("crash-doctor", true));

                inst.IsRunning = true;
                fakeLaunch.EmitGameLaunched(inst);
                fakeLaunch.EmitLog("<log4j:Message><![CDATA[Missing or unsupported mandatory dependencies:");
                fakeLaunch.EmitLog("\tMod ID: 'mezz_config', Requested by: 'jei', Expected range: '[0.6.10,1.0.0)', Actual version: '[MISSING]']]></log4j:Message>");
                fakeLaunch.EmitLog("\tMod ID: 'balm', Requested by: 'waystones', Expected range: '[7.3.28,)', Actual version: '[MISSING]']]></log4j:Message>");
                fakeLaunch.EmitLog("<log4j:Throwable><![CDATA[net.minecraftforge.fml.ModLoadingException: Mod \u00a7emodernfix\u00a7r only supports \u00a73jei\u00a7r \u00a7o15.8.0.11 or above\u00a7r");
                fakeLaunch.EmitLog("    <log4j:Message><![CDATA[Cowardly refusing to send event net.minecraftforge.client.event.sound.SoundEngineLoadEvent to a broken mod state]]></log4j:Message>");

                // Modal must appear automatically while Minecraft has NOT exited yet
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return mainVm.PluginModals.IsOpen && mainVm.PluginModals.ActiveContent != null;
                }, timeoutMs: 4000);

                Assert.True(string.IsNullOrEmpty(mainVm.PluginModals.Title));
                Assert.False(mainVm.PluginModals.HasSubtitle);
                Assert.False(mainVm.PluginModals.HasHeaderText);
                var texts = ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!).ToArray();
                Assert.Contains(texts, t => t.Contains("EntityCulling", StringComparison.Ordinal));
                Assert.Contains(texts, t => t.Contains("Just Enough Items", StringComparison.Ordinal));
                Assert.DoesNotContain(texts, t => t.Contains("-> mezz_config", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(FindControls<Button>(mainVm.PluginModals.ActiveContent!), b => ReadButtonText(b).Contains("mezz_config", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(texts, t => t.Contains("Cowardly refusing", StringComparison.OrdinalIgnoreCase));
                Assert.Contains(FindControls<Button>(mainVm.PluginModals.ActiveContent!), b => ReadButtonText(b) == "Install balm");
                AssertModalThemeAndActionDiscipline(mainVm);

                // Emit delayed Crash report saved to line while game is still open -> Open crash report appears
                var crashDir = Directory.CreateDirectory(Path.Combine(inst.Path, "crash-reports"));
                var liveCrashPath = Path.Combine(crashDir.FullName, "crash-live-fml.txt");
                await File.WriteAllTextAsync(
                    liveCrashPath,
                    "---- Minecraft Crash Report ----\nDescription: Mod loading error has occurred\n",
                    TestContext.Current.CancellationToken);
                fakeLaunch.EmitLog($"    <log4j:Message><![CDATA[Crash report saved to {liveCrashPath}]]></log4j:Message>");

                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return modalHost.GetVisualDescendants().OfType<Button>()
                        .Any(b => ReadButtonText(b) == "Open crash report");
                }, timeoutMs: 4000);

                // Relaunch while running must kill old stuck process before launching
                var relaunchBtn = modalHost.GetVisualDescendants().OfType<Button>()
                    .First(b => ReadButtonText(b) == "Relaunch profile");
                Assert.NotNull(relaunchBtn.Command);
                relaunchBtn.Command!.Execute(relaunchBtn.CommandParameter);

                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return launchEvents.Contains("kill:" + inst.Id) && launchEvents.Contains("start:" + inst.Id);
                }, timeoutMs: 4000);

                Assert.True(launchEvents.IndexOf("kill:" + inst.Id) < launchEvents.IndexOf("start:" + inst.Id));

                // Simulated exit from the killed old process must not re-pop the dismissed modal
                fakeLaunch.EmitGameExited(inst, 1);
                await Task.Delay(250, TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();
                Assert.False(mainVm.PluginModals.IsOpen);
            }
            finally
            {
                window.Close();
                mainVm.PluginThemeService.Dispose();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            L10n.ApplyDisplay(prevLang);
        }
    }

    [AvaloniaFact]
    public async Task CrashDoctorV2_DetectsCleanExitZeroWithSessionCrashReport_AndStaysSilentOnHealthySession()
    {
        var prevLang = L10n.CurrentLanguage;
        L10n.ApplyDisplay("en");
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);
        try
        {
            using var scope = new TempAppDataScope();
            var bundledDir = ResolveBundledPluginsDir();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();
            var fakeLaunch = new FakeLaunchService { CompleteImmediately = true };

            var brokenInst = await instances.CreateInstanceAsync("ExitZeroPack", "1.20.1", "Forge");
            var healthyInst = await instances.CreateInstanceAsync("HealthyPack", "1.20.1", "Forge");
            Assert.NotNull(brokenInst);
            Assert.NotNull(healthyInst);

            await CreateVersionedJarAsync(Path.Combine(brokenInst!.Path, "mods"), "entityculling-fabric.jar", "entityculling", "EntityCulling", "1.9.5", "1.20.1", forge: false);
            await CreateVersionedJarAsync(Path.Combine(brokenInst.Path, "mods"), "waystones.jar", "waystones", "Waystones", "14.1.21", "1.20.1", forge: true, requiredDepId: "balm");

            await CreateVersionedJarAsync(Path.Combine(healthyInst!.Path, "mods"), "goodmod.jar", "goodmod", "Good Mod", "1.0.0", "1.20.1", forge: true);
            Directory.CreateDirectory(Path.Combine(healthyInst.Path, "logs"));
            await File.WriteAllTextAsync(
                Path.Combine(healthyInst.Path, "logs", "latest.log"),
                "[12:00:00] [Render thread/INFO]: Sound engine started\n[12:01:00] [Render thread/INFO]: Stopping!\n",
                TestContext.Current.CancellationToken);

            var mainVm = new MainWindowViewModel(fakeLaunch, instances, accounts, initializeDiscordRpc: false);
            var modalHost = new PluginModalsControl { DataContext = mainVm };
            var window = new Window { Width = 1100, Height = 760, Content = modalHost };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            try
            {
                mainVm.PluginsManager.TrustConfirmationHandler = req =>
                {
                    req.Completion.TrySetResult(true);
                    return req.Completion.Task;
                };
                mainVm.PluginsManager.SeedBundledPlugins(bundledDir);
                mainVm.PluginsManager.ReloadPlugins();
                Assert.True(await mainVm.PluginsManager.SetPluginEnabledAsync("crash-doctor", true));

                // 1. Clean exit code 0 when user clicks Quit Game on Forge Mod Loading Errors screen with recent fml report
                fakeLaunch.EmitGameLaunched(brokenInst);
                await Task.Delay(50, TestContext.Current.CancellationToken);
                var brokenCrashDir = Directory.CreateDirectory(Path.Combine(brokenInst.Path, "crash-reports"));
                await File.WriteAllTextAsync(
                    Path.Combine(brokenCrashDir.FullName, "crash-fml-exit0.txt"),
                    "---- Minecraft Crash Report ----\nDescription: Mod loading error has occurred\n",
                    TestContext.Current.CancellationToken);

                fakeLaunch.EmitGameExited(brokenInst, 0);

                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return mainVm.PluginModals.IsOpen && mainVm.PluginModals.ActiveContent != null;
                }, timeoutMs: 4000);

                Assert.True(string.IsNullOrEmpty(mainVm.PluginModals.Title));
                Assert.False(mainVm.PluginModals.HasSubtitle);
                Assert.False(mainVm.PluginModals.HasHeaderText);
                Assert.False(mainVm.PluginModals.ShowCloseButton);
                Assert.False(mainVm.PluginModals.ShowFloatingCloseButton);
                Assert.Contains(FindControls<Button>(mainVm.PluginModals.ActiveContent!), b => ReadButtonText(b) == "Install balm");

                Assert.True(mainVm.PluginModals.RequestEscapeClose());
                Dispatcher.UIThread.RunJobs();
                Assert.False(mainVm.PluginModals.IsOpen);

                // 2. Healthy exit code 0 session stays completely silent
                fakeLaunch.EmitGameLaunched(healthyInst);
                fakeLaunch.EmitLog("[Render thread/INFO]: Sound engine started");
                fakeLaunch.EmitLog("[Render thread/INFO]: Stopping!");
                fakeLaunch.EmitGameExited(healthyInst, 0);

                await Task.Delay(950, TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();
                Assert.False(mainVm.PluginModals.IsOpen);
            }
            finally
            {
                window.Close();
                mainVm.PluginsManager.Dispose();
                mainVm.PluginThemeService.Dispose();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            L10n.ApplyDisplay(prevLang);
        }
    }

    [AvaloniaFact]
    public async Task CrashDoctorV2_PreservesButtonUnderscores_FiltersMixinInfoNoise_AndShowsInlineErrorWithCrossToast()
    {
        var prevLang = L10n.CurrentLanguage;
        L10n.ApplyDisplay("en");
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);
        try
        {
            using var scope = new TempAppDataScope();
            var bundledDir = ResolveBundledPluginsDir();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();
            var fakeLaunch = new FakeLaunchService { CompleteImmediately = true };

            var inst = await instances.CreateInstanceAsync("UnderscoreForgePack", "1.20.1", "Forge");
            Assert.NotNull(inst);
            var modsDir = Path.Combine(inst!.Path, "mods");
            await CreateVersionedJarAsync(modsDir, "jei-1.20.1-forge.jar", "jei", "Just Enough Items", "15.75.0", "1.20.1", forge: true, requiredDepId: "mezz_config", requiredDepRange: "[0.6.10,1.0.0)");
            await CreateVersionedJarAsync(modsDir, "needextra.jar", "needextra", "Extra Mod", "1.0.0", "1.20.1", forge: true, requiredDepId: "missing_lib_xyz");

            Directory.CreateDirectory(Path.Combine(inst.Path, "logs"));
            await File.WriteAllTextAsync(
                Path.Combine(inst.Path, "logs", "latest.log"),
                """
                [14:05:12] [main/INFO]: SpongePowered MIXIN Subsystem Version=0.8.5 Source=union:/C:/mods
                [14:05:13] [main/INFO]: Found mod file mixinextras-forge-0.4.1.jar of type GAMELIBRARY
                [DEBUG] "C:\runtime\jdk-17\bin\javaw.exe" -cp C:\libraries\mixin-0.8.5.jar
                [14:05:13] [main/ERROR]: Missing or unsupported mandatory dependencies:
                Mod ID: 'mezz_config', Requested by: 'jei', Expected range: '[0.6.10,1.0.0)', Actual version: '[MISSING]'
                """,
                TestContext.Current.CancellationToken);

            var mezzBytes = BuildJarBytes("mezz_config", "MezzConfig", "0.7.3", "1.20.1");
            var mezzSha512 = Convert.ToHexStringLower(SHA512.HashData(mezzBytes));
            var mezzUrl = "https://cdn.modrinth.com/data/7tEfOcA7/mezz_config-1.20.1-forge-0.7.3.jar";
            var mockHttp = new BundledMockCatalogHttpClient
            {
                TargetGameVersion = "1.20.1",
                TargetLoader = "forge"
            };
            mockHttp.MapDownload(mezzUrl, mezzBytes);
            mockHttp.MapProject("7tEfOcA7", "mezz_config", "MezzConfig", "mezz_config-1.20.1-forge-0.7.3.jar", mezzUrl, "0.7.3", mezzSha512, existingJarPath: null);

            var mainVm = new MainWindowViewModel(fakeLaunch, instances, accounts, initializeDiscordRpc: false);
            var modalsHost = new ModalsHostControl { DataContext = mainVm };
            var window = new Window { Width = 1100, Height = 760, Content = modalsHost };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            try
            {
                using var manager = mainVm.PluginsManager;
                var testHost = new PluginHostBridge(
                    instances,
                    accounts,
                    showToast: msg => mainVm.ShowToast(msg),
                    showToastWithTone: (msg, tone) => mainVm.ShowToast(msg, tone),
                    catalogHttpClient: mockHttp);
                testHost.AttachV2Services(mainVm.PluginServices, mainVm.PluginModals, mainVm.PluginThemeService, mainVm.VisualPatchService);

                manager.TrustConfirmationHandler = req =>
                {
                    req.Completion.TrySetResult(true);
                    return req.Completion.Task;
                };
                manager.Initialize(testHost, seedBundledPlugins: false);
                manager.SeedBundledPlugins(bundledDir);
                manager.ReloadPlugins();
                Assert.True(await manager.SetPluginEnabledAsync("crash-doctor", true));

                await manager.InvokeGameExitedAsync(inst, 1);
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return mainVm.PluginModals.IsOpen && mainVm.PluginModals.ActiveContent != null;
                }, timeoutMs: 4000);

                // 1. Verify [main/INFO] SpongePowered MIXIN & [DEBUG] javaw lines are excluded from keyLines
                Assert.Empty(FindControls<SelectableTextBlock>(mainVm.PluginModals.ActiveContent!));
                var reportPath = Path.Combine(
                    ZenithPaths.PluginsDir, "crash-doctor", $"report-{inst.Id}.json");
                var reportJson = await File.ReadAllTextAsync(reportPath, TestContext.Current.CancellationToken);
                using var reportDoc = JsonDocument.Parse(reportJson);
                var keyLinesText = string.Join("\n", reportDoc.RootElement.GetProperty("keyLines").EnumerateArray().Select(e => e.GetString() ?? string.Empty));
                Assert.DoesNotContain("SpongePowered MIXIN", keyLinesText, StringComparison.Ordinal);
                Assert.DoesNotContain("mixinextras", keyLinesText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("[DEBUG]", keyLinesText, StringComparison.Ordinal);
                Assert.Contains("Missing or unsupported mandatory dependencies", keyLinesText, StringComparison.Ordinal);

                // 2. Verify button uses explicit TextBlock so underscores are NEVER stripped by AccessText
                var mezzBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                    .FirstOrDefault(b => ReadButtonText(b) == "Install mezz_config");
                Assert.NotNull(mezzBtn);
                Assert.IsType<TextBlock>(mezzBtn!.Content);

                // 3. Clicking unresolvable dependency must show error cross toast AND inline card error in modal
                var missingBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                    .First(b => ReadButtonText(b) == "Install missing_lib_xyz");
                TriggerButtonClick(missingBtn);

                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return mainVm.IsToastVisible && mainVm.IsErrorToast &&
                           ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!)
                               .Any(t => t.Contains("Could not find a compatible build for missing_lib_xyz", StringComparison.Ordinal));
                }, timeoutMs: 5000);

                Assert.False(mainVm.IsSuccessToast);
                Assert.True(mainVm.IsErrorToast);

                // 4. Clicking Install mezz_config (resolved via spaced search) installs dependency cleanly with success toast
                mezzBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                    .First(b => ReadButtonText(b) == "Install mezz_config");
                TriggerButtonClick(mezzBtn);

                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return File.Exists(Path.Combine(modsDir, "mezz_config-1.20.1-forge-0.7.3.jar")) &&
                           mainVm.IsSuccessToast && !mainVm.IsErrorToast;
                }, timeoutMs: 6000);

                var postTexts = ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!).ToArray();
                Assert.DoesNotContain(postTexts, t => t.Contains("Could not find a compatible build for missing_lib_xyz", StringComparison.Ordinal));
            }
            finally
            {
                window.Close();
                mainVm.PluginThemeService.Dispose();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            L10n.ApplyDisplay(prevLang);
        }
    }

    [AvaloniaFact]
    public async Task CrashDoctorV2_DepButtonsDisableIndividuallyAndAllowConcurrentInstalls_WithoutTopProgress()
    {
        var prevLang = L10n.CurrentLanguage;
        L10n.ApplyDisplay("en");
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);
        try
        {
            using var scope = new TempAppDataScope();
            var bundledDir = ResolveBundledPluginsDir();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();
            var fakeLaunch = new FakeLaunchService { CompleteImmediately = true };

            var inst = await instances.CreateInstanceAsync("ConcurrentDepPack", "1.20.1", "Forge");
            Assert.NotNull(inst);
            var modsDir = Path.Combine(inst!.Path, "mods");
            await CreateVersionedJarAsync(modsDir, "jei-1.20.1-forge.jar", "jei", "Just Enough Items", "15.75.0", "1.20.1", forge: true, requiredDepId: "mezz_config", requiredDepRange: "[0.6.10,1.0.0)");
            await CreateVersionedJarAsync(modsDir, "waystones-1.20.1.jar", "waystones", "Waystones", "14.1.21", "1.20.1", forge: true, requiredDepId: "balm");

            var mezzBytes = BuildJarBytes("mezz_config", "MezzConfig", "0.7.3", "1.20.1");
            var mezzUrl = "https://cdn.modrinth.com/data/7tEfOcA7/mezz_config-1.20.1-forge-0.7.3.jar";
            var balmBytes = BuildJarBytes("balm", "Balm", "7.3.28", "1.20.1");
            var balmUrl = "https://cdn.modrinth.com/data/balmproj/balm-forge-1.20.1-7.3.28.jar";

            var mezzGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var balmGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var mockHttp = new BundledMockCatalogHttpClient
            {
                TargetGameVersion = "1.20.1",
                TargetLoader = "forge",
                BeforeDownloadAsync = async (url, _) =>
                {
                    if (url == mezzUrl) await mezzGate.Task;
                    else if (url == balmUrl) await balmGate.Task;
                }
            };
            mockHttp.MapDownload(mezzUrl, mezzBytes);
            mockHttp.MapProject("7tEfOcA7", "mezz_config", "MezzConfig", "mezz_config-1.20.1-forge-0.7.3.jar", mezzUrl, "0.7.3",
                Convert.ToHexStringLower(SHA512.HashData(mezzBytes)), existingJarPath: null);
            mockHttp.MapDownload(balmUrl, balmBytes);
            mockHttp.MapProject("balmproj", "balm", "Balm", "balm-forge-1.20.1-7.3.28.jar", balmUrl, "7.3.28",
                Convert.ToHexStringLower(SHA512.HashData(balmBytes)), existingJarPath: null);

            var mainVm = new MainWindowViewModel(fakeLaunch, instances, accounts, initializeDiscordRpc: false);
            var modalsHost = new ModalsHostControl { DataContext = mainVm };
            var window = new Window { Width = 1100, Height = 760, Content = modalsHost };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            try
            {
                using var manager = mainVm.PluginsManager;
                var testHost = new PluginHostBridge(instances, accounts, catalogHttpClient: mockHttp);
                testHost.AttachV2Services(mainVm.PluginServices, mainVm.PluginModals, mainVm.PluginThemeService, mainVm.VisualPatchService);
                manager.TrustConfirmationHandler = req =>
                {
                    req.Completion.TrySetResult(true);
                    return req.Completion.Task;
                };
                manager.Initialize(testHost, seedBundledPlugins: false);
                manager.SeedBundledPlugins(bundledDir);
                manager.ReloadPlugins();
                Assert.True(await manager.SetPluginEnabledAsync("crash-doctor", true));

                await manager.InvokeGameExitedAsync(inst, 1);
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return mainVm.PluginModals.IsOpen && mainVm.PluginModals.ActiveContent != null;
                }, timeoutMs: 4000);

                // Modal header is hidden cleanly and no top ProgressBar is shown
                Assert.False(mainVm.PluginModals.HasHeaderText);
                Assert.Empty(FindControls<ProgressBar>(mainVm.PluginModals.ActiveContent!));

                // Click Install mezz_config: ONLY that button disables; Install balm remains enabled
                var mezzBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!).First(b => ReadButtonText(b) == "Install mezz_config");
                var balmBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!).First(b => ReadButtonText(b) == "Install balm");
                TriggerButtonClick(mezzBtn);

                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    var m = FindControls<Button>(mainVm.PluginModals.ActiveContent!).First(b => ReadButtonText(b) == "Install mezz_config");
                    var bl = FindControls<Button>(mainVm.PluginModals.ActiveContent!).First(b => ReadButtonText(b) == "Install balm");
                    return !m.IsEnabled && bl.IsEnabled;
                }, timeoutMs: 4000);

                Assert.Empty(FindControls<ProgressBar>(mainVm.PluginModals.ActiveContent!));

                // Concurrently click Install balm while mezz_config is still downloading
                balmBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!).First(b => ReadButtonText(b) == "Install balm");
                TriggerButtonClick(balmBtn);

                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    var m = FindControls<Button>(mainVm.PluginModals.ActiveContent!).First(b => ReadButtonText(b) == "Install mezz_config");
                    var bl = FindControls<Button>(mainVm.PluginModals.ActiveContent!).First(b => ReadButtonText(b) == "Install balm");
                    return !m.IsEnabled && !bl.IsEnabled;
                }, timeoutMs: 4000);

                // Release mezz_config first: mezz finishes while balm stays disabled until balmGate releases
                mezzGate.TrySetResult();
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return File.Exists(Path.Combine(modsDir, "mezz_config-1.20.1-forge-0.7.3.jar"));
                }, timeoutMs: 5000);

                var balmStillBusy = FindControls<Button>(mainVm.PluginModals.ActiveContent!).First(b => ReadButtonText(b) == "Install balm");
                Assert.False(balmStillBusy.IsEnabled);

                balmGate.TrySetResult();
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return File.Exists(Path.Combine(modsDir, "balm-forge-1.20.1-7.3.28.jar"));
                }, timeoutMs: 5000);
            }
            finally
            {
                mezzGate.TrySetResult();
                balmGate.TrySetResult();
                window.Close();
                mainVm.PluginThemeService.Dispose();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            L10n.ApplyDisplay(prevLang);
        }
    }

    [AvaloniaFact]
    public async Task CrashDoctor_LargeModpackWith65ModsAndFabricApi55NestedJars_DoesNotHitJintMemoryLimit()
    {
        var prevLang = L10n.CurrentLanguage;
        L10n.ApplyDisplay("en");
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);
        try
        {
            ModMetaReader.ClearCache();
            using var scope = new TempAppDataScope();
            var bundledDir = ResolveBundledPluginsDir();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();

            var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
            var modalHost = new PluginModalsControl { DataContext = mainVm };
            var window = new Window { Width = 1100, Height = 760, Content = modalHost };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            try
            {
                using var manager = mainVm.PluginsManager;
                manager.TrustConfirmationHandler = req =>
                {
                    req.Completion.TrySetResult(true);
                    return req.Completion.Task;
                };
                manager.SeedBundledPlugins(bundledDir);
                manager.ReloadPlugins();
                Assert.True(await manager.SetPluginEnabledAsync("crash-doctor", true));

                var inst = await instances.CreateInstanceAsync("HeavyFabricPack", "26.2", "Fabric", "0.16.10");
                Assert.NotNull(inst);
                var modsDir = Path.Combine(inst!.Path, "mods");
                Directory.CreateDirectory(modsDir);

                // 1. Build a Fabric API jar containing 55 nested JiJ jars with non-trivial payload bytes
                var fabricApiPath = Path.Combine(modsDir, "fabric-api-0.120.0+26.2.jar");
                var paddingBytes = new byte[48 * 1024];
                new Random(42).NextBytes(paddingBytes);
                await using (var fs = new FileStream(fabricApiPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    var declaredJars = new List<object>();
                    for (int i = 0; i < 55; i++)
                    {
                        var subId = $"fabric-module-v{i}";
                        var nestedRel = $"META-INF/jars/{subId}-1.0.{i}.jar";
                        declaredJars.Add(new { file = nestedRel });

                        using var innerMs = new MemoryStream();
                        using (var innerZip = new ZipArchive(innerMs, ZipArchiveMode.Create, leaveOpen: true))
                        {
                            var metaEntry = innerZip.CreateEntry("fabric.mod.json");
                            await using (var w = new StreamWriter(metaEntry.Open(), Encoding.UTF8))
                                await w.WriteAsync(JsonSerializer.Serialize(new { id = subId, version = $"1.0.{i}+26.2" }));

                            var binEntry = innerZip.CreateEntry("assets/pad.bin", CompressionLevel.NoCompression);
                            await using var bs = binEntry.Open();
                            await bs.WriteAsync(paddingBytes);
                        }

                        var nestedEntry = zip.CreateEntry(nestedRel, CompressionLevel.NoCompression);
                        await using var outStream = nestedEntry.Open();
                        await outStream.WriteAsync(innerMs.ToArray());
                    }

                    var rootEntry = zip.CreateEntry("fabric.mod.json");
                    await using var rw = new StreamWriter(rootEntry.Open(), Encoding.UTF8);
                    await rw.WriteAsync(JsonSerializer.Serialize(new
                    {
                        id = "fabric-api",
                        name = "Fabric API",
                        version = "0.120.0+26.2",
                        depends = new Dictionary<string, string> { ["minecraft"] = "~26.2" },
                        jars = declaredJars
                    }));
                }

                // 2. Add 62 regular Fabric mods
                for (int i = 0; i < 62; i++)
                {
                    await CreateVersionedJarAsync(
                        modsDir,
                        $"sample-mod-{i:D2}.jar",
                        $"samplemod{i:D2}",
                        $"Sample Mod {i:D2}",
                        $"1.0.{i}+mc26.2",
                        "~26.2",
                        requiredDepId: $"fabric-module-v{i % 55}");
                }

                // 3. Add Sodium breaking both Iris and Better Block Entities
                await using (var fs = new FileStream(Path.Combine(modsDir, "sodium-fabric-0.9.4+mc26.2.jar"), FileMode.Create, FileAccess.Write, FileShare.None))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    var entry = zip.CreateEntry("fabric.mod.json");
                    await using var w = new StreamWriter(entry.Open(), Encoding.UTF8);
                    await w.WriteAsync("""
                        {
                          "id": "sodium",
                          "name": "Sodium",
                          "version": "0.9.4+mc26.2",
                          "depends": { "minecraft": "~26.2" },
                          "breaks": {
                            "iris": "<=1.11.4",
                            "betterblockentities": "<=1.3.9"
                          }
                        }
                        """);
                }
                await CreateVersionedJarAsync(modsDir, "iris-fabric-1.11.4+mc26.2.jar", "iris", "Iris", "1.11.4+mc26.2", "~26.2");
                await CreateVersionedJarAsync(modsDir, "betterblockentities-1.3.9+mc26.2.jar", "betterblockentities", "Better Block Entities", "1.3.9+mc26.2", "~26.2");

                Directory.CreateDirectory(Path.Combine(inst.Path, "logs"));
                await File.WriteAllTextAsync(
                    Path.Combine(inst.Path, "logs", "latest.log"),
                    "[main/ERROR]: Incompatible mods found! net.fabricmc.loader.impl.FormattedException: Mod 'Sodium' (sodium) 0.9.4+mc26.2 conflicts with iris <=1.11.4 and betterblockentities <=1.3.9",
                    TestContext.Current.CancellationToken);

                await manager.InvokeGameExitedAsync(inst, 1);
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return mainVm.PluginModals.IsOpen && mainVm.PluginModals.ActiveContent != null &&
                           FindControls<Button>(mainVm.PluginModals.ActiveContent!).Any(b => ReadButtonText(b) == "Disable Iris") &&
                           FindControls<Button>(mainVm.PluginModals.ActiveContent!).Any(b => ReadButtonText(b) == "Disable Better Block Entities");
                }, timeoutMs: 12000);

                var pluginInfo = manager.Plugins.Single(p => p.Id == "crash-doctor");
                Assert.Equal(PluginLoadStatus.Loaded, pluginInfo.Status);
                Assert.True(string.IsNullOrEmpty(pluginInfo.LastError), $"Unexpected Crash Doctor error: {pluginInfo.LastError}");
            }
            finally
            {
                window.Close();
                mainVm.PluginThemeService.Dispose();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            L10n.ApplyDisplay(prevLang);
        }
    }

    private static byte[] BuildJarBytes(string modId, string name, string version, string mcRange)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("fabric.mod.json");
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            var json = JsonSerializer.Serialize(new
            {
                id = modId,
                name,
                version,
                depends = new Dictionary<string, string> { ["minecraft"] = mcRange }
            });
            writer.Write(json);
        }
        return ms.ToArray();
    }

    private static async Task<string> CreateVersionedJarAsync(
        string modsDir,
        string fileName,
        string modId,
        string name,
        string version,
        string mcRange,
        bool forge = false,
        string? requiredDepId = null,
        string requiredDepRange = "[1.0,)")
    {
        Directory.CreateDirectory(modsDir);
        var fullPath = Path.Combine(modsDir, fileName);
        await using var fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        if (forge)
        {
            var depSection = string.IsNullOrWhiteSpace(requiredDepId)
                ? string.Empty
                : $"""

                [[dependencies.{modId}]]
                modId="{requiredDepId}"
                mandatory=true
                versionRange="{requiredDepRange}"
                """;
            var entry = zip.CreateEntry("META-INF/mods.toml");
            await using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            await writer.WriteAsync($"""
                [[mods]]
                modId="{modId}"
                displayName="{name}"
                version="{version}"

                [[dependencies.{modId}]]
                modId="minecraft"
                mandatory=true
                versionRange="[{mcRange}]"{depSection}
                """);
        }
        else
        {
            var depends = new Dictionary<string, string> { ["minecraft"] = mcRange };
            if (!string.IsNullOrWhiteSpace(requiredDepId))
                depends[requiredDepId] = "*";
            var entry = zip.CreateEntry("fabric.mod.json");
            await using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            await writer.WriteAsync(JsonSerializer.Serialize(new { id = modId, name, version, depends }));
        }

        return fullPath;
    }

    private sealed class BundledMockCatalogHttpClient : ICatalogHttpClient
    {
        private readonly Dictionary<string, (string ProjectId, string ModId, string Title, string FileName, string Url, string Ver, string Sha512)> _byHash = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (string ProjectId, string ModId, string Title, string FileName, string Url, string Ver, string Sha512)> _byProj = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (string ProjectId, string ModId, string Title)> _searchHits = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, byte[]> _downloads = new(StringComparer.OrdinalIgnoreCase);

        public string TargetGameVersion { get; set; } = "1.21.1";
        public string TargetLoader { get; set; } = "fabric";
        public Func<string, CancellationToken, Task>? BeforeDownloadAsync { get; set; }

        public void MapDownload(string url, byte[] bytes) => _downloads[url] = bytes;

        public void MapProject(string projectId, string modId, string title, string fileName, string url, string version, string sha512, string? existingJarPath)
        {
            var entry = (projectId, modId, title, fileName, url, version, sha512);
            _byProj[projectId] = entry;
            _searchHits[modId] = (projectId, modId, title);
            if (!string.IsNullOrWhiteSpace(existingJarPath) && File.Exists(existingJarPath))
            {
                var sha = Convert.ToHexStringLower(SHA512.HashData(File.ReadAllBytes(existingJarPath)));
                _byHash[sha] = entry;
            }
        }

        public void MapUnresolvableProject(string projectId, string modId, string title, string existingJarPath)
        {
            _searchHits[modId] = (projectId, modId, title);
            if (File.Exists(existingJarPath))
            {
                var sha = Convert.ToHexStringLower(SHA512.HashData(File.ReadAllBytes(existingJarPath)));
                _byHash[sha] = (projectId, modId, title, "", "", "", "");
            }
        }

        public Task<(int StatusCode, string Body)> SendAsync(HttpMethod method, string url, string? jsonBody = null, IReadOnlyDictionary<string, string>? headers = null, CancellationToken ct = default)
        {
            if (method == HttpMethod.Post && url == "https://api.modrinth.com/v2/version_files" && jsonBody != null)
            {
                var res = new Dictionary<string, object>();
                foreach (var kv in _byHash)
                {
                    if (jsonBody.Contains(kv.Key, StringComparison.OrdinalIgnoreCase))
                        res[kv.Key] = new { id = "v1", project_id = kv.Value.ProjectId, version_number = "1.0.0" };
                }
                return Task.FromResult((200, JsonSerializer.Serialize(res)));
            }

            if (method == HttpMethod.Get && url.StartsWith("https://api.modrinth.com/v2/projects?ids="))
            {
                var list = _searchHits.Values.Select(v => new { id = v.ProjectId, slug = v.ModId, title = v.Title }).ToList();
                return Task.FromResult((200, JsonSerializer.Serialize(list)));
            }

            if (method == HttpMethod.Get && url.StartsWith("https://api.modrinth.com/v2/search?"))
            {
                var hits = _searchHits.Values
                    .Where(v => url.Contains(Uri.EscapeDataString(v.ModId), StringComparison.OrdinalIgnoreCase) ||
                                url.Contains(Uri.EscapeDataString(v.ModId.Replace('_', ' ')), StringComparison.OrdinalIgnoreCase))
                    .Select(v => new { project_id = v.ProjectId, slug = v.ModId.Replace("_", ""), title = v.Title })
                    .ToList();
                return Task.FromResult((200, JsonSerializer.Serialize(new { hits })));
            }

            if (method == HttpMethod.Get && url.StartsWith("https://api.modrinth.com/v2/project/") && url.Contains("/version"))
            {
                var seg = url["https://api.modrinth.com/v2/project/".Length..].Split('/')[0];
                if (_byProj.TryGetValue(Uri.UnescapeDataString(seg), out var p) && !string.IsNullOrEmpty(p.Url))
                {
                    return Task.FromResult((200, JsonSerializer.Serialize(new[]
                    {
                        new
                        {
                            id = "v2",
                            version_number = p.Ver,
                            version_type = "release",
                            game_versions = new[] { TargetGameVersion },
                            loaders = new[] { TargetLoader },
                            files = new[]
                            {
                                new { primary = true, filename = p.FileName, url = p.Url, size = _downloads[p.Url].Length, hashes = new { sha512 = p.Sha512 } }
                            }
                        }
                    })));
                }
                return Task.FromResult((200, "[]"));
            }

            return Task.FromResult((404, "{}"));
        }

        public async Task DownloadToStreamAsync(string url, Stream destination, IProgress<double>? progress = null, CancellationToken ct = default)
        {
            if (BeforeDownloadAsync != null)
                await BeforeDownloadAsync(url, ct);
            if (!_downloads.TryGetValue(url, out var bytes))
                throw new HttpRequestException($"Mock URL missing: {url}");
            progress?.Report(0.5);
            await destination.WriteAsync(bytes, ct);
            progress?.Report(1.0);
        }
    }
}

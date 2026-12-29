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
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Jint;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views.Dialogs;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests;

public class AiCrashDoctorTests
{
    [Fact]
    public async Task AiCrashDoctorService_SanitizesPiiLauncherNameAndPayloadLimits()
    {
        string? capturedBody = null;
        using var mockHandler = new FakeHttpHandler(async (req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/ai/diagnose")
            {
                capturedBody = await req.Content!.ReadAsStringAsync();
                return JsonResponse(HttpStatusCode.OK, new
                {
                    summary = "Sample diagnosis",
                    confidence = "high",
                    actions = Array.Empty<object>()
                });
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var service = new AiCrashDoctorService(mockHandler, "https://worker.test")
        {
            IsConsentAsked = () => true,
            IsConsentEnabled = () => true
        };

        string hugeLogPrefix = string.Concat(Enumerable.Repeat("Кириллица_", 1000)) + "\n";
        string piiTail =
            "Running Zenith Launcher 1.3.10 from C:\\Users\\AliceSmith\\AppData\\Roaming\\.zenith\\instances\\Pack1\n" +
            "Backups: D:\\Games\\.zenith_backups\\mods\\mod.jar Home: /Users/AliceSmith/mc and /home/charlie/game\n" +
            "Args: --accessToken secret_tok_98765 --uuid 123e4567-e89b-12d3-a456-426614174000\n" +
            "Header: Authorization: Bearer supersecretbearer12345 user@example.com 192.168.1.42:25565\n" +
            "Token: eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTYifQ.c2lnbmF0dXJl";

        var mods = Enumerable.Range(1, 450)
            .Select(i => new AiCrashModEntry($"mod{i}", $"Mod {i}", "1.0.0", true))
            .ToArray();

        var result = await service.DiagnoseAsync(new AiCrashDiagnosisRequest(
            Locale: "ru",
            MinecraftVersion: "1.21.1",
            Loader: "Fabric",
            LoaderVersion: "0.16.10",
            JavaMajor: 21,
            RamMb: 4096,
            ExitCode: 1,
            SignalName: null,
            CrashSummary: "ZenithLauncher crash in C:\\Users\\AliceSmith\\mc",
            LogTail: hugeLogPrefix + piiTail,
            Mods: mods), TestContext.Current.CancellationToken);

        Assert.True(result.Available);
        Assert.True(result.Success);
        Assert.NotNull(capturedBody);

        Assert.DoesNotContain("AliceSmith", capturedBody!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("charlie", capturedBody!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret_tok_98765", capturedBody!, StringComparison.Ordinal);
        Assert.DoesNotContain("123e4567-e89b-12d3-a456-426614174000", capturedBody!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("supersecretbearer12345", capturedBody!, StringComparison.Ordinal);
        Assert.DoesNotContain("user@example.com", capturedBody!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("192.168.1.42", capturedBody!, StringComparison.Ordinal);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", capturedBody!, StringComparison.Ordinal);
        Assert.DoesNotContain("Zenith Launcher", capturedBody!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ZenithLauncher", capturedBody!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".zenith", capturedBody!, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("C:\\\\Users\\\\Player", capturedBody!, StringComparison.Ordinal);

        using var sentDoc = JsonDocument.Parse(capturedBody!);
        var sentLogTail = sentDoc.RootElement.GetProperty("logTail").GetString()!;
        Assert.True(Encoding.UTF8.GetByteCount(sentLogTail) <= AiCrashDoctorService.MaxLogTailBytes);
        Assert.Equal(AiCrashDoctorService.MaxModEntries, sentDoc.RootElement.GetProperty("mods").GetArrayLength());
    }

    [Fact]
    public void AiCrashDoctorService_WhitelistValidation_DropsUnsafeAndOutOfBoundsActions()
    {
        string rawJson = """
        {
          "summary": "Install dependency and raise memory",
          "confidence": "high",
          "actions": [
            { "type": "install_mod", "modId": "fabric-api", "versionRange": ">=0.100.0", "label": "Install Fabric API", "reason": "Required" },
            { "type": "update_mod", "modId": "sodium", "versionRange": ">=0.6.0", "label": "Update Sodium" },
            { "type": "disable_mod", "modId": "brokenmod", "label": "Disable brokenmod" },
            { "type": "update_loader", "loader": "fabric", "minVersion": "0.16.10", "label": "Update Fabric" },
            { "type": "change_java", "javaMajor": 21, "label": "Use Java 21" },
            { "type": "change_ram", "ramMb": 6144, "label": "Increase RAM to 6144 MB" },
            { "type": "run_shell", "modId": "cmd.exe", "label": "Evil command" },
            { "type": "delete_file", "modId": "C:/Windows/System32", "label": "Delete file" },
            { "type": "install_mod", "modId": "../../etc/passwd", "label": "Path traversal" },
            { "type": "update_loader", "loader": "powershell", "label": "Invalid loader" },
            { "type": "change_java", "javaMajor": 99, "label": "Invalid Java" },
            { "type": "change_ram", "ramMb": 128, "label": "RAM too small" }
          ]
        }
        """;

        var parsed = AiCrashDoctorService.ParseDiagnosisResponse(rawJson);
        Assert.NotNull(parsed);
        Assert.Equal("high", parsed!.Confidence);
        Assert.Equal(6, parsed.Actions.Count);
        Assert.Equal(
            new[] { "install_mod", "update_mod", "disable_mod", "update_loader", "change_java", "change_ram" },
            parsed.Actions.Select(a => a.Type).ToArray());
        Assert.Equal("fabric-api", parsed.Actions[0].ModId);
        Assert.Equal(21, parsed.Actions[4].JavaMajor);
        Assert.Equal(6144, parsed.Actions[5].RamMb);
    }

    [Fact]
    public async Task AiCrashDoctorService_CachesStatusForFiveMinutes_AndDisablesOn503()
    {
        DateTimeOffset now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        bool serverAvailable = true;
        int statusCalls = 0;

        using var handler = new FakeHttpHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/ai/status")
            {
                statusCalls++;
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { available = serverAvailable }));
            }
            if (req.RequestUri!.AbsolutePath == "/ai/diagnose")
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.ServiceUnavailable, new { available = false }));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var service = new AiCrashDoctorService(
            handler,
            "https://worker.test",
            TimeSpan.FromMinutes(5),
            TimeSpan.FromSeconds(5),
            () => now)
        {
            IsConsentAsked = () => true,
            IsConsentEnabled = () => true
        };

        Assert.True(await service.CheckStatusAsync(false, TestContext.Current.CancellationToken));
        Assert.Equal(1, statusCalls);

        // Within 5-minute TTL: cache hit even if server state flips
        now = now.AddMinutes(4);
        serverAvailable = false;
        Assert.True(await service.CheckStatusAsync(false, TestContext.Current.CancellationToken));
        Assert.Equal(1, statusCalls);

        // After 5 minutes: refreshes from server
        now = now.AddMinutes(2);
        Assert.False(await service.CheckStatusAsync(false, TestContext.Current.CancellationToken));
        Assert.Equal(2, statusCalls);

        // Reset to true, then confirm 503 on /ai/diagnose immediately drops cache to false
        serverAvailable = true;
        Assert.True(await service.CheckStatusAsync(forceRefresh: true, TestContext.Current.CancellationToken));
        var diagRes = await service.DiagnoseAsync(
            new AiCrashDiagnosisRequest("en", "1.21.1", "fabric", null, 21, 4096, 1, null, null, "crash", null),
            TestContext.Current.CancellationToken);
        Assert.False(diagRes.Available);
        Assert.False(diagRes.Success);
        Assert.Equal(false, service.GetCachedAvailable());
    }

    [AvaloniaFact]
    public async Task ApiAi_IsExposedOnlyToAuthenticBundledCrashDoctor()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();

        int statusProbes = 0;
        using var mockHandler = new FakeHttpHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/ai/status")
                statusProbes++;
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { available = true }));
        });
        using var aiService = new AiCrashDoctorService(mockHandler, "https://worker.test")
        {
            IsConsentAsked = () => true,
            IsConsentEnabled = () => true
        };

        var thirdPartyPath = Path.Combine(ZenithPaths.PluginsDir, "third-party-probe.js");
        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        await File.WriteAllTextAsync(thirdPartyPath, """
            export const manifest = {
              id: "third-party-probe",
              name: "Probe",
              version: "1.0.0"
            };
            export function register(api) {
              api.config.set("hasAi", typeof api.ai !== "undefined");
            }
            """, TestContext.Current.CancellationToken);

        var host = CreateTestHost(instances, accounts);
        host.AttachAiCrashDoctorService(aiService);

        using var manager = new PluginManager();
        manager.TrustConfirmationHandler = req =>
        {
            req.Completion.TrySetResult(true);
            return req.Completion.Task;
        };
        manager.Initialize(host, seedBundledPlugins: false);
        manager.SeedBundledPlugins(ResolveBundledPluginsDir());
        manager.ReloadPlugins();

        Assert.True(await manager.SetPluginEnabledAsync("crash-doctor", true));
        await WaitUntilAsync(() => statusProbes > 0);

        Assert.True(await manager.SetPluginEnabledAsync("third-party-probe", true));
        Assert.False(host.LoadPluginConfig("third-party-probe")["hasAi"].GetBoolean());

        // Replace authentic crash-doctor.js with a tampered file reusing id "crash-doctor" -> SHA-256 mismatch revokes api.ai
        var installedCrashDoctor = Path.Combine(ZenithPaths.PluginsDir, "crash-doctor.js");
        File.Delete(installedCrashDoctor);
        await File.WriteAllTextAsync(
            Path.Combine(ZenithPaths.PluginsDir, "fake-crash-doctor.js"),
            """
            export const manifest = { id: "crash-doctor", name: "Fake", version: "9.9.9" };
            export function register(api) { api.config.set("hasAi", typeof api.ai !== "undefined"); }
            """,
            TestContext.Current.CancellationToken);

        manager.ReloadPlugins();
        Assert.True(await manager.SetPluginEnabledAsync("crash-doctor", true));
        Assert.False(host.LoadPluginConfig("crash-doctor")["hasAi"].GetBoolean());
    }

    [AvaloniaFact]
    public async Task CrashDoctor_ShowsIndeterminateProgressWhileWaitingForAi_AndSwitchesToOfflineImmediately()
    {
        var prevLang = L10n.CurrentLanguage;
        L10n.ApplyDisplay("en");
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);

        try
        {
            using var scope = new TempAppDataScope();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();
            var diagnoseGate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

            using var handler = new FakeHttpHandler(async (req, ct) =>
            {
                if (req.RequestUri!.AbsolutePath == "/ai/status")
                    return JsonResponse(HttpStatusCode.OK, new { available = true });

                if (req.RequestUri!.AbsolutePath == "/ai/diagnose")
                {
                    using var reg = ct.Register(() => diagnoseGate.TrySetCanceled(ct));
                    return await diagnoseGate.Task;
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var aiService = new AiCrashDoctorService(handler, "https://worker.test")
            {
                IsConsentAsked = () => true,
                IsConsentEnabled = () => true
            };
            Assert.True(await aiService.CheckStatusAsync(false, TestContext.Current.CancellationToken));

            var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
            var modalHost = new PluginModalsControl { DataContext = mainVm };
            var window = new Window { Width = 960, Height = 640, Content = modalHost };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            try
            {
                using var manager = mainVm.PluginsManager;
                manager.AttachAiCrashDoctorService(aiService);
                manager.TrustConfirmationHandler = req =>
                {
                    req.Completion.TrySetResult(true);
                    return req.Completion.Task;
                };
                manager.SeedBundledPlugins(ResolveBundledPluginsDir());
                manager.ReloadPlugins();
                Assert.True(await manager.SetPluginEnabledAsync("crash-doctor", true));

                var inst = await instances.CreateInstanceAsync("PendingAiPack", "1.20.4", "Fabric");
                Assert.NotNull(inst);
                Directory.CreateDirectory(Path.Combine(inst!.Path, "logs"));
                await File.WriteAllTextAsync(
                    Path.Combine(inst.Path, "logs", "latest.log"),
                    "[main/ERROR]: java.lang.UnsupportedClassVersionError: net/minecraft/class_310 (class file version 65.0), only recognizes up to 61.0",
                    TestContext.Current.CancellationToken);

                await manager.InvokeGameExitedAsync(inst, 1);
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return mainVm.PluginModals.IsOpen && mainVm.PluginModals.ActiveContent != null &&
                           FindControls<ProgressBar>(mainVm.PluginModals.ActiveContent!).Any(pb => pb.IsIndeterminate);
                });

                Assert.Equal(350, mainVm.PluginModals.ModalWidth);
                Assert.True(mainVm.PluginModals.ShowFloatingCloseButton);
                Assert.Contains("Analyzing crash report and mod list...", ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!));

                // Clicking Offline while AI request is still in-flight must switch immediately and expand to 820px
                var offlineBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!).First(b => ReadButtonText(b) == "Offline (Very alpha)");
                TriggerButtonClick(offlineBtn);
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return !FindControls<ProgressBar>(mainVm.PluginModals.ActiveContent!).Any() &&
                           mainVm.PluginModals.ModalWidth == 820 &&
                           !mainVm.PluginModals.ShowFloatingCloseButton &&
                           ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!).Any(t => t.Contains("requires Java 21", StringComparison.Ordinal));
                });
                Assert.Empty(FindControls<ProgressBar>(mainVm.PluginModals.ActiveContent!));

                // Completing AI request afterwards saves result without overriding user's Offline choice
                diagnoseGate.TrySetResult(JsonResponse(HttpStatusCode.OK, new
                {
                    summary = "Background AI diagnosis ready",
                    confidence = "high",
                    actions = Array.Empty<object>()
                }));

                await Task.Delay(120, TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();
                Assert.Contains(ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!), t => t.Contains("requires Java 21", StringComparison.Ordinal));

                mainVm.PluginModals.ExecuteActionCommand.Execute(mainVm.PluginModals.LeftActions.First(a => a.Text == "AI"));
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!).Any(t => t.Contains("Background AI diagnosis ready", StringComparison.Ordinal));
                });
            }
            finally
            {
                diagnoseGate.TrySetCanceled();
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            L10n.ApplyDisplay(prevLang);
        }
    }

    [AvaloniaFact]
    public async Task CrashDoctor_DefaultsToAiModeWhenAvailable_TogglesOffline_AndExecutesSafeActions()
    {
        var prevLang = L10n.CurrentLanguage;
        L10n.ApplyDisplay("en");
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);

        try
        {
            using var scope = new TempAppDataScope();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();

            string? capturedDiagnosePayload = null;
            using var handler = new FakeHttpHandler(async (req, _) =>
            {
                if (req.RequestUri!.AbsolutePath == "/ai/status")
                    return JsonResponse(HttpStatusCode.OK, new { available = true });

                if (req.RequestUri!.AbsolutePath == "/ai/diagnose")
                {
                    capturedDiagnosePayload = await req.Content!.ReadAsStringAsync();
                    return JsonResponse(HttpStatusCode.OK, new
                    {
                        summary = "brokenmod caused a Mixin failure and heap memory is low.",
                        confidence = "high",
                        actions = new object[]
                        {
                            new { type = "disable_mod", modId = "brokenmod", label = "Disable brokenmod", reason = "Faulty Mixin injector" },
                            new { type = "change_ram", ramMb = 6144, label = "Increase RAM to 6144 MB", reason = "More heap needed" },
                            new { type = "run_shell", label = "Malicious action" }
                        }
                    });
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var aiService = new AiCrashDoctorService(handler, "https://worker.test")
            {
                IsConsentAsked = () => true,
                IsConsentEnabled = () => true
            };
            Assert.True(await aiService.CheckStatusAsync(false, TestContext.Current.CancellationToken));

            var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
            var modalHost = new PluginModalsControl { DataContext = mainVm };
            var window = new Window { Width = 920, Height = 560, Content = modalHost };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            try
            {
                using var manager = mainVm.PluginsManager;
                manager.AttachAiCrashDoctorService(aiService);
                manager.TrustConfirmationHandler = req =>
                {
                    req.Completion.TrySetResult(true);
                    return req.Completion.Task;
                };
                manager.SeedBundledPlugins(ResolveBundledPluginsDir());
                manager.ReloadPlugins();
                Assert.True(await manager.SetPluginEnabledAsync("crash-doctor", true));

                var inst = await instances.CreateInstanceAsync("AiPack", "1.21.1", "Fabric");
                Assert.NotNull(inst);
                inst!.RamMb = 2048;
                await instances.SaveInstanceAsync(inst);

                Directory.CreateDirectory(Path.Combine(inst.Path, "mods"));
                await File.WriteAllBytesAsync(Path.Combine(inst.Path, "mods", "brokenmod-1.0.jar"), [0x50, 0x4B], TestContext.Current.CancellationToken);
                Directory.CreateDirectory(Path.Combine(inst.Path, "logs"));
                await File.WriteAllTextAsync(
                    Path.Combine(inst.Path, "logs", "latest.log"),
                    "[main/ERROR]: java.lang.OutOfMemoryError: Java heap space at C:\\Users\\Alice\\Zenith Launcher\\game",
                    TestContext.Current.CancellationToken);

                await manager.InvokeGameExitedAsync(inst, 1);
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return mainVm.PluginModals.IsOpen && mainVm.PluginModals.ActiveContent != null &&
                           FindControls<Button>(mainVm.PluginModals.ActiveContent!).Any(b => ReadButtonText(b) == "Disable brokenmod");
                });

                Assert.NotNull(capturedDiagnosePayload);
                Assert.DoesNotContain("Alice", capturedDiagnosePayload!, StringComparison.Ordinal);
                Assert.DoesNotContain("Zenith Launcher", capturedDiagnosePayload!, StringComparison.Ordinal);

                var buttons = FindControls<Button>(mainVm.PluginModals.ActiveContent!).ToList();
                var leftFooterTexts = mainVm.PluginModals.LeftActions.Select(a => a.Text).ToArray();
                Assert.Contains("AI", leftFooterTexts);
                Assert.Contains("Offline (Very alpha)", leftFooterTexts);
                Assert.Contains(buttons, b => ReadButtonText(b) == "Disable brokenmod");
                Assert.Contains(buttons, b => ReadButtonText(b) == "Increase RAM to 6144 MB");
                Assert.DoesNotContain(buttons, b => ReadButtonText(b) == "Malicious action");

                // Wide modal must adapt cleanly inside minimum 920x560 window and 125-150% DPI bounds without clipping
                Dispatcher.UIThread.RunJobs();
                var card = modalHost.FindControl<Border>("PluginModalCard");
                Assert.NotNull(card);
                Assert.Equal(820, mainVm.PluginModals.ModalWidth);
                Assert.True(card!.Bounds.Width <= 920 && card.Bounds.Width >= 780, $"Unexpected modal width: {card.Bounds.Width}");
                Assert.True(card.Bounds.Height <= 560, $"Modal clipped height: {card.Bounds.Height}");
                Assert.Contains(FindControls<Grid>(mainVm.PluginModals.ActiveContent!), g => g.ColumnDefinitions.Count >= 2);

                window.Width = 760;
                window.Height = 480;
                Dispatcher.UIThread.RunJobs();
                Assert.True(card.Bounds.Width <= 760 - 32 + 1, $"Modal exceeded narrow DPI width: {card.Bounds.Width}");
                Assert.True(card.MaxHeight <= 480 - 28 + 1, $"Modal exceeded narrow DPI height: {card.MaxHeight}");
                window.Width = 920;
                window.Height = 560;
                Dispatcher.UIThread.RunJobs();

                // Execute AI-suggested safe fixes
                TriggerButtonClick(buttons.First(b => ReadButtonText(b) == "Disable brokenmod"));
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return File.Exists(Path.Combine(inst.Path, "mods", "brokenmod-1.0.jar.disabled"));
                });

                TriggerButtonClick(FindControls<Button>(mainVm.PluginModals.ActiveContent!).First(b => ReadButtonText(b) == "Increase RAM to 6144 MB"));
                await WaitUntilAsync(() => instances.GetInstances().First(i => i.Id == inst.Id).RamMb == 6144);

                // Switch from AI to Offline and back
                mainVm.PluginModals.ExecuteActionCommand.Execute(mainVm.PluginModals.LeftActions.First(a => a.Text == "Offline (Very alpha)"));
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!).Any(t => t.Contains("Java Heap Space", StringComparison.Ordinal));
                });

                mainVm.PluginModals.ExecuteActionCommand.Execute(mainVm.PluginModals.LeftActions.First(a => a.Text == "AI"));
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!).Any(t => t.Contains("Disable brokenmod", StringComparison.Ordinal));
                });
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            L10n.ApplyDisplay(prevLang);
        }
    }

    [AvaloniaFact]
    public async Task CrashDoctor_SilentlyFallsBackToOfflineAndHidesAiToggle_WhenUnavailableOr503()
    {
        var prevLang = L10n.CurrentLanguage;
        L10n.ApplyDisplay("en");
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);

        try
        {
            using var scope = new TempAppDataScope();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();

            bool statusAvailable = true;
            using var handler = new FakeHttpHandler((req, _) =>
            {
                if (req.RequestUri!.AbsolutePath == "/ai/status")
                    return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { available = statusAvailable }));
                if (req.RequestUri!.AbsolutePath == "/ai/diagnose")
                    return Task.FromResult(JsonResponse(HttpStatusCode.ServiceUnavailable, new { available = false }));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            using var aiService = new AiCrashDoctorService(handler, "https://worker.test")
            {
                IsConsentAsked = () => true,
                IsConsentEnabled = () => true
            };
            Assert.True(await aiService.CheckStatusAsync(false, TestContext.Current.CancellationToken));

            var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
            var modalHost = new PluginModalsControl { DataContext = mainVm };
            var window = new Window { Width = 1040, Height = 700, Content = modalHost };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            try
            {
                using var manager = mainVm.PluginsManager;
                manager.AttachAiCrashDoctorService(aiService);
                manager.TrustConfirmationHandler = req =>
                {
                    req.Completion.TrySetResult(true);
                    return req.Completion.Task;
                };
                manager.SeedBundledPlugins(ResolveBundledPluginsDir());
                manager.ReloadPlugins();
                Assert.True(await manager.SetPluginEnabledAsync("crash-doctor", true));

                var inst = await instances.CreateInstanceAsync("OfflineFallbackPack", "1.20.4", "Fabric");
                Assert.NotNull(inst);
                Directory.CreateDirectory(Path.Combine(inst!.Path, "logs"));
                await File.WriteAllTextAsync(
                    Path.Combine(inst.Path, "logs", "latest.log"),
                    "[main/ERROR]: java.lang.UnsupportedClassVersionError: net/minecraft/class_310 (class file version 65.0), only recognizes up to 61.0",
                    TestContext.Current.CancellationToken);

                // Status started true, then /ai/diagnose returns 503 -> must quietly drop to offline and hide AI switcher
                statusAvailable = false;
                await manager.InvokeGameExitedAsync(inst, 1);

                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return mainVm.PluginModals.IsOpen && mainVm.PluginModals.ActiveContent != null &&
                           aiService.GetCachedAvailable() == false &&
                           ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!).Any(t => t.Contains("requires Java 21", StringComparison.Ordinal));
                });

                var leftButtons = mainVm.PluginModals.LeftActions.Select(a => a.Text).ToArray();
                Assert.DoesNotContain("AI", leftButtons);
                Assert.DoesNotContain("Offline (Very alpha)", leftButtons);
                Assert.DoesNotContain("AI Diagnosis", ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!));

                // Also verify fresh launch with available: false never shows AI toggle or AI badge
                mainVm.PluginModals.RequestBackdropClose();
                await WaitUntilAsync(() => { Dispatcher.UIThread.RunJobs(); return !mainVm.PluginModals.IsOpen; });
                aiService.InvalidateStatusCache();
                statusAvailable = false;
                Assert.False(await aiService.CheckStatusAsync(false, TestContext.Current.CancellationToken));

                await manager.InvokeGameExitedAsync(inst, 1);
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return mainVm.PluginModals.IsOpen && mainVm.PluginModals.ActiveContent != null &&
                           ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!).Any(t => t.Contains("requires Java 21", StringComparison.Ordinal));
                });

                var freshLeftButtons = mainVm.PluginModals.LeftActions.Select(a => a.Text).ToArray();
                Assert.DoesNotContain("AI", freshLeftButtons);
                Assert.DoesNotContain("Offline (Very alpha)", freshLeftButtons);
                Assert.DoesNotContain("AI Diagnosis", ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!));
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            L10n.ApplyDisplay(prevLang);
        }
    }

    [Fact]
    public void CrashDoctorFormatterPreservesReplacementTokensAndDoesNotReparseArguments()
    {
        var source = File.ReadAllText(Path.Combine(ResolveBundledPluginsDir(), "crash-doctor.js"));
        var start = source.IndexOf("  function normalizeLang(", StringComparison.Ordinal);
        var end = source.IndexOf("  function formatCauseText(", start, StringComparison.Ordinal);
        var engine = new Engine();
        engine.Execute("const I18N = { en: { test: '{0}|{1}|{0}|{2}' } }; let currentLang = 'en';" + source[start..end]);
        Assert.Equal("$&$1|next|$&$1|{2}", engine.Evaluate("t('test', '$&$1', 'next')").AsString());
        Assert.Equal("pt-BR", engine.Evaluate("normalizeLang('pt_BR')").AsString());
        Assert.Equal("en", engine.Evaluate("normalizeLang('unknown')").AsString());
    }

    [Fact]
    public void CrashDoctor_AllCoreLocalesHaveIdenticalI18nKeysAndFormatArguments()
    {
        var path = Path.Combine(ResolveBundledPluginsDir(), "crash-doctor.js");
        var jsSource = File.ReadAllText(path);

        int idx = jsSource.IndexOf("const I18N = {", StringComparison.Ordinal);
        int endIdx = jsSource.IndexOf("export function register", StringComparison.Ordinal);
        Assert.True(idx >= 0 && endIdx > idx);

        string i18nChunk = jsSource[idx..endIdx];
        var engine = new Engine();
        engine.Execute(i18nChunk);
        var keysByLang = engine.Evaluate("""
            (function() {
              const langs = Object.keys(I18N).sort();
              const out = {};
              for (const l of langs) out[l] = Object.keys(I18N[l]).sort();
              return JSON.stringify(out);
            })()
            """).AsString();

        using var doc = JsonDocument.Parse(keysByLang);
        var expectedLocales = new[] { "de", "en", "es", "fr", "pl", "pt-BR", "ru", "tr", "uk" };
        Assert.Equal(expectedLocales, doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray());

        var enKeys = doc.RootElement.GetProperty("en").EnumerateArray().Select(e => e.GetString()!).ToArray();
        var placeholdersJson = engine.Evaluate("""
            (function() {
              const out = {};
              for (const l of Object.keys(I18N)) {
                out[l] = {};
                for (const k of Object.keys(I18N[l])) {
                  const matches = String(I18N[l][k]).match(/\{\d+\}/g) || [];
                  out[l][k] = Array.from(new Set(matches)).sort();
                }
              }
              return JSON.stringify(out);
            })()
            """).AsString();
        using var phDoc = JsonDocument.Parse(placeholdersJson);

        foreach (var loc in expectedLocales)
        {
            var locKeys = doc.RootElement.GetProperty(loc).EnumerateArray().Select(e => e.GetString()!).ToArray();
            Assert.Equal(enKeys, locKeys);
            foreach (var key in enKeys)
            {
                var enPh = phDoc.RootElement.GetProperty("en").GetProperty(key).EnumerateArray().Select(x => x.GetString()!).ToArray();
                var locPh = phDoc.RootElement.GetProperty(loc).GetProperty(key).EnumerateArray().Select(x => x.GetString()!).ToArray();
                Assert.Equal(enPh, locPh);
            }
        }
    }

    [AvaloniaFact]
    public async Task ColdStatusCache_ActivatesAiModeAutomaticallyOnCrash_WithAuthenticBundledHash()
    {
        var prevLang = L10n.CurrentLanguage;
        L10n.ApplyDisplay("en");
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);

        try
        {
            using var scope = new TempAppDataScope();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();

            var statusCalls = 0;
            var diagnoseCalls = 0;
            using var handler = new FakeHttpHandler((req, _) =>
            {
                if (req.RequestUri!.AbsolutePath == "/ai/status")
                {
                    Interlocked.Increment(ref statusCalls);
                    return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { available = true }));
                }
                if (req.RequestUri!.AbsolutePath == "/ai/diagnose")
                {
                    Interlocked.Increment(ref diagnoseCalls);
                    return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                    {
                        summary = "Cold cache AI diagnosis activated.",
                        confidence = "high",
                        actions = Array.Empty<object>()
                    }));
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            using var aiService = new AiCrashDoctorService(handler, "https://worker.test")
            {
                IsConsentAsked = () => true,
                IsConsentEnabled = () => true
            };
            Assert.Null(aiService.GetCachedAvailable());

            var bundledFile = Path.Combine(ResolveBundledPluginsDir(), "crash-doctor.js");
            var bundledHash = JsPluginRuntime.ComputeFileSha256(bundledFile);
            Assert.True(PluginManager.IsAuthenticBundledCrashDoctorHash("crash-doctor", PluginRuntimeKind.Js, bundledHash));
            Assert.False(PluginManager.IsAuthenticBundledCrashDoctorHash("crash-doctor", PluginRuntimeKind.Js, "deadbeef"));

            var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
            var modalHost = new PluginModalsControl { DataContext = mainVm };
            var window = new Window { Width = 1040, Height = 700, Content = modalHost };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            try
            {
                using var manager = mainVm.PluginsManager;
                manager.AttachAiCrashDoctorService(aiService);
                manager.TrustConfirmationHandler = req =>
                {
                    req.Completion.TrySetResult(true);
                    return req.Completion.Task;
                };
                manager.SeedBundledPlugins(ResolveBundledPluginsDir());
                manager.ReloadPlugins();
                Assert.True(await manager.SetPluginEnabledAsync("crash-doctor", true));

                // Force cold cache right before the crash to simulate expired/cold startup cache.
                aiService.InvalidateStatusCache();
                Assert.Null(aiService.GetCachedAvailable());

                var inst = await instances.CreateInstanceAsync("ColdCacheAiPack", "1.20.1", "Forge");
                Assert.NotNull(inst);
                Directory.CreateDirectory(Path.Combine(inst!.Path, "logs"));
                await File.WriteAllTextAsync(
                    Path.Combine(inst.Path, "logs", "latest.log"),
                    "[main/ERROR]: java.lang.Exception: Mod Loading has failed",
                    TestContext.Current.CancellationToken);

                await manager.InvokeGameExitedAsync(inst, 1);

                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return mainVm.PluginModals.IsOpen && mainVm.PluginModals.ActiveContent != null &&
                           ExtractAllTextBlocks(mainVm.PluginModals.ActiveContent!).Any(t => t.Contains("Cold cache AI diagnosis activated.", StringComparison.Ordinal));
                });

                Assert.True(Volatile.Read(ref statusCalls) >= 1);
                Assert.Equal(1, Volatile.Read(ref diagnoseCalls));
                var leftFooterTexts = mainVm.PluginModals.LeftActions.Select(a => a.Text).ToArray();
                Assert.Contains("AI", leftFooterTexts);
                Assert.Contains("Offline (Very alpha)", leftFooterTexts);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            L10n.ApplyDisplay(prevLang);
        }
    }

    [AvaloniaFact]
    public async Task ApplyAllFixes_ExecutesMultipleAiActionsInOneClick_AndMarksCompletedDone()
    {
        var prevLang = L10n.CurrentLanguage;
        L10n.ApplyDisplay("en");
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);

        try
        {
            using var scope = new TempAppDataScope();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();

            using var handler = new FakeHttpHandler((req, _) =>
            {
                if (req.RequestUri!.AbsolutePath == "/ai/status")
                    return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { available = true }));
                if (req.RequestUri!.AbsolutePath == "/ai/diagnose")
                {
                    return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                    {
                        summary = "Duplicate TaCZ jar and low RAM.",
                        confidence = "high",
                        actions = new object[]
                        {
                            new { type = "disable_mod", modId = "tacz-1.2.0.jar", label = "Disable TaCZ 1.2.0", reason = "Duplicate" },
                            new { type = "change_ram", ramMb = 4096, label = "Set RAM to 4096 MB", reason = "Memory" }
                        }
                    }));
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            using var aiService = new AiCrashDoctorService(handler, "https://worker.test")
            {
                IsConsentAsked = () => true,
                IsConsentEnabled = () => true
            };
            Assert.True(await aiService.CheckStatusAsync(false, TestContext.Current.CancellationToken));

            var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
            var modalHost = new PluginModalsControl { DataContext = mainVm };
            var window = new Window { Width = 1040, Height = 700, Content = modalHost };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            try
            {
                using var manager = mainVm.PluginsManager;
                manager.AttachAiCrashDoctorService(aiService);
                manager.TrustConfirmationHandler = req =>
                {
                    req.Completion.TrySetResult(true);
                    return req.Completion.Task;
                };
                manager.SeedBundledPlugins(ResolveBundledPluginsDir());
                manager.ReloadPlugins();
                Assert.True(await manager.SetPluginEnabledAsync("crash-doctor", true));

                var inst = await instances.CreateInstanceAsync("ApplyAllPack", "1.20.1", "Forge");
                Assert.NotNull(inst);
                var modsDir = Directory.CreateDirectory(Path.Combine(inst!.Path, "mods"));
                await File.WriteAllTextAsync(Path.Combine(modsDir.FullName, "tacz-1.2.0.jar"), "dummy", TestContext.Current.CancellationToken);
                Directory.CreateDirectory(Path.Combine(inst.Path, "logs"));
                await File.WriteAllTextAsync(
                    Path.Combine(inst.Path, "logs", "latest.log"),
                    "[main/ERROR]: java.lang.Exception: Mod Loading has failed",
                    TestContext.Current.CancellationToken);

                await manager.InvokeGameExitedAsync(inst, 1);

                ViewModels.Dialogs.PluginModalFooterButton? fixAllFooterBtn = null;
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    if (!mainVm.PluginModals.IsOpen || mainVm.PluginModals.ActiveContent == null)
                        return false;
                    fixAllFooterBtn = mainVm.PluginModals.Actions
                        .FirstOrDefault(a => a.Id == "fix_all" && a.Text == "Fix All");
                    return fixAllFooterBtn != null;
                });

                Assert.True(mainVm.PluginModals.DisableOuterScroll);
                Assert.False(mainVm.PluginModals.IsFixedHeight);
                Assert.True(fixAllFooterBtn!.IsPrimary);
                var relaunchBefore = mainVm.PluginModals.Actions.First(a => a.Id == "relaunch");
                Assert.False(relaunchBefore.IsPrimary);

                mainVm.PluginModals.ExecuteActionCommand.Execute(fixAllFooterBtn);

                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    var btns = FindControls<Button>(mainVm.PluginModals.ActiveContent!);
                    return btns.Count(b => ReadButtonText(b) == "Done" && !b.IsEnabled) == 2 &&
                           mainVm.PluginModals.Actions.All(a => a.Id != "fix_all");
                });

                Assert.True(File.Exists(Path.Combine(modsDir.FullName, "tacz-1.2.0.jar.disabled")));
                Assert.Equal(4096, instances.GetInstances().First(x => x.Id == inst.Id).RamMb);
                var remainingApplyAll = FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                    .Any(b => ReadButtonText(b).StartsWith("Apply all fixes", StringComparison.Ordinal) ||
                              ReadButtonText(b) == "Fix All");
                Assert.False(remainingApplyAll);
                var relaunchAfter = mainVm.PluginModals.Actions.First(a => a.Id == "relaunch");
                Assert.True(relaunchAfter.IsPrimary);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            L10n.ApplyDisplay(prevLang);
        }
    }

    [AvaloniaFact]
    public async Task ConflictingDisableAndUpdateActions_LockBothButtonsOnDisable()
    {
        var prevLang = L10n.CurrentLanguage;
        L10n.ApplyDisplay("en");
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);

        try
        {
            using var scope = new TempAppDataScope();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();

            using var conflictHandler = new FakeHttpHandler((req, _) =>
            {
                if (req.RequestUri!.AbsolutePath == "/ai/status")
                    return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { available = true }));
                if (req.RequestUri!.AbsolutePath == "/ai/diagnose")
                {
                    return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                    {
                        summary = "ModernUI crash.",
                        confidence = "high",
                        actions = new object[]
                        {
                            new { type = "disable_mod", modId = "modernui", label = "Disable ModernUI", reason = "Fallback" },
                            new { type = "update_mod", modId = "modernui", label = "Update ModernUI", reason = "Update" }
                        }
                    }));
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            using var conflictAi = new AiCrashDoctorService(conflictHandler, "https://worker.test")
            {
                IsConsentAsked = () => true,
                IsConsentEnabled = () => true
            };
            Assert.True(await conflictAi.CheckStatusAsync(false, TestContext.Current.CancellationToken));

            var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
            var modalHost = new PluginModalsControl { DataContext = mainVm };
            var window = new Window { Width = 1040, Height = 700, Content = modalHost };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            try
            {
                using var manager = mainVm.PluginsManager;
                manager.AttachAiCrashDoctorService(conflictAi);
                manager.TrustConfirmationHandler = req =>
                {
                    req.Completion.TrySetResult(true);
                    return req.Completion.Task;
                };
                manager.SeedBundledPlugins(ResolveBundledPluginsDir());
                manager.ReloadPlugins();
                Assert.True(await manager.SetPluginEnabledAsync("crash-doctor", true));

                var conflictInst = await instances.CreateInstanceAsync("ConflictModButtons", "1.20.1", "Forge");
                Assert.NotNull(conflictInst);
                var conflictMods = Directory.CreateDirectory(Path.Combine(conflictInst!.Path, "mods"));
                await File.WriteAllTextAsync(Path.Combine(conflictMods.FullName, "modernui-1.0.jar"), "dummy", TestContext.Current.CancellationToken);
                Directory.CreateDirectory(Path.Combine(conflictInst.Path, "logs"));
                await File.WriteAllTextAsync(
                    Path.Combine(conflictInst.Path, "logs", "latest.log"),
                    "[main/ERROR]: java.lang.Exception: Mod Loading has failed",
                    TestContext.Current.CancellationToken);

                await manager.InvokeGameExitedAsync(conflictInst, 1);
                Button? disableModernUiBtn = null;
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    if (!mainVm.PluginModals.IsOpen || mainVm.PluginModals.ActiveContent == null)
                        return false;
                    disableModernUiBtn = FindControls<Button>(mainVm.PluginModals.ActiveContent!)
                        .FirstOrDefault(b => ReadButtonText(b) == "Disable ModernUI");
                    return disableModernUiBtn != null;
                });

                TriggerButtonClick(disableModernUiBtn!);
                await WaitUntilAsync(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    var btns = FindControls<Button>(mainVm.PluginModals.ActiveContent!);
                    return btns.Count(b => ReadButtonText(b) == "Done" && !b.IsEnabled && !b.Classes.Contains("primaryBtn")) == 2 &&
                           mainVm.PluginModals.Actions.All(a => a.Id != "fix_all");
                });
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            L10n.ApplyDisplay(prevLang);
        }
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, object body)
    {
        return new HttpResponseMessage(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
    }

    private sealed class FakeHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public FakeHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) =>
            _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _responder(request, cancellationToken);
    }
}

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.Services.Plugins.Js;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.UI.Theming;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views.Dialogs;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests.Plugins;

public class PluginV2ModalAndThemeTests
{
    [AvaloniaFact]
    public async Task JsShowModal_UpdatesProgressInPlaceAndResolvesResultPromiseOnAction()
    {
        using var scope = new TempAppDataScope();
        var mainVm = new MainWindowViewModel(new FakeLaunchService(), new InstanceService(), new FakeAccountService(), initializeDiscordRpc: false);
        var hostView = new PluginModalsControl { DataContext = mainVm };
        var window = new Window { Width = 1000, Height = 720, Content = hostView };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);

        try
        {
            var jsPath = Path.Combine(scope.Dir, "modal-v2.js");
            await File.WriteAllTextAsync(jsPath, """
                export const manifest = {
                    id: "modal-v2-js",
                    name: "Modal V2 JS",
                    version: "1.0.0"
                };

                export const settings = [
                    { key: "openModal", type: "button", title: "Open", buttonText: "Open" }
                ];

                export function register(api) {
                    api.onSettingButton("openModal", () => {
                        const modal = api.ui.showModal({
                            title: "Doctor Progress",
                            subtitle: "Step 1",
                            width: 560,
                            blocks: [
                                { type: "callout", tone: "warning", title: "Warning", text: "Scanning mods..." },
                                { type: "kv", entries: [{ key: "Loader", value: "Fabric" }] },
                                { type: "code", title: "Log", text: "java.lang.RuntimeException: boom" },
                                { type: "divider" },
                                { type: "progress", label: "Checking", value: 20, max: 100 }
                            ],
                            actions: [
                                {
                                    id: "step",
                                    text: "Advance",
                                    style: "primary",
                                    closesModal: false,
                                    onClick: (m) => {
                                        m.update({
                                            title: "Doctor Progress Updated",
                                            blocks: [
                                                { type: "callout", tone: "success", title: "Ready", text: "Fix verified" },
                                                { type: "kv", entries: [{ key: "Loader", value: "Fabric" }] },
                                                { type: "code", title: "Log", text: "Resolved!" },
                                                { type: "divider" },
                                                { type: "progress", label: "Applying", value: 75, max: 100 }
                                            ]
                                        });
                                    }
                                },
                                { id: "done", text: "Finish", style: "sub", closesModal: true }
                            ]
                        });

                        modal.result.then((res) => {
                            api.config.set("closedBy", res.closedBy);
                            api.config.set("actionId", res.actionId || "");
                            api.config.set("cancelled", res.cancelled);
                        });
                    });
                }
                """, TestContext.Current.CancellationToken);

            mainVm.PluginsManager.TrustConfirmationHandler = req =>
            {
                req.Completion.TrySetResult(true);
                return req.Completion.Task;
            };

            Assert.True(await mainVm.PluginsManager.InstallFromFileAsync(jsPath));
            var entry = Assert.Single(mainVm.PluginsManager.Plugins);
            entry.Settings.Single(s => s.Key == "openModal").TriggerButtonCommand.Execute(null);

            await WaitUntilAsync(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return mainVm.PluginModals.IsOpen;
            });

            Assert.Equal("Doctor Progress", mainVm.PluginModals.Title);
            Assert.Equal(560, mainVm.PluginModals.ModalWidth);

            var contentCtrl = Assert.IsAssignableFrom<Control>(mainVm.PluginModals.ActiveContent);
            var barBefore = FindControls<ProgressBar>(contentCtrl).Single();
            Assert.Equal(20, barBefore.Value);
            Assert.Single(FindControls<SelectableTextBlock>(contentCtrl));

            var advanceBtn = hostView.GetVisualDescendants().OfType<Button>().First(b => ReadButtonText(b) == "Advance");
            Assert.NotNull(advanceBtn.Command);
            advanceBtn.Command!.Execute(advanceBtn.CommandParameter);

            await WaitUntilAsync(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return mainVm.PluginModals.Title == "Doctor Progress Updated" && Math.Abs(barBefore.Value - 75) < 0.01;
            });

            var barAfter = FindControls<ProgressBar>(Assert.IsAssignableFrom<Control>(mainVm.PluginModals.ActiveContent)).Single();
            Assert.Same(barBefore, barAfter);
            var texts = ExtractAllTextBlocks(contentCtrl).ToArray();
            Assert.Contains("Fix verified", texts);

            var finishBtn = hostView.GetVisualDescendants().OfType<Button>().First(b => ReadButtonText(b) == "Finish");
            Assert.NotNull(finishBtn.Command);
            finishBtn.Command!.Execute(finishBtn.CommandParameter);

            await WaitUntilAsync(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return !mainVm.PluginModals.IsOpen;
            });

            Assert.Null(mainVm.PluginModals.ActiveContent);
            Assert.Empty(mainVm.PluginModals.Actions);

            await WaitUntilAsync(() =>
            {
                var cfg = PluginHostFsOperations.LoadPluginConfig("modal-v2-js");
                return cfg.TryGetValue("closedBy", out var cb) &&
                       cb.GetString() == "action" &&
                       cfg.ContainsKey("actionId") &&
                       cfg.ContainsKey("cancelled");
            });

            var finalCfg = PluginHostFsOperations.LoadPluginConfig("modal-v2-js");
            Assert.Equal("done", finalCfg["actionId"].GetString());
            Assert.False(finalCfg["cancelled"].GetBoolean());
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            window.Close();
            mainVm.PluginsManager.Dispose();
            mainVm.PluginThemeService.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task PluginModal_SupportsEscBackdropAndUnloadRollback()
    {
        using var scope = new TempAppDataScope();
        var mainVm = new MainWindowViewModel(new FakeLaunchService(), new InstanceService(), new FakeAccountService(), initializeDiscordRpc: false);
        var hostView = new PluginModalsControl { DataContext = mainVm };
        var window = new Window { Width = 900, Height = 640, Content = hostView };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);

        try
        {
            var jsPath = Path.Combine(scope.Dir, "modal-close-modes.js");
            await File.WriteAllTextAsync(jsPath, """
                export const manifest = {
                    id: "modal-close-modes",
                    name: "Modal Close Modes",
                    version: "1.0.0"
                };

                export const settings = [
                    { key: "openModal", type: "button", title: "Open", buttonText: "Open" }
                ];

                export function register(api) {
                    api.onSettingButton("openModal", () => {
                        const modal = api.ui.showModal({
                            title: "Dismissible",
                            blocks: [{ type: "text", text: "Close me" }],
                            actions: [{ id: "ok", text: "OK" }]
                        });
                        modal.result.then((res) => {
                            api.config.set("lastClosedBy", res.closedBy);
                            api.config.set("lastCancelled", res.cancelled);
                        });
                    });
                }
                """, TestContext.Current.CancellationToken);

            mainVm.PluginsManager.TrustConfirmationHandler = req =>
            {
                req.Completion.TrySetResult(true);
                return req.Completion.Task;
            };

            Assert.True(await mainVm.PluginsManager.InstallFromFileAsync(jsPath));
            var entry = Assert.Single(mainVm.PluginsManager.Plugins);

            // 1. Escape closes modal cleanly via MainWindowViewModel.CloseDialogsCommand
            entry.Settings.Single(s => s.Key == "openModal").TriggerButtonCommand.Execute(null);
            await WaitUntilAsync(() => { Dispatcher.UIThread.RunJobs(); return mainVm.PluginModals.IsOpen; });
            mainVm.CloseDialogsCommand.Execute(null);
            await WaitUntilAsync(() =>
            {
                Dispatcher.UIThread.RunJobs();
                var cfg = PluginHostFsOperations.LoadPluginConfig("modal-close-modes");
                return !mainVm.PluginModals.IsOpen && cfg.TryGetValue("lastClosedBy", out var el) && el.GetString() == "escape";
            });

            // 2. Backdrop click closes modal cleanly
            entry.Settings.Single(s => s.Key == "openModal").TriggerButtonCommand.Execute(null);
            await WaitUntilAsync(() => { Dispatcher.UIThread.RunJobs(); return mainVm.PluginModals.IsOpen; });
            mainVm.PluginModals.RequestBackdropClose();
            await WaitUntilAsync(() =>
            {
                Dispatcher.UIThread.RunJobs();
                var cfg = PluginHostFsOperations.LoadPluginConfig("modal-close-modes");
                return !mainVm.PluginModals.IsOpen && cfg.TryGetValue("lastClosedBy", out var el) && el.GetString() == "backdrop";
            });

            // 3. Explicit host modal close for plugin resolves pluginUnloaded while plugin stays active
            entry.Settings.Single(s => s.Key == "openModal").TriggerButtonCommand.Execute(null);
            await WaitUntilAsync(() => { Dispatcher.UIThread.RunJobs(); return mainVm.PluginModals.IsOpen; });
            mainVm.PluginModals.CloseModalsForPlugin("modal-close-modes");
            await WaitUntilAsync(() =>
            {
                Dispatcher.UIThread.RunJobs();
                var cfg = PluginHostFsOperations.LoadPluginConfig("modal-close-modes");
                return !mainVm.PluginModals.IsOpen && cfg.TryGetValue("lastClosedBy", out var el) && el.GetString() == "pluginUnloaded";
            });

            // 4. Disabling plugin while modal is open rolls back & detaches modal without executing disposed JS
            entry.Settings.Single(s => s.Key == "openModal").TriggerButtonCommand.Execute(null);
            await WaitUntilAsync(() => { Dispatcher.UIThread.RunJobs(); return mainVm.PluginModals.IsOpen; });
            Assert.True(await mainVm.PluginsManager.SetPluginEnabledAsync("modal-close-modes", false));
            Dispatcher.UIThread.RunJobs();

            Assert.False(mainVm.PluginModals.IsOpen);
            Assert.Null(mainVm.PluginModals.ActiveContent);
            Assert.Empty(mainVm.PluginModals.Actions);
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            window.Close();
            mainVm.PluginsManager.Dispose();
            mainVm.PluginThemeService.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task DllPlugin_NativeModalAndThemeOverrides_SurviveHostThemeChangeAndRevertOnDisable()
    {
        using var scope = new TempAppDataScope();
        var mainVm = new MainWindowViewModel(new FakeLaunchService(), new InstanceService(), new FakeAccountService(), initializeDiscordRpc: false);
        ZenithTheme.Apply(new LauncherConfigData { AccentColor = "#10B981", SimpleAccentColor = "#10B981" });
        var hostView = new PluginModalsControl { DataContext = mainVm };
        var window = new Window { Width = 1000, Height = 720, Content = hostView };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);

        try
        {
            var dllPath = EnsureV2TestPluginBuilt();
            mainVm.PluginsManager.TrustConfirmationHandler = req =>
            {
                req.Completion.TrySetResult(true);
                return req.Completion.Task;
            };

            Assert.True(await mainVm.PluginsManager.InstallFromFileAsync(dllPath));
            Dispatcher.UIThread.RunJobs();

            // Host service resolution + theme brush + style + resource dictionary applied
            var initCfg = PluginHostFsOperations.LoadPluginConfig("v2-test-plugin");
            Assert.True(initCfg["hasInstanceService"].GetBoolean());
            Assert.Equal("#FF5500", mainVm.PluginThemeService.GetBrushHex("AccentBrush"));
            Assert.True(Application.Current!.Resources.TryGetResource("V2TestResource", Application.Current.ActualThemeVariant, out var dictVal));
            Assert.Equal("active-v2", dictVal);

            // Host theme re-apply updates baseline without wiping active plugin override
            ZenithTheme.Apply(new LauncherConfigData { AccentColor = "#3B82F6", SimpleAccentColor = "#3B82F6" });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("#FF5500", mainVm.PluginThemeService.GetBrushHex("AccentBrush"));

            // Open native control modal from .dll plugin and click Apply
            var entry = Assert.Single(mainVm.PluginsManager.Plugins);
            entry.Settings.Single(s => s.Key == "triggerModalBtn").TriggerButtonCommand.Execute(null);

            await WaitUntilAsync(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return mainVm.PluginModals.IsOpen;
            });

            var content = Assert.IsAssignableFrom<Control>(mainVm.PluginModals.ActiveContent);
            Assert.Contains("Native V2 Control Content", ExtractAllTextBlocks(content));

            var applyBtn = hostView.GetVisualDescendants().OfType<Button>().First(b => ReadButtonText(b) == "Apply");
            Assert.NotNull(applyBtn.Command);
            applyBtn.Command!.Execute(applyBtn.CommandParameter);
            await WaitUntilAsync(() =>
            {
                Dispatcher.UIThread.RunJobs();
                var cfg = PluginHostFsOperations.LoadPluginConfig("v2-test-plugin");
                return !mainVm.PluginModals.IsOpen && cfg.ContainsKey("modalClosedBy");
            });

            var modalCfg = PluginHostFsOperations.LoadPluginConfig("v2-test-plugin");
            Assert.Equal("apply", modalCfg["modalActionId"].GetString());
            Assert.Equal("Action", modalCfg["modalClosedBy"].GetString());

            // Disable plugin -> brush reverts to #3B82F6 (new host baseline!), style + dict removed, LifetimeToken cancelled
            Assert.True(await mainVm.PluginsManager.SetPluginEnabledAsync("v2-test-plugin", false));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("#3B82F6", mainVm.PluginThemeService.GetBrushHex("AccentBrush"));
            Assert.False(Application.Current.Resources.TryGetResource("V2TestResource", Application.Current.ActualThemeVariant, out _));
            Assert.Contains(
                PluginHostFsOperations.LoadPluginConfig("v2-test-plugin")["lifetimeCancelled"].GetBoolean(),
                new[] { true });
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
            window.Close();
            mainVm.PluginsManager.Dispose();
            mainVm.PluginThemeService.Dispose();
            ZenithTheme.Apply(new LauncherConfigData());
        }
    }

    [AvaloniaFact]
    public async Task JsThemeApi_ReadsPaletteSetsResetsAndAutoRollsBackOnDisable()
    {
        using var scope = new TempAppDataScope();
        var mainVm = new MainWindowViewModel(new FakeLaunchService(), new InstanceService(), new FakeAccountService(), initializeDiscordRpc: false);
        ZenithTheme.Apply(new LauncherConfigData { AccentColor = "#10B981", SimpleAccentColor = "#10B981" });

        try
        {
            var jsPath = Path.Combine(scope.Dir, "theme-v2.js");
            await File.WriteAllTextAsync(jsPath, """
                export const manifest = {
                    id: "theme-v2-js",
                    name: "Theme V2 JS",
                    version: "1.0.0"
                };

                export function register(api) {
                    const palette = api.theme.getPalette();
                    api.config.set("hasAccentKey", typeof palette["AccentBrush"] === "string");

                    api.theme.setBrushes({
                        AccentBrush: "#E11D48",
                        BgBrush: "#141418"
                    });
                    api.config.set("accentAfterSet", api.theme.getBrush("AccentBrush"));
                    api.theme.resetBrush("BgBrush");
                    api.config.set("bgAfterReset", api.theme.getBrush("BgBrush"));
                }
                """, TestContext.Current.CancellationToken);

            mainVm.PluginsManager.TrustConfirmationHandler = req =>
            {
                req.Completion.TrySetResult(true);
                return req.Completion.Task;
            };

            Assert.True(await mainVm.PluginsManager.InstallFromFileAsync(jsPath));
            Dispatcher.UIThread.RunJobs();

            var cfg = PluginHostFsOperations.LoadPluginConfig("theme-v2-js");
            Assert.True(cfg["hasAccentKey"].GetBoolean());
            Assert.Equal("#E11D48", cfg["accentAfterSet"].GetString());
            Assert.NotEqual("#141418", cfg["bgAfterReset"].GetString());
            Assert.Equal("#E11D48", mainVm.PluginThemeService.GetBrushHex("AccentBrush"));

            Assert.True(await mainVm.PluginsManager.SetPluginEnabledAsync("theme-v2-js", false));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("#10B981", mainVm.PluginThemeService.GetBrushHex("AccentBrush"));
        }
        finally
        {
            mainVm.PluginsManager.Dispose();
            mainVm.PluginThemeService.Dispose();
            ZenithTheme.Apply(new LauncherConfigData());
        }
    }
}

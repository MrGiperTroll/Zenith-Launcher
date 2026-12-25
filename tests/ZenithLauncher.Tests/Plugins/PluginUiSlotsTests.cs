using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views;
using ZenithLauncher.Views.Components;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests;

public class PluginUiSlotsTests
{
    [AvaloniaFact]
    public async Task PluginsUi_SearchThresholdCompactCardDetailsModalAndAuditClearWorkCleanly()
    {
        using var scope = new TempAppDataScope();
        var sampleDllSrc = EnsureSampleDotNetPluginBuilt();

        var instances = new InstanceService();
        var accounts = new FakeAccountService();
        var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
        try
        {
            mainVm.PluginsManager.TrustConfirmationHandler = req =>
            {
                req.Completion.TrySetResult(true);
                return req.Completion.Task;
            };
            mainVm.PluginsManager.Initialize(CreateTestHost(instances, accounts, managerForConfigSync: mainVm.PluginsManager));

            var js1 = Path.Combine(scope.Dir, "alpha.js");
            await File.WriteAllTextAsync(js1, """
                export const manifest = {
                    id: "alpha-js",
                    name: "World Auto Backup",
                    version: "1.2.0",
                    author: "Alice",
                    description: "Automatic local backups before game launch",
                    permissions: ["fs.instances"]
                };
                export const settings = [
                    { key: "autoZip", type: "bool", title: "Compress backups", defaultValue: true }
                ];
                export function register(api) {
                    api.onBeforeGameLaunch(ctx => {
                        api.listDir(ctx.instance.path);
                    });
                }
                """, TestContext.Current.CancellationToken);

            var js2 = Path.Combine(scope.Dir, "beta.js");
            await File.WriteAllTextAsync(js2, """
                export const manifest = {
                    id: "beta-js",
                    name: "Mod Exporter",
                    version: "2.0.0",
                    author: "Bob",
                    description: "Copies installed mod list to clipboard"
                };
                """, TestContext.Current.CancellationToken);

            Assert.True(await mainVm.PluginsManager.InstallFromFileAsync(js1));
            Assert.True(await mainVm.PluginsManager.InstallFromFileAsync(js2));
            Assert.True(await mainVm.PluginsManager.InstallFromFileAsync(sampleDllSrc));

            var settingsVm = mainVm.LauncherSettingsVm;
            Assert.Equal(3, settingsVm.TotalPluginsCount);
            Assert.False(settingsVm.ShowPluginSearchBar);
            Assert.Equal(3, settingsVm.FilteredPlugins.Count);

            // Add 2 more plugins so count crosses >= 5 threshold -> search bar appears
            var js3 = Path.Combine(scope.Dir, "gamma.js");
            await File.WriteAllTextAsync(js3, """
                export const manifest = { id: "gamma-js", name: "Gamma Helper", version: "1.0.0" };
                """, TestContext.Current.CancellationToken);
            var js4 = Path.Combine(scope.Dir, "delta.js");
            await File.WriteAllTextAsync(js4, """
                export const manifest = { id: "delta-js", name: "Delta Helper", version: "1.0.0" };
                """, TestContext.Current.CancellationToken);

            Assert.True(await mainVm.PluginsManager.InstallFromFileAsync(js3));
            Assert.True(await mainVm.PluginsManager.InstallFromFileAsync(js4));
            Assert.Equal(5, settingsVm.TotalPluginsCount);
            Assert.True(settingsVm.ShowPluginSearchBar);
            Assert.Equal(5, settingsVm.FilteredPlugins.Count);
            Assert.True(settingsVm.IsPluginFilterAll);
            Assert.False(settingsVm.ShowNoFilteredPlugins);

            // Compact card expandability & non-destructive disable
            var alphaEntry = mainVm.PluginsManager.Plugins.First(p => p.Id == "alpha-js");
            var betaEntry = mainVm.PluginsManager.Plugins.First(p => p.Id == "beta-js");
            Assert.True(alphaEntry.CanExpandSettings);
            Assert.False(betaEntry.CanExpandSettings);
            betaEntry.ToggleExpandCommand.Execute(null);
            Assert.False(betaEntry.IsExpanded);

            alphaEntry.IsExpanded = true;
            await mainVm.PluginsManager.SetPluginEnabledAsync("alpha-js", false);
            Assert.False(alphaEntry.IsEnabled);
            Assert.True(alphaEntry.IsExpanded);
            Assert.True(alphaEntry.HasSettings);
            Assert.True(alphaEntry.HasPermissions);
            await mainVm.PluginsManager.SetPluginEnabledAsync("alpha-js", true);

            // Filter: Enabled (drops beta-js immediately)
            betaEntry.IsEnabled = false;
            settingsVm.SelectPluginFilterCommand.Execute("Enabled");
            Assert.True(settingsVm.IsPluginFilterEnabled);
            Assert.Equal(4, settingsVm.FilteredPlugins.Count);
            Assert.DoesNotContain(settingsVm.FilteredPlugins, p => p.Id == "beta-js");

            // Search across Author / Description / Name + empty match state + Reset
            settingsVm.SelectPluginFilterCommand.Execute("All");
            settingsVm.PluginSearchQuery = "Alice";
            var byAuthor = Assert.Single(settingsVm.FilteredPlugins);
            Assert.Equal("alpha-js", byAuthor.Id);

            settingsVm.PluginSearchQuery = "clipboard";
            var byDesc = Assert.Single(settingsVm.FilteredPlugins);
            Assert.Equal("beta-js", byDesc.Id);

            settingsVm.PluginSearchQuery = "definitely-nonexistent-query";
            Assert.Empty(settingsVm.FilteredPlugins);
            Assert.True(settingsVm.ShowNoFilteredPlugins);

            settingsVm.ResetPluginFiltersCommand.Execute(null);
            Assert.Equal(string.Empty, settingsVm.PluginSearchQuery);
            Assert.True(settingsVm.IsPluginFilterAll);
            Assert.Equal(5, settingsVm.FilteredPlugins.Count);

            // Removing a plugin below threshold (< 5) hides search bar & clears active filters cleanly
            settingsVm.SelectPluginFilterCommand.Execute("Enabled");
            mainVm.PluginsManager.RemovePlugin("delta-js");
            Assert.Equal(4, settingsVm.TotalPluginsCount);
            Assert.False(settingsVm.ShowPluginSearchBar);
            Assert.True(settingsVm.IsPluginFilterAll);
            Assert.Equal(4, settingsVm.FilteredPlugins.Count);

            // Details & Audit modal + Audit log clearing
            alphaEntry = mainVm.PluginsManager.Plugins.First(p => p.Id == "alpha-js");
            settingsVm.OpenPluginDetailsCommand.Execute(alphaEntry);
            Assert.True(mainVm.IsPluginDetailsModalOpen);
            Assert.Same(alphaEntry, mainVm.InspectedPlugin);

            var createdInst = await instances.CreateInstanceAsync("FilterTestProfile", "1.20.4");
            Assert.NotNull(createdInst);
            await mainVm.PluginsManager.InvokeBeforeGameLaunchAsync(createdInst!);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.NotEmpty(mainVm.InspectedPlugin!.AuditEntries);

            mainVm.InspectedPlugin.ClearAuditLogCommand.Execute(null);
            Assert.Empty(mainVm.InspectedPlugin.AuditEntries);
            Assert.Equal(0, mainVm.InspectedPlugin.AuditCount);
            Assert.False(mainVm.InspectedPlugin.HasAuditEntries);

            mainVm.RemoveInspectedPluginCommand.Execute(null);
            Assert.False(mainVm.IsPluginDetailsModalOpen);
            Assert.Null(mainVm.InspectedPlugin);
            Assert.DoesNotContain(mainVm.PluginsManager.Plugins, p => p.Id == "alpha-js");
        }
        finally
        {
            mainVm.PluginsManager.Dispose();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }

    [AvaloniaFact]
    public async Task UiSlots_RegisterUpdateAndCleanlyDisposeForJsAndManagedPluginsWithAutoHomeRedirect()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();
        var mainWindow = new Window { Width = 800, Height = 600 };

        var pluginSlotsRuntime = new FakeManagedUiRuntime("managed-ui-test");
        using var manager = new PluginManager(new IPluginRuntime[] { new JsPluginRuntime(), pluginSlotsRuntime });
        var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
        using var _ = mainVm.PluginsManager;

        manager.TrustConfirmationHandler = req =>
        {
            req.Completion.TrySetResult(true);
            return req.Completion.Task;
        };
        var hostBridge = new PluginHostBridge(
            instances,
            accounts,
            getMainWindow: () => mainWindow);
        manager.Initialize(hostBridge);

        // Also verify copy-mod-list JS plugin fixture adds ModsToolbar action in real MainWindowViewModel
        mainVm.PluginsManager.TrustConfirmationHandler = req =>
        {
            req.Completion.TrySetResult(true);
            return req.Completion.Task;
        };
        var copyModsSrc = Path.Combine(scope.Dir, "copy-mod-list.js");
        await File.WriteAllTextAsync(copyModsSrc, """
            export const manifest = {
                id: "copy-mod-list",
                name: "Copy Mod List",
                version: "1.1.0",
                author: "Zenith Community",
                description: "Adds a Mods toolbar button to copy the profile's mod list.",
                permissions: ["fs.instances"]
            };
            export function register(api) {
                api.ui.addInstanceAction({
                    id: "copy-mod-list-mods-btn",
                    title: "Copy Mod List",
                    placement: "modsToolbar",
                    run: (instance) => { api.ui.copyText(instance.name); }
                });
            }
            """, TestContext.Current.CancellationToken);
        Assert.True(await mainVm.PluginsManager.InstallFromFileAsync(copyModsSrc));

        var createdInst = await instances.CreateInstanceAsync("UiSlotsProfile", "1.21.4", "Fabric", "0.16.0");
        Assert.NotNull(createdInst);
        mainVm.RefreshState();
        mainVm.SelectInstanceCommand.Execute(createdInst);

        // JS plugin registering SidebarPage + Top/Bottom HomeWidget + live update() + InstanceTab + InstanceActions + onInstanceSelected
        var jsPath = Path.Combine(scope.Dir, "ui-slots-js.js");
        await File.WriteAllTextAsync(jsPath, """
            export const manifest = {
                id: "ui-slots-js",
                name: "JS UI Slots Test",
                version: "1.0.0",
                permissions: ["fs.instances"]
            };

            let widgetHandle = null;
            export function register(api) {
                api.ui.addSidebarPage({
                    id: "js-dash",
                    title: "JS Dashboard",
                    order: 10,
                    render: () => [{ type: "heading", text: "Initial JS Page" }]
                });

                widgetHandle = api.ui.addHomeWidget({
                    id: "js-home-top",
                    title: "Top Widget",
                    placement: "top",
                    order: 5,
                    render: () => [{ type: "badge", text: "Initial Badge", tone: "accent" }]
                });

                api.ui.addHomeWidget({
                    id: "js-home-bot",
                    title: "Bottom Widget",
                    placement: "bottom",
                    order: 15,
                    blocks: [{ type: "text", text: "Footer text" }]
                });

                api.ui.addInstanceTab({
                    id: "js-tab",
                    title: "JS Inspector",
                    order: 70,
                    render: (inst) => [{ type: "heading", text: inst.name, subtitle: inst.version }]
                });

                api.ui.addInstanceAction({
                    id: "js-overview-act",
                    title: "Open Saves",
                    placement: "overview",
                    run: () => {}
                });

                api.ui.addInstanceAction({
                    id: "js-mods-act",
                    title: "JS Mods Btn",
                    placement: "modsToolbar",
                    run: () => {}
                });

                api.hooks.onInstanceSelected((inst) => {
                    if (inst && widgetHandle) {
                        widgetHandle.update([{ type: "text", text: `Updated:${inst.name}` }]);
                    }
                });
            }
            """, TestContext.Current.CancellationToken);

        Assert.True(await mainVm.PluginsManager.InstallFromFileAsync(jsPath));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        // Sidebar page & Home widgets registered cleanly
        var jsSidebar = Assert.Single(mainVm.PluginSidebarPages);
        Assert.Equal("JS Dashboard", jsSidebar.Title);
        Assert.True(mainVm.HasPluginSidebarPages);
        var topWidget = Assert.Single(mainVm.PluginTopHomeWidgets);
        Assert.Single(mainVm.PluginBottomHomeWidgets);
        Assert.True(mainVm.HasPluginTopHomeWidgets);
        Assert.True(mainVm.HasPluginBottomHomeWidgets);

        // Views instantiate cleanly with populated plugin UI slots
        var sidebarCtrl = new SidebarNavigationControl { DataContext = mainVm };
        var gridCtrl = new InstanceGridControl { DataContext = mainVm };
        Assert.NotNull(sidebarCtrl);
        Assert.NotNull(gridCtrl);

        // Select SidebarPage -> verify MainWindowViewModel navigates & caches page content
        mainVm.SelectPluginSidebarPageCommand.Execute(jsSidebar);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(mainVm.IsPluginPageView);
        Assert.Equal(LauncherNavPage.PluginPage, mainVm.CurrentPage);
        Assert.NotNull(mainVm.ActivePluginSidebarContent);
        Assert.True(jsSidebar.IsActive);

        // Live update() from onInstanceSelected replaces declarative content smoothly
        var secondInst = await instances.CreateInstanceAsync("SecondProfile", "1.20.4");
        mainVm.RefreshState();
        mainVm.SelectInstanceCommand.Execute(secondInst);
        var updateDeadline = DateTime.UtcNow.AddSeconds(3);
        string? updatedText = null;
        while (DateTime.UtcNow < updateDeadline)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            updatedText = ExtractAllTextBlocks(topWidget.Content).FirstOrDefault(t => t.Contains("Updated:SecondProfile", StringComparison.Ordinal));
            if (updatedText != null)
                break;
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }
        Assert.Equal("Updated:SecondProfile", updatedText);

        // Open EditInstanceView -> verify custom InstanceTab + Overview action + ModsToolbar action
        mainVm.EditInstanceCommand.Execute(createdInst);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var editVm = mainVm.CurrentEditInstanceVm;
        Assert.NotNull(editVm);
        var editView = new EditInstanceView { DataContext = editVm };
        var fileListView = new FileListView { DataContext = editVm!.ModList };
        Assert.NotNull(editView);
        Assert.NotNull(fileListView);

        var jsTab = Assert.Single(editVm.PluginTabs);
        Assert.Equal("JS Inspector", jsTab.Title);
        Assert.Single(editVm.PluginOverviewActions);
        Assert.Contains(editVm.ModList.PluginToolbarActions, a => a.SlotId == "copy-mod-list-mods-btn");
        Assert.Contains(editVm.ModList.PluginToolbarActions, a => a.SlotId == "js-mods-act");

        editVm.SelectPluginTabCommand.Execute(jsTab);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(editVm.IsPluginTabActive);
        Assert.NotNull(editVm.ActivePluginTabContent);
        Assert.Contains("UiSlotsProfile", ExtractAllTextBlocks(editVm.ActivePluginTabContent!));

        // Navigate back to JS Sidebar page, then disable plugin -> must remove all slots and auto-return to Home!
        mainVm.SelectPluginSidebarPageCommand.Execute(jsSidebar);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(mainVm.IsPluginPageView);

        Assert.True(await mainVm.PluginsManager.SetPluginEnabledAsync("ui-slots-js", false));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Empty(mainVm.PluginSidebarPages);
        Assert.Empty(mainVm.PluginTopHomeWidgets);
        Assert.Empty(mainVm.PluginBottomHomeWidgets);
        Assert.False(mainVm.IsPluginPageView);
        Assert.Equal(LauncherNavPage.Profiles, mainVm.CurrentPage);
        Assert.Null(mainVm.ActivePluginSidebarContent);

        // Managed .NET slot & Overlay test + JS overlay denial check
        var managedDllDummy = Path.Combine(scope.Dir, "managed-ui-test.dll");
        await File.WriteAllTextAsync(managedDllDummy, "dummy-managed-fixture");
        Assert.True(await manager.InstallFromFileAsync(managedDllDummy));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Same(mainWindow, pluginSlotsRuntime.CapturedMainWindow);
        Assert.Single(manager.SidebarPages);
        Assert.Single(manager.TopHomeWidgets);
        Assert.Single(manager.Overlays);
        Assert.True(manager.HasOverlays);
        Assert.Single(manager.GetInstanceTabs());

        // JS cannot register Overlay and gets null from GetMainWindow
        var jsBridgeScoped = new PluginScopedHost("js-overlay-denied", hostBridge, (_, _) => true, (_, _, _, _) => { }, isFullTrust: false);
        Assert.Null(jsBridgeScoped.GetMainWindow());
        Assert.Throws<UnauthorizedAccessException>(() =>
            jsBridgeScoped.RegisterOverlayControl(new PluginOverlayDescriptor { Id = "nope", Factory = () => new Border() }));

        // Clean unload removes managed Overlay & slots
        Assert.True(await manager.SetPluginEnabledAsync("managed-ui-test", false));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Empty(manager.Overlays);
        Assert.Empty(manager.SidebarPages);
        Assert.Empty(manager.TopHomeWidgets);
        manager.Dispose();
    }

    [AvaloniaFact]
    public async Task PluginSystem_DeclarativeInputFocusAndCaret_PreservedOnUpdate()
    {
        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var accounts = new FakeAccountService();

        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        var jsPath = Path.Combine(ZenithPaths.PluginsDir, "input-focus.js");
        await File.WriteAllTextAsync(jsPath, """
            export const manifest = {
                id: "input-focus",
                name: "Input Focus Test",
                version: "1.0.0"
            };

            export function register(api) {
                let query = "hello";
                let handle = null;
                function buildBlocks() {
                    return [
                        { type: "text", text: "Len=" + query.length },
                        {
                            type: "input",
                            id: "stable-search",
                            label: "Search",
                            value: query,
                            onChange: (val) => {
                                query = val;
                                if (handle) handle.update(buildBlocks());
                            }
                        }
                    ];
                }
                handle = api.ui.addHomeWidget({
                    id: "focus-widget",
                    title: "Focus Widget",
                    placement: "top",
                    render: () => buildBlocks()
                });
            }
            """, TestContext.Current.CancellationToken);

        using var manager = new PluginManager();
        manager.TrustConfirmationHandler = _ => Task.FromResult(true);
        manager.Initialize(CreateTestHost(instances, accounts));

        var entry = Assert.Single(manager.Plugins);
        Assert.True(await manager.SetPluginEnabledAsync(entry.Id, true));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var widget = Assert.Single(manager.TopHomeWidgets);
        var window = new Window { Width = 600, Height = 400, Content = widget.Content };
        try
        {
            window.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            var textBox = window.GetVisualDescendants().OfType<TextBox>().Single();
            textBox.Focus();
            textBox.CaretIndex = 2;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.True(textBox.IsFocused);
            Assert.Equal(2, textBox.CaretIndex);

            // Simulate typing at caret index 2 ("he" + "!" + "llo" -> "he!llo", caret moves to 3)
            textBox.SelectedText = "!";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline && !ExtractAllTextBlocks(widget.Content).Contains("Len=6"))
            {
                await Task.Delay(25, TestContext.Current.CancellationToken);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }

            var textBoxAfter = window.GetVisualDescendants().OfType<TextBox>().Single();
            Assert.Same(textBox, textBoxAfter);
            Assert.True(textBoxAfter.IsFocused, "Controlled TextBox must keep focus after handle.update().");
            Assert.Equal(3, textBoxAfter.CaretIndex);
            Assert.Equal("he!llo", textBoxAfter.Text);
            Assert.Contains("Len=6", ExtractAllTextBlocks(widget.Content));
        }
        finally
        {
            window.Close();
        }
    }
}

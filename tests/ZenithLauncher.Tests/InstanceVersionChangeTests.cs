using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views.Instances;

namespace ZenithLauncher.Tests;

public class InstanceVersionChangeTests
{
    private sealed class MockHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public MockHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _responder(request, cancellationToken);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task MigrationMissingRequiredDependencyNeverPublishesStagedProfile(bool clone, bool disable)
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var profile = (await instances.CreateInstanceAsync("MissingDependency", "1.20.1", "Fabric", "0.15.0"))!;
        var original = Path.Combine(profile.Path, "mods", "old.jar");
        CreateFabricModJar(original, "mymod", "1.20.1");
        var oldBytes = File.ReadAllBytes(original);
        var replacement = Path.Combine(scope.Dir, "replacement.jar");
        CreateFabricModJar(replacement, "mymod", "1.21.1");
        var newBytes = File.ReadAllBytes(replacement);
        const string url = "https://cdn.modrinth.com/files/new.jar";
        var body = $$$"""
        {
          "{{{Sha512Hex(oldBytes)}}}": {
            "id":"v2","project_id":"mymod","version_number":"2.0",
            "files":[{"url":"{{{url}}}","filename":"new.jar","primary":true,"hashes":{"sha512":"{{{Sha512Hex(newBytes)}}}"}}],
            "dependencies":[{"project_id":"absent","dependency_type":"required"}]
          }
        }
        """;
        using var handler = new MockHttpMessageHandler((request, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri?.AbsoluteUri == url
                    ? (HttpContent)new ByteArrayContent(newBytes)
                    : new StringContent(body, Encoding.UTF8, "application/json")
            }));
        var updates = new ContentUpdateService(handler)
        {
            DependencyResolver = (_, _, _, _, _) => Task.FromResult<ModrinthVersionDownload?>(null)
        };
        var migrations = new ZenithLauncher.Services.Instances.InstanceVersionMigrationService(instances, updates);
        var request = new ZenithLauncher.Services.Instances.InstanceVersionChangeRequest(
            profile, "1.21.1", "Fabric", "0.16.0", true, disable, clone);
        var ex = await Assert.ThrowsAsync<IOException>(() => migrations.ApplyAsync(request,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("absent", ex.Message);
        Assert.Equal("1.20.1", profile.Version);
        Assert.Single(instances.GetInstances());
        Assert.Equal(oldBytes, File.ReadAllBytes(original));
        Assert.False(File.Exists(Path.Combine(profile.Path, "mods", "new.jar")));
        Assert.False(File.Exists(original + ".disabled"));
    }
    private static string Sha512Hex(byte[] data) =>
        Convert.ToHexString(SHA512.HashData(data)).ToLowerInvariant();

    private static void CreateFabricModJar(string jarPath, string modId, string mcRange)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(jarPath)!);
        using var zip = ZipFile.Open(jarPath, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("fabric.mod.json");
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write($$"""
        {
          "schemaVersion": 1,
          "id": "{{modId}}",
          "version": "1.0.0",
          "name": "Test Fabric Mod",
          "depends": {
            "fabricloader": ">=0.15.0",
            "minecraft": "{{mcRange}}"
          }
        }
        """);
    }

    private static async Task<(MainWindowViewModel MainVm, InstanceService Instances, InstanceModel Instance, EditInstanceViewModel EditVm)> CreateTestHarnessAsync(
        string name = "VersionChangeProfile",
        string version = "1.20.1",
        string loaderType = "Forge",
        string loaderVersion = "47.2.0")
    {
        var instances = new InstanceService();
        var accounts = new FakeAccountService();
        var created = await instances.CreateInstanceAsync(name, version, loaderType, loaderVersion);
        Assert.NotNull(created);
        var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
        var editVm = new EditInstanceViewModel(created!, mainVm, instances)
        {
            // Incompatible-mod tests require a successful lookup with no replacement.
            // Migration tests that provide downloadable candidates override this service.
            ContentUpdateServiceOverride = new ContentUpdateService(new MockHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                })))
            {
                CurseForgeFingerprintMatcher = (_, _) =>
                    Task.FromResult(new Dictionary<uint, (long, long, string)>())
            },
            VersionCatalogLoaderOverride = _ => Task.FromResult(new List<CachedVersionEntry>
            {
                new() { Name = "1.21.1", Type = "release" },
                new() { Name = "1.20.4", Type = "release" },
                new() { Name = "1.20.1", Type = "release" },
                new() { Name = "24w33a", Type = "snapshot" }
            }),
            LoaderBuildsProviderOverride = (_, loader) => Task.FromResult(loader switch
            {
                "Fabric" => new List<string> { "0.16.5", "0.15.11" },
                "Forge" => new List<string> { "47.3.0", "47.2.0" },
                "NeoForge" => new List<string> { "21.1.40" },
                _ => new List<string>()
            })
        };
        return (mainVm, instances, created!, editVm);
    }

    [AvaloniaFact]
    public async Task ApplyVersionChangeAsync_UpdatesVersionLoaderAndPersistsToInstanceJson()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var (mainVm, instances, instance, editVm) = await CreateTestHarnessAsync();
        try
        {
            using (editVm)
            {
                await editVm.OpenChangeVersionDialogAsync(ct);
                Assert.True(editVm.IsChangeVersionDialogOpen);
                Assert.False(editVm.HasVersionChangeDiff);

                editVm.SelectedChangeMcVersion = "1.21.1";
                editVm.SelectedChangeLoaderType = "Fabric";
                await editVm.RefreshChangeLoaderVersionsAsync(ct);

                Assert.Equal("0.16.5", editVm.SelectedChangeLoaderVersion);
                Assert.True(editVm.HasVersionChangeDiff);

                await editVm.ApplyVersionChangeAsync(ct);

                Assert.False(editVm.IsChangeVersionDialogOpen);
                Assert.Equal("1.21.1", instance.Version);
                Assert.Equal("Fabric", instance.LoaderType);
                Assert.Equal("0.16.5", instance.LoaderVersion);

                // Verify persisted to instance.json on disk
                var jsonPath = Path.Combine(instance.Path, "instance.json");
                Assert.True(File.Exists(jsonPath));
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(jsonPath, ct));
                Assert.Equal("1.21.1", doc.RootElement.GetProperty("Version").GetString());
                Assert.Equal("Fabric", doc.RootElement.GetProperty("LoaderType").GetString());
                Assert.Equal("0.16.5", doc.RootElement.GetProperty("LoaderVersion").GetString());
            }
        }
        finally
        {
            mainVm.Dispose();
            instances.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task ApplyVersionChangeAsync_Forge1201ToVanilla1211_UpdatesSupportJavaAndSwitchesAwayFromModsTab()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var (mainVm, instances, instance, editVm) = await CreateTestHarnessAsync(version: "1.20.1", loaderType: "Forge", loaderVersion: "47.2.0");
        try
        {
            using (editVm)
            {
                editVm.SelectedTab = "Mods";
                Assert.True(editVm.HasModsSupport);
                Assert.True(editVm.HasShaderSupport);
                Assert.Equal(17, editVm.RequiredJavaMajor);

                await editVm.OpenChangeVersionDialogAsync(ct);
                editVm.SelectedChangeMcVersion = "1.21.1";
                editVm.SelectedChangeLoaderType = "Vanilla";
                await editVm.RefreshChangeLoaderVersionsAsync(ct);

                Assert.True(editVm.HasVersionChangeDiff);
                await editVm.ApplyVersionChangeAsync(ct);

                Assert.Equal("1.21.1", instance.Version);
                Assert.Equal("Vanilla", instance.LoaderType);
                Assert.Equal(string.Empty, instance.LoaderVersion);
                Assert.False(editVm.HasModsSupport);
                Assert.False(editVm.HasShaderSupport);
                Assert.Equal(21, editVm.RequiredJavaMajor);
                Assert.Equal("Overview", editVm.SelectedTab);
            }
        }
        finally
        {
            mainVm.Dispose();
            instances.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task ApplyVersionChangeAsync_PreservesCustomJavaPathAndSetsMismatchWarning()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var (mainVm, instances, instance, editVm) = await CreateTestHarnessAsync(version: "1.20.1", loaderType: "Fabric", loaderVersion: "0.15.11");
        try
        {
            using (editVm)
            {
                const string userJavaPath = @"C:\CustomJava\jdk-17\bin\javaw.exe";
                editVm.SelectedJavaMode = "Custom";
                editVm.CustomJavaPath = userJavaPath;
                instance.JavaMode = "Custom";
                instance.CustomJavaPath = userJavaPath;

                await editVm.OpenChangeVersionDialogAsync(ct);
                Assert.False(editVm.HasCustomJavaMismatchWarning);

                // 1.20.1 requires Java 17; 1.21.1 requires Java 21 -> warning must trigger
                editVm.SelectedChangeMcVersion = "1.21.1";
                await editVm.RefreshChangeLoaderVersionsAsync(ct);
                Assert.True(editVm.HasCustomJavaMismatchWarning);

                await editVm.ApplyVersionChangeAsync(ct);

                // CustomJavaPath MUST NEVER be overwritten or reset automatically
                Assert.Equal(userJavaPath, editVm.CustomJavaPath);
                Assert.Equal("Custom", editVm.SelectedJavaMode);
                Assert.Equal(userJavaPath, instance.CustomJavaPath);
                Assert.Equal("Custom", instance.JavaMode);
            }
        }
        finally
        {
            mainVm.Dispose();
            instances.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task ApplyVersionChangeAsync_IncompatibleMod_RespectsDisableToggleAndNeverDeletes()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var (mainVm, instances, instance, editVm) = await CreateTestHarnessAsync(version: "1.20.1", loaderType: "Fabric", loaderVersion: "0.15.11");
        try
        {
            using (editVm)
            {
                var modsDir = Path.Combine(instance.Path, "mods");
                var fabricJarPath = Path.Combine(modsDir, "test_fabric_mod-1.0.0.jar");
                CreateFabricModJar(fabricJarPath, "test_fabric_mod", "1.20.1");

                // 1. Default must be true; explicitly set false to verify jar remains untouched when disabled
                await editVm.OpenChangeVersionDialogAsync(ct);
                Assert.True(editVm.DisableIncompatibleModsOnVersionChange);
                editVm.DisableIncompatibleModsOnVersionChange = false;

                editVm.SelectedChangeMcVersion = "1.20.4";
                editVm.SelectedChangeLoaderType = "Forge";
                await editVm.RefreshChangeLoaderVersionsAsync(ct);
                await editVm.RefreshVersionChangeModAuditAsync(ct);

                Assert.Equal(1, editVm.VersionChangeTotalModsCount);
                Assert.Equal(1, editVm.VersionChangeIncompatibleModsCount);
                Assert.True(editVm.HasVersionChangeModWarning);

                await editVm.ApplyVersionChangeAsync(ct);

                // Jar must remain untouched when toggle is false
                Assert.True(File.Exists(fabricJarPath));
                Assert.False(File.Exists(fabricJarPath + ".disabled"));

                // 2. Switch to NeoForge 1.21.1 with DisableIncompatibleModsOnVersionChange = true
                await editVm.OpenChangeVersionDialogAsync(ct);
                editVm.SelectedChangeMcVersion = "1.21.1";
                editVm.SelectedChangeLoaderType = "NeoForge";
                editVm.DisableIncompatibleModsOnVersionChange = true;
                await editVm.RefreshChangeLoaderVersionsAsync(ct);
                await editVm.RefreshVersionChangeModAuditAsync(ct);

                Assert.Equal(1, editVm.VersionChangeIncompatibleModsCount);

                await editVm.ApplyVersionChangeAsync(ct);

                // Jar must be renamed to .disabled, never deleted
                Assert.False(File.Exists(fabricJarPath));
                Assert.True(File.Exists(fabricJarPath + ".disabled"));
            }
        }
        finally
        {
            mainVm.Dispose();
            instances.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task ApplyVersionChangeAsync_ClearsCachedPendingUpdatesInModList()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var (mainVm, instances, instance, editVm) = await CreateTestHarnessAsync(version: "1.20.1", loaderType: "Fabric", loaderVersion: "0.15.11");
        try
        {
            using (editVm)
            {
                var modsDir = Path.Combine(instance.Path, "mods");
                Directory.CreateDirectory(modsDir);
                var oldBytes = Encoding.UTF8.GetBytes("sodium-0.5.3-payload");
                var newBytes = Encoding.UTF8.GetBytes("sodium-0.5.8-payload");
                await File.WriteAllBytesAsync(Path.Combine(modsDir, "sodium-0.5.3.jar"), oldBytes, ct);

                var oldHash = Sha512Hex(oldBytes);
                var newHash = Sha512Hex(newBytes);
                var responseJson = $$"""
                {
                  "{{oldHash}}": {
                    "id": "ver-sodium-058",
                    "project_id": "AANobbMI",
                    "version_number": "0.5.8",
                    "files": [
                      {
                        "url": "https://cdn.modrinth.com/data/AANobbMI/versions/ver-sodium-058/sodium-0.5.8.jar",
                        "filename": "sodium-0.5.8.jar",
                        "primary": true,
                        "hashes": { "sha512": "{{newHash}}" }
                      }
                    ]
                  }
                }
                """;

                using var handler = new MockHttpMessageHandler((_, _) =>
                    Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
                    }));

                editVm.ModList.ConfigureContentUpdates(instance, "mod", new ContentUpdateService(handler));
                await editVm.ModList.CheckUpdatesAsync(ct);
                Assert.Equal(1, editVm.ModList.AvailableUpdatesCount);
                Assert.True(editVm.ModList.HasAvailableUpdates);

                await editVm.OpenChangeVersionDialogAsync(ct);
                editVm.SelectedChangeMcVersion = "1.21.1";
                await editVm.RefreshChangeLoaderVersionsAsync(ct);
                await editVm.ApplyVersionChangeAsync(ct);

                Assert.Equal(0, editVm.ModList.AvailableUpdatesCount);
                Assert.False(editVm.ModList.HasAvailableUpdates);
                Assert.All(editVm.ModList.Entries, e => Assert.False(e.HasUpdate));
            }
        }
        finally
        {
            mainVm.Dispose();
            instances.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task InstanceChangeVersionOverlay_RendersWarningTogglesStateAndAppliesCleanly()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var (mainVm, instances, instance, editVm) = await CreateTestHarnessAsync(version: "1.20.1", loaderType: "Fabric", loaderVersion: "0.15.11");
        try
        {
            using (editVm)
            {
                var modsDir = Path.Combine(instance.Path, "mods");
                var fabricJarPath = Path.Combine(modsDir, "ui_test_fabric_mod-1.0.0.jar");
                CreateFabricModJar(fabricJarPath, "ui_test_fabric_mod", "1.20.1");

                var overlay = new InstanceChangeVersionOverlay { DataContext = editVm };
                var window = new Window { Content = overlay, Width = 900, Height = 700 };
                window.Show();
                try
                {
                    Dispatcher.UIThread.RunJobs();

                    var warningsBlock = overlay.FindControl<Border>("WarningsBlock");
                    var modWarningPanel = overlay.FindControl<StackPanel>("ModWarningPanel");
                    var disableToggle = overlay.FindControl<ToggleSwitch>("DisableIncompatibleToggle");
                    var migrateToggle = overlay.FindControl<ToggleSwitch>("MigrateModsToggle");
                    var createAsNewToggle = overlay.FindControl<ToggleSwitch>("CreateAsNewToggle");
                    var snapshotsToggle = overlay.FindControl<ToggleSwitch>("SnapshotsToggle");
                    var applyBtn = overlay.FindControl<Button>("ApplyButton");
                    var versionsList = overlay.FindControl<ListBox>("VersionsListBox");
                    var loadersList = overlay.FindControl<ListBox>("LoadersListBox");

                    Assert.NotNull(warningsBlock);
                    Assert.NotNull(modWarningPanel);
                    Assert.NotNull(disableToggle);
                    Assert.NotNull(migrateToggle);
                    Assert.NotNull(createAsNewToggle);
                    Assert.NotNull(snapshotsToggle);
                    Assert.NotNull(applyBtn);
                    Assert.NotNull(versionsList);
                    Assert.NotNull(loadersList);

                    await editVm.OpenChangeVersionDialogAsync(ct);
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(editVm.IsChangeVersionDialogOpen);
                    Assert.False(applyBtn!.IsEnabled);

                    editVm.SelectedChangeMcVersion = "1.21.1";
                    editVm.SelectedChangeLoaderType = "NeoForge";
                    await editVm.RefreshChangeLoaderVersionsAsync(ct);
                    await editVm.RefreshVersionChangeModAuditAsync(ct);
                    Dispatcher.UIThread.RunJobs();

                    Assert.True(editVm.HasVersionChangeModWarning);
                    Assert.True(warningsBlock!.IsVisible);
                    Assert.True(modWarningPanel!.IsVisible);
                    Assert.True(applyBtn.IsEnabled);

                    disableToggle!.IsChecked = true;
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(editVm.DisableIncompatibleModsOnVersionChange);

                    await editVm.ApplyVersionChangeAsync(ct);
                    Dispatcher.UIThread.RunJobs();

                    Assert.False(editVm.IsChangeVersionDialogOpen);
                    Assert.Equal("1.21.1", instance.Version);
                    Assert.Equal("NeoForge", instance.LoaderType);
                    Assert.False(File.Exists(fabricJarPath));
                    Assert.True(File.Exists(fabricJarPath + ".disabled"));
                }
                finally
                {
                    window.Close();
                }
            }
        }
        finally
        {
            mainVm.Dispose();
            instances.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task InstanceChangeVersionOverlay_AutoSelectsCurrentMcVersionAndNewestLoaderBuild()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var (mainVm, instances, instance, editVm) = await CreateTestHarnessAsync(version: "1.20.1", loaderType: "Vanilla", loaderVersion: "");
        try
        {
            using (editVm)
            {
                var overlay = new InstanceChangeVersionOverlay { DataContext = editVm };
                var window = new Window { Content = overlay, Width = 900, Height = 700 };
                window.Show();
                try
                {
                    Dispatcher.UIThread.RunJobs();
                    var versionsList = overlay.FindControl<ListBox>("VersionsListBox")!;
                    var loaderDropdownBtn = overlay.FindControl<Button>("LoaderVersionDropdownBtn")!;
                    var loaderDisplayText = overlay.FindControl<TextBlock>("LoaderVersionDisplayText")!;

                    Assert.NotNull(loaderDropdownBtn.Flyout);

                    await editVm.OpenChangeVersionDialogAsync(ct);
                    Dispatcher.UIThread.RunJobs();

                    // Current MC version must be selected and highlighted in ListBox; DisableIncompatible defaults to true
                    Assert.True(editVm.DisableIncompatibleModsOnVersionChange);
                    Assert.Equal("1.20.1", editVm.SelectedChangeMcVersion);
                    Assert.Equal("1.20.1", versionsList.SelectedItem as string);
                    Assert.False(loaderDropdownBtn.IsEnabled);

                    // Switching to Fabric must auto-select AvailableChangeLoaderVersions[0] ("0.16.5") in the custom dropdown
                    editVm.SelectedChangeLoaderType = "Fabric";
                    await editVm.RefreshChangeLoaderVersionsAsync(ct);
                    Dispatcher.UIThread.RunJobs();

                    Assert.Equal("0.16.5", editVm.SelectedChangeLoaderVersion);
                    Assert.Equal("0.16.5", loaderDisplayText.Text);
                    Assert.True(loaderDropdownBtn.IsEnabled);
                    Assert.Equal(string.Empty, editVm.LoaderVersionPlaceholderText);

                    // Selecting another build updates display text immediately
                    editVm.SelectedChangeLoaderVersion = "0.15.11";
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal("0.15.11", loaderDisplayText.Text);

                    // Switching to NeoForge must auto-select NeoForge's newest build ("21.1.40")
                    editVm.SelectedChangeLoaderType = "NeoForge";
                    await editVm.RefreshChangeLoaderVersionsAsync(ct);
                    Dispatcher.UIThread.RunJobs();

                    Assert.Equal("21.1.40", editVm.SelectedChangeLoaderVersion);
                    Assert.Equal("21.1.40", loaderDisplayText.Text);
                }
                finally
                {
                    window.Close();
                }
            }
        }
        finally
        {
            mainVm.Dispose();
            instances.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task InstanceChangeVersionOverlay_ToggleSwitchAnimatesKnobAndFlyoutMatchesButtonWidth()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var (mainVm, instances, _, editVm) = await CreateTestHarnessAsync(version: "1.20.1", loaderType: "Fabric", loaderVersion: "0.16.5");
        try
        {
            using (editVm)
            {
                var overlay = new InstanceChangeVersionOverlay { DataContext = editVm };
                var window = new Window { Content = overlay, Width = 900, Height = 700 };
                window.Show();
                try
                {
                    await editVm.OpenChangeVersionDialogAsync(ct);
                    Dispatcher.UIThread.RunJobs();

                    var toggle = overlay.FindControl<ToggleSwitch>("SnapshotsToggle")!;
                    Assert.NotNull(toggle.KnobTransitions);
                    var knobTransition = Assert.Single(toggle.KnobTransitions!.OfType<Avalonia.Animation.DoubleTransition>());
                    Assert.Equal(Canvas.LeftProperty, knobTransition.Property);

                    // Verify native FluentTheme template parts (OuterBorder + SwitchKnobBounds + PART_MovingKnobs)
                    var descendants = toggle.GetVisualDescendants().ToList();
                    Assert.Contains(descendants.OfType<Border>(), b => b.Name == "OuterBorder");
                    Assert.Contains(descendants.OfType<Border>(), b => b.Name == "SwitchKnobBounds");
                    Assert.DoesNotContain(descendants.OfType<Border>(), b => b.Name == "SwitchTrack");
                    var movingKnobs = descendants.OfType<Panel>().FirstOrDefault(p => p.Name == "PART_MovingKnobs");
                    Assert.NotNull(movingKnobs);

                    // Verify Flyout width syncs to LoaderVersionDropdownBtn and ScrollViewer reserves scrollbar lane
                    var loaderDropdownBtn = overlay.FindControl<Button>("LoaderVersionDropdownBtn")!;
                    var flyoutRoot = overlay.FindControl<Border>("LoaderVersionsFlyoutRoot")!;
                    var flyoutScroll = overlay.FindControl<ScrollViewer>("LoaderVersionsScroll")!;
                    Assert.False(flyoutScroll.AllowAutoHide);

                    Assert.True(loaderDropdownBtn.Bounds.Width > 200);
                    loaderDropdownBtn.Flyout!.ShowAt(loaderDropdownBtn);
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(Math.Max(220, loaderDropdownBtn.Bounds.Width - 10), flyoutRoot.Width, 1);
                    loaderDropdownBtn.Flyout.Hide();
                }
                finally
                {
                    window.Close();
                }
            }
        }
        finally
        {
            mainVm.Dispose();
            instances.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task ApplyVersionChangeAsync_MigratesCompatibleModWithBackupAndDisablesOnlyUnmigratedIncompatibleMod()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var (mainVm, instances, instance, editVm) = await CreateTestHarnessAsync(version: "1.20.1", loaderType: "Fabric", loaderVersion: "0.15.11");
        try
        {
            using (editVm)
            {
                var modsDir = Path.Combine(instance.Path, "mods");
                var migratableOldPath = Path.Combine(modsDir, "migratable_mod-1.0.0.jar");
                var stuckOldPath = Path.Combine(modsDir, "stuck_mod-1.0.0.jar");
                CreateFabricModJar(migratableOldPath, "migratable_mod", "1.20.1");
                CreateFabricModJar(stuckOldPath, "stuck_mod", "1.20.1");

                // Prepare a real valid 1.21.1 Fabric jar payload that ContentUpdateService will download
                var tempNewJar = Path.Combine(instance.Path, "_staging_new.jar");
                CreateFabricModJar(tempNewJar, "migratable_mod", "1.21.1");
                var newJarBytes = await File.ReadAllBytesAsync(tempNewJar, ct);
                File.Delete(tempNewJar);

                var oldHash = Sha512Hex(await File.ReadAllBytesAsync(migratableOldPath, ct));
                var newHash = Sha512Hex(newJarBytes);
                const string downloadUrl = "https://cdn.modrinth.com/data/MIGRATE1/versions/ver-1211/migratable_mod-2.0.0.jar";

                var responseJson = $$"""
                {
                  "{{oldHash}}": {
                    "id": "ver-1211",
                    "project_id": "MIGRATE1",
                    "version_number": "2.0.0",
                    "files": [
                      {
                        "url": "{{downloadUrl}}",
                        "filename": "migratable_mod-2.0.0.jar",
                        "primary": true,
                        "hashes": { "sha512": "{{newHash}}" }
                      }
                    ]
                  }
                }
                """;

                using var handler = new MockHttpMessageHandler((req, _) =>
                {
                    if (req.RequestUri?.AbsoluteUri == downloadUrl)
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new ByteArrayContent(newJarBytes)
                        });
                    }

                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
                    });
                });

                editVm.ContentUpdateServiceOverride = new ContentUpdateService(handler);

                await editVm.OpenChangeVersionDialogAsync(ct);
                editVm.SelectedChangeMcVersion = "1.21.1";
                await editVm.RefreshChangeLoaderVersionsAsync(ct);
                await editVm.RefreshVersionChangeModAuditAsync(ct);

                // Defaults MigrateModsOnVersionChange to true when incompatible mods exist on Fabric
                Assert.True(editVm.HasVersionChangeModWarning);
                Assert.True(editVm.MigrateModsOnVersionChange);

                editVm.DisableIncompatibleModsOnVersionChange = true;
                await editVm.ApplyVersionChangeAsync(ct);

                // Migratable mod was updated to 2.0.0 and remains ENABLED, with backup in .zenith_backups\mods\
                var migratedNewPath = Path.Combine(modsDir, "migratable_mod-2.0.0.jar");
                Assert.True(File.Exists(migratedNewPath));
                Assert.False(File.Exists(migratedNewPath + ".disabled"));
                Assert.False(File.Exists(migratableOldPath));

                var backupsDir = Path.Combine(instance.Path, ".zenith_backups", "mods");
                Assert.True(Directory.Exists(backupsDir));
                Assert.Contains(Directory.GetFiles(backupsDir), f => Path.GetFileName(f).Contains("migratable_mod-1.0.0.jar", StringComparison.OrdinalIgnoreCase));

                // Unmigrated incompatible mod was disabled (renamed to .disabled), never deleted
                Assert.False(File.Exists(stuckOldPath));
                Assert.True(File.Exists(stuckOldPath + ".disabled"));
            }
        }
        finally
        {
            mainVm.Dispose();
            instances.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task ApplyVersionChangeAsync_CreateAsNewProfile_CopiesWorldsConfigsRegistrySkipsCachesAndLeavesSourceUntouched()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var (mainVm, instances, source, editVm) = await CreateTestHarnessAsync(name: "SurvivalBase", version: "1.20.1", loaderType: "Fabric", loaderVersion: "0.15.11");
        try
        {
            using (editVm)
            {
                const string customJava = @"C:\CustomJava\jdk-17\bin\javaw.exe";
                source.JavaMode = "Custom";
                source.CustomJavaPath = customJava;
                source.Group = "MainGroup";
                instances.SaveInstance(source);

                // Populate user data that MUST be copied
                var worldLevelDat = Path.Combine(source.Path, "saves", "MyWorld", "level.dat");
                Directory.CreateDirectory(Path.GetDirectoryName(worldLevelDat)!);
                await File.WriteAllTextAsync(worldLevelDat, "world-nbt-data", ct);

                var configFile = Path.Combine(source.Path, "config", "test.toml");
                Directory.CreateDirectory(Path.GetDirectoryName(configFile)!);
                await File.WriteAllTextAsync(configFile, "enabled = true", ct);

                await File.WriteAllTextAsync(Path.Combine(source.Path, "options.txt"), "fov:90", ct);
                await File.WriteAllTextAsync(Path.Combine(source.Path, "servers.dat"), "servers-binary", ct);

                // Populate ephemeral/cache folders that MUST be skipped
                Directory.CreateDirectory(Path.Combine(source.Path, "logs"));
                await File.WriteAllTextAsync(Path.Combine(source.Path, "logs", "latest.log"), "log", ct);
                Directory.CreateDirectory(Path.Combine(source.Path, "natives"));
                await File.WriteAllTextAsync(Path.Combine(source.Path, "natives", "lwjgl.dll"), "dll", ct);
                Directory.CreateDirectory(Path.Combine(source.Path, ".zenith_backups", "mods"));
                await File.WriteAllTextAsync(Path.Combine(source.Path, ".zenith_backups", "mods", "old.jar"), "bak", ct);

                // Populate mods + ContentInstalledRegistry
                var modsDir = Path.Combine(source.Path, "mods");
                var migratablePath = Path.Combine(modsDir, "clone_migratable-1.0.0.jar");
                var stuckPath = Path.Combine(modsDir, "clone_stuck-1.0.0.jar");
                CreateFabricModJar(migratablePath, "clone_migratable", "1.20.1");
                CreateFabricModJar(stuckPath, "clone_stuck", "1.20.1");
                ContentInstalledRegistry.MarkInstalled(source.Path, "CLONEPROJ", "clone_migratable-1.0.0.jar");

                // Mock ContentUpdateService returning a 1.21.1 update for clone_migratable
                var tempNewJar = Path.Combine(source.Path, "_tmp_clone_new.jar");
                CreateFabricModJar(tempNewJar, "clone_migratable", "1.21.1");
                var newJarBytes = await File.ReadAllBytesAsync(tempNewJar, ct);
                File.Delete(tempNewJar);

                var oldHash = Sha512Hex(await File.ReadAllBytesAsync(migratablePath, ct));
                var newHash = Sha512Hex(newJarBytes);
                const string downloadUrl = "https://cdn.modrinth.com/data/CLONEPROJ/versions/v2/clone_migratable-2.0.0.jar";
                var responseJson = $$"""
                {
                  "{{oldHash}}": {
                    "id": "v2",
                    "project_id": "CLONEPROJ",
                    "version_number": "2.0.0",
                    "files": [
                      {
                        "url": "{{downloadUrl}}",
                        "filename": "clone_migratable-2.0.0.jar",
                        "primary": true,
                        "hashes": { "sha512": "{{newHash}}" }
                      }
                    ]
                  }
                }
                """;

                using var handler = new MockHttpMessageHandler((req, _) =>
                {
                    if (req.RequestUri?.AbsoluteUri == downloadUrl)
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(newJarBytes) });
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(responseJson, Encoding.UTF8, "application/json") });
                });
                editVm.ContentUpdateServiceOverride = new ContentUpdateService(handler);

                await editVm.OpenChangeVersionDialogAsync(ct);
                Assert.False(editVm.CreateAsNewInstanceOnVersionChange);

                editVm.SelectedChangeMcVersion = "1.21.1";
                editVm.SelectedChangeLoaderType = "Fabric";
                editVm.CreateAsNewInstanceOnVersionChange = true;
                editVm.DisableIncompatibleModsOnVersionChange = true;
                await editVm.RefreshChangeLoaderVersionsAsync(ct);
                await editVm.RefreshVersionChangeModAuditAsync(ct);
                Assert.True(editVm.MigrateModsOnVersionChange);

                await editVm.ApplyVersionChangeAsync(ct);

                var cloned = editVm.LastCreatedVersionChangeInstance;
                Assert.NotNull(cloned);
                Assert.NotEqual(source.Id, cloned!.Id);
                Assert.Equal("SurvivalBase (1.21.1)", cloned.Name);

                // Cloned profile must appear immediately in both InstanceService and MainWindowViewModel.Instances
                Assert.Contains(instances.GetInstances(), i => i.Id == cloned.Id);
                Assert.Contains(mainVm.Instances, i => i.Id == cloned.Id);
                Assert.Equal("1.21.1", cloned.Version);
                Assert.Equal("Fabric", cloned.LoaderType);
                Assert.Equal("0.16.5", cloned.LoaderVersion);
                Assert.Equal(customJava, cloned.CustomJavaPath);
                Assert.Equal("MainGroup", cloned.Group);

                // Worlds, configs, options, servers, and ContentInstalledRegistry must be copied
                Assert.Equal("world-nbt-data", await File.ReadAllTextAsync(Path.Combine(cloned.Path, "saves", "MyWorld", "level.dat"), ct));
                Assert.Equal("enabled = true", await File.ReadAllTextAsync(Path.Combine(cloned.Path, "config", "test.toml"), ct));
                Assert.Equal("fov:90", await File.ReadAllTextAsync(Path.Combine(cloned.Path, "options.txt"), ct));
                Assert.Equal("servers-binary", await File.ReadAllTextAsync(Path.Combine(cloned.Path, "servers.dat"), ct));
                var clonedRegistry = ContentInstalledRegistry.LoadMap(cloned.Path);
                Assert.True(clonedRegistry.ContainsKey("CLONEPROJ"));

                // Ephemeral/cache directories must NOT be copied from source
                Assert.False(Directory.Exists(Path.Combine(cloned.Path, "logs")));
                Assert.False(Directory.Exists(Path.Combine(cloned.Path, "natives")));
                Assert.False(File.Exists(Path.Combine(cloned.Path, ".zenith_backups", "mods", "old.jar")));

                // Mod migration & disable happened strictly in the cloned profile
                Assert.True(File.Exists(Path.Combine(cloned.Path, "mods", "clone_migratable-2.0.0.jar")));
                Assert.True(File.Exists(Path.Combine(cloned.Path, "mods", "clone_stuck-1.0.0.jar.disabled")));
                Assert.False(File.Exists(Path.Combine(cloned.Path, "mods", "clone_stuck-1.0.0.jar")));

                // Source profile must remain 100% untouched
                Assert.Equal("1.20.1", source.Version);
                Assert.Equal("Fabric", source.LoaderType);
                Assert.Equal("0.15.11", source.LoaderVersion);
                Assert.True(File.Exists(migratablePath));
                Assert.True(File.Exists(stuckPath));
                Assert.False(File.Exists(stuckPath + ".disabled"));
                Assert.False(File.Exists(Path.Combine(modsDir, "clone_migratable-2.0.0.jar")));
            }
        }
        finally
        {
            mainVm.Dispose();
            instances.Dispose();
        }
    }
}

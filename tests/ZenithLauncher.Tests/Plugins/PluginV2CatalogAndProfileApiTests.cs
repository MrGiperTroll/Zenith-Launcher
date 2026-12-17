using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.ViewModels;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests.Plugins;

public class PluginV2CatalogAndProfileApiTests
{
    private sealed class MockCatalogHttpClient : ICatalogHttpClient
    {
        private readonly ConcurrentDictionary<(string Method, string Url), (int Status, string Body)> _responses = new();
        private readonly List<(string Url, string? Body)> _requests = new();
        private readonly ConcurrentDictionary<string, byte[]> _downloads = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<(string Url, string? Body)> Requests => _requests;

        public void MapResponse(HttpMethod method, string url, int status, string body) =>
            _responses[(method.Method, url)] = (status, body);

        public void MapDownload(string url, byte[] content) =>
            _downloads[url] = content;

        public Func<HttpMethod, string, string?, (int Status, string Body)?>? DynamicHandler { get; set; }

        public Task<(int StatusCode, string Body)> SendAsync(
            HttpMethod method,
            string url,
            string? jsonBody = null,
            IReadOnlyDictionary<string, string>? headers = null,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            lock (_requests)
                _requests.Add((url, jsonBody));

            if (DynamicHandler != null)
            {
                var dyn = DynamicHandler(method, url, jsonBody);
                if (dyn.HasValue)
                    return Task.FromResult(dyn.Value);
            }

            if (_responses.TryGetValue((method.Method, url), out var hit))
                return Task.FromResult(hit);

            return Task.FromResult((404, "{}"));
        }

        public async Task DownloadToStreamAsync(
            string url,
            Stream destination,
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (!_downloads.TryGetValue(url, out var bytes))
                throw new HttpRequestException($"Mock download URL not found: {url}");

            progress?.Report(0.25);
            await destination.WriteAsync(bytes.AsMemory(0, bytes.Length), ct);
            progress?.Report(1.0);
        }
    }

    [AvaloniaFact]
    public async Task JsCatalogApi_IdentifiesModsViaHashesAndFallback_AndInstallsReplacementSafely()
    {
        using var scope = new TempAppDataScope();
        var instanceService = new InstanceService();
        var accountService = new FakeAccountService();
        var inst = await instanceService.CreateInstanceAsync("CatalogPack", "1.21.4", "Fabric", "0.16.10");
        Assert.NotNull(inst);

        var modsDir = Path.Combine(inst!.Path, "mods");
        await CreateFakeFabricModJarAsync(modsDir, "sodium-old.jar", "sodium", "Sodium", "0.5.8");
        var oldJarPath = Path.Combine(modsDir, "sodium-old.jar");
        var oldBytes = await File.ReadAllBytesAsync(oldJarPath, TestContext.Current.CancellationToken);
        var oldSha512 = Convert.ToHexStringLower(SHA512.HashData(oldBytes));

        await CreateFakeFabricModJarAsync(modsDir, "iris-custom.jar", "iris", "Iris Shaders", "1.7.0");
        var searchOnlyPath = Path.Combine(modsDir, "iris-custom.jar");

        var newBytes = Encoding.UTF8.GetBytes("PK\x03\x04-fake-sodium-1.21.4-jar-content");
        var newSha512 = Convert.ToHexStringLower(SHA512.HashData(newBytes));
        var newUrl = "https://cdn.modrinth.com/data/AANobbMI/versions/v065/sodium-fabric-0.6.5+mc1.21.4.jar";

        var mockHttp = new MockCatalogHttpClient();
        mockHttp.MapDownload(newUrl, newBytes);
        mockHttp.DynamicHandler = (method, url, body) =>
        {
            if (method == HttpMethod.Post && url == "https://api.modrinth.com/v2/version_files" && body != null)
            {
                if (body.Contains("sha512") && body.Contains(oldSha512, StringComparison.OrdinalIgnoreCase))
                {
                    return (200, JsonSerializer.Serialize(new Dictionary<string, object>
                    {
                        [oldSha512] = new { id = "v058", project_id = "AANobbMI", version_number = "0.5.8" }
                    }));
                }
                return (200, "{}");
            }
            if (method == HttpMethod.Get && url.StartsWith("https://api.modrinth.com/v2/projects?ids="))
            {
                return (200, """[{"id":"AANobbMI","slug":"sodium","title":"Sodium"}]""");
            }
            if (method == HttpMethod.Get && url.StartsWith("https://api.modrinth.com/v2/search?") && url.Contains("iris"))
            {
                return (200, """{"hits":[{"project_id":"YL57xq9U","slug":"iris","title":"Iris Shaders"}]}""");
            }
            if (method == HttpMethod.Get && url.StartsWith("https://api.modrinth.com/v2/project/AANobbMI/version"))
            {
                return (200, JsonSerializer.Serialize(new[]
                {
                    new
                    {
                        id = "v065",
                        version_number = "0.6.5+mc1.21.4",
                        version_type = "release",
                        game_versions = new[] { "1.21.4" },
                        loaders = new[] { "fabric" },
                        files = new[]
                        {
                            new
                            {
                                primary = true,
                                filename = "sodium-fabric-0.6.5+mc1.21.4.jar",
                                url = newUrl,
                                size = newBytes.Length,
                                hashes = new { sha512 = newSha512 }
                            }
                        }
                    }
                }));
            }
            return null;
        };

        var mutatedIds = new List<string>();
        var host = new PluginHostBridge(
            instanceService,
            accountService,
            onInstanceMutated: id => mutatedIds.Add(id),
            catalogHttpClient: mockHttp);

        var manager = new PluginManager();
        manager.TrustConfirmationHandler = req =>
        {
            req.Completion.TrySetResult(true);
            return req.Completion.Task;
        };
        manager.Initialize(host, seedBundledPlugins: false);

        var jsPath = Path.Combine(scope.Dir, "catalog-v2.js");
        await File.WriteAllTextAsync(jsPath, $$"""
            export const manifest = {
                id: "catalog-v2",
                name: "Catalog V2",
                version: "1.0.0",
                permissions: ["network", "fs.instances"]
            };
            export const settings = [
                { key: "run", type: "button", title: "Run", buttonText: "Run" },
                { key: "badHash", type: "button", title: "BadHash", buttonText: "BadHash" }
            ];
            export function register(api) {
                api.onSettingButton("run", async () => {
                    const idMap = await api.catalog.identifyMods([{{JsonSerializer.Serialize(oldJarPath)}}, {{JsonSerializer.Serialize(searchOnlyPath)}}]);
                    api.config.set("oldSource", idMap[{{JsonSerializer.Serialize(oldJarPath)}}].source);
                    api.config.set("oldProject", idMap[{{JsonSerializer.Serialize(oldJarPath)}}].projectId);
                    api.config.set("irisSource", idMap[{{JsonSerializer.Serialize(searchOnlyPath)}}].source);

                    const foundVer = await api.catalog.findCompatibleVersion({
                        projectId: "AANobbMI",
                        gameVersion: "1.21.4",
                        loader: "Fabric"
                    });
                    api.config.set("foundVersion", foundVer ? foundVer.versionNumber : "");

                    const progressValues = [];
                    const installRes = await api.catalog.installMod({
                        instanceId: {{JsonSerializer.Serialize(inst.Id)}},
                        version: foundVer,
                        replaceFileName: "sodium-old.jar"
                    }, (p) => progressValues.push(p));

                    api.config.set("installOk", installRes.success);
                    api.config.set("backupPath", installRes.backupFilePath || "");
                    api.config.set("progressCount", progressValues.length);
                    api.config.set("done", true);
                });

                api.onSettingButton("badHash", async () => {
                    const badRes = await api.catalog.installMod({
                        instanceId: {{JsonSerializer.Serialize(inst.Id)}},
                        fileName: "broken.jar",
                        downloadUrl: {{JsonSerializer.Serialize(newUrl)}},
                        expectedSha512: "0000000000000000000000000000000000000000000000000000000000000000"
                    });
                    api.config.set("badOk", badRes.success);
                    api.config.set("badErr", badRes.error || "");
                });
            }
            """, TestContext.Current.CancellationToken);

        Assert.True(await manager.InstallFromFileAsync(jsPath));
        var pluginEntry = Assert.Single(manager.Plugins);
        pluginEntry.Settings.Single(s => s.Key == "run").TriggerButtonCommand.Execute(null);
        await WaitUntilAsync(() => PluginHostFsOperations.LoadPluginConfig("catalog-v2").ContainsKey("done"));

        var cfg = PluginHostFsOperations.LoadPluginConfig("catalog-v2");
        Assert.Equal("modrinth", cfg["oldSource"].GetString());
        Assert.Equal("AANobbMI", cfg["oldProject"].GetString());
        Assert.Equal("modrinth-search", cfg["irisSource"].GetString());
        Assert.Equal("0.6.5+mc1.21.4", cfg["foundVersion"].GetString());
        Assert.True(cfg["installOk"].GetBoolean());
        Assert.True(cfg["progressCount"].GetInt32() > 0);

        var installedPath = Path.Combine(modsDir, "sodium-fabric-0.6.5+mc1.21.4.jar");
        Assert.True(File.Exists(installedPath));
        Assert.False(File.Exists(oldJarPath));

        // Backup must live strictly outside mods/ inside .zenith_backups/mods/ so ModConflictAudit reports 0 issues
        var backupPath = cfg["backupPath"].GetString();
        Assert.False(string.IsNullOrEmpty(backupPath));
        Assert.True(File.Exists(backupPath));
        Assert.Contains($"{Path.DirectorySeparatorChar}.zenith_backups{Path.DirectorySeparatorChar}mods{Path.DirectorySeparatorChar}", backupPath);
        Assert.Empty(ModConflictAudit.AnalyzeDirectory(modsDir));

        // Registry marked installed
        var regMap = ContentInstalledRegistry.LoadMap(inst.Path);
        Assert.True(regMap.TryGetValue("AANobbMI", out var mappedFile) && mappedFile == "sodium-fabric-0.6.5+mc1.21.4.jar");
        Assert.Contains(inst.Id, mutatedIds);

        // Verify SHA-512 mismatch fails safely without writing partial jar
        pluginEntry.Settings.Single(s => s.Key == "badHash").TriggerButtonCommand.Execute(null);
        await WaitUntilAsync(() => PluginHostFsOperations.LoadPluginConfig("catalog-v2").ContainsKey("badErr"));
        var cfg2 = PluginHostFsOperations.LoadPluginConfig("catalog-v2");
        Assert.False(cfg2["badOk"].GetBoolean());
        Assert.False(File.Exists(Path.Combine(modsDir, "broken.jar")));
    }

    [AvaloniaFact]
    public async Task JavaAndProfileApis_EnforcePermissionsSecurityAndSettingsSync()
    {
        using var scope = new TempAppDataScope();
        var fakeJdk21 = Path.Combine(scope.Dir, "runtime", "jdk-21.0.5");
        Directory.CreateDirectory(Path.Combine(fakeJdk21, "bin"));
        Directory.CreateDirectory(Path.Combine(fakeJdk21, "lib"));
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(Path.Combine(fakeJdk21, "bin", "javaw.exe"), string.Empty, ct);
        await File.WriteAllTextAsync(Path.Combine(fakeJdk21, "lib", "jvm.cfg"), "-server KNOWN\n", ct);
        await File.WriteAllTextAsync(Path.Combine(fakeJdk21, "release"), "JAVA_VERSION=\"21.0.5\"\nOS_ARCH=\"amd64\"\n", ct);

        var instanceService = new InstanceService();
        var accountService = new FakeAccountService();
        var inst = await instanceService.CreateInstanceAsync("ProfileOps", "1.20.1", "Vanilla", "");
        Assert.NotNull(inst);

        Directory.CreateDirectory(Path.Combine(inst!.Path, "logs"));
        Directory.CreateDirectory(Path.Combine(inst.Path, "mods"));
        await CreateFakeFabricModJarAsync(Path.Combine(inst.Path, "mods"), "sample.jar", "sample", "Sample Mod", "1.0.0");
        await File.WriteAllTextAsync(Path.Combine(inst.Path, "logs", "latest.log"), "crash line\n", ct);
        await File.WriteAllTextAsync(Path.Combine(inst.Path, "mods", "bad.exe"), "mz", ct);

        var openedFiles = new List<string>();
        var host = new PluginHostBridge(
            instanceService,
            accountService,
            openFile: path => { openedFiles.Add(path); return true; },
            javaInventory: new JavaInventoryService(scope.Dir));

        var manager = new PluginManager();
        manager.TrustConfirmationHandler = req =>
        {
            req.Completion.TrySetResult(true);
            return req.Completion.Task;
        };
        manager.Initialize(host, seedBundledPlugins: false);

        var jsPath = Path.Combine(scope.Dir, "profile-ops.js");
        await File.WriteAllTextAsync(jsPath, $$"""
            export const manifest = {
                id: "profile-ops",
                name: "Profile Ops",
                version: "1.0.0",
                permissions: ["fs.instances"]
            };
            export const settings = [{ key: "test", type: "button", title: "Test", buttonText: "Test" }];
            export function register(api) {
                api.onSettingButton("test", async () => {
                    api.config.set("rec21", api.java.getRecommendedMajor("1.21.4"));
                    api.config.set("rec17", api.java.getRecommendedMajor("1.20.1"));
                    const javas = await api.java.listInstalled();
                    api.config.set("hasFake21", javas.some(j => j.majorVersion === 21 && j.source === "ZenithRuntime" && j.isValid));

                    api.config.set("openLogOk", api.instances.openFile({{JsonSerializer.Serialize(inst.Id)}}, "logs/latest.log"));
                    api.config.set("openMissingLog", api.instances.openFile({{JsonSerializer.Serialize(inst.Id)}}, "logs/missing.log"));

                    let blockedExt = false;
                    try { api.instances.openFile({{JsonSerializer.Serialize(inst.Id)}}, "mods/bad.exe"); } catch { blockedExt = true; }
                    let blockedTraversal = false;
                    try { api.instances.openFile({{JsonSerializer.Serialize(inst.Id)}}, "../launcher.log"); } catch { blockedTraversal = true; }
                    api.config.set("blockedExt", blockedExt);
                    api.config.set("blockedTraversal", blockedTraversal);

                    const updated = await api.instances.updateSettings({{JsonSerializer.Serialize(inst.Id)}}, {
                        gameVersion: "1.21.4",
                        loaderType: "fabric",
                        loaderVersion: "0.16.10",
                        minRamMb: 1024,
                        ramMb: 4096,
                        jvmArgs: "-XX:+UseG1GC -javaagent:evil.jar -agentlib:jdwp"
                    });
                    api.config.set("updated", updated);

                    const readBack = api.instances.getSettings({{JsonSerializer.Serialize(inst.Id)}});
                    api.config.set("verAfter", readBack.gameVersion);
                    api.config.set("loaderAfter", readBack.loaderType);
                    const audit = api.instances.auditMods({{JsonSerializer.Serialize(inst.Id)}});
                    api.config.set("auditTotal", audit ? audit.totalEnabledMods : -1);
                    api.config.set("done", true);
                });
            }
            """, ct);

        Assert.True(await manager.InstallFromFileAsync(jsPath));
        var entry = Assert.Single(manager.Plugins);
        entry.Settings.Single(s => s.Key == "test").TriggerButtonCommand.Execute(null);
        await WaitUntilAsync(() => PluginHostFsOperations.LoadPluginConfig("profile-ops").ContainsKey("done"));

        var cfg = PluginHostFsOperations.LoadPluginConfig("profile-ops");
        Assert.Equal(21, cfg["rec21"].GetInt32());
        Assert.Equal(17, cfg["rec17"].GetInt32());
        Assert.True(cfg["hasFake21"].GetBoolean());
        Assert.True(cfg["openLogOk"].GetBoolean());
        Assert.False(cfg["openMissingLog"].GetBoolean());
        Assert.True(cfg["blockedExt"].GetBoolean());
        Assert.True(cfg["blockedTraversal"].GetBoolean());
        Assert.Single(openedFiles);
        Assert.True(cfg["updated"].GetBoolean());
        Assert.Equal("1.21.4", cfg["verAfter"].GetString());
        Assert.Equal("Fabric", cfg["loaderAfter"].GetString());
        Assert.Equal(1, cfg["auditTotal"].GetInt32());

        // JavaMode must NOT be altered when not passed in updateSettings
        Assert.Null(inst.JavaMode);
        Assert.Equal("1.21.4", inst.Version);
        Assert.Equal("Fabric", inst.LoaderType);
        Assert.Equal("0.16.10", inst.LoaderVersion);
        Assert.Equal(1024, inst.MinRamMb);
        Assert.Equal(4096, inst.RamMb);
        // -javaagent and -agentlib must be filtered without jvm.advanced
        Assert.Equal("-XX:+UseG1GC", inst.JvmArgs);
        Assert.Contains(manager.GetAuditLog("profile-ops"), a => a.Action == "jvm.filter" && a.Outcome == PluginAuditOutcome.Filtered);

        // Plugin with jvm.advanced keeps advanced JVM flags
        var advJsPath = Path.Combine(scope.Dir, "profile-adv.js");
        await File.WriteAllTextAsync(advJsPath, $$"""
            export const manifest = {
                id: "profile-adv",
                name: "Profile Adv",
                version: "1.0.0",
                permissions: ["fs.instances", "jvm.advanced"]
            };
            export const settings = [{ key: "adv", type: "button", title: "Adv", buttonText: "Adv" }];
            export function register(api) {
                api.onSettingButton("adv", async () => {
                    await api.instances.updateSettings({{JsonSerializer.Serialize(inst.Id)}}, {
                        jvmArgs: "-XX:+UseG1GC -javaagent:profiler.jar"
                    });
                    api.config.set("advDone", true);
                });
            }
            """, ct);
        Assert.True(await manager.InstallFromFileAsync(advJsPath));
        var advEntry = manager.Plugins.Single(p => p.Id == "profile-adv");
        advEntry.Settings.Single(s => s.Key == "adv").TriggerButtonCommand.Execute(null);
        await WaitUntilAsync(() => PluginHostFsOperations.LoadPluginConfig("profile-adv").ContainsKey("advDone"));
        Assert.Equal("-XX:+UseG1GC -javaagent:profiler.jar", inst.JvmArgs);
    }

    [AvaloniaFact]
    public async Task EditInstanceSyncAndMainWindowRefreshState_PreserveLiveFlagsAndSyncUi()
    {
        using var scope = new TempAppDataScope();
        var instanceService = new InstanceService();
        var accountService = new FakeAccountService();
        var mainVm = new MainWindowViewModel(new FakeLaunchService(), instanceService, accountService, initializeDiscordRpc: false);

        var inst = await instanceService.CreateInstanceAsync("LiveSyncPack", "1.20.1", "Vanilla", "");
        Assert.NotNull(inst);

        inst!.IsRunning = true;
        inst.IsLaunching = true;
        mainVm.RefreshState();
        Assert.True(inst.IsRunning);
        Assert.True(inst.IsLaunching);

        var editVm = new EditInstanceViewModel(inst, mainVm, instanceService);
        Assert.False(editVm.HasModsSupport);
        Assert.Equal(17, editVm.RequiredJavaMajor);

        // Mutate via PluginHostBridge directly
        await CreateFakeFabricModJarAsync(Path.Combine(inst.Path, "mods"), "fabric-api.jar", "fabric-api", "Fabric API", "0.100.0");
        var host = new PluginHostBridge(
            instanceService,
            accountService,
            onInstanceMutated: _ => editVm.SyncExternalInstanceChanges());

        var fakeJavaBinDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "Java21", "bin"));
        var fakeJavawPath = Path.Combine(fakeJavaBinDir.FullName, "javaw.exe");
        await File.WriteAllTextAsync(fakeJavawPath, string.Empty, TestContext.Current.CancellationToken);

        Assert.True(await host.UpdateInstanceSettingsAsync(inst.Id, new PluginInstanceSettingsUpdate
        {
            GameVersion = "1.21.4",
            LoaderType = "Fabric",
            LoaderVersion = "0.16.10",
            RamMb = 3072,
            JavaMode = "Custom",
            CustomJavaPath = fakeJavawPath
        }));

        await WaitUntilAsync(() => editVm.ModList.Entries.Count == 1);
        Dispatcher.UIThread.RunJobs();

        Assert.True(editVm.HasModsSupport);
        Assert.True(editVm.HasShaderSupport);
        Assert.Equal(21, editVm.RequiredJavaMajor);
        Assert.Equal(3072, editVm.RamMb);
        Assert.Equal("Custom", editVm.SelectedJavaMode);
        Assert.Equal(fakeJavawPath, editVm.CustomJavaPath);
    }

    [Fact]
    public async Task CatalogModResolver_ResolvesUnderscoreDependencies_ViaRequesterGraphSlugAndCurseForgeRanking()
    {
        using var scope = new TempAppDataScope();
        var modsDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "mods"));
        var requesterPath = Path.Combine(modsDir.FullName, "jei-1.20.1-forge-15.75.0.244.jar");
        await File.WriteAllBytesAsync(requesterPath, new byte[] { 10, 20, 30, 40 }, TestContext.Current.CancellationToken);
        var requesterSha512 = Convert.ToHexStringLower(SHA512.HashData(File.ReadAllBytes(requesterPath)));

        var depJarBytes = new byte[] { 55, 66, 77, 88 };
        var depSha512 = Convert.ToHexStringLower(SHA512.HashData(depJarBytes));
        var mock = new TieredMockHttpClient(
            requesterSha512: requesterSha512,
            depSha512: depSha512,
            depLen: depJarBytes.Length);

        var resolver = new CatalogModResolverService(mock);

        // 1. Tier 0: RequesterFilePath + VersionRange picks 0.7.3 (within [0.6.10,1.0.0)) over 1.0.5 release
        var viaGraph = await resolver.FindCompatibleVersionAsync(new PluginCatalogFindRequest
        {
            ModId = "mezz_config",
            Query = "mezz_config",
            RequesterFilePath = requesterPath,
            VersionRange = "[0.6.10,1.0.0)",
            GameVersion = "1.20.1",
            Loader = "Forge"
        }, TestContext.Current.CancellationToken);

        Assert.NotNull(viaGraph);
        Assert.Equal("7tEfOcA7", viaGraph!.ProjectId);
        Assert.Equal("0.7.3", viaGraph.VersionNumber);
        Assert.Equal("mezz_config-1.20.1-forge-0.7.3.jar", viaGraph.FileName);

        // 2. Tier 1: Direct Modrinth slug lookup works for underscore modId when raw /search?query=mezz_config yields 0 hits
        mock.EnableDirectSlugLookup = true;
        var viaSlug = await resolver.FindCompatibleVersionAsync(new PluginCatalogFindRequest
        {
            ModId = "mezz_config",
            Query = "mezz_config",
            GameVersion = "1.20.1",
            Loader = "Forge"
        }, TestContext.Current.CancellationToken);

        Assert.NotNull(viaSlug);
        Assert.Equal("7tEfOcA7", viaSlug!.ProjectId);

        // 3. Tier 2: Spaced search fallback ("mezz config") works even if direct /project/{slug} returns 404
        mock.EnableDirectSlugLookup = false;
        var viaSpacedSearch = await resolver.FindCompatibleVersionAsync(new PluginCatalogFindRequest
        {
            ModId = "mezz_config",
            Query = "mezz_config",
            GameVersion = "1.20.1",
            Loader = "Forge"
        }, TestContext.Current.CancellationToken);

        Assert.NotNull(viaSpacedSearch);
        Assert.Equal("7tEfOcA7", viaSpacedSearch!.ProjectId);

        // 4. Tier 3: CurseForge fallback picks exact slug & high-download official project over low-download clone
        var viaCf = await resolver.FindCompatibleVersionAsync(new PluginCatalogFindRequest
        {
            ModId = "custom_lib",
            Query = "custom_lib",
            GameVersion = "1.20.1",
            Loader = "Forge"
        }, TestContext.Current.CancellationToken);

        Assert.NotNull(viaCf);
        Assert.Equal("curseforge", viaCf!.Source);
        Assert.Equal("900002", viaCf.ProjectId);
        Assert.Equal("customlib-1.20.1-2.0.0.jar", viaCf.FileName);
    }

    [Fact]
    public async Task CatalogModResolver_FabricApiSubmodule_RedirectsWhenMissingAndReturnsNullWhenFabricApiInstalled()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var modsDir = Path.Combine(scope.Dir, "mods");
        Directory.CreateDirectory(modsDir);

        var requesterPath = Path.Combine(modsDir, "some_mod-1.0.0.jar");
        await CreateFakeFabricModJarAsync(modsDir, "some_mod-1.0.0.jar", "some_mod", "Some Mod", "1.0.0");

        Assert.True(CatalogModResolverService.IsFabricApiSubmodule("fabric-resource-loader-v0"));
        Assert.True(CatalogModResolverService.IsFabricApiSubmodule("fabric-api-base"));
        Assert.True(CatalogModResolverService.IsFabricApiSubmodule("fabric-lifecycle-events-v1"));
        Assert.False(CatalogModResolverService.IsFabricApiSubmodule("fabric-api"));
        Assert.False(CatalogModResolverService.IsFabricApiSubmodule("fabric-language-kotlin"));

        var mock = new MockCatalogHttpClient
        {
            DynamicHandler = (method, url, _) =>
            {
                if (method == HttpMethod.Get && url.StartsWith("https://api.modrinth.com/v2/project/P7dR8mSH/version", StringComparison.OrdinalIgnoreCase))
                {
                    return (200, JsonSerializer.Serialize(new[]
                    {
                        new
                        {
                            id = "fapi_v1",
                            version_number = "0.105.0+1.21.1",
                            version_type = "release",
                            game_versions = new[] { "1.21.1" },
                            loaders = new[] { "fabric" },
                            files = new[]
                            {
                                new { primary = true, filename = "fabric-api-0.105.0+1.21.1.jar", url = "https://cdn.modrinth.com/data/P7dR8mSH/fabric-api.jar", size = 1024, hashes = new { sha512 = "abc" } }
                            }
                        }
                    }));
                }
                return null;
            }
        };

        var resolver = new CatalogModResolverService(mock);

        // 1. When fabric-api is NOT installed in mods/, fabric-resource-loader-v0 must redirect to fabric-api (P7dR8mSH)
        var resolved = await resolver.FindCompatibleVersionAsync(new PluginCatalogFindRequest
        {
            ModId = "fabric-resource-loader-v0",
            Query = "fabric-resource-loader-v0",
            RequesterFilePath = requesterPath,
            VersionRange = ">=1.1.0",
            GameVersion = "1.21.1",
            Loader = "Fabric"
        }, ct);

        Assert.NotNull(resolved);
        Assert.Equal("P7dR8mSH", resolved!.ProjectId);
        Assert.Equal("fabric-api-0.105.0+1.21.1.jar", resolved.FileName);

        // 2. When fabric-api IS already installed in mods/, do NOT return a bogus installable submodule
        await CreateFakeFabricModJarAsync(modsDir, "fabric-api-0.105.0+1.21.1.jar", "fabric-api", "Fabric API", "0.105.0+1.21.1");

        var blocked = await resolver.FindCompatibleVersionAsync(new PluginCatalogFindRequest
        {
            ModId = "fabric-resource-loader-v0",
            Query = "fabric-resource-loader-v0",
            RequesterFilePath = requesterPath,
            VersionRange = ">=1.1.0",
            GameVersion = "1.21.1",
            Loader = "Fabric"
        }, ct);

        Assert.Null(blocked);
    }

    private sealed class TieredMockHttpClient : ICatalogHttpClient
    {
        private readonly string _requesterSha512;
        private readonly string _depSha512;
        private readonly int _depLen;

        public bool EnableDirectSlugLookup { get; set; }

        public TieredMockHttpClient(string requesterSha512, string depSha512, int depLen)
        {
            _requesterSha512 = requesterSha512;
            _depSha512 = depSha512;
            _depLen = depLen;
        }

        public Task<(int StatusCode, string Body)> SendAsync(HttpMethod method, string url, string? jsonBody = null, IReadOnlyDictionary<string, string>? headers = null, CancellationToken ct = default)
        {
            if (method == HttpMethod.Post && url == "https://api.modrinth.com/v2/version_files" && jsonBody != null)
            {
                if (jsonBody.Contains(_requesterSha512, StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult((200, JsonSerializer.Serialize(new Dictionary<string, object>
                    {
                        [_requesterSha512] = new { id = "8v3RFqan", project_id = "u6dRKJwZ", version_number = "15.75.0.244" }
                    })));
                }
                return Task.FromResult((200, "{}"));
            }

            if (method == HttpMethod.Get && url == "https://api.modrinth.com/v2/version/8v3RFqan")
            {
                return Task.FromResult((200, JsonSerializer.Serialize(new
                {
                    id = "8v3RFqan",
                    dependencies = new[]
                    {
                        new { project_id = "BOHUKqOz", dependency_type = "optional" },
                        new { project_id = "7tEfOcA7", dependency_type = "required" }
                    }
                })));
            }

            if (method == HttpMethod.Get && url.StartsWith("https://api.modrinth.com/v2/projects?ids="))
            {
                return Task.FromResult((200, JsonSerializer.Serialize(new[]
                {
                    new { id = "BOHUKqOz", slug = "mezzconfiggui", title = "MezzConfigGUI" },
                    new { id = "7tEfOcA7", slug = "mezzconfig", title = "MezzConfig" }
                })));
            }

            if (method == HttpMethod.Get && url == "https://api.modrinth.com/v2/project/mezzconfig")
            {
                if (!EnableDirectSlugLookup)
                    return Task.FromResult((404, "{}"));

                return Task.FromResult((200, JsonSerializer.Serialize(new
                {
                    id = "7tEfOcA7",
                    slug = "mezzconfig",
                    title = "MezzConfig",
                    project_type = "mod"
                })));
            }

            if (method == HttpMethod.Get && url.StartsWith("https://api.modrinth.com/v2/project/7tEfOcA7/version"))
            {
                return Task.FromResult((200, JsonSerializer.Serialize(new[]
                {
                    new
                    {
                        id = "v_new",
                        version_number = "1.0.5",
                        version_type = "release",
                        game_versions = new[] { "1.20.1" },
                        loaders = new[] { "forge" },
                        files = new[]
                        {
                            new { primary = true, filename = "mezz_config-1.20.1-forge-1.0.5.jar", url = "https://cdn.modrinth.com/data/7tEfOcA7/1.0.5.jar", size = _depLen, hashes = new { sha512 = _depSha512 } }
                        }
                    },
                    new
                    {
                        id = "v_match",
                        version_number = "0.7.3",
                        version_type = "beta",
                        game_versions = new[] { "1.20.1" },
                        loaders = new[] { "forge" },
                        files = new[]
                        {
                            new { primary = true, filename = "mezz_config-1.20.1-forge-0.7.3.jar", url = "https://cdn.modrinth.com/data/7tEfOcA7/0.7.3.jar", size = _depLen, hashes = new { sha512 = _depSha512 } }
                        }
                    }
                })));
            }

            if (method == HttpMethod.Get && url.StartsWith("https://api.modrinth.com/v2/search?"))
            {
                // Mimic real Modrinth: raw underscore "mezz_config" yields 0 hits; spaced "mezz config" finds MezzConfig
                if (url.Contains("query=mezz%20config", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult((200, JsonSerializer.Serialize(new
                    {
                        hits = new[]
                        {
                            new { project_id = "7tEfOcA7", slug = "mezzconfig", title = "MezzConfig", downloads = 4600000L, categories = new[] { "forge", "library" } }
                        }
                    })));
                }
                return Task.FromResult((200, "{\"hits\":[]}"));
            }

            if (method == HttpMethod.Get && url.Contains("/mods/search?", StringComparison.Ordinal) &&
                (url.Contains("custom", StringComparison.OrdinalIgnoreCase)))
            {
                return Task.FromResult((200, JsonSerializer.Serialize(new
                {
                    data = new[]
                    {
                        new { id = 900001L, slug = "customlib-unofficial-fork", name = "CustomLib Fork", downloadCount = 122d },
                        new { id = 900002L, slug = "customlib", name = "CustomLib", downloadCount = 500000d }
                    }
                })));
            }

            if (method == HttpMethod.Get && url.Contains("/mods/900002/files", StringComparison.Ordinal))
            {
                return Task.FromResult((200, JsonSerializer.Serialize(new
                {
                    data = new[]
                    {
                        new
                        {
                            id = 55001L,
                            displayName = "2.0.0",
                            fileName = "customlib-1.20.1-2.0.0.jar",
                            downloadUrl = "https://edge.forgecdn.net/files/55/1/customlib-1.20.1-2.0.0.jar",
                            fileLength = (long)_depLen,
                            gameVersions = new[] { "1.20.1", "Forge" },
                            hashes = new[] { new { algo = 1, value = "abc123" } }
                        }
                    }
                })));
            }

            return Task.FromResult((404, "{}"));
        }

        public Task DownloadToStreamAsync(string url, Stream destination, IProgress<double>? progress = null, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    [Fact]
    public async Task InstallResolvedModAsync_RollsBackBackupsOnMoveFailureOrCancel_AndNeverOverwritesBackups()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instanceDir = Path.Combine(scope.Dir, "instances", "RollbackPack");
        var modsDir = Path.Combine(instanceDir, "mods");
        var backupDir = Path.Combine(instanceDir, ".zenith_backups", "mods");
        Directory.CreateDirectory(modsDir);

        var oldModPath = Path.Combine(modsDir, "old-mod.jar");
        var existingDestPath = Path.Combine(modsDir, "new-mod.jar");
        await File.WriteAllTextAsync(oldModPath, "old-content", ct);
        await File.WriteAllTextAsync(existingDestPath, "dest-content", ct);

        var mockHttp = new MockCatalogHttpClient();
        mockHttp.MapDownload("https://cdn.example.com/new-mod.jar", new byte[] { 1, 2, 3, 4 });
        var resolver = new CatalogModResolverService(mockHttp);
        var instance = new InstanceModel { Id = "rollback-inst", Name = "RollbackPack", Path = instanceDir };

        // 1. Move failure must restore BOTH backups back to mods/
        resolver.MoveFileForTest = (_, _) => throw new IOException("disk full");
        var failRes = await resolver.InstallResolvedModAsync(instance, new PluginCatalogInstallRequest
        {
            InstanceId = instance.Id,
            DownloadUrl = "https://cdn.example.com/new-mod.jar",
            FileName = "new-mod.jar",
            ReplaceFileName = "old-mod.jar"
        }, ct: ct);

        Assert.False(failRes.Success);
        Assert.Contains("disk full", failRes.Error ?? "");
        Assert.True(File.Exists(oldModPath));
        Assert.Equal("old-content", await File.ReadAllTextAsync(oldModPath, ct));
        Assert.True(File.Exists(existingDestPath));
        Assert.Equal("dest-content", await File.ReadAllTextAsync(existingDestPath, ct));
        Assert.Empty(Directory.GetFiles(backupDir));

        // 2. Cancellation during replacement must also restore backups to mods/
        using var cancelCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        resolver.MoveFileForTest = (_, _) =>
        {
            cancelCts.Cancel();
            cancelCts.Token.ThrowIfCancellationRequested();
        };
        await Assert.ThrowsAsync<OperationCanceledException>(() => resolver.InstallResolvedModAsync(instance, new PluginCatalogInstallRequest
        {
            InstanceId = instance.Id,
            DownloadUrl = "https://cdn.example.com/new-mod.jar",
            FileName = "new-mod.jar",
            ReplaceFileName = "old-mod.jar"
        }, ct: cancelCts.Token));

        Assert.True(File.Exists(oldModPath));
        Assert.True(File.Exists(existingDestPath));
        Assert.Empty(Directory.GetFiles(backupDir));

        // 3. Repeated replacements create unique backup files instead of overwriting
        resolver.MoveFileForTest = null;
        var ok1 = await resolver.InstallResolvedModAsync(instance, new PluginCatalogInstallRequest
        {
            InstanceId = instance.Id,
            DownloadUrl = "https://cdn.example.com/new-mod.jar",
            FileName = "new-mod.jar",
            ReplaceFileName = "old-mod.jar"
        }, ct: ct);
        Assert.True(ok1.Success);

        var ok2 = await resolver.InstallResolvedModAsync(instance, new PluginCatalogInstallRequest
        {
            InstanceId = instance.Id,
            DownloadUrl = "https://cdn.example.com/new-mod.jar",
            FileName = "new-mod.jar"
        }, ct: ct);
        Assert.True(ok2.Success);
        Assert.Equal(3, Directory.GetFiles(backupDir).Length);
    }

    [Fact]
    public async Task FindCompatibleVersionAsync_WithVersionRange_DoesNotReturnOutOfRangeModrinthVersion()
    {
        var ct = TestContext.Current.CancellationToken;
        var mock = new MockCatalogHttpClient
        {
            DynamicHandler = (method, url, _) =>
            {
                if (method == HttpMethod.Get && url.StartsWith("https://api.modrinth.com/v2/search?", StringComparison.OrdinalIgnoreCase))
                {
                    return (200, JsonSerializer.Serialize(new
                    {
                        hits = new[]
                        {
                            new { project_id = "MR_WRONG", slug = "ranged-wrong", title = "Wrong Range", downloads = 10000L, categories = new[] { "fabric" } },
                            new { project_id = "MR_RIGHT", slug = "ranged-right", title = "Right Range", downloads = 5000L, categories = new[] { "fabric" } }
                        }
                    }));
                }

                if (method == HttpMethod.Get && url.StartsWith("https://api.modrinth.com/v2/project/MR_WRONG/version", StringComparison.OrdinalIgnoreCase))
                {
                    return (200, JsonSerializer.Serialize(new[]
                    {
                        new
                        {
                            id = "v100",
                            version_number = "1.0.0",
                            version_type = "release",
                            game_versions = new[] { "1.21.1" },
                            loaders = new[] { "fabric" },
                            files = new[]
                            {
                                new { primary = true, filename = "ranged-1.0.0.jar", url = "https://cdn.modrinth.com/data/MR_WRONG/1.0.0.jar", size = 100 }
                            }
                        }
                    }));
                }

                if (method == HttpMethod.Get && url.StartsWith("https://api.modrinth.com/v2/project/MR_RIGHT/version", StringComparison.OrdinalIgnoreCase))
                {
                    return (200, JsonSerializer.Serialize(new[]
                    {
                        new
                        {
                            id = "v210",
                            version_number = "2.1.0",
                            version_type = "release",
                            game_versions = new[] { "1.21.1" },
                            loaders = new[] { "fabric" },
                            files = new[]
                            {
                                new { primary = true, filename = "ranged-2.1.0.jar", url = "https://cdn.modrinth.com/data/MR_RIGHT/2.1.0.jar", size = 100 }
                            }
                        }
                    }));
                }

                if (method == HttpMethod.Get && url.Contains("/mods/search?", StringComparison.Ordinal))
                {
                    return (200, JsonSerializer.Serialize(new
                    {
                        data = new[]
                        {
                            new { id = 888001L, slug = "ranged-cf", name = "Ranged CF", downloadCount = 1000d }
                        }
                    }));
                }

                if (method == HttpMethod.Get && url.Contains("/mods/888001/files", StringComparison.Ordinal))
                {
                    return (200, JsonSerializer.Serialize(new
                    {
                        data = new[]
                        {
                            new
                            {
                                id = 77001L,
                                displayName = "3.1.0",
                                fileName = "ranged-cf-3.1.0.jar",
                                downloadUrl = "https://edge.forgecdn.net/files/77/1/ranged-cf-3.1.0.jar",
                                fileLength = 100L,
                                gameVersions = new[] { "1.21.1", "Fabric" },
                                hashes = new[] { new { algo = 1, value = "abc" } }
                            }
                        }
                    }));
                }

                return null;
            }
        };

        var resolver = new CatalogModResolverService(mock);

        // 1. First Modrinth search hit lacks [2.0.0,3.0.0) -> must skip it and pick second Modrinth hit (2.1.0)
        var secondHitMatch = await resolver.FindCompatibleVersionAsync(new PluginCatalogFindRequest
        {
            ModId = "rangedmod",
            Query = "rangedmod",
            VersionRange = "[2.0.0,3.0.0)",
            GameVersion = "1.21.1",
            Loader = "Fabric"
        }, ct);

        Assert.NotNull(secondHitMatch);
        Assert.Equal("modrinth", secondHitMatch!.Source);
        Assert.Equal("MR_RIGHT", secondHitMatch.ProjectId);
        Assert.Equal("2.1.0", secondHitMatch.VersionNumber);

        // 2. When Source == "modrinth" and no Modrinth version satisfies [3.0.0,), must return null instead of out-of-range fallback
        var modrinthOnlyMiss = await resolver.FindCompatibleVersionAsync(new PluginCatalogFindRequest
        {
            Source = "modrinth",
            ModId = "rangedmod",
            Query = "rangedmod",
            VersionRange = "[3.0.0,)",
            GameVersion = "1.21.1",
            Loader = "Fabric"
        }, ct);
        Assert.Null(modrinthOnlyMiss);

        // 3. With Source == "auto", failing Modrinth range falls through to CurseForge
        var curseForgeFallback = await resolver.FindCompatibleVersionAsync(new PluginCatalogFindRequest
        {
            ModId = "rangedmod",
            Query = "rangedmod",
            VersionRange = "[3.0.0,)",
            GameVersion = "1.21.1",
            Loader = "Fabric"
        }, ct);

        Assert.NotNull(curseForgeFallback);
        Assert.Equal("curseforge", curseForgeFallback!.Source);
        Assert.Equal("888001", curseForgeFallback.ProjectId);
        Assert.Equal("3.1.0", curseForgeFallback.VersionNumber);
    }
}

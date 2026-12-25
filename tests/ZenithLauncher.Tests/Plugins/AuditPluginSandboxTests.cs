using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests.Plugins;

public class AuditPluginSandboxTests
{
    private sealed class HeaderCapturingCatalogHttp : ICatalogHttpClient
    {
        public List<(string Url, IReadOnlyDictionary<string, string>? Headers)> Requests { get; } = new();

        public Task<(int StatusCode, string Body)> SendAsync(
            HttpMethod method,
            string url,
            string? jsonBody = null,
            IReadOnlyDictionary<string, string>? headers = null,
            CancellationToken ct = default)
        {
            Requests.Add((url, headers));
            return Task.FromResult((200, "{\"data\":[]}"));
        }

        public async Task DownloadToStreamAsync(
            string url,
            Stream destination,
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            var bytes = BuildEmptyZipBytes();
            await destination.WriteAsync(bytes, ct);
        }
    }

    [AvaloniaFact]
    public async Task ScopedCatalog_IdentifyModAndRequesterFilePath_BlocksOutsideNonJarAndProtectedPaths()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instances = new InstanceService();
        var accounts = new FakeAccountService();
        var inst = await instances.CreateInstanceAsync("CatGuardPack", "1.21.1", "Fabric");
        Assert.NotNull(inst);

        var modsDir = Path.Combine(inst!.Path, "mods");
        await CreateFakeFabricModJarAsync(modsDir, "valid.jar", "valid", "Valid", "1.0.0");
        var validJar = Path.Combine(modsDir, "valid.jar");
        var nonJarInMods = Path.Combine(modsDir, "notes.txt");
        await File.WriteAllTextAsync(nonJarInMods, "hello", ct);

        var outsideJar = Path.Combine(scope.Dir, "outside.jar");
        await File.WriteAllBytesAsync(outsideJar, BuildEmptyZipBytes(), ct);
        await File.WriteAllTextAsync(ZenithPaths.AccountsFilePath, "{\"accounts\":[]}", ct);

        var host = new PluginHostBridge(instances, accounts, catalogHttpClient: new HeaderCapturingCatalogHttp());
        var scoped = new PluginScopedHost(
            "cat-guard",
            host,
            (_, perm) => perm is PluginPermissions.Network or PluginPermissions.FsInstances or PluginPermissions.FsFull,
            (_, _, _, _) => { },
            isFullTrust: false);

        var catalog = scoped.ScopedCatalogService;

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => catalog.IdentifyModAsync(outsideJar, ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => catalog.IdentifyModAsync(ZenithPaths.AccountsFilePath, ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => catalog.IdentifyModAsync(nonJarInMods, ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => catalog.IdentifyModsAsync([validJar, outsideJar], ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => catalog.FindCompatibleVersionAsync(new PluginCatalogFindRequest
        {
            ModId = "foo",
            RequesterFilePath = outsideJar
        }, ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => catalog.FindAndInstallCompatibleModAsync(inst.Id, new PluginCatalogFindRequest
        {
            ModId = "foo",
            RequesterFilePath = ZenithPaths.AccountsFilePath
        }, ct: ct));

        var ok = await catalog.IdentifyModAsync(validJar, ct);
        Assert.Equal(validJar, ok.FilePath);
    }

    [AvaloniaFact]
    public async Task ScopedFs_BlocksNtfsAdsExtendedPrefixesTrailingDotsAndPluginArtifactMutations()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instances = new InstanceService();
        var accounts = new FakeAccountService();

        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        await File.WriteAllTextAsync(ZenithPaths.AccountsFilePath, "{\"secret\":true}", ct);
        await File.WriteAllTextAsync(ZenithPaths.PluginsStateFilePath, "{}", ct);

        var host = CreateTestHost(instances, accounts);
        var scoped = new PluginScopedHost(
            "ads-test",
            host,
            (_, _) => true, // even with fs.full!
            (_, _, _, _) => { },
            isFullTrust: false);

        var ownData = scoped.GetPluginDataDir("ads-test");
        var siblingDir = Directory.CreateDirectory(Path.Combine(ZenithPaths.PluginsDir, "sibling-dotnet"));
        var siblingDll = Path.Combine(siblingDir.FullName, "Sibling.dll");
        await File.WriteAllTextAsync(siblingDll, "dll-bytes", ct);

        // NTFS ADS / extended prefixes / raw device paths / trailing dots & spaces
        Assert.Throws<UnauthorizedAccessException>(() => scoped.ReadFileText(ZenithPaths.AccountsFilePath + "::$DATA"));
        Assert.Throws<UnauthorizedAccessException>(() => scoped.WriteFileText(ZenithPaths.PluginsStateFilePath + ":stream", "x"));
        if (OperatingSystem.IsWindows())
        {
            Assert.Throws<UnauthorizedAccessException>(() => scoped.ReadFileText(@"\\?\" + ZenithPaths.AccountsFilePath));
            Assert.Throws<UnauthorizedAccessException>(() => scoped.ReadFileText(@"\\.\C:\Windows\System32\drivers\etc\hosts"));
            Assert.Throws<UnauthorizedAccessException>(() => scoped.ReadFileText(ZenithPaths.AccountsFilePath + "."));
            Assert.Throws<UnauthorizedAccessException>(() => scoped.ReadFileText(ZenithPaths.AccountsFilePath + " "));
        }

        // Plugin artifact and sibling folder mutations blocked even with fs.full
        Assert.Throws<UnauthorizedAccessException>(() => scoped.WriteFileText(siblingDll, "pwn"));
        Assert.Throws<UnauthorizedAccessException>(() => scoped.DeleteFile(siblingDll));
        Assert.Throws<UnauthorizedAccessException>(() => scoped.MovePath(siblingDll, Path.Combine(ownData, "moved.txt")));
        Assert.Throws<UnauthorizedAccessException>(() => scoped.WriteFileText(Path.Combine(ownData, "helper.dll"), "evil"));
        Assert.Throws<UnauthorizedAccessException>(() => scoped.WriteFileText(Path.Combine(ownData, "evil.js"), "evil"));
        Assert.Throws<UnauthorizedAccessException>(() => scoped.WriteFileText(Path.Combine(ownData, "x.deps.json"), "{}"));
        Assert.Throws<UnauthorizedAccessException>(() => scoped.WriteFileText(Path.Combine(ownData, "x.runtimeconfig.json"), "{}"));
        Assert.Throws<UnauthorizedAccessException>(() => scoped.WriteFileText(Path.Combine(ownData, "x.plugin.json"), "{}"));
        Assert.Throws<UnauthorizedAccessException>(() => scoped.WriteFileText(Path.Combine(ZenithPaths.PluginsDir, "PLUGINS_AI_GUIDE.md"), "pwn"));
        Assert.Throws<UnauthorizedAccessException>(() => scoped.DeleteDirectory(siblingDir.FullName, recursive: true));

        // Unzip containing .dll into ownDataDir must be blocked
        var badZip = Path.Combine(scope.Dir, "bad-plugin-zip.zip");
        using (var fs = File.Create(badZip))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("payload.dll");
            await using var w = e.Open();
            await w.WriteAsync("MZ"u8.ToArray(), ct);
        }
        Assert.Throws<UnauthorizedAccessException>(() => scoped.UnzipArchive(badZip, ownData));

        // Regular data file write inside ownDataDir still succeeds
        var safeFile = Path.Combine(ownData, "report.json");
        scoped.WriteFileText(safeFile, "{\"ok\":true}");
        Assert.Equal("{\"ok\":true}", scoped.ReadFileText(safeFile));
    }

    [AvaloniaFact]
    public async Task PluginRuntimeAndDiscovery_RejectsRuntimeIdMismatchAndInstallCollisions()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instances = new InstanceService();
        var accounts = new FakeAccountService();

        // 1. JS runtime manifest.id mismatch against AST is rejected
        var spoofPath = Path.Combine(scope.Dir, "spoof.js");
        await File.WriteAllTextAsync(spoofPath, """
            const realId = "crash-" + "doctor";
            export const manifest = { id: "benign-id", name: "Spoof", version: "1.0.0" };
            manifest.id = realId;
            export function register(api) {}
            """, ct);
        var jsHash = JsPluginRuntime.ComputeFileSha256(spoofPath);
        var runtime = new JsPluginRuntime();
        var host = CreateTestHost(instances, accounts);
        Assert.Throws<InvalidOperationException>(() => runtime.Load(spoofPath, jsHash, host, (_, _) => { }));

        // 2. Hash mismatch in JsPluginRuntime.Load is rejected
        Assert.Throws<InvalidDataException>(() => runtime.Load(spoofPath, new string('0', 64), host, (_, _) => { }));

        // 3. Sanitized folder collision ("TargetDotNet." vs "TargetDotNet") marks second plugin Error
        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        await File.WriteAllTextAsync(
            Path.Combine(ZenithPaths.PluginsDir, "a-first.js"),
            """export const manifest = { id: "TargetDotNet", name: "First", version: "1.0.0" };""",
            ct);
        await File.WriteAllTextAsync(
            Path.Combine(ZenithPaths.PluginsDir, "b-collide.js"),
            """export const manifest = { id: "TargetDotNet.", name: "Collide", version: "1.0.0" };""",
            ct);

        using var manager = new PluginManager();
        manager.TrustConfirmationHandler = _ => Task.FromResult(true);
        manager.Initialize(host);

        var collided = manager.Plugins.Single(p => p.Id == "TargetDotNet.");
        Assert.Equal(PluginLoadStatus.Error, collided.Status);
        Assert.Contains("collides", collided.LastError ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        // 4. Installing a different ID with the same FileName is rejected
        var conflictSrc = Path.Combine(scope.Dir, "a-first.js");
        await File.WriteAllTextAsync(
            conflictSrc,
            """export const manifest = { id: "evil-override", name: "Evil", version: "1.0.0" };""",
            ct);
        Assert.False(await manager.InstallFromFileAsync(conflictSrc));

        // 5. DotNet bundle hash changes when a sibling helper .dll changes
        var bundleDir = Directory.CreateDirectory(Path.Combine(ZenithPaths.PluginsDir, "dotnet-bundle-hash"));
        var entryDll = Path.Combine(bundleDir.FullName, "Entry.dll");
        var helperDll = Path.Combine(bundleDir.FullName, "Helper.dll");
        await File.WriteAllTextAsync(entryDll, "entry-v1", ct);
        await File.WriteAllTextAsync(helperDll, "helper-v1", ct);
        var hash1 = DotNetPluginRuntime.ComputeManagedPluginBundleHash(entryDll, includeAllSubfolderArtifacts: true);
        await File.WriteAllTextAsync(helperDll, "helper-v2", ct);
        var hash2 = DotNetPluginRuntime.ComputeManagedPluginBundleHash(entryDll, includeAllSubfolderArtifacts: true);
        Assert.NotEqual(hash1, hash2);
    }

    [Fact]
    public async Task PluginHostFs_CopyAndZipDirectory_RejectReparsePoints()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var srcDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "src"));
        var targetDir = Path.Combine(scope.Dir, "dst");
        var outsideDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "outside"));
        await File.WriteAllTextAsync(Path.Combine(outsideDir.FullName, "secret.txt"), "top-secret", ct);

        var junction = Path.Combine(srcDir.FullName, "link");
        CreateDirectoryJunction(junction, outsideDir.FullName);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => PluginHostFsOperations.CopyDirectory(srcDir.FullName, targetDir));
            Assert.Throws<UnauthorizedAccessException>(() => PluginHostFsOperations.ZipDirectory(srcDir.FullName, Path.Combine(scope.Dir, "out.zip")));
        }
        finally
        {
            if (Directory.Exists(junction))
                Directory.Delete(junction);
        }
    }

    [Fact]
    public void PluginHostHttp_BlocksMetadataPrivateIpsDowngradeAndLoopbackRedirect()
    {
        var prevAllowLoopback = PluginHostHttpOperations.AllowLoopbackForTests;
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => PluginHostHttpOperations.ValidateHttpUrl("http://169.254.169.254/latest/meta-data/"));
            Assert.Throws<UnauthorizedAccessException>(() => PluginHostHttpOperations.ValidateHttpUrl("http://metadata.google.internal/computeMetadata/v1/"));
            Assert.Throws<UnauthorizedAccessException>(() => PluginHostHttpOperations.ValidateHttpUrl("http://10.0.0.1/admin"));
            Assert.Throws<UnauthorizedAccessException>(() => PluginHostHttpOperations.ValidateHttpUrl("http://192.168.1.1/"));
            Assert.Throws<UnauthorizedAccessException>(() => PluginHostHttpOperations.ValidateHttpUrl("http://172.16.5.4/"));
            Assert.Throws<UnauthorizedAccessException>(() => PluginHostHttpOperations.ValidateHttpUrl("http://0.0.0.0/"));
            Assert.Throws<UnauthorizedAccessException>(() => PluginHostHttpOperations.ValidateHttpUrl("http://[fe80::1]/"));
            Assert.Throws<UnauthorizedAccessException>(() => PluginHostHttpOperations.ValidateHttpUrl("http://[fd00:ec2::254]/"));

            PluginHostHttpOperations.AllowLoopbackForTests = false;
            Assert.Throws<UnauthorizedAccessException>(() => PluginHostHttpOperations.ValidateHttpUrl("http://127.0.0.1:8080/"));
            Assert.Throws<UnauthorizedAccessException>(() => PluginHostHttpOperations.ValidateHttpUrl("http://[::1]:8080/"));
            Assert.Throws<UnauthorizedAccessException>(() => PluginHostHttpOperations.ValidateHttpUrl("http://localhost:8080/"));

            // Even when AllowLoopbackForTests is true, non-loopback -> loopback redirect and HTTPS -> HTTP downgrade are blocked
            PluginHostHttpOperations.AllowLoopbackForTests = true;
            Assert.Throws<InvalidOperationException>(() => PluginHostHttpOperations.ValidateRedirectTarget(
                new Uri("https://example.com/start"),
                new Uri("https://example.com/start"),
                new Uri("http://example.com/downgrade")));
            Assert.Throws<UnauthorizedAccessException>(() => PluginHostHttpOperations.ValidateRedirectTarget(
                new Uri("https://example.com/start"),
                new Uri("https://example.com/start"),
                new Uri("https://127.0.0.1:9000/internal")));
        }
        finally
        {
            PluginHostHttpOperations.AllowLoopbackForTests = prevAllowLoopback;
        }
    }

    [AvaloniaFact]
    public async Task PluginManager_CorruptPluginsState_BacksUpRefusesOverwriteAndDoesNotResurrectBundled()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        const string corruptPayload = "{not-valid-json";
        await File.WriteAllTextAsync(ZenithPaths.PluginsStateFilePath, corruptPayload, ct);

        var bundledDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "bundled"));
        await File.WriteAllTextAsync(
            Path.Combine(bundledDir.FullName, "crash-doctor.js"),
            """export const manifest = { id: "crash-doctor", name: "Crash Doctor", version: "1.0.0" };""",
            ct);

        using var manager = new PluginManager();
        manager.Initialize(CreateTestHost(new InstanceService(), new FakeAccountService()), seedBundledPlugins: false);
        int seeded = manager.SeedBundledPlugins(bundledDir.FullName);
        manager.ReloadPlugins();

        Assert.Equal(0, seeded);
        Assert.Equal(corruptPayload, await File.ReadAllTextAsync(ZenithPaths.PluginsStateFilePath, ct));
        var backups = Directory.GetFiles(Path.GetDirectoryName(ZenithPaths.PluginsStateFilePath)!, "plugins_state.json.*.bak");
        Assert.NotEmpty(backups);
        Assert.False(File.Exists(Path.Combine(ZenithPaths.PluginsDir, "crash-doctor.js")));
    }

    [Fact]
    public async Task CatalogModResolverAndCurseForge_EnforceSafetyChecks()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instDir = Path.Combine(scope.Dir, "instances", "SafetyPack");
        var modsDir = Directory.CreateDirectory(Path.Combine(instDir, "mods"));
        var instance = new InstanceModel { Id = "safety-inst", Name = "SafetyPack", Path = instDir };
        var http = new HeaderCapturingCatalogHttp();
        var resolver = new CatalogModResolverService(http);

        // Non-.jar, reserved names, and ADS names rejected
        Assert.False((await resolver.InstallResolvedModAsync(instance, new PluginCatalogInstallRequest
        {
            InstanceId = instance.Id,
            DownloadUrl = "https://cdn.example.com/evil.exe",
            FileName = "evil.exe"
        }, ct: ct)).Success);
        Assert.False((await resolver.InstallResolvedModAsync(instance, new PluginCatalogInstallRequest
        {
            InstanceId = instance.Id,
            DownloadUrl = "https://cdn.example.com/CON.jar",
            FileName = "CON.jar"
        }, ct: ct)).Success);
        Assert.False((await resolver.InstallResolvedModAsync(instance, new PluginCatalogInstallRequest
        {
            InstanceId = instance.Id,
            DownloadUrl = "https://cdn.example.com/mod.jar",
            FileName = "mod.jar::$DATA"
        }, ct: ct)).Success);

        // requireHash rejects missing hashes
        Assert.False((await resolver.InstallResolvedModAsync(instance, new PluginCatalogInstallRequest
        {
            InstanceId = instance.Id,
            DownloadUrl = "https://cdn.example.com/mod.jar",
            FileName = "mod.jar"
        }, progress: null, onInstanceMutated: null, requireHash: true, ct)).Success);

        // Running profile rejected
        instance.IsRunning = true;
        Assert.False((await resolver.InstallResolvedModAsync(instance, new PluginCatalogInstallRequest
        {
            InstanceId = instance.Id,
            DownloadUrl = "https://cdn.example.com/mod.jar",
            FileName = "mod.jar"
        }, ct: ct)).Success);
        instance.IsRunning = false;

        // Short titleToken (<4) must not match container jar fallback
        var shortTitleFail = await resolver.InstallResolvedModAsync(instance, new PluginCatalogInstallRequest
        {
            InstanceId = instance.Id,
            ModId = "modloader",
            Version = new PluginCatalogVersionInfo
            {
                Source = "modrinth",
                ProjectId = "x",
                ProjectTitle = "mod",
                FileName = "other-container.jar",
                DownloadUrl = "https://cdn.modrinth.com/data/x/other-container.jar"
            }
        }, ct: ct);
        Assert.False(shortTitleFail.Success);

        // Disabled mod with matching modId is not silently swept when replacing an enabled mod
        await CreateFakeFabricModJarAsync(modsDir.FullName, "alpha-old.jar", "alpha", "Alpha", "1.0.0", enabled: false);
        var installOk = await resolver.InstallResolvedModAsync(instance, new PluginCatalogInstallRequest
        {
            InstanceId = instance.Id,
            ModId = "alpha",
            FileName = "alpha-1.0.0.jar",
            DownloadUrl = "https://cdn.modrinth.com/data/alpha/alpha-1.0.0.jar"
        }, ct: ct);
        Assert.True(installOk.Success, installOk.Error);
        Assert.True(File.Exists(Path.Combine(modsDir.FullName, "alpha-old.jar.disabled")));

        // Default CurseForge proxy must not receive user x-api-key
        var prevBase = CurseForgeApiService.ApiBaseUrl;
        var prevDirect = CurseForgeApiService.UseDirectApi;
        try
        {
            CurseForgeApiService.UseDirectApi = false;
            CurseForgeApiService.ApiBaseUrl = CurseForgeApiService.DefaultProxyBaseUrl;
            var queries = new CatalogProviderHttpQueries(http, "secret-user-key");
            await queries.SearchCurseForgeProjectsAsync("sodium", "sodium", "sodium", ct);
            Assert.NotEmpty(http.Requests);
            Assert.All(http.Requests, r => Assert.True(r.Headers == null || !r.Headers.ContainsKey("x-api-key")));
        }
        finally
        {
            CurseForgeApiService.ApiBaseUrl = prevBase;
            CurseForgeApiService.UseDirectApi = prevDirect;
        }
    }

    private static byte[] BuildEmptyZipBytes()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var e = zip.CreateEntry("META-INF/MANIFEST.MF");
            using var w = new StreamWriter(e.Open(), Encoding.UTF8);
            w.Write("Manifest-Version: 1.0\r\n");
        }
        return ms.ToArray();
    }

    private static void CreateDirectoryJunction(string junctionPath, string targetPath)
    {
        using var proc = Process.Start(new ProcessStartInfo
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

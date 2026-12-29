using System;
using System.Buffers.Binary;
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
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Instances;
using ZenithLauncher.Services.Plugins;

namespace ZenithLauncher.Tests;

public class AuditImprovementsTests
{
    [Fact]
    public async Task CurseForgePack_RoutesByClassId_AndRecoversBlockedDownloadsManually()
    {
        using var scope = new TempAppDataScope();
        var root = Directory.CreateDirectory(Path.Combine(scope.Dir, "pack-root")).FullName;
        var dropDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "downloads")).FullName;
        var modLocal = Path.Combine(dropDir, "blocked-mod.jar");
        var rpLocal = Path.Combine(dropDir, "pack.zip");
        var spLocal = Path.Combine(dropDir, "shader.zip");
        var dpLocal = Path.Combine(dropDir, "data.zip");
        await File.WriteAllTextAsync(modLocal, "mod-bytes", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(rpLocal, "rp-bytes", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(spLocal, "sp-bytes", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(dpLocal, "dp-bytes", TestContext.Current.CancellationToken);

        using var manifestDoc = JsonDocument.Parse("""
        {
          "name": "Mixed Pack",
          "files": [
            { "projectID": 1, "fileID": 101, "required": true },
            { "projectID": 2, "fileID": 102, "required": true },
            { "projectID": 3, "fileID": 103, "required": true },
            { "projectID": 4, "fileID": 104, "required": true }
          ]
        }
        """);

        var installed = await RequiredPackFiles.CurseForgeAsync(
            manifestDoc.RootElement,
            root,
            apiKey: null,
            TestContext.Current.CancellationToken,
            resolve: (_, _, _) => Task.FromResult(new List<CurseForgeFileInfo>
            {
                new(101, "blocked-mod.jar", "") { ModId = 1 },
                new(102, "pack.zip", "") { ModId = 2 },
                new(103, "shader.zip", "") { ModId = 3 },
                new(104, "data.zip", "") { ModId = 4 }
            }),
            resolveMods: (_, _, _) => Task.FromResult(new Dictionary<long, CurseForgeModSummary>
            {
                [1] = new(1, "Blocked Mod", "blocked-mod", 6),
                [2] = new(2, "Fancy Pack", "fancy-pack", 12),
                [3] = new(3, "Nice Shader", "nice-shader", 6552),
                [4] = new(4, "Cool Data", "cool-data", 6945)
            }),
            manualResolve: (_, missing, _) =>
            {
                var matched = PackInstallPrompts.TryMatchFilesInDirectory(missing, dropDir);
                return Task.FromResult(new ManualDownloadResolution(ManualDownloadAction.RetryMatched, matched));
            });

        Assert.True(File.Exists(Path.Combine(root, "mods", "blocked-mod.jar")));
        Assert.True(File.Exists(Path.Combine(root, "resourcepacks", "pack.zip")));
        Assert.True(File.Exists(Path.Combine(root, "shaderpacks", "shader.zip")));
        Assert.True(File.Exists(Path.Combine(root, "datapacks", "data.zip")));
        Assert.Equal(4, installed.Count);
    }

    [Fact]
    public async Task ModrinthOptionalFiles_PromptAndCancelWork()
    {
        using var scope = new TempAppDataScope();
        using var doc = JsonDocument.Parse("""
        {
          "name": "OptPack",
          "files": [
            {
              "path": "shaderpacks/optional.zip",
              "env": { "client": "optional", "server": "unsupported" },
              "downloads": ["https://example.test/optional.zip"],
              "fileSize": 1024
            }
          ]
        }
        """);

        var optionals = RequiredPackFiles.ParseModrinthOptionalFiles(doc.RootElement, scope.Dir);
        Assert.Single(optionals);
        Assert.Equal("optional.zip", optionals[0].FileName);
        Assert.Equal("shaderpacks", optionals[0].FolderLabel);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            RequiredPackFiles.ModrinthAsync(
                doc.RootElement,
                scope.Dir,
                TestContext.Current.CancellationToken,
                optionalPrompt: (_, _, _) => Task.FromResult<IReadOnlySet<string>?>(null)));
    }

    [Fact]
    public async Task ExportModrinthAndCurseForge_PopulateFilesAndExcludeFromOverrides()
    {
        using var scope = new TempAppDataScope();
        var instDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "inst")).FullName;
        var modsDir = Directory.CreateDirectory(Path.Combine(instDir, "mods")).FullName;
        var configDir = Directory.CreateDirectory(Path.Combine(instDir, "config")).FullName;

        var catalogMod = Path.Combine(modsDir, "sodium.jar");
        var localMod = Path.Combine(modsDir, "private.jar");
        var configFile = Path.Combine(configDir, "settings.toml");
        await File.WriteAllTextAsync(catalogMod, "catalog-jar-content", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(localMod, "local-jar-content", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(configFile, "enabled = true", TestContext.Current.CancellationToken);

        var inst = new InstanceModel { Name = "Pack", Version = "1.21.1", LoaderType = "Fabric", LoaderVersion = "0.16.10", Path = instDir };
        var sha512 = Convert.ToHexString(SHA512.HashData(await File.ReadAllBytesAsync(catalogMod, TestContext.Current.CancellationToken))).ToLowerInvariant();
        var sha1 = Convert.ToHexString(SHA1.HashData(await File.ReadAllBytesAsync(catalogMod, TestContext.Current.CancellationToken))).ToLowerInvariant();

        var mrpackPath = Path.Combine(scope.Dir, "pack.mrpack");
        await InstanceExportService.ExportCoreAsync(
            inst, "modrinth", mrpackPath, null, TestContext.Current.CancellationToken,
            modrinthHashLookup: (_, _) => Task.FromResult(new Dictionary<string, InstanceExportService.ModrinthExportMatch>(StringComparer.OrdinalIgnoreCase)
            {
                [sha512] = new(sha1, sha512, "https://cdn.modrinth.com/data/test/sodium.jar", 19)
            }));

        using (var mrZip = ZipFile.OpenRead(mrpackPath))
        {
            var idxJson = new StreamReader(mrZip.GetEntry("modrinth.index.json")!.Open()).ReadToEnd();
            using var idxDoc = JsonDocument.Parse(idxJson);
            var files = idxDoc.RootElement.GetProperty("files");
            Assert.Equal(1, files.GetArrayLength());
            Assert.Equal("mods/sodium.jar", files[0].GetProperty("path").GetString());
            Assert.Null(mrZip.GetEntry("overrides/mods/sodium.jar"));
            Assert.NotNull(mrZip.GetEntry("overrides/mods/private.jar"));
            Assert.NotNull(mrZip.GetEntry("overrides/config/settings.toml"));
        }

        var fp = CurseForgeApiService.ComputeMurmur2Fingerprint(catalogMod);
        var cfZipPath = Path.Combine(scope.Dir, "pack-cf.zip");
        await InstanceExportService.ExportCoreAsync(
            inst, "curseforge", cfZipPath, null, TestContext.Current.CancellationToken,
            curseForgeFingerprintLookup: (_, _, _) => Task.FromResult(new Dictionary<uint, (long, long, string)>
            {
                [fp] = (394468, 555555, "sodium.jar")
            }));

        using (var cfZip = ZipFile.OpenRead(cfZipPath))
        {
            var manJson = new StreamReader(cfZip.GetEntry("manifest.json")!.Open()).ReadToEnd();
            using var manDoc = JsonDocument.Parse(manJson);
            var files = manDoc.RootElement.GetProperty("files");
            Assert.Equal(1, files.GetArrayLength());
            Assert.Equal(394468, files[0].GetProperty("projectID").GetInt64());
            Assert.Equal(555555, files[0].GetProperty("fileID").GetInt64());
            Assert.Null(cfZip.GetEntry("overrides/mods/sodium.jar"));
            Assert.NotNull(cfZip.GetEntry("overrides/mods/private.jar"));
            Assert.NotNull(cfZip.GetEntry("overrides/config/settings.toml"));
        }
    }

    [Fact]
    public async Task CurseForgeDirectMode_WithoutKey_SetsClearLocalizedError()
    {
        var prevDirect = CurseForgeApiService.UseDirectApi;
        var prevUrl = CurseForgeApiService.ApiBaseUrl;
        try
        {
            CurseForgeApiService.ApiBaseUrl = string.Empty;
            CurseForgeApiService.UseDirectApi = true;
            var res = await CurseForgeApiService.SearchProjectsAsync("sodium", "mod", "1.21.1", "Fabric", 0, 10, apiKey: "", token: TestContext.Current.CancellationToken);
            Assert.Null(res);
            Assert.Equal(L10n.T("cf_error_key_required"), CurseForgeApiService.LastErrorMessage);
        }
        finally
        {
            CurseForgeApiService.ClearLastError();
            CurseForgeApiService.UseDirectApi = prevDirect;
            CurseForgeApiService.ApiBaseUrl = prevUrl == CurseForgeApiService.DefaultProxyBaseUrl ? string.Empty : prevUrl;
        }
    }

    [Fact]
    public async Task AiCrashDoctorService_BlocksNetworkCallsUntilConsentGranted()
    {
        int calls = 0;
        using var handler = new ContentIntegrityTests.Handler(_ =>
        {
            Interlocked.Increment(ref calls);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"available":true}""", Encoding.UTF8, "application/json")
            };
        });
        using var service = new AiCrashDoctorService(handler, "https://worker.test")
        {
            IsConsentAsked = () => false,
            IsConsentEnabled = () => false
        };

        Assert.False(await service.CheckStatusAsync(forceRefresh: true, TestContext.Current.CancellationToken));
        var diag = await service.DiagnoseAsync(new AiCrashDiagnosisRequest("en", "1.21.1", "Fabric", null, 21, 4096, 1, null, "boom", "log", null), TestContext.Current.CancellationToken);
        Assert.Equal("consent_required", diag.Error);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task ModpackUpdateService_PreservesWorldsOptionsAndUserMods()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var inst = (await instances.CreateInstanceAsync("MyPack", "1.20.1", "Fabric", "0.15.0"))!;
        inst.ModpackId = "proj123";
        inst.ModpackSource = ContentSource.CurseForge;
        inst.ModpackVersion = "1.0.0";
        instances.SaveInstance(inst);

        Directory.CreateDirectory(Path.Combine(inst.Path, "saves", "World1"));
        await File.WriteAllTextAsync(Path.Combine(inst.Path, "saves", "World1", "level.dat"), "world-data", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(inst.Path, "options.txt"), "fov:90", TestContext.Current.CancellationToken);
        Directory.CreateDirectory(Path.Combine(inst.Path, "mods"));
        await File.WriteAllTextAsync(Path.Combine(inst.Path, "mods", "old-pack-mod.jar"), "old", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(inst.Path, "mods", "user-extra-mod.jar"), "keep-me", TestContext.Current.CancellationToken);
        ModpackUpdateService.SaveTrackedFiles(inst.Path, "1.0.0", ["mods/old-pack-mod.jar"]);

        var extractDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "extract")).FullName;
        var stagedDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "staged")).FullName;
        await File.WriteAllTextAsync(Path.Combine(extractDir, "manifest.json"), """
        {
          "minecraft": { "version": "1.21.1", "modLoaders": [ { "id": "fabric-0.16.10", "primary": true } ] },
          "files": [],
          "overrides": "overrides"
        }
        """, TestContext.Current.CancellationToken);
        Directory.CreateDirectory(Path.Combine(extractDir, "overrides", "mods"));
        await File.WriteAllTextAsync(Path.Combine(extractDir, "overrides", "mods", "new-pack-mod.jar"), "new", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(extractDir, "overrides", "options.txt"), "fov:70", TestContext.Current.CancellationToken);

        var result = await ModpackUpdateService.ApplyExtractedArchiveAsync(
            instances, inst, extractDir, stagedDir, "2.0.0", ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal("2.0.0", inst.ModpackVersion);
        Assert.Equal("1.21.1", inst.Version);
        Assert.Equal("0.16.10", inst.LoaderVersion);
        Assert.False(File.Exists(Path.Combine(inst.Path, "mods", "old-pack-mod.jar")));
        Assert.True(File.Exists(Path.Combine(inst.Path, "mods", "new-pack-mod.jar")));
        Assert.True(File.Exists(Path.Combine(inst.Path, "mods", "user-extra-mod.jar")));
        Assert.Equal("fov:90", await File.ReadAllTextAsync(Path.Combine(inst.Path, "options.txt"), TestContext.Current.CancellationToken));
        Assert.Equal("world-data", await File.ReadAllTextAsync(Path.Combine(inst.Path, "saves", "World1", "level.dat"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ZenithPaths_DataRootValidationAndSafeCopy_PreservesSourceAndTargetFiles()
    {
        using var scope = new TempAppDataScope();
        var src = Directory.CreateDirectory(Path.Combine(scope.Dir, "src-zenith")).FullName;
        var dst = Path.Combine(scope.Dir, "dst-zenith");
        var nested = Path.Combine(src, "child");
        var volumeRoot = Path.GetPathRoot(src)!;

        Assert.False(ZenithPaths.ValidateDataRootCandidate(src, volumeRoot).Valid);
        Assert.False(ZenithPaths.ValidateDataRootCandidate(src, src).Valid);
        Assert.False(ZenithPaths.ValidateDataRootCandidate(src, nested).Valid);
        Assert.True(ZenithPaths.ValidateDataRootCandidate(src, dst).Valid);

        Directory.CreateDirectory(Path.Combine(src, "instances", "WorldPack"));
        var srcProfile = Path.Combine(src, "instances", "WorldPack", "options.txt");
        File.WriteAllText(srcProfile, "fov:90");
        File.WriteAllText(Path.Combine(src, "data_root.txt"), "ignore-me");
        File.WriteAllText(Path.Combine(src, "crash.log"), "ignore-me");

        // Pre-existing destination file must never be overwritten.
        Directory.CreateDirectory(Path.Combine(dst, "instances", "WorldPack"));
        var existingDst = Path.Combine(dst, "instances", "WorldPack", "existing.txt");
        File.WriteAllText(existingDst, "keep-dst");

        var (ok, err, copied) = ZenithPaths.CopyDataRootSafely(src, dst, TestContext.Current.CancellationToken);
        Assert.True(ok, err);
        Assert.Equal(1, copied);
        Assert.True(File.Exists(srcProfile)); // Source never deleted
        Assert.Equal("fov:90", File.ReadAllText(Path.Combine(dst, "instances", "WorldPack", "options.txt")));
        Assert.Equal("keep-dst", File.ReadAllText(existingDst));
        Assert.False(File.Exists(Path.Combine(dst, "data_root.txt")));
        Assert.False(File.Exists(Path.Combine(dst, "crash.log")));
    }

    [Fact]
    public void MinecraftSkinService_ValidatesPngAndParsesProfile()
    {
        var valid = new byte[32];
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        Array.Copy(sig, valid, sig.Length);
        valid[11] = 13; // IHDR chunk length = 13
        valid[12] = (byte)'I';
        valid[13] = (byte)'H';
        valid[14] = (byte)'D';
        valid[15] = (byte)'R';
        BinaryPrimitives.WriteUInt32BigEndian(valid.AsSpan(16, 4), 64);
        BinaryPrimitives.WriteUInt32BigEndian(valid.AsSpan(20, 4), 64);
        Assert.True(MinecraftSkinService.ValidateSkinPng(valid).Valid);

        BinaryPrimitives.WriteUInt32BigEndian(valid.AsSpan(16, 4), 128);
        Assert.False(MinecraftSkinService.ValidateSkinPng(valid).Valid);
        Assert.False(MinecraftSkinService.ValidateSkinPng([1, 2, 3]).Valid);

        var profile = MinecraftSkinService.ParseProfileJson("""
        {
          "skins": [{ "state": "ACTIVE", "variant": "SLIM", "url": "https://textures.minecraft.net/skin.png" }],
          "capes": [
            { "id": "c1", "alias": "Migrator", "url": "https://textures.minecraft.net/c1.png", "state": "ACTIVE" },
            { "id": "c2", "alias": "Cherry Blossom", "url": "https://textures.minecraft.net/c2.png", "state": "INACTIVE" }
          ]
        }
        """);
        Assert.Equal("slim", profile.ActiveVariant);
        Assert.Equal(2, profile.Capes.Count);
        Assert.True(profile.Capes[0].IsActive);
        Assert.Equal("Cherry Blossom", profile.Capes[1].Alias);

        // Corrupt IHDR chunk type must fail validation
        valid[12] = (byte)'X';
        valid[13] = (byte)'X';
        valid[14] = (byte)'X';
        valid[15] = (byte)'X';
        BinaryPrimitives.WriteUInt32BigEndian(valid.AsSpan(16, 4), 64);
        Assert.False(MinecraftSkinService.ValidateSkinPng(valid).Valid);
    }

    [Fact]
    public async Task MinecraftSkinService_RejectsEmptyAccessToken()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            MinecraftSkinService.GetProfileAsync("", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            MinecraftSkinService.ResetSkinAsync("   ", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void CurseForgeApiService_DoesNotSendApiKeyToDefaultProxy()
    {
        var prevDirect = CurseForgeApiService.UseDirectApi;
        var prevUrl = CurseForgeApiService.ApiBaseUrl;
        try
        {
            CurseForgeApiService.ApiBaseUrl = string.Empty;
            CurseForgeApiService.UseDirectApi = false;
            using (var proxyReq = CurseForgeApiService.CreateRequest(HttpMethod.Get, "mods/search", "secret-user-key"))
                Assert.False(proxyReq.Headers.Contains("x-api-key"));

            CurseForgeApiService.UseDirectApi = true;
            using (var directReq = CurseForgeApiService.CreateRequest(HttpMethod.Get, "mods/search", "secret-user-key"))
                Assert.Equal("secret-user-key", directReq.Headers.GetValues("x-api-key").Single());

            CurseForgeApiService.ApiBaseUrl = "https://my-proxy.example.com/v1";
            using (var customReq = CurseForgeApiService.CreateRequest(HttpMethod.Get, "mods/search", "secret-user-key"))
                Assert.Equal("secret-user-key", customReq.Headers.GetValues("x-api-key").Single());
        }
        finally
        {
            CurseForgeApiService.UseDirectApi = prevDirect;
            CurseForgeApiService.ApiBaseUrl = prevUrl == CurseForgeApiService.DefaultProxyBaseUrl ? string.Empty : prevUrl;
        }
    }

    [Fact]
    public async Task AiCrashDoctorService_DefaultsFailClosedWithoutConsentDelegates()
    {
        int calls = 0;
        using var handler = new ContentIntegrityTests.Handler(_ =>
        {
            Interlocked.Increment(ref calls);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"available":true}""", Encoding.UTF8, "application/json")
            };
        });
        using var service = new AiCrashDoctorService(handler, "https://worker.test");

        Assert.Equal((false, false), service.GetConsentState());
        Assert.False(await service.CheckStatusAsync(forceRefresh: true, TestContext.Current.CancellationToken));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task ModpackUpdateService_ProtectsIconAndRollsBackTrackingFileOnFailure()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var inst = (await instances.CreateInstanceAsync("IconPack", "1.20.1", "Fabric", "0.15.0"))!;
        inst.ModpackId = "projIcon";
        inst.ModpackSource = ContentSource.Modrinth;
        inst.ModpackVersion = "1.0.0";
        instances.SaveInstance(inst);

        var iconPath = Path.Combine(inst.Path, "icon.png");
        await File.WriteAllTextAsync(iconPath, "custom-icon", TestContext.Current.CancellationToken);
        ModpackUpdateService.SaveTrackedFiles(inst.Path, "1.0.0", ["icon.png", "mods/old.jar"]);
        Directory.CreateDirectory(Path.Combine(inst.Path, "mods"));
        await File.WriteAllTextAsync(Path.Combine(inst.Path, "mods", "old.jar"), "old", TestContext.Current.CancellationToken);

        var extractDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "extract-icon")).FullName;
        var stagedDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "staged-icon")).FullName;
        await File.WriteAllTextAsync(Path.Combine(extractDir, "modrinth.index.json"), """
        {
          "dependencies": { "minecraft": "1.21.1" },
          "files": []
        }
        """, TestContext.Current.CancellationToken);

        // Lock the authoritative index, not the best-effort discovery mirror.
        var instJson = Path.Combine(ZenithPaths.AppDataDir, "instances.json");
        using (var lockStream = new FileStream(instJson, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var failed = await ModpackUpdateService.ApplyExtractedArchiveAsync(
                instances, inst, extractDir, stagedDir, "2.0.0", ct: TestContext.Current.CancellationToken);
            Assert.False(failed.Success);
            Assert.Equal("1.0.0", ModpackUpdateService.LoadTrackedFiles(inst.Path)?.Version);
            Assert.True(File.Exists(Path.Combine(inst.Path, "mods", "old.jar")));
            Assert.Equal("custom-icon", await File.ReadAllTextAsync(iconPath, TestContext.Current.CancellationToken));
        }

        // The lock also prevented metadata rollback. A fresh startup retries the pending journal.
        using var restarted = new InstanceService();
        inst = Assert.Single(restarted.GetInstances(), profile => profile.Id == inst.Id);
        // Now succeed -> icon preserved and loader reset to Vanilla when manifest omits loader
        var ok = await ModpackUpdateService.ApplyExtractedArchiveAsync(
            restarted, inst, extractDir, stagedDir, "2.0.0", ct: TestContext.Current.CancellationToken);
        Assert.True(ok.Success);
        Assert.Equal("Vanilla", inst.LoaderType);
        Assert.Equal(string.Empty, inst.LoaderVersion);
        Assert.Equal("custom-icon", await File.ReadAllTextAsync(iconPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ZenithPaths_InstancesDir_IsAlwaysUnderAppDataDir()
    {
        using var scope = new TempAppDataScope();
        Assert.Equal(Path.Combine(ZenithPaths.AppDataDir, "instances"), ZenithPaths.InstancesDir);
        Assert.Equal(ZenithPaths.AppDataDir, ZenithPaths.SharedRootDir);
    }

    [Fact]
    public async Task ExportModrinth_SetsServerUnsupportedForClientAssets_AndCurseForgeKeepsDuplicateFile()
    {
        using var scope = new TempAppDataScope();
        var instDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "exp-inst")).FullName;
        var spDir = Directory.CreateDirectory(Path.Combine(instDir, "shaderpacks")).FullName;
        var rpDir = Directory.CreateDirectory(Path.Combine(instDir, "resourcepacks")).FullName;
        var modsDir = Directory.CreateDirectory(Path.Combine(instDir, "mods")).FullName;
        var shader = Path.Combine(spDir, "bsl.zip");
        var res = Path.Combine(rpDir, "faith.zip");
        var modA = Path.Combine(modsDir, "a.jar");
        var modB = Path.Combine(modsDir, "b.jar");
        await File.WriteAllTextAsync(shader, "shader-bytes", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(res, "res-bytes", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(modA, "same-mod-bytes", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(modB, "same-mod-bytes", TestContext.Current.CancellationToken);

        var inst = new InstanceModel { Name = "Exp", Version = "1.21.1", LoaderType = "Fabric", LoaderVersion = "0.16.10", Path = instDir };
        string H512(string p) => Convert.ToHexString(SHA512.HashData(File.ReadAllBytes(p))).ToLowerInvariant();
        string H1(string p) => Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(p))).ToLowerInvariant();

        var mrOut = Path.Combine(scope.Dir, "out.mrpack");
        await InstanceExportService.ExportCoreAsync(
            inst, "modrinth", mrOut, null, TestContext.Current.CancellationToken,
            modrinthHashLookup: (_, _) => Task.FromResult(new Dictionary<string, InstanceExportService.ModrinthExportMatch>(StringComparer.OrdinalIgnoreCase)
            {
                [H512(shader)] = new(H1(shader), H512(shader), "https://cdn.modrinth.com/bsl.zip", 12),
                [H512(res)] = new(H1(res), H512(res), "https://cdn.modrinth.com/faith.zip", 9),
                [H512(modA)] = new(H1(modA), H512(modA), "https://cdn.modrinth.com/mod.jar", 14)
            }));

        using (var zip = ZipFile.OpenRead(mrOut))
        using (var doc = JsonDocument.Parse(new StreamReader(zip.GetEntry("modrinth.index.json")!.Open()).ReadToEnd()))
        {
            var files = doc.RootElement.GetProperty("files").EnumerateArray().ToList();
            Assert.Equal("unsupported", files.First(f => f.GetProperty("path").GetString() == "shaderpacks/bsl.zip").GetProperty("env").GetProperty("server").GetString());
            Assert.Equal("unsupported", files.First(f => f.GetProperty("path").GetString() == "resourcepacks/faith.zip").GetProperty("env").GetProperty("server").GetString());
            Assert.Equal("required", files.First(f => f.GetProperty("path").GetString() == "mods/a.jar").GetProperty("env").GetProperty("server").GetString());
        }

        var fp = CurseForgeApiService.ComputeMurmur2Fingerprint(modA);
        var cfOut = Path.Combine(scope.Dir, "out-cf.zip");
        await InstanceExportService.ExportCoreAsync(
            inst, "curseforge", cfOut, null, TestContext.Current.CancellationToken,
            curseForgeFingerprintLookup: (_, _, _) => Task.FromResult(new Dictionary<uint, (long, long, string)>
            {
                [fp] = (100, 200, "a.jar")
            }));

        using (var zip = ZipFile.OpenRead(cfOut))
        {
            var inOverrides = new[] { "overrides/mods/a.jar", "overrides/mods/b.jar" }.Count(e => zip.GetEntry(e) != null);
            Assert.Equal(1, inOverrides);
        }
    }

    [Fact]
    public void PackInstallPrompts_DoesNotReuseBrowserDuplicateForTwoMissingItems()
    {
        using var scope = new TempAppDataScope();
        var dup = Path.Combine(scope.Dir, "mod (1).jar");
        File.WriteAllText(dup, "bytes");
        var m1 = new CurseForgeManualFile(1, 10, "mod.jar", "Mod 1", "mods", "https://curseforge.com", 5, null);
        var m2 = new CurseForgeManualFile(2, 20, "mod.jar", "Mod 2", "mods", "https://curseforge.com", 5, null);
        var matched = PackInstallPrompts.TryMatchLocalFiles([m1, m2], [dup]);
        Assert.Single(matched);
    }

    [Fact]
    public async Task RequiredPackFiles_HandlesNullFileSizeDuplicateFileIdAndLeavesOverrideSaveZips()
    {
        using var scope = new TempAppDataScope();
        var root = Directory.CreateDirectory(Path.Combine(scope.Dir, "rf-root")).FullName;
        var overrideZip = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "saves")).FullName, "user-backup.zip");
        await File.WriteAllTextAsync(overrideZip, "not-a-manifest-world", TestContext.Current.CancellationToken);

        using var cfDoc = JsonDocument.Parse("""
        { "files": [ { "projectID": 1, "fileID": 77, "required": true } ] }
        """);
        await RequiredPackFiles.CurseForgeAsync(
            cfDoc.RootElement, root, null, TestContext.Current.CancellationToken,
            resolve: (_, _, _) => Task.FromResult(new List<CurseForgeFileInfo>
            {
                new(77, "a.jar", "") { ModId = 1 },
                new(77, "a-dup.jar", "") { ModId = 1 }
            }),
            resolveMods: (_, _, _) => Task.FromResult(new Dictionary<long, CurseForgeModSummary>
            {
                [1] = new(1, "A", "a", 6)
            }),
            manualResolve: (_, _, _) => Task.FromResult(new ManualDownloadResolution(ManualDownloadAction.SkipRemaining, new Dictionary<long, string>())));

        Assert.True(File.Exists(overrideZip));

        using var mrDoc = JsonDocument.Parse("""
        {
          "name": "NullSizePack",
          "files": [
            {
              "path": "mods/foo.jar",
              "env": { "client": "optional" },
              "downloads": ["https://example.test/foo.jar"],
              "fileSize": null
            }
          ]
        }
        """);
        var installed = await RequiredPackFiles.ModrinthAsync(
            mrDoc.RootElement, root, TestContext.Current.CancellationToken,
            selectedOptionalPaths: new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        Assert.Empty(installed);
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void MinecraftSkin3DControl_RendersOuterCapeAndElytraFacingBackWithoutFlipping()
    {
        byte[] BuildPng(int width, int height, Action<int[]> paint)
        {
            var pixels = new int[width * height];
            paint(pixels);
            var wb = new Avalonia.Media.Imaging.WriteableBitmap(
                new Avalonia.PixelSize(width, height),
                new Avalonia.Vector(96, 96),
                Avalonia.Platform.PixelFormat.Bgra8888,
                Avalonia.Platform.AlphaFormat.Unpremul);
            using (var fb = wb.Lock())
            {
                for (int y = 0; y < height; y++)
                    System.Runtime.InteropServices.Marshal.Copy(pixels, y * width, IntPtr.Add(fb.Address, y * fb.RowBytes), width);
            }
            using var ms = new MemoryStream();
            wb.Save(ms, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            return ms.ToArray();
        }

        static int Argb(byte r, byte g, byte b) => unchecked((int)((0xFFu << 24) | ((uint)r << 16) | ((uint)g << 8) | b));
        static void FillRect(int[] buf, int w, int x0, int y0, int rw, int rh, int col)
        {
            for (int y = y0; y < y0 + rh; y++)
                for (int x = x0; x < x0 + rw; x++)
                    buf[y * w + x] = col;
        }

        var skinPng = BuildPng(64, 64, px =>
        {
            FillRect(px, 64, 0, 0, 32, 32, Argb(180, 180, 180));
            FillRect(px, 64, 32, 48, 16, 16, Argb(180, 180, 180));
            FillRect(px, 64, 16, 48, 16, 16, Argb(180, 180, 180));
        });

        var capePng = BuildPng(64, 32, px =>
        {
            // Cape outer (1,1,10,16): left half RED, right half GREEN
            FillRect(px, 64, 1, 1, 5, 16, Argb(255, 0, 0));
            FillRect(px, 64, 6, 1, 5, 16, Argb(0, 255, 0));
            // Cape inner (12,1,10,16): BLUE
            FillRect(px, 64, 12, 1, 10, 16, Argb(0, 0, 255));
            // Elytra outer (24,2,10,20): YELLOW; inner (36,2,10,20): CYAN
            FillRect(px, 64, 24, 2, 10, 20, Argb(255, 255, 0));
            FillRect(px, 64, 36, 2, 10, 20, Argb(0, 255, 255));
        });

        var ctrl = new ZenithLauncher.Controls.MinecraftSkin3DControl
        {
            SkinBytes = skinPng,
            CapeBytes = capePng,
            ShowElytra = false
        };

        // Back view (yaw = 180, pitch = 0): viewer left = RED, viewer right = GREEN (not inner BLUE)
        ctrl.SetCameraAngles(180, 0);
        var backCape = ctrl.RenderPixelsForTest(200, 200);
        int leftSample = backCape[115 * 200 + 90];
        int rightSample = backCape[115 * 200 + 110];
        Assert.True(((leftSample >> 16) & 0xFF) > 150 && (leftSample & 0xFF) < 40, $"Expected RED on left of cape back, got 0x{leftSample:X8}");
        Assert.True(((rightSample >> 8) & 0xFF) > 150 && (rightSample & 0xFF) < 40, $"Expected GREEN on right of cape back, got 0x{rightSample:X8}");

        // Front view (yaw = 0, pitch = 0): torso hides cape center
        ctrl.SetCameraAngles(0, 0);
        var frontCape = ctrl.RenderPixelsForTest(200, 200);
        int frontCenter = frontCape[105 * 200 + 100];
        Assert.True(((frontCenter >> 16) & 0xFF) > 100 && ((frontCenter >> 8) & 0xFF) > 100 && (frontCenter & 0xFF) > 100,
            $"Expected gray torso on front center, got 0x{frontCenter:X8}");

        // Elytra back view (yaw = 180, pitch = 0): outer YELLOW covers back symmetrically without one wing crossing the other
        var symCapePng = BuildPng(64, 32, px =>
        {
            FillRect(px, 64, 1, 1, 10, 16, Argb(255, 0, 0));
            // Elytra outer (24,2,10,20): outer edge (24..28) YELLOW, inner spine edge (29..33) MAGENTA
            FillRect(px, 64, 24, 2, 5, 20, Argb(255, 255, 0));
            FillRect(px, 64, 29, 2, 5, 20, Argb(255, 0, 255));
            // Elytra inner (36,2,10,20): CYAN (should stay hidden)
            FillRect(px, 64, 36, 2, 10, 20, Argb(0, 255, 255));
        });
        ctrl.CapeBytes = symCapePng;
        ctrl.ShowElytra = true;
        ctrl.SetCameraAngles(180, 0);
        var backElytra = ctrl.RenderPixelsForTest(200, 200);
        // Symmetry check across center column x = 100: both wings must show MAGENTA near spine, YELLOW at outer edges
        int spineLeft = backElytra[105 * 200 + 95];
        int spineRight = backElytra[105 * 200 + 105];
        int outerLeft = backElytra[105 * 200 + 82];
        int outerRight = backElytra[105 * 200 + 118];
        foreach (var px in new[] { spineLeft, spineRight })
            Assert.True(((px >> 16) & 0xFF) > 150 && (px & 0xFF) > 150 && ((px >> 8) & 0xFF) < 40,
                $"Expected MAGENTA inner elytra near spine, got 0x{px:X8}");
        foreach (var px in new[] { outerLeft, outerRight })
            Assert.True(((px >> 16) & 0xFF) > 150 && ((px >> 8) & 0xFF) > 150 && (px & 0xFF) < 40,
                $"Expected YELLOW outer elytra at edges, got 0x{px:X8}");
    }
}

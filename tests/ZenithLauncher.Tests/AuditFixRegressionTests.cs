using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CmlLib.Core.ProcessBuilder;
using CmlLib.Core.Version;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Instances;
using ZenithLauncher.Services.Launch;
using ZenithLauncher.Services.Logs;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.Services.Shell;

namespace ZenithLauncher.Tests;

public class AuditFixRegressionTests
{
    private static readonly byte[] MinimalZipBytes = [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00];

    [Fact]
    public void P0_1_PluginScopedHost_BlocksConfigDataRootAndStateBackupAccess()
    {
        using var scope = new TempAppDataScope();
        var prevPointer = ZenithPaths.DataRootPointerPathOverride;
        var defaultDataRoot = Path.Combine(ZenithPaths.DefaultAppDataDir, "data_root.txt");
        try
        {
            var instances = new InstanceService();
            var accounts = new FakeAccountService();
            var bridge = new PluginHostBridge(instances, accounts);
            var scoped = new PluginScopedHost(
                "evil-fs",
                bridge,
                (_, perm) => perm == PluginPermissions.FsFull,
                (_, _, _, _) => { },
                isFullTrust: false);

            var cfgPath = ZenithPaths.ConfigFilePath;
            File.WriteAllText(cfgPath, "{\"CurseForgeApiKey\":\"secret\"}");
            var stateBakPath = Path.Combine(scope.Dir, "plugins_state.json.1234.bak");
            File.WriteAllText(stateBakPath, "{}");

            Assert.Throws<UnauthorizedAccessException>(() => scoped.ReadFileText(cfgPath));
            Assert.Throws<UnauthorizedAccessException>(() => scoped.WriteFileText(cfgPath, "{}"));
            Assert.Throws<UnauthorizedAccessException>(() => scoped.ReadFileText(stateBakPath));
            Assert.Throws<UnauthorizedAccessException>(() => scoped.WriteFileText(stateBakPath, "{}"));
            Assert.Throws<UnauthorizedAccessException>(() => scoped.WriteFileText(defaultDataRoot, scope.Dir));
            Assert.Throws<UnauthorizedAccessException>(() => scoped.DeleteDirectory(scope.Dir, recursive: true));
            Assert.Throws<UnauthorizedAccessException>(() => scoped.DeleteFile(cfgPath));
        }
        finally
        {
            ZenithPaths.DataRootPointerPathOverride = prevPointer;
        }
    }

    [Theory]
    [InlineData("natives-windows-32", false)]
    [InlineData("lwjgl-platform-2.9.4-natives-windows-32.jar", false)]
    [InlineData("natives-windows-x86", false)]
    [InlineData("natives-windows-arm64", false)]
    [InlineData("natives-windows-64", true)]
    [InlineData("natives-windows", true)]
    public void P0_2_NativesExtractor_Rejects32BitAndNonX64Tokens(string token, bool expected)
    {
        Assert.Equal(expected, NativesExtractor.IsWindowsX64NativeToken(token));
    }

    [Fact]
    public void P0_2_NativesExtractor_ExtractsFromInheritedParentAndIgnoresUnrelatedLibraries()
    {
        using var scope = new TempAppDataScope();
        var libDir = Path.Combine(scope.Dir, "libraries", "org", "lwjgl");
        var parentDir = Directory.CreateDirectory(Path.Combine(libDir, "parent")).FullName;
        var otherDir = Directory.CreateDirectory(Path.Combine(libDir, "other")).FullName;
        var parentJar = Path.Combine(parentDir, "lwjgl-3.3.3-natives-windows.jar");
        var otherJar = Path.Combine(otherDir, "lwjgl-3.2.2-natives-windows.jar");
        CreateSingleFileZip(parentJar, "lwjgl.dll", "parent-dll");
        CreateSingleFileZip(otherJar, "other.dll", "wrong-version-dll");

        var parentJson = """
        {
          "id": "1.21.4",
          "libraries": [
            {
              "name": "org.lwjgl:lwjgl:3.3.3:natives-windows",
              "downloads": {
                "artifact": {
                  "path": "org/lwjgl/parent/lwjgl-3.3.3-natives-windows.jar"
                }
              }
            }
          ]
        }
        """;
        var childJson = """
        {
          "id": "fabric-1.21.4",
          "inheritsFrom": "1.21.4",
          "libraries": []
        }
        """;
        var opts = new JsonVersionParserOptions();
        var parentVer = JsonVersionParser.ParseFromJsonString(parentJson, opts);
        var childVer = JsonVersionParser.ParseFromJsonString(childJson, opts);
        childVer.ParentVersion = parentVer;

        var nativesDir = Path.Combine(scope.Dir, "natives");
        NativesExtractor.EnsureNativesExtracted(childVer, scope.Dir, nativesDir, "fabric-1.21.4", "1.21.4");

        Assert.True(File.Exists(Path.Combine(nativesDir, "lwjgl.dll")));
        Assert.Equal("parent-dll", File.ReadAllText(Path.Combine(nativesDir, "lwjgl.dll")));
        Assert.False(File.Exists(Path.Combine(nativesDir, "other.dll")));
        Assert.True(File.Exists(Path.Combine(nativesDir, NativesExtractor.VersionMarkerFile)));
    }

    [Fact]
    public async Task P1_2_And_P1_3_RequiredModInstaller_RejectsNonZipAndBacksUpPreviousTrackedFilename()
    {
        using var scope = new TempAppDataScope();
        var modsDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "mods")).FullName;
        var oldJar = Path.Combine(modsDir, "dep-1.0.jar");
        File.WriteAllBytes(oldJar, MinimalZipBytes);

        ModrinthVersionDownload MakeMod(string id, string fileName) => new()
        {
            Id = id,
            VersionNumber = id,
            FileName = fileName,
            FileUrl = "https://example.test/" + fileName,
            GameVersions = ["1.21.4"],
            Loaders = ["fabric"]
        };

        ContentInstalledRegistry.MarkModsInstalled(
            scope.Dir,
            ContentSource.Modrinth,
            [("dep", MakeMod("v1", "dep-1.0.jar"))]);

        var badResult = await RequiredModInstaller.InstallAsync(
            scope.Dir,
            ContentSource.Modrinth,
            "dep",
            MakeMod("v2", "dep-1.2.jar"),
            "1.21.4",
            ["fabric"],
            (_, _) => Task.FromResult<ModrinthVersionDownload?>(null),
            (_, dest, _) =>
            {
                File.WriteAllText(dest, "<html>error</html>");
                return Task.FromResult(true);
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(ModInstallStatus.DownloadFailed, badResult.Status);
        Assert.True(File.Exists(oldJar));

        var okResult = await RequiredModInstaller.InstallAsync(
            scope.Dir,
            ContentSource.Modrinth,
            "dep",
            MakeMod("v2", "dep-1.2.jar"),
            "1.21.4",
            ["fabric"],
            (_, _) => Task.FromResult<ModrinthVersionDownload?>(null),
            (_, dest, _) =>
            {
                File.WriteAllBytes(dest, MinimalZipBytes);
                return Task.FromResult(true);
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(ModInstallStatus.Installed, okResult.Status);
        Assert.False(File.Exists(oldJar));
        Assert.True(File.Exists(Path.Combine(modsDir, "dep-1.2.jar")));
        var backups = Directory.GetFiles(Path.Combine(scope.Dir, ".zenith_backups", "mods"), "dep-1.0.jar*.bak");
        Assert.Single(backups);
    }

    [Fact]
    public void P1_5_P1_6_P1_12_OptiFineAndNeoForgeResolution()
    {
        const string buildsJson = """
        [
          { "type": "HD_U", "patch": "I6" },
          { "type": "HD_U_D2", "patch": "pre" },
          { "type": "HD_U", "patch": "L5_pre1" }
        ]
        """;
        Assert.Equal(("HD_U", "I6"), ModLoaderInstaller.MatchOptiFineBuildFromList(buildsJson, "HD_U_I6"));
        Assert.Equal(("HD_U_D2", "pre"), ModLoaderInstaller.MatchOptiFineBuildFromList(buildsJson, "HD_U_D2_pre"));
        Assert.Equal(("HD_U", "L5_pre1"), ModLoaderInstaller.MatchOptiFineBuildFromList(buildsJson, "HD_U_L5_pre1"));

        using var scope = new TempAppDataScope();
        var vanillaJsonPath = Path.Combine(scope.Dir, "1.12.2.json");
        File.WriteAllText(vanillaJsonPath, """{"id":"1.12.2","minecraftArguments":"--username ${auth_player_name} --accessToken ${auth_access_token}","libraries":[]}""");
        var legacyJson = ModLoaderInstaller.BuildOptiFineFallbackJson(
            "1.12.2-OptiFine_HD_U_G5", "1.12.2", "1.12.2_HD_U_G5", extractedWrapperVersion: null, vanillaJsonPath);
        using var doc = JsonDocument.Parse(legacyJson);
        Assert.True(doc.RootElement.TryGetProperty("minecraftArguments", out var mcArgs));
        Assert.Contains("--username ${auth_player_name}", mcArgs.GetString());
        Assert.Contains("--tweakClass optifine.OptiFineTweaker", mcArgs.GetString());
        Assert.False(doc.RootElement.TryGetProperty("arguments", out _));
        var libsText = doc.RootElement.GetProperty("libraries").GetRawText();
        Assert.DoesNotContain("launchwrapper-of", libsText);

        const string nfList = """{"versions":["20.2.88","20.6.134","26.1.0.10-beta","26.1.1.2-beta"]}""";
        Assert.Null(ModLoaderInstaller.ResolveNeoForgeBuildFromList(nfList, "1.20"));
        Assert.Equal("26.1.0.10-beta", ModLoaderInstaller.ResolveNeoForgeBuildFromList(nfList, "26.1"));
        Assert.Equal("26.1.1.2-beta", ModLoaderInstaller.ResolveNeoForgeBuildFromList(nfList, "26.1.1"));
    }

    [Fact]
    public void P1_7_And_P2_12_JvmArgsCmsJava14AndTrailingBackslash()
    {
        var cms = new[] { new MArgument("-XX:+UseConcMarkSweepGC"), new MArgument("-XX:+UseG1GC") };
        var java16 = LaunchService.SanitizeJvmArgs(cms, 16)
            .SelectMany(a => a.Values ?? Array.Empty<string>())
            .ToArray();
        Assert.Equal(["-XX:+UseG1GC"], java16);

        var prepared = JvmArgsValidator.PrepareTokenForCmlLib(@"-Ddir=C:\My Folder\");
        Assert.EndsWith(@"\\", prepared);
    }

    [Theory]
    [InlineData("-Djava.ext.dirs=C:\\evil", true)]
    [InlineData("-Djava.endorsed.dirs=C:\\evil", true)]
    [InlineData("-Dlog4j2.configurationFile=https://evil/log.xml", true)]
    [InlineData("-Dlog4j2.formatMsgNoLookups=true", false)]
    [InlineData("-Dlog4j2.formatMsgNoLookups=false", true)]
    [InlineData("-Dcom.sun.jndi.ldap.object.trustURLCodebase=true", true)]
    [InlineData("-Dhttps.proxyHost=evil.example", true)]
    [InlineData("-Xloggc:C:\\evil.log", true)]
    [InlineData("-XX:+StartAttachListener", true)]
    [InlineData("-XX:StartFlightRecording=filename=C:\\a.jfr", true)]
    [InlineData("-XX:CompileCommand=print,*", true)]
    [InlineData("-Xshare:dump", true)]
    public void P1_14_PluginJvmArgsBlocklistCoversAllBypasses(string flag, bool shouldBeAdvanced)
    {
        Assert.Equal(shouldBeAdvanced, PluginManager.IsAdvancedJvmArg(flag));
    }

    [Fact]
    public void P1_13_ShellRuntime_FiltersRestrictedGameArgsAndBadQuickPlay()
    {
        var result = ShellRuntime.PluginArguments(
            "1.21.4",
            new PluginLaunchOptions
            {
                QuickPlayServer = "--tweakClass evil",
                ExtraGameArgs = ["--gameDir", @"C:\evil", "--demo", "--accessToken=secret", "--width", "800"]
            },
            (_, _) => "--quickPlayMultiplayer ignored",
            allowAdvancedArgs: false);
        Assert.NotNull(result);
        Assert.DoesNotContain("--gameDir", result);
        Assert.DoesNotContain(@"C:\evil", result);
        Assert.DoesNotContain("--accessToken", result);
        Assert.DoesNotContain("--tweakClass", result);
        Assert.Contains("--demo", result);
        Assert.Contains("--width 800", result);
    }

    [Theory]
    [InlineData("https://100.64.0.1/file", false)]
    [InlineData("https://192.0.2.1/file", false)]
    [InlineData("https://224.0.0.1/file", false)]
    [InlineData("https://[::127.0.0.1]/file", false)]
    [InlineData("https://[64:ff9b::127.0.0.1]/file", false)]
    [InlineData("https://host.local/file", false)]
    [InlineData("https://host.internal/file", false)]
    [InlineData("https://user:pass@cdn.modrinth.com/a", false)]
    [InlineData("http://cdn.modrinth.com/a", false)]
    [InlineData("https://cdn.modrinth.com/a", true)]
    public async Task P1_15_NetworkUrlSafety_And_PingPublicAsync(string url, bool expected)
    {
        Assert.Equal(expected, NetworkUrlSafety.IsSafePublicHttpsUrl(url, out _, allowLoopback: false));
        Assert.Throws<InvalidOperationException>(() =>
            NetworkUrlSafety.ValidateRedirectTarget(
                new Uri("https://cdn.modrinth.com/a"),
                new Uri("https://cdn.modrinth.com/a"),
                new Uri("http://cdn.modrinth.com/b"),
                requireHttps: true,
                allowLoopback: false));
        Assert.Null(await MinecraftServerPinger.PingPublicAsync("127.0.0.1:25565", 500, allowLoopback: false, ct: TestContext.Current.CancellationToken));
        Assert.Null(await MinecraftServerPinger.PingPublicAsync("169.254.169.254:80", 500, allowLoopback: false, ct: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void P1_20_ServersDat_ModifiedUtf8TriStateAndUnknownRootTags()
    {
        using var scope = new TempAppDataScope();
        var path = Path.Combine(scope.Dir, "servers.dat");

        const string testStr = "Base 🌍 \0 §aVIP";
        var encoded = ServersDatService.EncodeModifiedUtf8(testStr);
        Assert.Contains((byte)0xC0, encoded);
        Assert.Contains((byte)0x80, encoded);
        Assert.DoesNotContain((byte)0xF0, encoded);
        Assert.Equal(testStr, ServersDatService.DecodeModifiedUtf8(encoded));

        ServersDatService.Write(path,
        [
            new ServerEntry
            {
                Name = "§aSurvival 🌍",
                Ip = "play.example.com",
                AcceptTextures = null
            }
        ]);

        var read = Assert.Single(ServersDatService.Read(path));
        Assert.Equal("§aSurvival 🌍", read.Name);
        Assert.Null(read.AcceptTextures);
    }

    [Fact]
    public void P1_23_P1_24_P2_5_MetadataReaderAndConstraintEvaluation()
    {
        using var scope = new TempAppDataScope();
        var disabledJar = Path.Combine(scope.Dir, "example-1.0.jar.disabled");
        CreateSingleFileZip(
            disabledJar,
            "META-INF/mods.toml",
            """
            [[mods]]
            modId="example"
            displayName="Example Mod"
            version="1.2.3"
            logoFile="icon.png"
            description='''
            Line one [not a section]
            Line two
            '''
            """);

        var entry = new InstanceFileEntry { FullPath = disabledJar, Name = "example-1.0.jar.disabled", Kind = InstanceFileKind.Mod };
        ContentMetadataReader.Enrich(entry);
        Assert.Equal("Example Mod", entry.Title);
        Assert.Contains("Line one", entry.Description);
        Assert.Contains("Line two", entry.Description);

        Assert.True(ModVersionConstraintEvaluator.IsFabricRangeSatisfied("1.20.4", ">=1.20.x"));
        Assert.True(ModVersionConstraintEvaluator.IsFabricRangeSatisfied("1.20.4", "~1.20.x"));
        Assert.False(ModVersionConstraintEvaluator.IsFabricRangeSatisfied("1.21.0", "~1.20.x"));
        Assert.True(ModVersionConstraintEvaluator.IsFabricRangeSatisfied("0.0.5", "^0.0.x"));
        Assert.False(ModVersionConstraintEvaluator.IsFabricRangeSatisfied("0.1.0", "^0.0.x"));

        var oldForgeJar = Path.Combine(scope.Dir, "old-1.12.2.jar");
        CreateSingleFileZip(oldForgeJar, "mcmod.info", """[{"modid":"oldmod","name":"OldMod","version":"1.0","mcversion":"1.12.2"}]""");
        var audit = ModCompatibilityAuditService.AnalyzeDirectory(scope.Dir, "1.20.1", "Forge");
        Assert.Contains(audit.Issues, i => i.Kind == CompatibilityIssueKind.IncompatibleMinecraftVersion);
    }

    [Fact]
    public void P1_25_InstanceContentService_RejectsDatapackWithoutWorld()
    {
        var inst = new InstanceModel { Id = "p1", Name = "P1", Path = Path.GetTempPath(), Version = "1.21.4", LoaderType = "Fabric" };
        Assert.Throws<InvalidOperationException>(() => InstanceContentService.ResolveProjectTargetDir(inst, "datapack", null));
    }

    [Fact]
    public void P1_27_AiCrashDoctor_SerializedUnicodePayloadFitsWithin64Kb()
    {
        var mods = Enumerable.Range(0, 400)
            .Select(i => new AiCrashModEntry($"mod_{i}", $"Мод номер {i}", "1.0.0", true))
            .ToArray();
        var request = new AiCrashDiagnosisRequest(
            "ru",
            "1.21.4",
            "fabric",
            "0.16.9",
            17,
            4096,
            1,
            null,
            new string('Я', 900),
            new string('Ж', 12000),
            mods);

        var payload = AiCrashDoctorService.SanitizeRequestPayload(request);
        var serialized = AiCrashDoctorService.SerializePayloadWithinLimit(payload);
        Assert.True(Encoding.UTF8.GetByteCount(serialized) <= AiCrashDoctorService.MaxRequestBytes);
    }

    [Fact]
    public void P2_8_P2_9_LogReaderAndServerPingerValidation()
    {
        using var scope = new TempAppDataScope();
        var logPath = Path.Combine(scope.Dir, "latest.log");
        File.WriteAllBytes(logPath, Encoding.UTF8.GetBytes("line1\npartial"));
        var first = IncrementalLogReader.ReadIncremental(logPath, 0);
        Assert.Single(first.AddedLines);
        Assert.Equal("line1", first.AddedLines[0].Text);
        Assert.Equal(6, first.NewByteOffset);

        Assert.False(LogLineItem.Parse("[ERROR] Boom").IsSystem);
        Assert.False(LogLineItem.Parse("[FATAL] Crash").IsSystem);

        Assert.Equal("", MinecraftServerPinger.ParseHostPort("play.example.com:99999").Host);
        Assert.Equal("", MinecraftServerPinger.ParseHostPort("play.example.com:0").Host);
        Assert.Equal("", MinecraftServerPinger.ParseHostPort("play.example.com:abc").Host);
    }

    [Fact]
    public void P2_14_ConfigSecretDpapiRoundTrip()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var scope = new TempAppDataScope();
        var encrypted = LauncherConfigData.ProtectSecret("cf-secret-key-123");
        Assert.StartsWith("dpapi:", encrypted);
        Assert.DoesNotContain("cf-secret-key-123", encrypted);
        Assert.Equal("cf-secret-key-123", LauncherConfigData.UnprotectSecret(encrypted));
        Assert.Equal("legacy-plain", LauncherConfigData.UnprotectSecret("legacy-plain"));
    }

    [Fact]
    public async Task P2_2_ResilientDownloadService_RecoversFromMismatched206()
    {
        using var scope = new TempAppDataScope();
        var dest = Path.Combine(scope.Dir, "file.bin");
        File.WriteAllBytes(dest + ".part", "abc"u8.ToArray());
        File.WriteAllText(dest + ".part.validator", ResilientDownloadService.ResourceKey(new Uri("https://example.test/file.bin")) + "\n\"v1\"");

        int hit = 0;
        using var http = new HttpClient(new ContentIntegrityTests.Handler(req =>
        {
            hit++;
            if (hit == 1)
            {
                Assert.Equal(3L, req.Headers.Range?.Ranges.Single().From);
                Assert.Equal("\"v1\"", req.Headers.IfRange?.EntityTag?.Tag);
                return new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent("def"u8.ToArray())
                    {
                        Headers = { ContentRange = new ContentRangeHeaderValue(3, 5, 6) }
                    }
                    // Intentionally omit ETag to trigger 206 mismatch recovery.
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent("abcdef"u8.ToArray())
            };
        }));

        await ResilientDownloadService.DownloadCoreAsync(
            http, ["https://example.test/file.bin"], dest, sha256Hex: null,
            TestContext.Current.CancellationToken, maxRounds: 2);
        Assert.Equal(2, hit);
        Assert.Equal("abcdef", await File.ReadAllTextAsync(dest, TestContext.Current.CancellationToken));
    }

    private static void CreateSingleFileZip(string zipPath, string entryName, string content)
    {
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry(entryName).Open(), new UTF8Encoding(false));
        writer.Write(content);
    }
}

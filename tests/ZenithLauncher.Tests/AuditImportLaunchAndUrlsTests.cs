using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Common.Utils;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Instances;
using ZenithLauncher.Services.Launch;
using ZenithLauncher.ViewModels.Components;

namespace ZenithLauncher.Tests;

public class AuditImportLaunchAndUrlsTests
{
    [Fact]
    public void SanitizeImportedJvmArgs_RemovesDisallowedFlagsAndKeepsSafeFlags()
    {
        var raw =
            "-XX:+UseG1GC " +
            "-javaagent:evil.jar " +
            "\"-agentlib:jdwp=transport=dt_socket\" " +
            "-agentpath:native.dll " +
            "-javaagent split-agent.jar " +
            "-XX:OnError=\"calc.exe\" " +
            "-XX:OnOutOfMemoryError=reboot " +
            "-Xbootclasspath/a:bad.jar " +
            "@args.txt " +
            "-XX:Flags=custom.flags " +
            "-Djava.library.path=C:\\evil " +
            "-Dorg.lwjgl.librarypath=C:\\evil2 " +
            "-Djava.system.class.loader=com.EvilLoader " +
            "-Xmx4G";

        var (sanitized, dropped) = InstanceImportService.SanitizeImportedJvmArgs(raw);

        Assert.Equal("-XX:+UseG1GC -Xmx4G", sanitized);
        Assert.Equal(12, dropped);
    }

    [Fact]
    public void SanitizeImportedJvmArgs_DropsMalformedQuotes()
    {
        var (sanitized, dropped) = InstanceImportService.SanitizeImportedJvmArgs("-Xmx2G -Dbad=\"unclosed");
        Assert.Equal(string.Empty, sanitized);
        Assert.True(dropped > 0);
    }

    [Fact]
    public async Task InstanceImportService_DropsJavaPath_FiltersJvmArgs_AndSkipsProtectedFiles()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();

        var mmcDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "mmc_inst")).FullName;
        var mcDir = Directory.CreateDirectory(Path.Combine(mmcDir, ".minecraft")).FullName;
        Directory.CreateDirectory(Path.Combine(mcDir, "mods"));
        await File.WriteAllTextAsync(Path.Combine(mcDir, "mods", "ok.jar"), "jar", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Combine(mmcDir, "instance.cfg"),
            "name=ImportedMmc\nIntendedVersion=1.20.1\nJavaPath=C:\\Windows\\System32\\cmd.exe\nJvmArgs=-XX:+UseG1GC -javaagent:bad.jar\n",
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Combine(mmcDir, "mmc-pack.json"),
            """{"formatVersion":1,"components":[{"uid":"net.minecraft","version":"1.20.1"}]}""",
            TestContext.Current.CancellationToken);

        var found = MultiMcPrismImporter.ReadInstanceDir(mmcDir, "fallback");
        Assert.NotNull(found);
        Assert.Equal(string.Empty, found!.JavaPath);

        var result = await InstanceImportService.ImportAsync(service, mmcDir, TestContext.Current.CancellationToken);
        Assert.Equal(1, result.Imported);
        Assert.Contains(result.Warnings, w => w.Contains("JVM argument", StringComparison.OrdinalIgnoreCase));

        var imported = Assert.Single(service.GetInstances());
        Assert.True(string.IsNullOrEmpty(imported.CustomJavaPath));
        Assert.Equal("-XX:+UseG1GC", imported.JvmArgs);

        // Protected metadata files in Modrinth overrides / client-overrides must not be imported
        var packDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "mr_protected")).FullName;
        Directory.CreateDirectory(Path.Combine(packDir, "overrides", ".zenith_backups"));
        Directory.CreateDirectory(Path.Combine(packDir, "client-overrides"));
        await File.WriteAllTextAsync(
            Path.Combine(packDir, "modrinth.index.json"),
            """{"formatVersion":1,"game":"minecraft","name":"ProtectedPack","dependencies":{"minecraft":"1.21.1"},"files":[]}""",
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(packDir, "overrides", ".zenith-installed.json"), "evil", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(packDir, "overrides", "instance.json"), "evil", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(packDir, "overrides", ".zenith_backups", "b.bak"), "evil", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(packDir, "client-overrides", ".zenith-modpack-files.json"), "evil", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(packDir, "overrides", "options.txt"), "fov:70", TestContext.Current.CancellationToken);

        var mrRes = await InstanceImportService.ImportAsync(service, packDir, TestContext.Current.CancellationToken);
        Assert.Equal(1, mrRes.Imported);
        var mrInst = Assert.Single(service.GetInstances(), i => i.Name == "ProtectedPack");
        Assert.True(File.Exists(Path.Combine(mrInst.Path, "options.txt")));
        Assert.False(File.Exists(Path.Combine(mrInst.Path, ".zenith-installed.json")));
        Assert.False(Directory.Exists(Path.Combine(mrInst.Path, ".zenith_backups")));
        Assert.NotEqual("evil", await File.ReadAllTextAsync(Path.Combine(mrInst.Path, ".zenith-modpack-files.json"), TestContext.Current.CancellationToken));
        Assert.NotEqual("evil", await File.ReadAllTextAsync(Path.Combine(mrInst.Path, "instance.json"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InstanceImportService_RejectsInvalidVersionAndUnsafeUrls()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();

        var badPack = Directory.CreateDirectory(Path.Combine(scope.Dir, "bad_ver_pack")).FullName;
        await File.WriteAllTextAsync(
            Path.Combine(badPack, "modrinth.index.json"),
            """{"formatVersion":1,"game":"minecraft","name":"BadVer","dependencies":{"minecraft":"../1.20.1"},"files":[]}""",
            TestContext.Current.CancellationToken);

        var res = await InstanceImportService.ImportAsync(service, badPack, TestContext.Current.CancellationToken);
        Assert.Equal(0, res.Imported);
        Assert.Equal(1, res.Skipped);

        string[] unsafeUrls =
        [
            "http://example.com/pack.mrpack",
            "file:///C:/pack.mrpack",
            "https://localhost/pack.mrpack",
            "https://127.0.0.1/pack.mrpack",
            "https://169.254.169.254/latest/meta-data",
            "https://10.0.0.5/pack.mrpack",
            "https://192.168.1.1/pack.mrpack",
            "https://[::1]/pack.mrpack",
            "https://user:pass@example.com/pack.mrpack"
        ];

        foreach (var badUrl in unsafeUrls)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                InstanceImportService.ImportFromUrlAsync(service, badUrl, TestContext.Current.CancellationToken));
        }
    }

    [Theory]
    [InlineData("https://example.com/page", true)]
    [InlineData("http://example.com/page", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("&#106;avascript&#x3a;alert(1)", false)]
    [InlineData("&amp;#106;avascript:alert(1)", false)]
    [InlineData("file:///C:/Windows/System32/cmd.exe", false)]
    [InlineData("\\\\server\\share\\file.exe", false)]
    [InlineData("https://user:pass@example.com/page", false)]
    [InlineData("https://example.com/\r\nheader", false)]
    [InlineData("ms-msdt:/id PCWDiagnostic", false)]
    public void SafeExternalHttpUrl_AllowsOnlyCleanHttpAndHttps(string url, bool expected)
    {
        Assert.Equal(expected, CatalogDownloadHelper.IsSafeExternalHttpUrl(url));
    }

    [Fact]
    public void MarkdownBlockParser_StripsUnsafeLinksAndEntities()
    {
        var md = """
            [Safe](https://example.com/ok)
            <a href="&#106;avascript:alert(1)">BadHtml</a>
            [BadRef][evil]
            [SafeRef][good]

            [evil]: file:///C:/Windows/System32/calc.exe
            [good]: https://modrinth.com/mod/sodium
            """;

        var blocks = MarkdownBlockParser.Parse(md);
        Assert.All(blocks, b =>
        {
            foreach (var span in b.Spans)
            {
                if (!string.IsNullOrEmpty(span.LinkUrl))
                    Assert.True(CatalogDownloadHelper.IsSafeExternalHttpUrl(span.LinkUrl), $"Unsafe link leaked: {span.LinkUrl}");
            }
            if (!string.IsNullOrEmpty(b.LinkUrl))
                Assert.True(CatalogDownloadHelper.IsSafeExternalHttpUrl(b.LinkUrl), $"Unsafe block link leaked: {b.LinkUrl}");
        });

        Assert.Contains(blocks, b => b.Spans.Exists(s => s.Text == "BadHtml" && s.LinkUrl == null));
        Assert.Contains(blocks, b => b.Spans.Exists(s => s.Text.Contains("BadRef", StringComparison.Ordinal) && s.LinkUrl == null));
        Assert.Contains(blocks, b => b.Spans.Exists(s => s.Text == "SafeRef" && s.LinkUrl == "https://modrinth.com/mod/sodium"));
    }

    [Fact]
    public void InstanceShortcutService_EscapesQuotesTrailingSlashAndCreatesShortcut()
    {
        using var scope = new TempAppDataScope();
        var inst = new InstanceModel { Name = "Pack \"A\"\\\r\n", Version = "1.21.4" };

        var args = InstanceShortcutService.BuildShortcutArguments(inst);
        Assert.Equal("--launch \"Pack \\\"A\\\"\\\\\"", args);

        if (OperatingSystem.IsWindows())
        {
            var lnkPath = Path.Combine(scope.Dir, "shortcut-test.lnk");
            var exePath = Environment.ProcessPath ?? Path.Combine(Environment.SystemDirectory, "notepad.exe");
            Assert.True(InstanceShortcutService.CreateWindowsShortcut(inst, lnkPath, exePath, scope.Dir));
            Assert.True(File.Exists(lnkPath));
            Assert.True(new FileInfo(lnkPath).Length > 0);
        }
    }

    [Theory]
    [InlineData("mods/file.jar:ads")]
    [InlineData("mods/CON.txt")]
    [InlineData("NUL")]
    [InlineData("mods/trail.")]
    [InlineData("mods/trail ")]
    [InlineData("mods/../escape.txt")]
    public void ZipHelper_RejectsDisallowedEntryNames(string entryName)
    {
        using var scope = new TempAppDataScope();
        var zipPath = Path.Combine(scope.Dir, "bad.zip");
        var outDir = Path.Combine(scope.Dir, "out");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            using var w = new StreamWriter(zip.CreateEntry(entryName).Open());
            w.Write("x");
        }

        Assert.Throws<InvalidDataException>(() => ZipHelper.SafeExtractZip(zipPath, outDir, overwriteFiles: true));
    }

    [Fact]
    public void ZipHelper_EnforcesLimitsAndCleansPartialOutput()
    {
        using var scope = new TempAppDataScope();
        var outDir = Path.Combine(scope.Dir, "out");

        var manyZip = Path.Combine(scope.Dir, "many.zip");
        using (var zip = ZipFile.Open(manyZip, ZipArchiveMode.Create))
        {
            for (int i = 0; i < 4; i++)
                using (var w = new StreamWriter(zip.CreateEntry($"f{i}.txt").Open()))
                    w.Write("ok");
        }
        Assert.Throws<InvalidDataException>(() =>
            ZipHelper.SafeExtractZip(manyZip, outDir, overwriteFiles: true, maxEntries: 3, maxSingleEntryBytes: 1024, maxTotalExtractedBytes: 4096, maxCompressionRatio: 200));

        var bigZip = Path.Combine(scope.Dir, "big.zip");
        using (var zip = ZipFile.Open(bigZip, ZipArchiveMode.Create))
        {
            using var s = zip.CreateEntry("large.bin").Open();
            s.Write(new byte[2048]);
        }
        Assert.Throws<InvalidDataException>(() =>
            ZipHelper.SafeExtractZip(bigZip, outDir, overwriteFiles: true, maxEntries: 10, maxSingleEntryBytes: 512, maxTotalExtractedBytes: 4096, maxCompressionRatio: 200));
        Assert.False(File.Exists(Path.Combine(outDir, "large.bin")));

        // Decompression ratio bomb (> 200:1 on entry > 1 MB)
        var bombZip = Path.Combine(scope.Dir, "bomb.zip");
        using (var zip = ZipFile.Open(bombZip, ZipArchiveMode.Create))
        {
            using var s = zip.CreateEntry("zeros.bin", CompressionLevel.SmallestSize).Open();
            var block = new byte[65536];
            for (int i = 0; i < 32; i++) s.Write(block); // 2 MB of zeros
        }
        Assert.Throws<InvalidDataException>(() => ZipHelper.SafeExtractZip(bombZip, outDir, overwriteFiles: true));
        Assert.False(File.Exists(Path.Combine(outDir, "zeros.bin")));
    }

    [Fact]
    public async Task RequiredPackFiles_AndExportService_EnforceSafetyInvariants()
    {
        using var scope = new TempAppDataScope();

        Assert.Throws<InvalidDataException>(() => RequiredPackFiles.Under(scope.Dir, "mods/CON.jar"));
        Assert.Throws<InvalidDataException>(() => RequiredPackFiles.Under(scope.Dir, "mods/a:b"));
        Assert.Throws<InvalidDataException>(() => RequiredPackFiles.Under(scope.Dir, "instance.json"));
        Assert.Throws<InvalidDataException>(() => RequiredPackFiles.Under(scope.Dir, ".zenith-installed.json"));
        Assert.Throws<InvalidDataException>(() => RequiredPackFiles.Under(scope.Dir, ".zenith_backups/old.jar"));

        using var noHashDoc = JsonDocument.Parse("""
        {
          "name": "NoHash",
          "files": [
            { "path": "mods/a.jar", "downloads": ["https://cdn.modrinth.com/a.jar"] }
          ]
        }
        """);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            RequiredPackFiles.ModrinthAsync(noHashDoc.RootElement, scope.Dir, TestContext.Current.CancellationToken));

        using var httpDoc = JsonDocument.Parse("""
        {
          "name": "HttpUrl",
          "files": [
            {
              "path": "mods/a.jar",
              "hashes": { "sha1": "0123456789abcdef0123456789abcdef01234567" },
              "downloads": ["http://example.com/a.jar"]
            }
          ]
        }
        """);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            RequiredPackFiles.ModrinthAsync(httpDoc.RootElement, scope.Dir, TestContext.Current.CancellationToken));

        // PackInstallPrompts.VerifyOptionalSha1 rejects malformed or mismatched SHA-1
        var testFile = Path.Combine(scope.Dir, "sample.jar");
        await File.WriteAllTextAsync(testFile, "hello", TestContext.Current.CancellationToken);
        var actualSha1 = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes("hello")));
        Assert.True(PackInstallPrompts.VerifyOptionalSha1(testFile, actualSha1));
        Assert.False(PackInstallPrompts.VerifyOptionalSha1(testFile, "not-a-sha1"));
        Assert.False(PackInstallPrompts.VerifyOptionalSha1(testFile, new string('0', 40)));

        // InstanceExportService blocks target anywhere inside instance.Path and strips INI newlines / JavaPath
        var instDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "inst")).FullName;
        Directory.CreateDirectory(Path.Combine(instDir, "saves"));
        var inst = new InstanceModel
        {
            Name = "My\r\nName=Evil",
            Version = "1.21.4\nExtra=1",
            CustomJavaPath = "C:\\Secret\\java.exe",
            JvmArgs = "-XX:+UseG1GC\nInjected=1",
            Path = instDir
        };
        await Assert.ThrowsAsync<IOException>(() =>
            InstanceExportService.ExportAsync(inst, "prism", Path.Combine(instDir, "saves", "out.zip"), cancellationToken: TestContext.Current.CancellationToken));

        var outZip = Path.Combine(scope.Dir, "prism.zip");
        await InstanceExportService.ExportAsync(inst, "prism", outZip, cancellationToken: TestContext.Current.CancellationToken);
        using var zip = ZipFile.OpenRead(outZip);
        var cfg = new StreamReader(zip.GetEntry("instance.cfg")!.Open()).ReadToEnd();
        Assert.DoesNotContain("JavaPath=", cfg);
        Assert.DoesNotContain("\nExtra=1", cfg);
        Assert.DoesNotContain("\nInjected=1", cfg);
        Assert.DoesNotContain("\r\nName=Evil", cfg);
    }

    [Fact]
    public void Authlib_InstanceId_JavaExe_AndModLoaderValidators_Work()
    {
        using var scope = new TempAppDataScope();

        Assert.True(LaunchService.IsTrustedAuthlibDownloadUrl("https://authlib-injector.yushi.moe/artifact/53/authlib-injector-1.2.8.jar"));
        Assert.True(LaunchService.IsTrustedAuthlibDownloadUrl("https://github.com/yushijinhun/authlib-injector/releases/download/v1.2.8/authlib-injector-1.2.8.jar"));
        Assert.False(LaunchService.IsTrustedAuthlibDownloadUrl("https://github.com/yawk/authlib-injector/releases/download/v1.2.8/authlib-injector-1.2.8.jar"));
        Assert.False(LaunchService.IsTrustedAuthlibDownloadUrl("http://authlib-injector.yushi.moe/a.jar"));
        Assert.False(LaunchService.IsTrustedAuthlibDownloadUrl("https://evil.example/authlib.jar"));

        var validHash = new string('a', 64);
        Assert.True(LaunchService.TryParseAuthlibMetadata(
            "{\"download_url\":\"https://authlib-injector.yushi.moe/artifact/53/authlib-injector-1.2.8.jar\",\"checksums\":{\"sha256\":\"" + validHash + "\"}}",
            out var dlUrl,
            out var sha));
        Assert.Equal(validHash, sha);
        Assert.StartsWith("https://authlib-injector.yushi.moe/", dlUrl);
        Assert.False(LaunchService.TryParseAuthlibMetadata(
            """{"download_url":"https://authlib-injector.yushi.moe/artifact/53/authlib-injector-1.2.8.jar"}""",
            out _,
            out _));
        Assert.False(LaunchService.TryParseAuthlibMetadata(
            "{\"download_url\":\"https://evil.example/a.jar\",\"checksums\":{\"sha256\":\"" + validHash + "\"}}",
            out _,
            out _));

        LaunchService.ValidateSafeInstanceId("abc123_profile-1");
        Assert.Throws<InvalidDataException>(() => LaunchService.ValidateSafeInstanceId(".."));
        Assert.Throws<InvalidDataException>(() => LaunchService.ValidateSafeInstanceId("a/b"));
        Assert.Throws<InvalidDataException>(() => LaunchService.ValidateSafeInstanceId("CON"));

        var badExe = Path.Combine(scope.Dir, "not-java.exe");
        var goodExe = Path.Combine(scope.Dir, "javaw.exe");
        File.WriteAllText(badExe, "stub");
        File.WriteAllText(goodExe, "stub");
        Assert.Throws<InvalidOperationException>(() => JavaRuntimeService.ValidateJavaExecutablePath(badExe, "missing"));
        Assert.Equal(goodExe, JavaRuntimeService.ValidateJavaExecutablePath(goodExe, "missing"));

        ModLoaderInstaller.ValidateArtifactToken("1.21.4", "mc");
        ModLoaderInstaller.ValidateArtifactToken("47.4.10", "forge");
        Assert.Throws<InvalidDataException>(() => ModLoaderInstaller.ValidateArtifactToken("../1.21.4", "mc"));
        Assert.Throws<InvalidDataException>(() => ModLoaderInstaller.ValidateArtifactToken("1.21:4", "mc"));

        var digestFile = Path.Combine(scope.Dir, "installer.jar");
        var data = Encoding.UTF8.GetBytes("installer-content");
        File.WriteAllBytes(digestFile, data);
        Assert.True(ModLoaderInstaller.VerifyFileDigest(digestFile, Convert.ToHexString(SHA1.HashData(data)), "SHA1"));
        Assert.True(ModLoaderInstaller.VerifyFileDigest(digestFile, Convert.ToHexString(SHA256.HashData(data)), "SHA256"));
        Assert.True(ModLoaderInstaller.VerifyFileDigest(digestFile, Convert.ToHexString(SHA512.HashData(data)), "SHA512"));
        Assert.False(ModLoaderInstaller.VerifyFileDigest(digestFile, new string('0', 40), "SHA1"));
    }

    [Fact]
    public async Task QuickPlayValidation_AndBoundedIpcRead_Work()
    {
        using var scope = new TempAppDataScope();
        var instDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "inst")).FullName;
        Directory.CreateDirectory(Path.Combine(instDir, "saves", "SurvivalWorld"));

        Assert.True(LaunchViewModel.IsValidQuickPlayWorldFolder(instDir, "SurvivalWorld"));
        Assert.False(LaunchViewModel.IsValidQuickPlayWorldFolder(instDir, "MissingWorld"));
        Assert.False(LaunchViewModel.IsValidQuickPlayWorldFolder(instDir, "../SurvivalWorld"));
        Assert.False(LaunchViewModel.IsValidQuickPlayWorldFolder(instDir, "-bad"));
        Assert.False(LaunchViewModel.IsValidQuickPlayWorldFolder(instDir, "Survival\"World"));
        Assert.False(LaunchViewModel.IsValidQuickPlayWorldFolder(instDir, "CON"));

        Assert.Equal("--quickPlayMultiplayer \"[::1]:25565\"", LaunchViewModel.BuildQuickPlayMultiplayerArg("1.21.1", "[::1]:25565"));
        Assert.Null(LaunchViewModel.BuildQuickPlayMultiplayerArg("1.21.1", "-Xmx1G"));
        Assert.Null(LaunchViewModel.BuildQuickPlayMultiplayerArg("1.21.1", "play.test.net\" --accessToken x"));
        Assert.Null(LaunchViewModel.BuildQuickPlayMultiplayerArg("1.21.1", "play.test.net\n--evil"));
        Assert.Null(LaunchViewModel.BuildQuickPlayMultiplayerArg("1.21.1", "play.test.net:99999"));

        using (var showStream = new MemoryStream(Encoding.UTF8.GetBytes("SHOW\r\n")))
            Assert.Equal(Array.Empty<string>(), await Program.ReadCommandAsync(showStream, TestContext.Current.CancellationToken));

        using (var hugeStream = new MemoryStream(Encoding.UTF8.GetBytes(new string('A', Program.MaxIpcLineBytes + 1) + "\n")))
            Assert.Null(await Program.ReadCommandAsync(hugeStream, TestContext.Current.CancellationToken));
    }
}

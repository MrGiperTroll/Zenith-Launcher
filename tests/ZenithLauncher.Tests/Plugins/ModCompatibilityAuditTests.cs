using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Instances;

namespace ZenithLauncher.Tests.Plugins;

public class ModCompatibilityAuditTests
{
    [Theory]
    [InlineData("*", "1.21.4", true)]
    [InlineData("1.21.x", "1.21.4", true)]
    [InlineData("1.21.*", "1.20.1", false)]
    [InlineData("~1.21.1", "1.21.4", true)]
    [InlineData("~1.21.1", "1.22.0", false)]
    [InlineData("^1.21.1", "1.21.5", true)]
    [InlineData("^1.21.1", "2.0.0", false)]
    [InlineData(">=1.20.1 <=1.20.4", "1.20.2", true)]
    [InlineData(">=1.20.1 <=1.20.4", "1.20.6", false)]
    [InlineData("1.20.1 || 1.21.1", "1.21.1", true)]
    [InlineData("1.20.1 || 1.21.1", "1.21.4", false)]
    public void EvaluateFabricSemVer_SupportsWildcardsOperatorsTildeCaretAndUnions(string constraint, string actual, bool expected)
    {
        Assert.Equal(expected, ModVersionConstraintEvaluator.IsFabricRangeSatisfied(actual, constraint));
    }

    [Theory]
    [InlineData("[1.20.1,1.21)", "1.20.1", true)]
    [InlineData("[1.20.1,1.21)", "1.20.6", true)]
    [InlineData("[1.20.1,1.21)", "1.21", false)]
    [InlineData("[1.20.1]", "1.20.1", true)]
    [InlineData("[1.20.1]", "1.20.2", false)]
    [InlineData("(1.20,1.20.4]", "1.20", false)]
    [InlineData("(1.20,1.20.4]", "1.20.4", true)]
    [InlineData("(,1.20.4]", "1.19.4", true)]
    [InlineData("(,1.20.4]", "1.20.5", false)]
    [InlineData("[1.20.1,1.20.4],[1.21,1.21.4]", "1.21.1", true)]
    [InlineData("[1.20.1,1.20.4],[1.21,1.21.4]", "1.20.6", false)]
    public void EvaluateMavenRange_SupportsInclusiveExclusiveBoundsAndMultiIntervals(string range, string actual, bool expected)
    {
        Assert.Equal(expected, ModVersionConstraintEvaluator.IsMavenRangeSatisfied(actual, range));
    }

    [Fact]
    public async Task ModMetaReader_ParsesFabricQuiltNeoForgeForgeMcmodAndClassMajor()
    {
        using var scope = new TempAppDataScope();
        var modsDir = Path.Combine(scope.Dir, "mods");
        Directory.CreateDirectory(modsDir);

        var fabricJar = Path.Combine(modsDir, "sample-fabric.jar");
        await CreateJarAsync(fabricJar, ("fabric.mod.json", """
            {
              "id": "sodium",
              "name": "Sodium",
              "version": "0.6.5",
              "provides": ["indium-compat"],
              "depends": {
                "minecraft": "~1.21.1",
                "fabric-api": ">=0.100.0"
              },
              "breaks": {
                "optifine": "*"
              }
            }
            """), classMajor: 65);

        var quiltJar = Path.Combine(modsDir, "sample-quilt.jar");
        await CreateJarAsync(quiltJar, ("quilt.mod.json", """
            {
              "quilt_loader": {
                "id": "qsl",
                "version": "9.0.0",
                "provides": [{ "id": "fabric-api", "version": "0.102.0" }],
                "metadata": { "name": "Quilt Standard Libraries" },
                "depends": [{ "id": "minecraft", "versions": ">=1.21 <=1.21.4" }]
              }
            }
            """));

        var neoJar = Path.Combine(modsDir, "sample-neoforge.jar");
        await CreateJarAsync(neoJar, ("META-INF/neoforge.mods.toml", """
            [[mods]]
            modId="jei"
            version="19.8.0"
            displayName="Just Enough Items"

            [[dependencies.jei]]
            modId="minecraft"
            mandatory=true
            versionRange="[1.21,1.21.5)"
            """));

        var legacyJar = Path.Combine(modsDir, "sample-legacy.jar");
        await CreateJarAsync(legacyJar, ("mcmod.info", """
            [{ "modid": "thaumcraft", "name": "Thaumcraft", "version": "6.1", "mcversion": "1.12.2" }]
            """));

        Assert.True(ModMetaReader.TryReadDetailedMetadata(fabricJar, out var fMeta));
        Assert.Equal("sodium", fMeta.ModId);
        Assert.Contains("Fabric", fMeta.DetectedLoaders);
        Assert.Contains("indium-compat", fMeta.Provides);
        Assert.Equal(21, fMeta.BytecodeJavaMajor);
        Assert.Contains(fMeta.Dependencies, d => d.ModId == "optifine" && d.Kind == "conflicts");

        Assert.True(ModMetaReader.TryReadDetailedMetadata(quiltJar, out var qMeta));
        Assert.Contains("Quilt", qMeta.DetectedLoaders);
        Assert.Contains("fabric-api", qMeta.Provides);

        Assert.True(ModMetaReader.TryReadDetailedMetadata(neoJar, out var nMeta));
        Assert.Contains("NeoForge", nMeta.DetectedLoaders);
        Assert.Contains("[1.21,1.21.5)", nMeta.MinecraftVersionRanges);

        Assert.True(ModMetaReader.TryReadDetailedMetadata(legacyJar, out var lMeta));
        Assert.Equal("thaumcraft", lMeta.ModId);
        Assert.Contains("1.12.2", lMeta.MinecraftVersionRanges);
    }

    [Fact]
    public async Task AnalyzeDirectory_OneWrongModInCompatiblePack_FlagsSingleModNotWholeModpackMismatch()
    {
        using var scope = new TempAppDataScope();
        var modsDir = Path.Combine(scope.Dir, "mods");
        Directory.CreateDirectory(modsDir);

        foreach (var id in new[] { "fabric-api", "sodium", "lithium", "iris" })
        {
            await CreateJarAsync(Path.Combine(modsDir, $"{id}.jar"), ("fabric.mod.json",
                $$"""{ "id": "{{id}}", "name": "{{id}}", "version": "1.0.0", "depends": { "minecraft": "~1.21.4", "fabric-api": "*" } }"""));
        }

        await CreateJarAsync(Path.Combine(modsDir, "outdated-forge.jar"), ("META-INF/mods.toml", """
            [[mods]]
            modId="oldmod"
            version="2.0.0"
            displayName="Old Forge Mod"

            [[dependencies.oldmod]]
            modId="minecraft"
            mandatory=true
            versionRange="[1.20.1,1.20.2)"
            """));

        var report = ModCompatibilityAuditService.AnalyzeDirectory(modsDir, "1.21.4", "Fabric");

        Assert.Equal(5, report.TotalEnabledMods);
        Assert.Equal(4, report.CompatibleModsCount);
        Assert.Equal(1, report.IncompatibleModsCount);
        Assert.False(report.IsWholeModpackMismatch);
        Assert.Equal("Fabric", report.DominantLoader);
        Assert.Equal("1.21.4", report.DominantMinecraftVersion);

        var issue = Assert.Single(report.Issues);
        Assert.Equal("outdated-forge.jar", issue.FileName);
        Assert.Equal(CompatibilityIssueKind.WrongLoader, issue.Kind);
    }

    [Fact]
    public async Task AnalyzeDirectory_WholeForge1201ModpackOnFabric1214_FlagsWholeModpackMismatch()
    {
        using var scope = new TempAppDataScope();
        var modsDir = Path.Combine(scope.Dir, "mods");
        Directory.CreateDirectory(modsDir);

        for (int i = 1; i <= 6; i++)
        {
            await CreateJarAsync(Path.Combine(modsDir, $"forge-mod-{i}.jar"), ("META-INF/mods.toml", $$"""
                [[mods]]
                modId="forgemod{{i}}"
                version="1.2.3"
                displayName="Forge Mod {{i}}"

                [[dependencies.forgemod{{i}}]]
                modId="minecraft"
                mandatory=true
                versionRange="[1.20.1,1.20.2)"
                """));
        }

        var report = ModCompatibilityAuditService.AnalyzeDirectory(modsDir, "1.21.4", "Fabric");

        Assert.Equal(6, report.TotalEnabledMods);
        Assert.Equal(0, report.CompatibleModsCount);
        Assert.Equal(6, report.IncompatibleModsCount);
        Assert.True(report.IsWholeModpackMismatch);
        Assert.Equal("Forge", report.DominantLoader);
        Assert.True(report.DominantLoaderShare >= 0.8);
        Assert.Equal("1.20.1", report.DominantMinecraftVersion);
        Assert.True(report.DominantVersionShare >= 0.8);
    }

    [Fact]
    public async Task AnalyzeDirectory_IgnoresDisabledMods_DetectsMissingDependencyProvidesAndConflicts()
    {
        using var scope = new TempAppDataScope();
        var modsDir = Path.Combine(scope.Dir, "mods");
        Directory.CreateDirectory(modsDir);

        await CreateJarAsync(Path.Combine(modsDir, "qsl.jar"), ("quilt.mod.json", """
            {
              "quilt_loader": {
                "id": "qsl",
                "version": "1.0.0",
                "provides": ["fabric-api"],
                "depends": [{ "id": "minecraft", "versions": "1.21.4" }]
              }
            }
            """));

        await CreateJarAsync(Path.Combine(modsDir, "mod-needing-cloth.jar"), ("fabric.mod.json", """
            {
              "id": "mymod",
              "name": "My Mod",
              "version": "1.0.0",
              "depends": {
                "minecraft": "1.21.4",
                "fabric-api": "*",
                "cloth-config": ">=15.0.0"
              }
            }
            """));

        await CreateJarAsync(Path.Combine(modsDir, "bad-ignored.jar.disabled"), ("META-INF/mods.toml", """
            [[mods]]
            modId="ignored"
            version="1.0.0"
            displayName="Ignored Disabled Mod"
            """));

        var report = ModCompatibilityAuditService.AnalyzeDirectory(modsDir, "1.21.4", "Quilt");

        Assert.Equal(2, report.TotalEnabledMods);
        var issue = Assert.Single(report.Issues);
        Assert.Equal(CompatibilityIssueKind.MissingDependency, issue.Kind);
        Assert.Equal("cloth-config", issue.RequiredModId);
        var (_, incompatible) = InstanceVersionMigrationService.EvaluateModCompatibility(
            modsDir, "1.21.4", "Quilt", TestContext.Current.CancellationToken);
        Assert.Equal(Path.Combine(modsDir, "mod-needing-cloth.jar"), Assert.Single(incompatible));
    }

    [Fact]
    public async Task ModMetaReader_ExtractsFabricApiNestedJarsIntoProvidesAndAuditSatisfiesSubmoduleDependencies()
    {
        using var scope = new TempAppDataScope();
        var modsDir = Path.Combine(scope.Dir, "mods");
        Directory.CreateDirectory(modsDir);

        var fabricApiPath = Path.Combine(modsDir, "fabric-api-0.100.8+1.21.jar");
        await CreateFabricJarWithNestedSubmodulesAsync(
            fabricApiPath,
            """
            {
              "id": "fabric-api",
              "name": "Fabric API",
              "version": "0.100.8+1.21",
              "depends": { "minecraft": "~1.21" },
              "jars": [
                { "file": "META-INF/jars/fabric-resource-loader-v0-1.1.5.jar" },
                { "file": "META-INF/jars/fabric-api-base-0.4.42.jar" }
              ]
            }
            """,
            ("META-INF/jars/fabric-resource-loader-v0-1.1.5.jar",
                """{ "id": "fabric-resource-loader-v0", "version": "1.1.5+abc" }"""),
            ("META-INF/jars/fabric-api-base-0.4.42.jar",
                """{ "id": "fabric-api-base", "version": "0.4.42+def" }"""));

        Assert.True(ModMetaReader.TryReadDetailedMetadata(fabricApiPath, out var apiMeta));
        Assert.Equal("fabric-api", apiMeta.ModId);
        Assert.Contains("fabric-resource-loader-v0", apiMeta.Provides);
        Assert.Contains("fabric-api-base", apiMeta.Provides);
        Assert.Equal("1.1.5+abc", apiMeta.ProvidedVersions["fabric-resource-loader-v0"]);

        await CreateJarAsync(Path.Combine(modsDir, "dependent-mod.jar"), ("fabric.mod.json", """
            {
              "id": "depmod",
              "name": "Dependent Mod",
              "version": "1.0.0",
              "depends": {
                "minecraft": "~1.21",
                "fabric-resource-loader-v0": ">=1.1.0",
                "fabric-api-base": "*"
              }
            }
            """));

        var report = ModCompatibilityAuditService.AnalyzeDirectory(modsDir, "1.21.1", "Fabric");
        Assert.Equal(2, report.TotalEnabledMods);
        Assert.Empty(report.Issues);
    }

    [Fact]
    public async Task AnalyzeDirectory_AndMigration_DetectsAllFabricBreaksWithBuildMetadataAndDisablesConflictingTargets()
    {
        Assert.True(ModVersionConstraintEvaluator.IsFabricRangeSatisfied("1.11.4+mc26.2", "<=1.11.4"));
        Assert.True(ModVersionConstraintEvaluator.IsFabricRangeSatisfied("1.3.9+mc26.2", "<=1.3.9"));
        Assert.False(ModVersionConstraintEvaluator.IsFabricRangeSatisfied("1.11.5+mc26.2", "<=1.11.4"));

        using var scope = new TempAppDataScope();
        var instances = new InstanceService();
        var inst = await instances.CreateInstanceAsync("BreaksTestPack", "26.2", "Fabric", "0.16.10");
        Assert.NotNull(inst);
        var modsDir = Path.Combine(inst!.Path, "mods");
        Directory.CreateDirectory(modsDir);

        var sodiumJar = Path.Combine(modsDir, "sodium-fabric-0.9.4+mc26.2.jar");
        var irisJar = Path.Combine(modsDir, "iris-fabric-1.11.4+mc26.2.jar");
        var bbeJar = Path.Combine(modsDir, "betterblockentities-1.3.9+mc26.2.jar");

        await CreateJarAsync(sodiumJar, ("fabric.mod.json", """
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
            """));
        await CreateJarAsync(irisJar, ("fabric.mod.json", """
            {
              "id": "iris",
              "name": "Iris",
              "version": "1.11.4+mc26.2",
              "depends": { "minecraft": "~26.2" }
            }
            """));
        await CreateJarAsync(bbeJar, ("fabric.mod.json", """
            {
              "id": "betterblockentities",
              "name": "Better Block Entities",
              "version": "1.3.9+mc26.2",
              "depends": { "minecraft": "~26.2" }
            }
            """));

        var report = ModCompatibilityAuditService.AnalyzeDirectory(modsDir, "26.2", "Fabric");
        Assert.Equal(3, report.TotalEnabledMods);
        Assert.Equal(2, report.IncompatibleModsCount);
        Assert.Equal(2, report.Issues.Count);
        Assert.All(report.Issues, i => Assert.Equal(CompatibilityIssueKind.IncompatibleModConflict, i.Kind));
        Assert.Contains(report.Issues, i => i.RequiredModId == "iris" && i.ConflictingFileName == "iris-fabric-1.11.4+mc26.2.jar");
        Assert.Contains(report.Issues, i => i.RequiredModId == "betterblockentities" && i.ConflictingFileName == "betterblockentities-1.3.9+mc26.2.jar");

        var ct = TestContext.Current.CancellationToken;
        var (totalMods, incompatiblePaths) = InstanceVersionMigrationService.EvaluateModCompatibility(modsDir, "26.2", "Fabric", ct);
        Assert.Equal(3, totalMods);
        Assert.Equal(2, incompatiblePaths.Count);
        Assert.Contains(irisJar, incompatiblePaths);
        Assert.Contains(bbeJar, incompatiblePaths);
        Assert.DoesNotContain(sodiumJar, incompatiblePaths);

        var migration = new InstanceVersionMigrationService(instances, new ContentUpdateService());
        var result = await migration.ApplyAsync(new InstanceVersionChangeRequest(
            SourceInstance: inst,
            NewVersion: "26.2",
            NewLoaderType: "Fabric",
            NewLoaderVersion: "0.16.10",
            MigrateMods: false,
            DisableIncompatibleMods: true,
            CreateAsNewInstance: false), cancellationToken: ct);

        Assert.Equal(2, result.DisabledModsCount);
        Assert.True(File.Exists(sodiumJar));
        Assert.False(File.Exists(irisJar));
        Assert.True(File.Exists(irisJar + ".disabled"));
        Assert.False(File.Exists(bbeJar));
        Assert.True(File.Exists(bbeJar + ".disabled"));
    }

    [Fact]
    public async Task AnalyzeDirectory_ForgePlaceholderJarVersion_ResolvesFromManifestAndDoesNotFalsePositive()
    {
        using var scope = new TempAppDataScope();
        var modsDir = Path.Combine(scope.Dir, "mods-forge-placeholder");
        Directory.CreateDirectory(modsDir);

        await CreateMultiEntryJarAsync(Path.Combine(modsDir, "geckolib-forge-1.20.1-4.8.6.jar"),
            ("META-INF/MANIFEST.MF", "Manifest-Version: 1.0\r\nImplementation-Version: 4.8.6\r\n"),
            ("META-INF/mods.toml", """
                modLoader="javafml"
                loaderVersion="[47,)"
                [[mods]]
                modId="geckolib"
                version="${file.jarVersion}"
                displayName="GeckoLib 4"
                [[dependencies.geckolib]]
                modId="forge"
                mandatory=true
                versionRange="[47,)"
                [[dependencies.geckolib]]
                modId="minecraft"
                mandatory=true
                versionRange="[1.20.1,1.20.2)"
                """));

        await CreateMultiEntryJarAsync(Path.Combine(modsDir, "cupboard-1.20.1-2.7.jar"),
            ("META-INF/mods.toml", """
                modLoader="javafml"
                loaderVersion="[47,)"
                [[mods]]
                modId="cupboard"
                version="${file.jarVersion}"
                displayName="Cupboard"
                [[dependencies.cupboard]]
                modId="minecraft"
                mandatory=true
                versionRange="[1.20.1,1.20.2)"
                """));

        await CreateMultiEntryJarAsync(Path.Combine(modsDir, "ballistic_frontiers.jar"),
            ("META-INF/mods.toml", """
                modLoader="javafml"
                loaderVersion="[47,)"
                [[mods]]
                modId="ballistic_frontiers"
                version="1.0.0"
                displayName="Ballistic Frontiers"
                [[dependencies.ballistic_frontiers]]
                modId="minecraft"
                mandatory=true
                versionRange="[1.20.1,1.20.2)"
                [[dependencies.ballistic_frontiers]]
                modId="geckolib"
                mandatory=true
                versionRange="[4.2,)"
                [[dependencies.ballistic_frontiers]]
                modId="cupboard"
                mandatory=true
                versionRange="[2.0,)"
                """));

        var report = ModCompatibilityAuditService.AnalyzeDirectory(modsDir, "1.20.1", "Forge");
        Assert.Equal(3, report.TotalEnabledMods);
        Assert.Empty(report.Issues);
    }

    [Fact]
    public async Task AnalyzeDirectory_UniversalMultiLoaderJar_CompatibleWithForgeAndIgnoresFabricOnlyDeps()
    {
        using var scope = new TempAppDataScope();
        var modsDir = Path.Combine(scope.Dir, "mods-multiloader");
        Directory.CreateDirectory(modsDir);

        await CreateMultiEntryJarAsync(Path.Combine(modsDir, "BadOptimizations-2.1.4-1.20.1.jar"),
            ("fabric.mod.json", """
                {
                  "id": "badoptimizations",
                  "name": "BadOptimizations",
                  "version": "2.1.4",
                  "depends": {
                    "minecraft": "1.20.1",
                    "fabric-api": "*"
                  }
                }
                """),
            ("META-INF/mods.toml", """
                modLoader="javafml"
                loaderVersion="[47,)"
                [[mods]]
                modId="badoptimizations"
                version="2.1.4"
                displayName="BadOptimizations"
                [[dependencies.badoptimizations]]
                modId="forge"
                mandatory=true
                versionRange="[47,)"
                [[dependencies.badoptimizations]]
                modId="minecraft"
                mandatory=true
                versionRange="[1.20.1,1.20.2)"
                """));

        var forgeReport = ModCompatibilityAuditService.AnalyzeDirectory(modsDir, "1.20.1", "Forge");
        Assert.Equal(1, forgeReport.TotalEnabledMods);
        Assert.Empty(forgeReport.Issues);
    }

    [Fact]
    public async Task AnalyzeDirectory_ForgeJarInJar_SatisfiesMandatoryDependency()
    {
        using var scope = new TempAppDataScope();
        var modsDir = Path.Combine(scope.Dir, "mods-forge-jarjar");
        Directory.CreateDirectory(modsDir);

        byte[] innerJarBytes;
        using (var ms = new MemoryStream())
        {
            using (var innerZip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                var mf = innerZip.CreateEntry("META-INF/MANIFEST.MF");
                await using (var w = new StreamWriter(mf.Open(), Encoding.UTF8))
                    await w.WriteAsync("Manifest-Version: 1.0\r\nImplementation-Version: 5.9.1\r\n");

                var toml = innerZip.CreateEntry("META-INF/mods.toml");
                await using (var w = new StreamWriter(toml.Open(), Encoding.UTF8))
                    await w.WriteAsync("""
                        modLoader="javafml"
                        [[mods]]
                        modId="curios"
                        version="${file.jarVersion}"
                        """);
            }
            innerJarBytes = ms.ToArray();
        }

        var parentJarPath = Path.Combine(modsDir, "bundle-mod.jar");
        await using (var fs = new FileStream(parentJarPath, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var toml = zip.CreateEntry("META-INF/mods.toml");
            await using (var w = new StreamWriter(toml.Open(), Encoding.UTF8))
                await w.WriteAsync("""
                    modLoader="javafml"
                    [[mods]]
                    modId="bundle_mod"
                    version="1.0.0"
                    [[dependencies.bundle_mod]]
                    modId="minecraft"
                    mandatory=true
                    versionRange="[1.20.1,1.20.2)"
                    """);

            var meta = zip.CreateEntry("META-INF/jarjar/metadata.json");
            await using (var w = new StreamWriter(meta.Open(), Encoding.UTF8))
                await w.WriteAsync("""{"jars":[{"path":"META-INF/jarjar/curios.jar"}]}""");

            var nested = zip.CreateEntry("META-INF/jarjar/curios.jar");
            await using var ns = nested.Open();
            await ns.WriteAsync(innerJarBytes, TestContext.Current.CancellationToken);
        }

        await CreateMultiEntryJarAsync(Path.Combine(modsDir, "artifacts.jar"),
            ("META-INF/mods.toml", """
                modLoader="javafml"
                [[mods]]
                modId="artifacts"
                version="9.5.0"
                displayName="Artifacts"
                [[dependencies.artifacts]]
                modId="minecraft"
                mandatory=true
                versionRange="[1.20.1,1.20.2)"
                [[dependencies.artifacts]]
                modId="curios"
                mandatory=true
                versionRange="[5.0,)"
                """));

        var report = ModCompatibilityAuditService.AnalyzeDirectory(modsDir, "1.20.1", "Forge");
        Assert.Equal(2, report.TotalEnabledMods);
        Assert.Empty(report.Issues);
    }

    private static async Task CreateMultiEntryJarAsync(string fullPath, params (string EntryName, string Content)[] files)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await using var fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (name, content) in files)
        {
            var entry = zip.CreateEntry(name);
            await using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            await writer.WriteAsync(content);
        }
    }

    private static async Task CreateFabricJarWithNestedSubmodulesAsync(
        string fullPath,
        string rootFabricJson,
        params (string NestedJarPath, string NestedFabricJson)[] nestedJars)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await using var fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        var rootEntry = zip.CreateEntry("fabric.mod.json");
        await using (var w = new StreamWriter(rootEntry.Open(), Encoding.UTF8))
            await w.WriteAsync(rootFabricJson);

        foreach (var (nestedPath, nestedJson) in nestedJars)
        {
            using var ms = new MemoryStream();
            using (var innerZip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                var innerEntry = innerZip.CreateEntry("fabric.mod.json");
                await using var iw = new StreamWriter(innerEntry.Open(), Encoding.UTF8);
                await iw.WriteAsync(nestedJson);
            }

            var jarEntry = zip.CreateEntry(nestedPath);
            await using var outStream = jarEntry.Open();
            await outStream.WriteAsync(ms.ToArray());
        }
    }

    private static async Task CreateJarAsync(string fullPath, (string EntryName, string Content) metadataFile, int classMajor = 0)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await using var fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        var entry = zip.CreateEntry(metadataFile.EntryName);
        await using (var writer = new StreamWriter(entry.Open(), Encoding.UTF8))
            await writer.WriteAsync(metadataFile.Content);

        if (classMajor > 0)
        {
            var classEntry = zip.CreateEntry("com/example/Main.class");
            await using var cs = classEntry.Open();
            await cs.WriteAsync(new byte[]
            {
                0xCA, 0xFE, 0xBA, 0xBE,
                0x00, 0x00,
                (byte)(classMajor >> 8), (byte)(classMajor & 0xFF)
            });
        }
    }
}

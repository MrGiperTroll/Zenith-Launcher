using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using CmlLib.Core.Version;
using Xunit;
using ZenithLauncher.Services.Launch;

namespace ZenithLauncher.Tests;

public sealed class LoaderAndNativesRegressionTests
{
    [Theory]
    [InlineData("natives-windows", true)]
    [InlineData("natives_windows", true)]
    [InlineData("org/lwjgl/lwjgl/3.3.3/lwjgl-3.3.3-natives-windows.jar", true)]
    [InlineData("org/lwjgl/lwjgl/3.3.3/lwjgl-3.3.3-natives-windows-x86_64.jar", true)]
    [InlineData("org/lwjgl/lwjgl/3.3.3/lwjgl-3.3.3-natives-windows-x86-64.jar", true)]
    [InlineData("org/lwjgl/lwjgl/3.3.3/lwjgl-3.3.3-natives-windows-arm64.jar", false)]
    [InlineData("org/lwjgl/lwjgl/3.3.3/lwjgl-3.3.3-natives-windows-aarch64.jar", false)]
    [InlineData("org/lwjgl/lwjgl/3.3.3/lwjgl-3.3.3-natives-windows-x86.jar", false)]
    [InlineData("org/lwjgl/lwjgl/3.3.3/lwjgl-3.3.3-natives-windows-win32.jar", false)]
    [InlineData("org/lwjgl/lwjgl/3.3.3/lwjgl-3.3.3-natives-windows-i686.jar", false)]
    [InlineData("natives-windows-arm64", false)]
    [InlineData("natives-windows-x86", false)]
    [InlineData("natives-linux", false)]
    [InlineData("natives-macos", false)]
    public void NativesExtractor_IsWindowsX64NativeToken_FiltersArchitectures(string token, bool expected)
    {
        Assert.Equal(expected, NativesExtractor.IsWindowsX64NativeToken(token));
    }

    [Fact]
    public void NativesExtractor_SkipsNonX64Jars_AndPurgesStaleDllsOnVersionChange()
    {
        using var scope = new TempAppDataScope();
        var libsDir = Path.Combine(scope.Dir, "libraries");
        var nativesDir = Path.Combine(scope.Dir, "instance", "natives");
        Directory.CreateDirectory(nativesDir);

        // Pre-seed stale DLL from an older version
        var stalePath = Path.Combine(nativesDir, "old_lwjgl_stale.dll");
        File.WriteAllBytes(stalePath, Encoding.ASCII.GetBytes("STALE"));

        // Create arm64, x86, and x64 native jars
        var arm64Rel = "org/lwjgl/lwjgl/3.3.3/lwjgl-3.3.3-natives-windows-arm64.jar";
        var x86Rel = "org/lwjgl/lwjgl/3.3.3/lwjgl-3.3.3-natives-windows-x86.jar";
        var x64Rel = "org/lwjgl/lwjgl/3.3.3/lwjgl-3.3.3-natives-windows.jar";

        CreateNativeJar(Path.Combine(libsDir, arm64Rel), "lwjgl.dll", "ARM64_BYTES");
        CreateNativeJar(Path.Combine(libsDir, x86Rel), "lwjgl.dll", "X86_BYTES");
        CreateNativeJar(Path.Combine(libsDir, x64Rel), "lwjgl.dll", "X64_BYTES");

        var opts = new JsonVersionParserOptions();
        var version = JsonVersionParser.ParseFromJsonString($$"""
        {
          "id": "1.21.1",
          "libraries": [
            { "name": "org.lwjgl:lwjgl:3.3.3:natives-windows-arm64", "downloads": { "artifact": { "path": "{{arm64Rel}}" } } },
            { "name": "org.lwjgl:lwjgl:3.3.3:natives-windows-x86", "downloads": { "artifact": { "path": "{{x86Rel}}" } } },
            { "name": "org.lwjgl:lwjgl:3.3.3:natives-windows", "downloads": { "artifact": { "path": "{{x64Rel}}" } } }
          ]
        }
        """, opts);

        NativesExtractor.EnsureNativesExtracted(version, scope.Dir, nativesDir, "1.21.1", "1.21.1");

        Assert.False(File.Exists(stalePath));
        var extracted = File.ReadAllText(Path.Combine(nativesDir, "lwjgl.dll"), Encoding.ASCII);
        Assert.Equal("X64_BYTES", extracted);
        Assert.Equal("1.21.1", File.ReadAllText(Path.Combine(nativesDir, NativesExtractor.VersionMarkerFile)).Trim());

        File.WriteAllText(Path.Combine(nativesDir, "lwjgl.dll"), "BAD_BYTES");
        Assert.True(NativesExtractor.EnsureNativesExtracted(version, scope.Dir, nativesDir, "1.21.1", "1.21.1"));
        Assert.Equal("X64_BYTES", File.ReadAllText(Path.Combine(nativesDir, "lwjgl.dll")));
        File.Delete(Path.Combine(libsDir, x64Rel));
        Assert.False(NativesExtractor.EnsureNativesExtracted(version, scope.Dir, nativesDir, "1.21.1", "1.21.1"));

        // Switching targetVersion clears DLLs from the previous version before extracting new ones
        var x64NewRel = "org/lwjgl/lwjgl/3.3.4/lwjgl-3.3.4-natives-windows.jar";
        CreateNativeJar(Path.Combine(libsDir, x64NewRel), "lwjgl.dll", "X64_334_BYTES");
        var versionNew = JsonVersionParser.ParseFromJsonString($$"""
        {
          "id": "1.21.4",
          "libraries": [
            { "name": "org.lwjgl:lwjgl:3.3.4:natives-windows", "downloads": { "artifact": { "path": "{{x64NewRel}}" } } }
          ]
        }
        """, opts);

        NativesExtractor.EnsureNativesExtracted(versionNew, scope.Dir, nativesDir, "1.21.4", "1.21.4");
        Assert.Equal("X64_334_BYTES", File.ReadAllText(Path.Combine(nativesDir, "lwjgl.dll"), Encoding.ASCII));
        Assert.Equal("1.21.4", File.ReadAllText(Path.Combine(nativesDir, NativesExtractor.VersionMarkerFile)).Trim());
    }

    [Fact]
    public void NativesExtractor_KeepsLwjgl3NativesForJava8VersionsAndReextractsMissingGlfw()
    {
        using var scope = new TempAppDataScope();
        var libsDir = Path.Combine(scope.Dir, "libraries");
        var nativesDir = Path.Combine(scope.Dir, "instance", "natives");
        Directory.CreateDirectory(nativesDir);

        // Simulate a profile previously launched under the buggy extractor: marker matches and glfw.dll is missing.
        File.WriteAllText(Path.Combine(nativesDir, NativesExtractor.VersionMarkerFile), "1.16.5");
        File.WriteAllBytes(Path.Combine(nativesDir, "lwjgl.dll"), Encoding.ASCII.GetBytes("LWJGL"));

        var glfwRel = "org/lwjgl/lwjgl-glfw/3.2.2/lwjgl-glfw-3.2.2-natives-windows.jar";
        var jemallocRel = "org/lwjgl/lwjgl-jemalloc/3.2.2/lwjgl-jemalloc-3.2.2-natives-windows.jar";
        var openglRel = "org/lwjgl/lwjgl-opengl/3.2.2/lwjgl-opengl-3.2.2-natives-windows.jar";
        CreateNativeJar(Path.Combine(libsDir, glfwRel), "glfw.dll", "GLFW_BYTES");
        CreateNativeJar(Path.Combine(libsDir, jemallocRel), "jemalloc.dll", "JEMALLOC_BYTES");
        CreateNativeJar(Path.Combine(libsDir, openglRel), "lwjgl_opengl.dll", "OPENGL_BYTES");

        var opts = new JsonVersionParserOptions();
        var version = JsonVersionParser.ParseFromJsonString($$"""
        {
          "id": "1.16.5",
          "libraries": [
            {
              "name": "org.lwjgl:lwjgl-glfw:3.2.2",
              "natives": { "windows": "natives-windows" },
              "downloads": { "classifiers": { "natives-windows": { "path": "{{glfwRel}}" } } }
            },
            {
              "name": "org.lwjgl:lwjgl-jemalloc:3.2.2",
              "natives": { "windows": "natives-windows" },
              "downloads": { "classifiers": { "natives-windows": { "path": "{{jemallocRel}}" } } }
            },
            {
              "name": "org.lwjgl:lwjgl-opengl:3.2.2",
              "natives": { "windows": "natives-windows" },
              "downloads": { "classifiers": { "natives-windows": { "path": "{{openglRel}}" } } }
            }
          ]
        }
        """, opts);

        NativesExtractor.EnsureNativesExtracted(version, scope.Dir, nativesDir, "1.16.5", "1.16.5");

        Assert.Equal("GLFW_BYTES", File.ReadAllText(Path.Combine(nativesDir, "glfw.dll"), Encoding.ASCII));
        Assert.Equal("JEMALLOC_BYTES", File.ReadAllText(Path.Combine(nativesDir, "jemalloc.dll"), Encoding.ASCII));
        Assert.Equal("OPENGL_BYTES", File.ReadAllText(Path.Combine(nativesDir, "lwjgl_opengl.dll"), Encoding.ASCII));
    }

    [Fact]
    public void NativesExtractor_PurgesLwjgl3NativesForLegacyLwjgl2Versions()
    {
        using var scope = new TempAppDataScope();
        var nativesDir = Path.Combine(scope.Dir, "instance", "natives");
        Directory.CreateDirectory(nativesDir);

        var staleGlfw = Path.Combine(nativesDir, "glfw.dll");
        var lwjgl2 = Path.Combine(nativesDir, "lwjgl64.dll");
        File.WriteAllText(Path.Combine(nativesDir, NativesExtractor.VersionMarkerFile), "1.12.2");
        File.WriteAllBytes(staleGlfw, Encoding.ASCII.GetBytes("LWJGL3"));
        File.WriteAllBytes(lwjgl2, Encoding.ASCII.GetBytes("LWJGL2"));

        var opts = new JsonVersionParserOptions();
        var version = JsonVersionParser.ParseFromJsonString("""
        {
          "id": "1.12.2",
          "libraries": [
            { "name": "org.lwjgl.lwjgl:lwjgl-platform:2.9.4-nightly-20150209" }
          ]
        }
        """, opts);

        NativesExtractor.EnsureNativesExtracted(version, scope.Dir, nativesDir, "1.12.2", "1.12.2");

        Assert.False(File.Exists(staleGlfw));
        Assert.True(File.Exists(lwjgl2));
    }

    [Theory]
    [InlineData("1.12.2", true)]
    [InlineData("1.8.9", true)]
    [InlineData("1.13", false)]
    [InlineData("1.16.5", false)]
    [InlineData("1.21.4", false)]
    public void NativesExtractor_IsPreLwjgl3GameVersion_UsesLwjglBoundary(string version, bool expected)
    {
        Assert.Equal(expected, NativesExtractor.IsPreLwjgl3GameVersion(version));
    }

    [Fact]
    public void NeoForgeBuildResolvers_NoBroken20163Fallback_AndParses1201ForgeBuilds()
    {
        const string neoForgeJson = """{"versions":["20.2.88","20.4.237","21.1.72"]}""";
        Assert.Null(ModLoaderInstaller.ResolveNeoForgeBuildFromList(neoForgeJson, "1.20.1"));
        Assert.Equal("21.1.72", ModLoaderInstaller.ResolveNeoForgeBuildFromList(neoForgeJson, "1.21.1"));

        const string neoForge1201Json = """{"versions":["1.20.1-47.1.70","1.20.1-47.1.106","1.20.1-47.1.102","1.20.2-20.2.0"]}""";
        Assert.Equal("47.1.106", ModLoaderInstaller.ResolveNeoForge1201BuildFromList(neoForge1201Json));
    }

    [Fact]
    public void BuildForgeCoordinateCandidates_IncludesLegacySuffixesWithoutDuplicating()
    {
        Assert.Equal(
            new[] { "1.8.9-11.15.1.2318", "1.8.9-11.15.1.2318-1.8.9" },
            ModLoaderInstaller.BuildForgeCoordinateCandidates("1.8.9", "11.15.1.2318"));
        Assert.Equal(
            new[] { "1.8.9-11.15.1.2318-1.8.9" },
            ModLoaderInstaller.BuildForgeCoordinateCandidates("1.8.9", "11.15.1.2318-1.8.9"));
        Assert.Equal(
            new[] { "1.9-12.16.1.1938", "1.9-12.16.1.1938-1.9", "1.9-12.16.1.1938-1.9.0" },
            ModLoaderInstaller.BuildForgeCoordinateCandidates("1.9", "12.16.1.1938"));
        Assert.Equal(
            new[] { "1.7.2-10.12.2.1161", "1.7.2-10.12.2.1161-1.7.2", "1.7.2-10.12.2.1161-mc172" },
            ModLoaderInstaller.BuildForgeCoordinateCandidates("1.7.2", "10.12.2.1161"));
    }

    [Fact]
    public void FindExistingForgeVersionId_MatchesLegacySuffixedProfileId()
    {
        using var scope = new TempAppDataScope();
        var legacyId = "1.8.9-forge1.8.9-11.15.1.2318-1.8.9";
        var dir = Path.Combine(scope.Dir, "versions", legacyId);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"{legacyId}.json"), "{}");

        Assert.Equal(legacyId, ModLoaderInstaller.FindExistingForgeVersionId(scope.Dir, "1.8.9", "11.15.1.2318"));
    }

    [Fact]
    public void TryInstallLegacyForgeInstaller_ExtractsUniversalJarAndVersionJson()
    {
        using var scope = new TempAppDataScope();
        var installerPath = Path.Combine(scope.Dir, "forge-1.7.10-10.13.4.1614-1.7.10-installer.jar");
        const string profileJson = """
        {
          "install": {
            "target": "1.7.10-Forge10.13.4.1614-1.7.10",
            "path": "net.minecraftforge:forge:1.7.10-10.13.4.1614-1.7.10",
            "filePath": "forge-1.7.10-10.13.4.1614-1.7.10-universal.jar",
            "minecraft": "1.7.10"
          },
          "versionInfo": {
            "id": "1.7.10-Forge10.13.4.1614-1.7.10",
            "inheritsFrom": "1.7.10",
            "mainClass": "net.minecraft.launchwrapper.Launch",
            "libraries": []
          }
        }
        """;
        CreateLegacyForgeJar(installerPath, profileJson, "forge-1.7.10-10.13.4.1614-1.7.10-universal.jar", "UNIVERSAL_JAR");

        var ok = ModLoaderInstaller.TryInstallLegacyForgeInstaller(installerPath, scope.Dir, null, out var versionId);
        Assert.True(ok);
        Assert.Equal("1.7.10-Forge10.13.4.1614-1.7.10", versionId);

        var expectedLib = Path.Combine(scope.Dir, "libraries", "net", "minecraftforge", "forge", "1.7.10-10.13.4.1614-1.7.10", "forge-1.7.10-10.13.4.1614-1.7.10.jar");
        var expectedJson = Path.Combine(scope.Dir, "versions", "1.7.10-Forge10.13.4.1614-1.7.10", "1.7.10-Forge10.13.4.1614-1.7.10.json");
        Assert.True(File.Exists(expectedLib));
        Assert.Equal("UNIVERSAL_JAR", File.ReadAllText(expectedLib, Encoding.ASCII));
        Assert.True(File.Exists(expectedJson));
        Assert.Equal(versionId, ModLoaderInstaller.FindExistingForgeVersionId(scope.Dir, "1.7.10", "10.13.4.1614-1.7.10"));
    }

    [Fact]
    public void TryInstallLegacyForgeInstaller_ReturnsFalseForModernInstaller_AndRejectsTraversal()
    {
        using var scope = new TempAppDataScope();
        var modernPath = Path.Combine(scope.Dir, "forge-modern.jar");
        CreateLegacyForgeJar(modernPath, """{"spec":1,"version":"1.20.1-forge-47.2.0","processors":[]}""", null, null);
        Assert.False(ModLoaderInstaller.TryInstallLegacyForgeInstaller(modernPath, scope.Dir, null, out _));

        var evilPath = Path.Combine(scope.Dir, "forge-evil.jar");
        const string evilProfile = """
        {
          "install": {
            "path": "net.minecraftforge:forge:1.7.10-10.13.4.1614-1.7.10",
            "filePath": "../evil.jar"
          },
          "versionInfo": {
            "id": "1.7.10-Forge10.13.4.1614-1.7.10"
          }
        }
        """;
        CreateLegacyForgeJar(evilPath, evilProfile, "../evil.jar", "BAD");
        Assert.Throws<InvalidDataException>(() =>
            ModLoaderInstaller.TryInstallLegacyForgeInstaller(evilPath, scope.Dir, null, out _));
    }

    private static void CreateNativeJar(string path, string dllName, string payload)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = zip.CreateEntry(dllName);
        using var s = entry.Open();
        s.Write(Encoding.ASCII.GetBytes(payload));
    }

    private static void CreateLegacyForgeJar(string path, string profileJson, string? jarEntryName, string? jarPayload)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var profileEntry = zip.CreateEntry("install_profile.json");
        using (var s = profileEntry.Open())
            s.Write(Encoding.UTF8.GetBytes(profileJson));
        if (jarEntryName != null && jarPayload != null)
        {
            var entry = zip.CreateEntry(jarEntryName);
            using var s = entry.Open();
            s.Write(Encoding.ASCII.GetBytes(jarPayload));
        }
    }
}

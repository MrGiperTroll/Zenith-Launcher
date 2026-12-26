using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CmlLib.Core;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Launch;

/// <summary>
/// Resolves and installs Forge, Fabric, NeoForge, Quilt, and OptiFine mod loaders
/// into the shared .zenith versions/libraries hierarchy with fallback mirrors.
/// </summary>
internal static class ModLoaderInstaller
{
    private static readonly Regex SafeArtifactTokenRegex = new(@"^[A-Za-z0-9._+-]{1,64}$", RegexOptions.Compiled);

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    internal static void ValidateArtifactToken(string? value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !SafeArtifactTokenRegex.IsMatch(value) ||
            value.Contains("..", StringComparison.Ordinal) ||
            value.StartsWith('.') ||
            value.EndsWith('.'))
        {
            throw new InvalidDataException($"Invalid {fieldName}: '{value}'.");
        }
        var dot = value.IndexOf('.');
        var stem = dot >= 0 ? value[..dot] : value;
        if (ReservedWindowsNames.Contains(stem))
            throw new InvalidDataException($"Invalid {fieldName}: '{value}'.");
    }

    private static string EnsureSubPath(string rootDir, params string[] segments)
    {
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDir));
        var combined = rootFull;
        foreach (var seg in segments)
            combined = Path.Combine(combined, seg);
        var full = Path.GetFullPath(combined);
        if (!full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Resolved path escapes '{rootDir}'.");
        return full;
    }

    private static string CreateTempInstallerDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"zenith-installer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task<(string Algorithm, string HexDigest)> FetchOfficialChecksumAsync(
        (string Algorithm, string Url, int ExpectedLength)[] sources,
        CancellationToken cancellationToken)
    {
        foreach (var (algo, url, expectedLen) in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var raw = await LaunchService.SharedHttp.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
                var token = raw.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
                if (token != null && token.Length == expectedLen && token.All(Uri.IsHexDigit))
                    return (algo, token);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"Checksum fetch failed ({url}): {ex.Message}");
            }
        }
        throw new InvalidDataException("Could not fetch an official installer checksum.");
    }

    internal static bool VerifyFileDigest(string filePath, string expectedHex, string algorithm)
    {
        if (string.IsNullOrWhiteSpace(expectedHex) || !File.Exists(filePath))
            return false;
        using var fs = File.OpenRead(filePath);
        byte[] digest = algorithm.ToUpperInvariant() switch
        {
            "SHA256" => SHA256.HashData(fs),
            "SHA512" => SHA512.HashData(fs),
            "SHA1" => SHA1.HashData(fs),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Unsupported hash algorithm.")
        };
        return string.Equals(Convert.ToHexString(digest), expectedHex.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<string> InstallForgeAsync(
        InstanceModel instance,
        string zenithRoot,
        string javaExe,
        Action<string>? log,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateArtifactToken(instance.Version, "Minecraft version");
        log?.Invoke("Checking Forge version info...");

        string forgeVer;
        if (!string.IsNullOrEmpty(instance.LoaderVersion) && instance.LoaderVersion != "Latest (Auto)")
        {
            forgeVer = instance.LoaderVersion;
        }
        else
        {
            var candidates = new[]
            {
                "https://files.minecraftforge.net/net/minecraftforge/forge/maven-metadata.json",
                "https://bmclapi2.bangbang93.com/maven/net/minecraftforge/forge/maven-metadata.json",
                "https://mirror.sjtu.edu.cn/bmclapi/net/minecraftforge/forge/maven-metadata.json",
                "https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.json",
                $"https://bmclapi2.bangbang93.com/forge/minecraft/{instance.Version}"
            };

            var forgeListRes = await WebFallback.GetStringFirstAsync(candidates).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (forgeListRes is null)
                throw new Exception($"Failed to fetch Forge version list for {instance.Version} (all mirrors failed).");

            forgeVer = ResolveForgeBuildFromList(forgeListRes, instance.Version)
                       ?? throw new Exception("No Forge versions available for " + instance.Version);
        }

        ValidateArtifactToken(forgeVer, "Forge version");
        var forgeFullVer = $"{instance.Version}-{forgeVer}";
        var targetVersion = FindExistingForgeVersionId(zenithRoot, instance.Version, forgeVer)
                            ?? $"{instance.Version}-forge-{forgeVer}";

        var targetJson = EnsureSubPath(zenithRoot, "versions", targetVersion, $"{targetVersion}.json");
        if (!File.Exists(targetJson))
        {
            var profilesJsonPath = Path.Combine(zenithRoot, "launcher_profiles.json");
            if (!File.Exists(profilesJsonPath)) File.WriteAllText(profilesJsonPath, "{\n  \"profiles\": {}\n}");

            log?.Invoke($"Downloading Forge installer {forgeVer}...");
            var tempDir = CreateTempInstallerDir();
            var tempInstaller = Path.Combine(tempDir, $"forge-{forgeFullVer}-installer.jar");
            try
            {
                var (algo, expectedDigest) = await FetchOfficialChecksumAsync(
                [
                    ("SHA1", $"https://maven.minecraftforge.net/net/minecraftforge/forge/{forgeFullVer}/forge-{forgeFullVer}-installer.jar.sha1", 40),
                    ("SHA1", $"https://files.minecraftforge.net/maven/net/minecraftforge/forge/{forgeFullVer}/forge-{forgeFullVer}-installer.jar.sha1", 40)
                ], cancellationToken).ConfigureAwait(false);

                await ResilientDownloadService.DownloadFileAsync(new[]
                {
                    $"https://maven.minecraftforge.net/net/minecraftforge/forge/{forgeFullVer}/forge-{forgeFullVer}-installer.jar",
                    $"https://files.minecraftforge.net/maven/net/minecraftforge/forge/{forgeFullVer}/forge-{forgeFullVer}-installer.jar",
                    $"https://bmclapi2.bangbang93.com/maven/net/minecraftforge/forge/{forgeFullVer}/forge-{forgeFullVer}-installer.jar",
                    $"https://mirror.sjtu.edu.cn/bmclapi/net/minecraftforge/forge/{forgeFullVer}/forge-{forgeFullVer}-installer.jar"
                }, tempInstaller, ct: cancellationToken).ConfigureAwait(false);

                if (!VerifyFileDigest(tempInstaller, expectedDigest, algo))
                {
                    try { File.Delete(tempInstaller); } catch { }
                    throw new InvalidDataException($"Forge installer {algo} checksum mismatch for {forgeFullVer}.");
                }

                // Legacy Forge installers (1.7.10, 1.8.9, pre-2851 1.12.2) use install_profile.json v1
                // and do not support headless --installClient; extract universal jar + versionInfo directly.
                if (TryInstallLegacyForgeInstaller(tempInstaller, zenithRoot, log, out var legacyVersionId) &&
                    !string.IsNullOrWhiteSpace(legacyVersionId))
                {
                    targetVersion = legacyVersionId;
                }
                else
                {
                    log?.Invoke("Installing Forge...");
                    await JavaRuntimeService.RunJavaInstallerAsync(
                        javaExe,
                        ["-jar", tempInstaller, "--installClient", zenithRoot],
                        log,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        log?.Invoke($"Validating {targetVersion} files...");
        var launcher = new MinecraftLauncher(new MinecraftPath(zenithRoot) { BasePath = zenithRoot });
        await LaunchService.WithManifestRetryAsync(() => launcher.InstallAsync(targetVersion, cancellationToken).AsTask(), cancellationToken).ConfigureAwait(false);
        return targetVersion;
    }

    public static async Task<string> InstallFabricAsync(
        InstanceModel instance,
        string zenithRoot,
        Action<string>? log,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateArtifactToken(instance.Version, "Minecraft version");
        log?.Invoke("Fetching Fabric Loader profile...");

        string loaderVer;
        if (!string.IsNullOrEmpty(instance.LoaderVersion) && instance.LoaderVersion != "Latest (Auto)")
        {
            loaderVer = instance.LoaderVersion;
        }
        else
        {
            var metaRes = await FetchFabricLoaderListAsync(instance.Version, cancellationToken).ConfigureAwait(false)
                          ?? throw new Exception($"Failed to fetch Fabric loader list for {instance.Version} (all mirrors failed).");
            loaderVer = ParseFirstLoaderVersion(metaRes, "Fabric", instance.Version);
        }

        ValidateArtifactToken(loaderVer, "Fabric loader version");
        var profileJson = await FetchFabricProfileJsonAsync(instance.Version, loaderVer, cancellationToken).ConfigureAwait(false)
                          ?? throw new Exception($"Failed to fetch Fabric profile json for {loaderVer} (all mirrors failed).");
        var targetVersion = $"fabric-loader-{loaderVer}-{instance.Version}";
        return await WriteProfileAndInstallAsync(zenithRoot, targetVersion, profileJson, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<string> InstallNeoForgeAsync(
        InstanceModel instance,
        string zenithRoot,
        string javaExe,
        Action<string>? log,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateArtifactToken(instance.Version, "Minecraft version");
        log?.Invoke("Checking NeoForge version info...");

        // NeoForge for Minecraft 1.20.1 was published under net/neoforged/forge (1.20.1-47.1.x),
        // while net/neoforged/neoforge starts at 20.2.x (Minecraft 1.20.2+).
        if (instance.Version.Equals("1.20.1", StringComparison.OrdinalIgnoreCase))
        {
            return await InstallNeoForge1201Async(instance, zenithRoot, javaExe, log, cancellationToken).ConfigureAwait(false);
        }

        string matchedVer;
        if (!string.IsNullOrEmpty(instance.LoaderVersion) && instance.LoaderVersion != "Latest (Auto)")
        {
            matchedVer = instance.LoaderVersion;
        }
        else
        {
            var neoRes = await WebFallback.GetStringFirstAsync(
                "https://maven.neoforged.net/api/maven/versions/releases/net/neoforged/neoforge",
                "https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.xml").WaitAsync(cancellationToken).ConfigureAwait(false)
              ?? throw new Exception("Failed to fetch NeoForge versions (all mirrors failed).");

            matchedVer = ResolveNeoForgeBuildFromList(neoRes, instance.Version)
                         ?? throw new Exception("No matching NeoForge version for " + instance.Version);
        }

        ValidateArtifactToken(matchedVer, "NeoForge version");
        var targetVersion = $"neoforge-{matchedVer}";
        var targetJson = EnsureSubPath(zenithRoot, "versions", targetVersion, $"{targetVersion}.json");
        if (!File.Exists(targetJson))
        {
            var profilesJsonPath = Path.Combine(zenithRoot, "launcher_profiles.json");
            if (!File.Exists(profilesJsonPath)) File.WriteAllText(profilesJsonPath, "{\n  \"profiles\": {}\n}");

            log?.Invoke($"Downloading NeoForge installer {matchedVer}...");
            var tempDir = CreateTempInstallerDir();
            var tempInstaller = Path.Combine(tempDir, $"neoforge-{matchedVer}-installer.jar");
            try
            {
                var (algo, expectedDigest) = await FetchOfficialChecksumAsync(
                [
                    ("SHA256", $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{matchedVer}/neoforge-{matchedVer}-installer.jar.sha256", 64),
                    ("SHA512", $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{matchedVer}/neoforge-{matchedVer}-installer.jar.sha512", 128),
                    ("SHA1", $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{matchedVer}/neoforge-{matchedVer}-installer.jar.sha1", 40)
                ], cancellationToken).ConfigureAwait(false);

                await ResilientDownloadService.DownloadFileAsync(new[]
                {
                    $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{matchedVer}/neoforge-{matchedVer}-installer.jar",
                    $"https://bmclapi2.bangbang93.com/maven/net/neoforged/neoforge/{matchedVer}/neoforge-{matchedVer}-installer.jar",
                    $"https://mirror.sjtu.edu.cn/bmclapi/net/neoforged/neoforge/{matchedVer}/neoforge-{matchedVer}-installer.jar"
                }, tempInstaller, ct: cancellationToken).ConfigureAwait(false);

                if (!VerifyFileDigest(tempInstaller, expectedDigest, algo))
                {
                    try { File.Delete(tempInstaller); } catch { }
                    throw new InvalidDataException($"NeoForge installer {algo} checksum mismatch for {matchedVer}.");
                }

                log?.Invoke("Running NeoForge Installer...");
                await JavaRuntimeService.RunJavaInstallerAsync(
                    javaExe,
                    ["-jar", tempInstaller, "--installClient", zenithRoot],
                    log,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        log?.Invoke($"Validating {targetVersion} files...");
        var launcher = new MinecraftLauncher(new MinecraftPath(zenithRoot) { BasePath = zenithRoot });
        await LaunchService.WithManifestRetryAsync(() => launcher.InstallAsync(targetVersion, cancellationToken).AsTask(), cancellationToken).ConfigureAwait(false);
        return targetVersion;
    }

    private static async Task<string> InstallNeoForge1201Async(
        InstanceModel instance,
        string zenithRoot,
        string javaExe,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        string forgeVer;
        if (!string.IsNullOrEmpty(instance.LoaderVersion) &&
            instance.LoaderVersion != "Latest (Auto)" &&
            !string.Equals(instance.LoaderVersion, "20.1.63", StringComparison.OrdinalIgnoreCase))
        {
            forgeVer = instance.LoaderVersion.StartsWith("1.20.1-", StringComparison.OrdinalIgnoreCase)
                ? instance.LoaderVersion["1.20.1-".Length..]
                : instance.LoaderVersion;
        }
        else
        {
            var legacyList = await WebFallback.GetStringFirstAsync(
                "https://maven.neoforged.net/api/maven/versions/releases/net/neoforged/forge",
                "https://maven.neoforged.net/releases/net/neoforged/forge/maven-metadata.xml").WaitAsync(cancellationToken).ConfigureAwait(false)
              ?? throw new Exception("Failed to fetch NeoForge 1.20.1 versions (all mirrors failed).");

            forgeVer = ResolveNeoForge1201BuildFromList(legacyList)
                       ?? throw new Exception("No matching NeoForge version found for Minecraft 1.20.1.");
        }

        ValidateArtifactToken(forgeVer, "NeoForge 1.20.1 version");
        var fullVer = $"1.20.1-{forgeVer}";
        var targetVersion = $"1.20.1-forge-{forgeVer}";
        var targetJson = EnsureSubPath(zenithRoot, "versions", targetVersion, $"{targetVersion}.json");
        if (!File.Exists(targetJson))
        {
            var profilesJsonPath = Path.Combine(zenithRoot, "launcher_profiles.json");
            if (!File.Exists(profilesJsonPath)) File.WriteAllText(profilesJsonPath, "{\n  \"profiles\": {}\n}");

            log?.Invoke($"Downloading NeoForge 1.20.1 installer {fullVer}...");
            var tempDir = CreateTempInstallerDir();
            var tempInstaller = Path.Combine(tempDir, $"forge-{fullVer}-installer.jar");
            try
            {
                var (algo, expectedDigest) = await FetchOfficialChecksumAsync(
                [
                    ("SHA256", $"https://maven.neoforged.net/releases/net/neoforged/forge/{fullVer}/forge-{fullVer}-installer.jar.sha256", 64),
                    ("SHA512", $"https://maven.neoforged.net/releases/net/neoforged/forge/{fullVer}/forge-{fullVer}-installer.jar.sha512", 128),
                    ("SHA1", $"https://maven.neoforged.net/releases/net/neoforged/forge/{fullVer}/forge-{fullVer}-installer.jar.sha1", 40)
                ], cancellationToken).ConfigureAwait(false);

                await ResilientDownloadService.DownloadFileAsync(new[]
                {
                    $"https://maven.neoforged.net/releases/net/neoforged/forge/{fullVer}/forge-{fullVer}-installer.jar",
                    $"https://bmclapi2.bangbang93.com/maven/net/neoforged/forge/{fullVer}/forge-{fullVer}-installer.jar"
                }, tempInstaller, ct: cancellationToken).ConfigureAwait(false);

                if (!VerifyFileDigest(tempInstaller, expectedDigest, algo))
                {
                    try { File.Delete(tempInstaller); } catch { }
                    throw new InvalidDataException($"NeoForge 1.20.1 installer {algo} checksum mismatch for {fullVer}.");
                }

                log?.Invoke("Running NeoForge 1.20.1 Installer...");
                await JavaRuntimeService.RunJavaInstallerAsync(
                    javaExe,
                    ["-jar", tempInstaller, "--installClient", zenithRoot],
                    log,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        log?.Invoke($"Validating {targetVersion} files...");
        var launcher = new MinecraftLauncher(new MinecraftPath(zenithRoot) { BasePath = zenithRoot });
        await LaunchService.WithManifestRetryAsync(() => launcher.InstallAsync(targetVersion, cancellationToken).AsTask(), cancellationToken).ConfigureAwait(false);
        return targetVersion;
    }

    public static async Task<string> InstallQuiltAsync(
        InstanceModel instance,
        string zenithRoot,
        Action<string>? log,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateArtifactToken(instance.Version, "Minecraft version");
        log?.Invoke("Fetching Quilt Loader profile...");

        string loaderVer;
        if (!string.IsNullOrEmpty(instance.LoaderVersion) && instance.LoaderVersion != "Latest (Auto)")
        {
            loaderVer = instance.LoaderVersion;
        }
        else
        {
            var metaRes = await FetchQuiltLoaderListAsync(instance.Version, cancellationToken).ConfigureAwait(false)
                          ?? throw new Exception($"Failed to fetch Quilt loader list for {instance.Version} (all mirrors failed).");
            loaderVer = ParseFirstLoaderVersion(metaRes, "Quilt", instance.Version);
        }

        ValidateArtifactToken(loaderVer, "Quilt loader version");
        var profileJson = await FetchQuiltProfileJsonAsync(instance.Version, loaderVer, cancellationToken).ConfigureAwait(false)
                          ?? throw new Exception($"Failed to fetch Quilt profile json for {loaderVer} (all mirrors failed).");
        var targetVersion = $"quilt-loader-{loaderVer}-{instance.Version}";
        return await WriteProfileAndInstallAsync(zenithRoot, targetVersion, profileJson, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<string> InstallOptiFineAsync(
        InstanceModel instance,
        string zenithRoot,
        string javaExe,
        Action<string>? log,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateArtifactToken(instance.Version, "Minecraft version");
        log?.Invoke("Fetching OptiFine metadata...");

        string type, patch;
        if (!string.IsNullOrEmpty(instance.LoaderVersion) && instance.LoaderVersion != "Latest (Auto)")
        {
            var parts = instance.LoaderVersion.Split('_', 2);
            if (parts.Length == 2)
            {
                type = parts[0];
                patch = parts[1];
            }
            else
            {
                (type, patch) = await FetchLatestOptiFineBuildAsync(instance.Version, cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            (type, patch) = await FetchLatestOptiFineBuildAsync(instance.Version, cancellationToken).ConfigureAwait(false);
        }

        ValidateArtifactToken(type, "OptiFine type");
        ValidateArtifactToken(patch, "OptiFine patch");
        var ofEdition = $"{instance.Version}_{type}_{patch}";
        var targetVersion = $"{instance.Version}-OptiFine_{type}_{patch}";
        ValidateArtifactToken(ofEdition, "OptiFine edition");
        ValidateArtifactToken(targetVersion, "OptiFine target version");

        var verDir = EnsureSubPath(zenithRoot, "versions", targetVersion);
        Directory.CreateDirectory(verDir);
        var targetJson = EnsureSubPath(verDir, $"{targetVersion}.json");

        if (!File.Exists(targetJson))
        {
            log?.Invoke($"Downloading OptiFine {type} {patch}...");
            var ofUrl = $"https://bmclapi2.bangbang93.com/optifine/{instance.Version}/{type}/{patch}";
            var tempDir = CreateTempInstallerDir();
            var tempInstaller = Path.Combine(tempDir, $"OptiFine_{ofEdition}.jar");
            try
            {
                await ResilientDownloadService.DownloadFileAsync(new[]
                {
                    ofUrl,
                    $"https://bmclapi.bangbang93.com/optifine/{instance.Version}/{type}/{patch}"
                }, tempInstaller, ct: cancellationToken).ConfigureAwait(false);

                var vanillaJar = EnsureSubPath(zenithRoot, "versions", instance.Version, $"{instance.Version}.jar");
                if (!File.Exists(vanillaJar))
                {
                    var launcher = new MinecraftLauncher(new MinecraftPath(zenithRoot) { BasePath = zenithRoot });
                    await LaunchService.WithManifestRetryAsync(() => launcher.InstallAsync(instance.Version, cancellationToken).AsTask(), cancellationToken).ConfigureAwait(false);
                }

                var mavenLibDir = Path.Combine(zenithRoot, "libraries");
                var ofLibDir = EnsureSubPath(mavenLibDir, "optifine", "OptiFine", ofEdition);
                Directory.CreateDirectory(ofLibDir);
                var destOptifineJar = EnsureSubPath(ofLibDir, $"OptiFine-{ofEdition}.jar");

                log?.Invoke("Patching Minecraft with OptiFine (headless)...");
                await JavaRuntimeService.RunJavaInstallerAsync(
                    javaExe,
                    ["-cp", tempInstaller, "optifine.Patcher", vanillaJar, tempInstaller, destOptifineJar],
                    log,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                string wrapperVersion = "2.3";
                string? versionJson = null;

                using (var archive = ZipFile.OpenRead(tempInstaller))
                {
                    foreach (var entry in archive.Entries)
                    {
                        if (entry.Name.StartsWith("launchwrapper-of-", StringComparison.Ordinal) &&
                            entry.Name.EndsWith(".jar", StringComparison.Ordinal))
                        {
                            wrapperVersion = entry.Name["launchwrapper-of-".Length..^4];
                            ValidateArtifactToken(wrapperVersion, "OptiFine launchwrapper version");
                            var wrapperDir = EnsureSubPath(mavenLibDir, "optifine", "launchwrapper-of", wrapperVersion);
                            Directory.CreateDirectory(wrapperDir);
                            var wrapperPath = EnsureSubPath(wrapperDir, entry.Name);
                            if (File.Exists(wrapperPath) && File.GetAttributes(wrapperPath).HasFlag(FileAttributes.ReparsePoint))
                                throw new InvalidDataException($"OptiFine wrapper destination is a reparse point: '{wrapperPath}'.");
                            if (!File.Exists(wrapperPath))
                                entry.ExtractToFile(wrapperPath, false);
                        }
                        else if (entry.Name == "launch.json")
                        {
                            using var stream = entry.Open();
                            using var reader = new StreamReader(stream);
                            versionJson = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                        }
                    }
                }

                if (string.IsNullOrEmpty(versionJson))
                {
                    var profileObj = new JsonObject
                    {
                        ["id"] = targetVersion,
                        ["inheritsFrom"] = instance.Version,
                        ["type"] = "release",
                        ["mainClass"] = "net.minecraft.launchwrapper.Launch",
                        ["arguments"] = new JsonObject
                        {
                            ["game"] = new JsonArray("--tweakClass", "optifine.OptiFineTweaker")
                        },
                        ["libraries"] = new JsonArray
                        {
                            new JsonObject { ["name"] = $"optifine:OptiFine:{ofEdition}" },
                            new JsonObject { ["name"] = $"optifine:launchwrapper-of:{wrapperVersion}" }
                        }
                    };
                    versionJson = profileObj.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
                }

                await File.WriteAllTextAsync(targetJson, versionJson, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        log?.Invoke($"Validating {targetVersion} files...");
        var finalLauncher = new MinecraftLauncher(new MinecraftPath(zenithRoot) { BasePath = zenithRoot });
        await LaunchService.WithManifestRetryAsync(() => finalLauncher.InstallAsync(targetVersion, cancellationToken).AsTask(), cancellationToken).ConfigureAwait(false);
        return targetVersion;
    }

    private static string ParseFirstLoaderVersion(string metaRes, string loaderName, string gameVersion)
    {
        using var doc = JsonDocument.Parse(metaRes);
        if (doc.RootElement.GetArrayLength() == 0)
            throw new Exception($"No {loaderName} versions available for " + gameVersion);
        var loaderVer = doc.RootElement[0].GetProperty("loader").GetProperty("version").GetString();
        if (string.IsNullOrEmpty(loaderVer))
            throw new Exception($"Failed to resolve {loaderName} loader version.");
        return loaderVer;
    }

    private static async Task<string> WriteProfileAndInstallAsync(string zenithRoot, string targetVersion, string profileJson, CancellationToken cancellationToken)
    {
        ValidateArtifactToken(targetVersion, "loader target version");
        var verDir = EnsureSubPath(zenithRoot, "versions", targetVersion);
        Directory.CreateDirectory(verDir);
        await File.WriteAllTextAsync(EnsureSubPath(verDir, $"{targetVersion}.json"), profileJson, cancellationToken).ConfigureAwait(false);
        var launcher = new MinecraftLauncher(new MinecraftPath(zenithRoot) { BasePath = zenithRoot });
        await LaunchService.WithManifestRetryAsync(() => launcher.InstallAsync(targetVersion, cancellationToken).AsTask(), cancellationToken).ConfigureAwait(false);
        return targetVersion;
    }

    private static async Task<(string Type, string Patch)> FetchLatestOptiFineBuildAsync(string gameVersion, CancellationToken cancellationToken)
    {
        var ofRes = await WebFallback.GetStringFirstAsync(
            $"https://bmclapi2.bangbang93.com/optifine/{gameVersion}",
            $"https://bmclapi.bangbang93.com/optifine/{gameVersion}").WaitAsync(cancellationToken).ConfigureAwait(false);
        if (ofRes is null)
            throw new Exception("Failed to fetch OptiFine versions for " + gameVersion);
        using var doc = JsonDocument.Parse(ofRes);
        if (doc.RootElement.GetArrayLength() == 0)
            throw new Exception("No OptiFine versions available for " + gameVersion);
        var type = doc.RootElement[0].GetProperty("type").GetString()!;
        var patch = doc.RootElement[0].GetProperty("patch").GetString()!;
        return (type, patch);
    }

    internal static string? ResolveForgeBuildFromList(string json, string gameVersion)
    {
        var prefix = gameVersion + "-";
        try
        {
            using var doc = JsonDocument.Parse(json);

            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty(gameVersion, out var gameArr) &&
                gameArr.ValueKind == JsonValueKind.Array)
            {
                var builds = gameArr.EnumerateArray()
                    .Select(e =>
                    {
                        try { return e.GetString(); }
                        catch { return null; }
                    })
                    .Where(s => s is not null && s.StartsWith(prefix) && !s.Contains("installer") && !s.Contains("universal"))
                    .Select(s => s![prefix.Length..])
                    .ToList();
                if (builds.Count > 0)
                {
                    builds.Sort((a, b) => ModLoaderService.CompareBuildTokens(b, a));
                    return builds[0];
                }
            }

            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("versions", out var versions))
            {
                var builds = versions.EnumerateArray()
                    .Select(e =>
                    {
                        try { return e.GetString(); }
                        catch { return null; }
                    })
                    .Where(s => s is not null && s.StartsWith(prefix) && !s.Contains("installer") && !s.Contains("universal"))
                    .Select(s => s![prefix.Length..])
                    .ToList();
                if (builds.Count > 0)
                {
                    builds.Sort((a, b) => ModLoaderService.CompareBuildTokens(b, a));
                    return builds[0];
                }
            }

            var perGameBuilds = new List<string>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                try
                {
                    string? v;
                    if (el.ValueKind == JsonValueKind.String) v = el.GetString();
                    else if (el.TryGetProperty("version", out var pv)) v = pv.GetString();
                    else continue;

                    if (v is not null && v.StartsWith(prefix) && !v.Contains("installer") && !v.Contains("universal"))
                        perGameBuilds.Add(v[prefix.Length..]);
                }
                catch { }
            }
            if (perGameBuilds.Count > 0)
            {
                perGameBuilds.Sort((a, b) => ModLoaderService.CompareBuildTokens(b, a));
                return perGameBuilds[0];
            }
        }
        catch { }
        return null;
    }

    internal static string? FindExistingForgeVersionId(string zenithRoot, string gameVersion, string forgeVer)
    {
        var candidates = new[]
        {
            $"{gameVersion}-forge-{forgeVer}",
            $"{gameVersion}-Forge{forgeVer}",
            $"{gameVersion}-forge{gameVersion}-{forgeVer}"
        };

        foreach (var id in candidates)
        {
            try
            {
                var jsonPath = EnsureSubPath(zenithRoot, "versions", id, $"{id}.json");
                if (File.Exists(jsonPath))
                    return id;
            }
            catch (InvalidDataException)
            {
                continue;
            }
        }
        return null;
    }

    internal static bool TryInstallLegacyForgeInstaller(
        string installerJarPath,
        string zenithRoot,
        Action<string>? log,
        out string? installedVersionId)
    {
        installedVersionId = null;
        if (!File.Exists(installerJarPath))
            return false;

        using var archive = ZipFile.OpenRead(installerJarPath);
        var profileEntry = archive.GetEntry("install_profile.json");
        if (profileEntry == null)
            return false;

        var profileBytes = ReadZipEntryBounded(profileEntry, 2 * 1024 * 1024);
        if (profileBytes == null)
            return false;

        var profileText = Encoding.UTF8.GetString(profileBytes);
        if (profileText.Length > 0 && profileText[0] == '\uFEFF')
            profileText = profileText[1..];

        using var doc = JsonDocument.Parse(profileText);
        var root = doc.RootElement;
        if (!root.TryGetProperty("install", out var installEl) || installEl.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("versionInfo", out var versionInfoEl) || versionInfoEl.ValueKind != JsonValueKind.Object)
        {
            // Modern Forge installer (spec >= 1, processors pipeline) — run Java installer instead.
            return false;
        }

        var coord = installEl.TryGetProperty("path", out var pathEl) ? pathEl.GetString() : null;
        var filePath = installEl.TryGetProperty("filePath", out var fpEl) ? fpEl.GetString() : null;
        var versionId = versionInfoEl.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;

        if (string.IsNullOrWhiteSpace(coord) || string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(versionId))
            throw new InvalidDataException("Legacy Forge install_profile.json is missing required fields.");

        ValidateArtifactToken(versionId, "Legacy Forge version ID");
        if (filePath.Contains('/') || filePath.Contains('\\') || filePath.Contains("..", StringComparison.Ordinal))
            throw new InvalidDataException($"Invalid legacy Forge embedded file path: '{filePath}'.");

        var universalEntry = archive.GetEntry(filePath)
            ?? throw new InvalidDataException($"Legacy Forge universal jar '{filePath}' not found in installer.");

        var libSegments = ResolveMavenCoordinateSegments(coord);
        var libDestPath = EnsureSubPath(zenithRoot, ["libraries", .. libSegments]);
        Directory.CreateDirectory(Path.GetDirectoryName(libDestPath)!);

        log?.Invoke($"Installing legacy Forge {versionId} directly from install_profile.json...");
        var libBytes = ReadZipEntryBounded(universalEntry, 64 * 1024 * 1024)
            ?? throw new InvalidDataException($"Legacy Forge universal jar '{filePath}' exceeds size limit.");

        var tmpLib = libDestPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tmpLib, libBytes);
            File.Move(tmpLib, libDestPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmpLib)) File.Delete(tmpLib); } catch { }
        }

        var versionJsonPath = EnsureSubPath(zenithRoot, "versions", versionId, $"{versionId}.json");
        Directory.CreateDirectory(Path.GetDirectoryName(versionJsonPath)!);
        var tmpJson = versionJsonPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmpJson, versionInfoEl.GetRawText(), new UTF8Encoding(false));
            File.Move(tmpJson, versionJsonPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmpJson)) File.Delete(tmpJson); } catch { }
        }

        installedVersionId = versionId;
        return true;
    }

    private static string[] ResolveMavenCoordinateSegments(string coordinate)
    {
        var parts = coordinate.Split(':');
        if (parts.Length is < 3 or > 4)
            throw new InvalidDataException($"Invalid Maven coordinate: '{coordinate}'.");

        var group = parts[0];
        var artifact = parts[1];
        var version = parts[2];
        var classifier = parts.Length == 4 ? parts[3] : null;

        ValidateArtifactToken(artifact, "Maven artifact");
        ValidateArtifactToken(version, "Maven version");
        if (classifier != null) ValidateArtifactToken(classifier, "Maven classifier");

        var groupSegments = group.Split('.');
        foreach (var seg in groupSegments)
            ValidateArtifactToken(seg, "Maven group segment");

        var jarName = classifier == null
            ? $"{artifact}-{version}.jar"
            : $"{artifact}-{version}-{classifier}.jar";

        var segments = new List<string>(groupSegments.Length + 3);
        segments.AddRange(groupSegments);
        segments.Add(artifact);
        segments.Add(version);
        segments.Add(jarName);
        return segments.ToArray();
    }

    private static byte[]? ReadZipEntryBounded(ZipArchiveEntry entry, int maxBytes)
    {
        if (entry.Length > maxBytes)
            return null;

        using var s = entry.Open();
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int total = 0;
        int read;
        while ((read = s.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
                return null;
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    internal static string? ResolveNeoForge1201BuildFromList(string text)
    {
        var versions = ModLoaderService.ParseMavenVersionList(text);
        if (versions is null || versions.Count == 0) return null;

        const string prefix = "1.20.1-";
        var matching = versions
            .Where(v => v.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(v => v[prefix.Length..])
            .ToList();
        if (matching.Count == 0) return null;

        matching.Sort((a, b) => ModLoaderService.CompareBuildTokens(b, a));
        return matching[0];
    }

    internal static string? ResolveNeoForgeBuildFromList(string text, string gameVersion)
    {
        var versions = ModLoaderService.ParseMavenVersionList(text);
        if (versions is null || versions.Count == 0) return null;

        var target = ModLoaderService.ParseNeoForgeTarget(gameVersion);
        if (target != null)
        {
            var prefix = $"{target.Value.Major}.{target.Value.Minor}.";
            var matching = versions.Where(v => v.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matching.Count > 0)
            {
                matching.Sort((a, b) => ModLoaderService.CompareBuildTokens(b, a));
                return matching[0];
            }
        }

        var legacyPrefix = (gameVersion.StartsWith("1.") ? gameVersion[2..] : gameVersion) + ".";
        var legacyMatching = versions.Where(v => v.StartsWith(legacyPrefix, StringComparison.OrdinalIgnoreCase) || v.StartsWith(gameVersion, StringComparison.OrdinalIgnoreCase)).ToList();
        if (legacyMatching.Count > 0)
        {
            legacyMatching.Sort((a, b) => ModLoaderService.CompareBuildTokens(b, a));
            return legacyMatching[0];
        }

        return null;
    }

    private static Task<string?> FetchFabricProfileJsonAsync(string gameVersion, string loaderVer, CancellationToken cancellationToken = default) =>
        WebFallback.GetStringFirstAsync(
            $"https://meta.fabricmc.net/v2/versions/loader/{gameVersion}/{loaderVer}/profile/json",
            $"https://bmclapi2.bangbang93.com/fabric-meta/v2/versions/loader/{gameVersion}/{loaderVer}/profile/json").WaitAsync(cancellationToken);

    private static Task<string?> FetchFabricLoaderListAsync(string gameVersion, CancellationToken cancellationToken = default) =>
        WebFallback.GetStringFirstAsync(
            $"https://meta.fabricmc.net/v2/versions/loader/{gameVersion}",
            $"https://bmclapi2.bangbang93.com/fabric-meta/v2/versions/loader/{gameVersion}").WaitAsync(cancellationToken);

    private static Task<string?> FetchQuiltProfileJsonAsync(string gameVersion, string loaderVer, CancellationToken cancellationToken = default) =>
        WebFallback.GetStringFirstAsync(
            $"https://meta.quiltmc.org/v3/versions/loader/{gameVersion}/{loaderVer}/profile/json",
            $"https://meta.quiltmc.org/v2/versions/loader/{gameVersion}/{loaderVer}/profile/json",
            $"https://bmclapi2.bangbang93.com/quilt-meta/v3/versions/loader/{gameVersion}/{loaderVer}/profile/json").WaitAsync(cancellationToken);

    private static Task<string?> FetchQuiltLoaderListAsync(string gameVersion, CancellationToken cancellationToken = default) =>
        WebFallback.GetStringFirstAsync(
            $"https://meta.quiltmc.org/v3/versions/loader/{gameVersion}",
            $"https://meta.quiltmc.org/v2/versions/loader/{gameVersion}",
            $"https://bmclapi2.bangbang93.com/quilt-meta/v3/versions/loader/{gameVersion}").WaitAsync(cancellationToken);
}

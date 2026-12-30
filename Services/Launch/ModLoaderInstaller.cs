using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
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
    private static readonly object ProfilesJsonGate = new();
    private const long MaxWrapperJarBytes = 16L * 1024 * 1024;
    private const int MaxLaunchJsonBytes = 2 * 1024 * 1024;
    private const long RatioCheckThresholdBytes = 1024L * 1024;
    private const double MaxZipCompressionRatio = 200.0;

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
                var raw = await LaunchService.GetStringSafeAsync(url, cancellationToken).ConfigureAwait(false);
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

    internal static string[] BuildForgeCoordinateCandidates(string gameVersion, string forgeVer)
    {
        var candidates = new List<string>(4) { $"{gameVersion}-{forgeVer}" };
        if (!forgeVer.EndsWith($"-{gameVersion}", StringComparison.OrdinalIgnoreCase))
        {
            candidates.Add($"{gameVersion}-{forgeVer}-{gameVersion}");
            if (gameVersion.Count(c => c == '.') == 1)
                candidates.Add($"{gameVersion}-{forgeVer}-{gameVersion}.0");
            if (string.Equals(gameVersion, "1.7.2", StringComparison.OrdinalIgnoreCase))
                candidates.Add($"{gameVersion}-{forgeVer}-mc172");
        }
        return candidates.ToArray();
    }

    private static async Task<(string Coordinate, string Algorithm, string HexDigest)> FetchForgeInstallerChecksumAsync(
        string[] coordinateCandidates,
        CancellationToken cancellationToken)
    {
        foreach (var coord in coordinateCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (string Algorithm, string Url, int ExpectedLength)[] sources =
            [
                ("SHA1", $"https://maven.minecraftforge.net/net/minecraftforge/forge/{coord}/forge-{coord}-installer.jar.sha1", 40),
                ("SHA1", $"https://files.minecraftforge.net/maven/net/minecraftforge/forge/{coord}/forge-{coord}-installer.jar.sha1", 40)
            ];
            foreach (var (algo, url, expectedLen) in sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var raw = await LaunchService.GetStringSafeAsync(url, cancellationToken).ConfigureAwait(false);
                    var token = raw.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
                    if (token != null && token.Length == expectedLen && token.All(Uri.IsHexDigit))
                        return (coord, algo, token);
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

    private static void EnsureLauncherProfilesJson(string zenithRoot)
    {
        var profilesJsonPath = Path.Combine(zenithRoot, "launcher_profiles.json");
        lock (ProfilesJsonGate)
        {
            if (!File.Exists(profilesJsonPath))
                AtomicFileWriter.WriteAllText(profilesJsonPath, "{\n  \"profiles\": {}\n}");
        }
    }

    private static async Task DownloadVerifiedInstallerAsync(
        string[] mirrors,
        string destPath,
        string algorithm,
        string expectedDigest,
        string label,
        CancellationToken cancellationToken)
    {
        if (string.Equals(algorithm, "SHA256", StringComparison.OrdinalIgnoreCase))
        {
            await ResilientDownloadService.DownloadFileAsync(
                mirrors, destPath, sha256Hex: expectedDigest, ct: cancellationToken).ConfigureAwait(false);
            return;
        }

        Exception? lastError = null;
        foreach (var mirror in mirrors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await ResilientDownloadService.DownloadFileAsync(
                    [mirror], destPath, ct: cancellationToken, maxRounds: 2).ConfigureAwait(false);

                if (VerifyFileDigest(destPath, expectedDigest, algorithm))
                    return;

                lastError = new InvalidDataException($"{label} {algorithm} checksum mismatch from {mirror}.");
                LauncherLog.Warn(lastError.Message);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
                LauncherLog.Warn($"{label} download mirror failed ({mirror}): {ex.Message}");
            }

            TryDeleteFile(destPath);
            TryDeleteFile(destPath + ".part");
            TryDeleteFile(destPath + ".part.validator");
        }

        throw lastError ?? new InvalidDataException($"{label} {algorithm} checksum verification failed across all mirrors.");
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException ex) { LauncherLog.Warn($"Failed to delete temporary file '{path}': {ex.Message}"); }
        catch (UnauthorizedAccessException ex) { LauncherLog.Warn($"Failed to delete temporary file '{path}': {ex.Message}"); }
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
                "https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.xml",
                $"https://bmclapi2.bangbang93.com/forge/minecraft/{instance.Version}"
            };

            var forgeListRes = await WebFallback.GetStringFirstAsync(candidates, cancellationToken).ConfigureAwait(false);
            if (forgeListRes is null)
                throw new Exception($"Failed to fetch Forge version list for {instance.Version} (all mirrors failed).");

            forgeVer = ResolveForgeBuildFromList(forgeListRes, instance.Version)
                       ?? throw new Exception("No Forge versions available for " + instance.Version);
        }

        ValidateArtifactToken(forgeVer, "Forge version");
        var targetVersion = FindExistingForgeVersionId(zenithRoot, instance.Version, forgeVer)
                            ?? $"{instance.Version}-forge-{forgeVer}";

        var targetJson = EnsureSubPath(zenithRoot, "versions", targetVersion, $"{targetVersion}.json");
        if (!File.Exists(targetJson))
        {
            EnsureLauncherProfilesJson(zenithRoot);

            log?.Invoke($"Downloading Forge installer {forgeVer}...");
            var coordinateCandidates = BuildForgeCoordinateCandidates(instance.Version, forgeVer);
            var tempDir = CreateTempInstallerDir();
            try
            {
                var (resolvedCoord, algo, expectedDigest) = await FetchForgeInstallerChecksumAsync(
                    coordinateCandidates, cancellationToken).ConfigureAwait(false);
                ValidateArtifactToken(resolvedCoord, "Forge artifact coordinate");
                var tempInstaller = Path.Combine(tempDir, $"forge-{resolvedCoord}-installer.jar");

                await DownloadVerifiedInstallerAsync(
                [
                    $"https://maven.minecraftforge.net/net/minecraftforge/forge/{resolvedCoord}/forge-{resolvedCoord}-installer.jar",
                    $"https://files.minecraftforge.net/maven/net/minecraftforge/forge/{resolvedCoord}/forge-{resolvedCoord}-installer.jar",
                    $"https://bmclapi2.bangbang93.com/maven/net/minecraftforge/forge/{resolvedCoord}/forge-{resolvedCoord}-installer.jar",
                    $"https://mirror.sjtu.edu.cn/bmclapi/net/minecraftforge/forge/{resolvedCoord}/forge-{resolvedCoord}-installer.jar"
                ], tempInstaller, algo, expectedDigest, $"Forge installer {resolvedCoord}", cancellationToken).ConfigureAwait(false);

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
        var launcher = MinecraftGameInstaller.CreateLauncher(new MinecraftPath(zenithRoot) { BasePath = zenithRoot });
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
        log?.Invoke("Checking Fabric Loader profile...");

        string loaderVer;
        if (!string.IsNullOrEmpty(instance.LoaderVersion) && instance.LoaderVersion != "Latest (Auto)")
        {
            loaderVer = instance.LoaderVersion;
        }
        else
        {
            var metaRes = await FetchFabricLoaderListAsync(instance.Version, cancellationToken).ConfigureAwait(false)
                          ?? throw new HttpRequestException($"Failed to fetch Fabric loader list for {instance.Version} (all mirrors failed).");
            loaderVer = ParseFirstLoaderVersion(metaRes, "Fabric", instance.Version);
        }

        ValidateArtifactToken(loaderVer, "Fabric loader version");
        return await InstallLoaderProfileAsync(zenithRoot, "fabric", instance.Version, loaderVer,
            FabricProfileUrls(instance.Version, loaderVer), cancellationToken).ConfigureAwait(false);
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
                [
                    "https://maven.neoforged.net/api/maven/versions/releases/net/neoforged/neoforge",
                    "https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.xml"
                ],
                cancellationToken).ConfigureAwait(false)
              ?? throw new Exception("Failed to fetch NeoForge versions (all mirrors failed).");

            matchedVer = ResolveNeoForgeBuildFromList(neoRes, instance.Version)
                         ?? throw new Exception("No matching NeoForge version for " + instance.Version);
        }

        ValidateArtifactToken(matchedVer, "NeoForge version");
        var targetVersion = $"neoforge-{matchedVer}";
        var targetJson = EnsureSubPath(zenithRoot, "versions", targetVersion, $"{targetVersion}.json");
        if (!File.Exists(targetJson))
        {
            EnsureLauncherProfilesJson(zenithRoot);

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

                await DownloadVerifiedInstallerAsync(
                [
                    $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{matchedVer}/neoforge-{matchedVer}-installer.jar",
                    $"https://bmclapi2.bangbang93.com/maven/net/neoforged/neoforge/{matchedVer}/neoforge-{matchedVer}-installer.jar",
                    $"https://mirror.sjtu.edu.cn/bmclapi/net/neoforged/neoforge/{matchedVer}/neoforge-{matchedVer}-installer.jar"
                ], tempInstaller, algo, expectedDigest, $"NeoForge installer {matchedVer}", cancellationToken).ConfigureAwait(false);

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
        var launcher = MinecraftGameInstaller.CreateLauncher(new MinecraftPath(zenithRoot) { BasePath = zenithRoot });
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
                [
                    "https://maven.neoforged.net/api/maven/versions/releases/net/neoforged/forge",
                    "https://maven.neoforged.net/releases/net/neoforged/forge/maven-metadata.xml"
                ],
                cancellationToken).ConfigureAwait(false)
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
            EnsureLauncherProfilesJson(zenithRoot);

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

                await DownloadVerifiedInstallerAsync(
                [
                    $"https://maven.neoforged.net/releases/net/neoforged/forge/{fullVer}/forge-{fullVer}-installer.jar",
                    $"https://bmclapi2.bangbang93.com/maven/net/neoforged/forge/{fullVer}/forge-{fullVer}-installer.jar"
                ], tempInstaller, algo, expectedDigest, $"NeoForge 1.20.1 installer {fullVer}", cancellationToken).ConfigureAwait(false);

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
        var launcher = MinecraftGameInstaller.CreateLauncher(new MinecraftPath(zenithRoot) { BasePath = zenithRoot });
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
        log?.Invoke("Checking Quilt Loader profile...");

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
        return await InstallLoaderProfileAsync(zenithRoot, "quilt", instance.Version, loaderVer,
            QuiltProfileUrls(instance.Version, loaderVer), cancellationToken).ConfigureAwait(false);
    }

    public static async Task<string> InstallOptiFineAsync(
        InstanceModel instance,
        string zenithRoot,
        string javaExe,
        Action<string>? log,
        CancellationToken cancellationToken = default,
        Func<string, string, CancellationToken, Task<bool>>? confirmArtifact = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateArtifactToken(instance.Version, "Minecraft version");
        log?.Invoke("Fetching OptiFine metadata...");

        var (type, patch) = await ResolveOptiFineBuildAsync(instance.Version, instance.LoaderVersion, cancellationToken).ConfigureAwait(false);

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
                    var launcher = MinecraftGameInstaller.CreateLauncher(new MinecraftPath(zenithRoot) { BasePath = zenithRoot });
                    await LaunchService.WithManifestRetryAsync(() => launcher.InstallAsync(instance.Version, cancellationToken).AsTask(), cancellationToken).ConfigureAwait(false);
                }

                var mavenLibDir = Path.Combine(zenithRoot, "libraries");
                var ofLibDir = EnsureSubPath(mavenLibDir, "optifine", "OptiFine", ofEdition);
                Directory.CreateDirectory(ofLibDir);
                var destOptifineJar = EnsureSubPath(ofLibDir, $"OptiFine-{ofEdition}.jar");

                const string optiFineTrustWarning =
                    "[WARN] OptiFine is downloaded from BMCLAPI without an official upstream SHA-256 digest before executing optifine.Patcher.";
                log?.Invoke(optiFineTrustWarning);
                LauncherLog.Warn(optiFineTrustWarning);

                // Hold a read-only Windows lease from hashing through execution to bind the consent to these bytes.
                await using var approvedArtifact = await OpenApprovedOptiFineArtifactAsync(
                    tempInstaller, ofEdition, confirmArtifact, cancellationToken).ConfigureAwait(false);
                log?.Invoke("Patching Minecraft with OptiFine (headless)...");
                await JavaRuntimeService.RunJavaInstallerAsync(
                    javaExe,
                    ["-cp", tempInstaller, "optifine.Patcher", vanillaJar, tempInstaller, destOptifineJar],
                    log,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                string? extractedWrapperVersion = null;
                string? versionJson = null;

                using (var archive = ZipFile.OpenRead(tempInstaller))
                {
                    foreach (var entry in archive.Entries)
                    {
                        if (entry.Name.StartsWith("launchwrapper-of-", StringComparison.Ordinal) &&
                            entry.Name.EndsWith(".jar", StringComparison.Ordinal))
                        {
                            var wrapperVersion = entry.Name["launchwrapper-of-".Length..^4];
                            ValidateArtifactToken(wrapperVersion, "OptiFine launchwrapper version");
                            var wrapperDir = EnsureSubPath(mavenLibDir, "optifine", "launchwrapper-of", wrapperVersion);
                            Directory.CreateDirectory(wrapperDir);
                            var wrapperPath = EnsureSubPath(wrapperDir, entry.Name);
                            if (File.Exists(wrapperPath) && File.GetAttributes(wrapperPath).HasFlag(FileAttributes.ReparsePoint))
                                throw new InvalidDataException($"OptiFine wrapper destination is a reparse point: '{wrapperPath}'.");
                            if (!File.Exists(wrapperPath))
                                ExtractZipEntryBounded(entry, wrapperPath, MaxWrapperJarBytes);
                            extractedWrapperVersion = wrapperVersion;
                        }
                        else if (entry.Name == "launch.json")
                        {
                            var launchBytes = ReadZipEntryBounded(entry, MaxLaunchJsonBytes)
                                ?? throw new InvalidDataException($"OptiFine launch.json exceeds maximum allowed size ({MaxLaunchJsonBytes} bytes).");
                            versionJson = Encoding.UTF8.GetString(launchBytes);
                            if (versionJson.Length > 0 && versionJson[0] == '\uFEFF')
                                versionJson = versionJson[1..];
                        }
                    }
                }

                if (string.IsNullOrEmpty(versionJson))
                {
                    var vanillaJsonPath = EnsureSubPath(zenithRoot, "versions", instance.Version, $"{instance.Version}.json");
                    versionJson = BuildOptiFineFallbackJson(
                        targetVersion,
                        instance.Version,
                        ofEdition,
                        extractedWrapperVersion,
                        vanillaJsonPath,
                        log);
                }

                await AtomicFileWriter.WriteAllTextAsync(targetJson, versionJson, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        log?.Invoke($"Validating {targetVersion} files...");
        var finalLauncher = MinecraftGameInstaller.CreateLauncher(new MinecraftPath(zenithRoot) { BasePath = zenithRoot });
        await LaunchService.WithManifestRetryAsync(() => finalLauncher.InstallAsync(targetVersion, cancellationToken).AsTask(), cancellationToken).ConfigureAwait(false);
        return targetVersion;
    }

    internal static async Task<FileStream> OpenApprovedOptiFineArtifactAsync(string path, string edition,
        Func<string, string, CancellationToken, Task<bool>>? confirmArtifact, CancellationToken token)
    {
        if (confirmArtifact == null)
            throw new UnauthorizedAccessException("OptiFine mirror artifacts require interactive approval.");
        var lease = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var fingerprint = Convert.ToHexStringLower(await SHA256.HashDataAsync(lease, token).ConfigureAwait(false));
            if (!await confirmArtifact(edition, fingerprint, token).ConfigureAwait(false))
                throw new OperationCanceledException("OptiFine installation declined.", token);
            token.ThrowIfCancellationRequested();
            return lease;
        }
        catch
        {
            await lease.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal static string BuildOptiFineFallbackJson(
        string targetVersion,
        string gameVersion,
        string ofEdition,
        string? extractedWrapperVersion,
        string vanillaJsonPath,
        Action<string>? log = null)
    {
        string? parentMinecraftArguments = null;
        bool parentHasLaunchWrapper = false;

        if (File.Exists(vanillaJsonPath))
        {
            using var parentDoc = JsonDocument.Parse(File.ReadAllText(vanillaJsonPath));
            var root = parentDoc.RootElement;
            if (root.TryGetProperty("minecraftArguments", out var mcArgsEl) &&
                mcArgsEl.ValueKind == JsonValueKind.String)
            {
                var argsStr = mcArgsEl.GetString();
                if (!string.IsNullOrWhiteSpace(argsStr))
                    parentMinecraftArguments = argsStr.Trim();
            }

            if (root.TryGetProperty("libraries", out var libsEl) && libsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var lib in libsEl.EnumerateArray())
                {
                    if (lib.TryGetProperty("name", out var nameEl) &&
                        nameEl.ValueKind == JsonValueKind.String &&
                        nameEl.GetString() is { } libName &&
                        libName.StartsWith("net.minecraft:launchwrapper:", StringComparison.OrdinalIgnoreCase))
                    {
                        parentHasLaunchWrapper = true;
                        break;
                    }
                }
            }
        }

        var libraries = new JsonArray
        {
            new JsonObject { ["name"] = $"optifine:OptiFine:{ofEdition}" }
        };

        if (!string.IsNullOrEmpty(extractedWrapperVersion))
        {
            libraries.Add(new JsonObject { ["name"] = $"optifine:launchwrapper-of:{extractedWrapperVersion}" });
        }
        else if (!parentHasLaunchWrapper)
        {
            const string missingWrapperWarn =
                "[WARN] OptiFine installer did not contain launchwrapper-of and parent vanilla JSON does not declare net.minecraft:launchwrapper.";
            log?.Invoke(missingWrapperWarn);
            LauncherLog.Warn(missingWrapperWarn);
        }

        var profileObj = new JsonObject
        {
            ["id"] = targetVersion,
            ["inheritsFrom"] = gameVersion,
            ["type"] = "release",
            ["mainClass"] = "net.minecraft.launchwrapper.Launch"
        };

        if (parentMinecraftArguments != null)
        {
            var combinedArgs = parentMinecraftArguments.Contains("optifine.OptiFineTweaker", StringComparison.OrdinalIgnoreCase)
                ? parentMinecraftArguments
                : $"{parentMinecraftArguments} --tweakClass optifine.OptiFineTweaker";
            profileObj["minecraftArguments"] = combinedArgs;
        }
        else
        {
            profileObj["arguments"] = new JsonObject
            {
                ["game"] = new JsonArray("--tweakClass", "optifine.OptiFineTweaker")
            };
        }

        profileObj["libraries"] = libraries;
        return profileObj.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static string ParseFirstLoaderVersion(string metaRes, string loaderName, string gameVersion)
    {
        using var doc = JsonDocument.Parse(metaRes);
        var root = doc.RootElement;
        if (root.GetArrayLength() == 0)
            throw new Exception($"No {loaderName} versions available for " + gameVersion);

        string? firstVersion = null;
        foreach (var entry in root.EnumerateArray())
        {
            if (!entry.TryGetProperty("loader", out var loader) ||
                !loader.TryGetProperty("version", out var verEl))
                continue;

            var version = verEl.GetString();
            if (string.IsNullOrEmpty(version))
                continue;

            firstVersion ??= version;
            if (loader.TryGetProperty("stable", out var stableEl) && stableEl.ValueKind == JsonValueKind.True)
                return version;
        }

        return firstVersion ?? throw new Exception($"Failed to resolve {loaderName} loader version.");
    }

    internal static async Task EnsureLoaderProfileAsync(string path, string loader, string gameVersion,
        string loaderVersion, string[] urls, Func<string, CancellationToken, Task<string?>> fetch, CancellationToken token)
    {
        var id = $"{loader}-loader-{loaderVersion}-{gameVersion}";
        var group = loader == "fabric" ? "net.fabricmc" : "org.quiltmc";
        var coordinate = $"{group}:{loader}-loader:{loaderVersion}";

        // A profile supplies executable code and JVM arguments. A mirror is not an authority for either.
        var sourceHost = loader switch
        {
            "fabric" => "meta.fabricmc.net",
            "quilt" => "meta.quiltmc.org",
            _ => throw new ArgumentException("Unsupported loader.", nameof(loader))
        };
        bool IsOfficialProfileUrl(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
            && string.Equals(uri.Host, sourceHost, StringComparison.OrdinalIgnoreCase)
            && (uri.AbsolutePath == $"/v2/versions/loader/{gameVersion}/{loaderVersion}/profile/json"
                || loader == "quilt" && uri.AbsolutePath == $"/v3/versions/loader/{gameVersion}/{loaderVersion}/profile/json")
            && uri.Query.Length == 0 && uri.Fragment.Length == 0;
        static string Fingerprint(string json) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));

        bool Matches(string json)
        {
            if (Encoding.UTF8.GetByteCount(json) > MaxLaunchJsonBytes) return false;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                return root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("id", out var version) && version.ToString() == id
                    && root.TryGetProperty("inheritsFrom", out var parent) && parent.ValueKind == JsonValueKind.String
                    && parent.GetString() == gameVersion
                    && root.TryGetProperty("mainClass", out var main) && main.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(main.GetString())
                    && root.TryGetProperty("libraries", out var libs) && libs.ValueKind == JsonValueKind.Array
                    && libs.EnumerateArray().Any(lib => lib.ValueKind == JsonValueKind.Object
                        && lib.TryGetProperty("name", out var name) && name.ToString() == coordinate);
            }
            catch (JsonException ex)
            {
                LauncherLog.Warn($"Invalid JSON for {id}: {ex.Message}");
                return false;
            }
        }

        token.ThrowIfCancellationRequested();
        var file = new FileInfo(path);
        var receipt = new FileInfo(path + ".zenith-official.sha256");
        if (file.Exists && file.Length <= MaxLaunchJsonBytes && receipt.Exists && receipt.Length == 64)
        {
            var cached = await File.ReadAllTextAsync(path, token).ConfigureAwait(false);
            if (Matches(cached) && string.Equals(Fingerprint(cached),
                    await File.ReadAllTextAsync(receipt.FullName, token).ConfigureAwait(false), StringComparison.Ordinal))
                return;
        }

        bool receivedContent = false;
        foreach (var url in urls)
        {
            token.ThrowIfCancellationRequested();
            string? json;
            if (!IsOfficialProfileUrl(url)) continue;
            try { json = await fetch(url, token).ConfigureAwait(false); }
            catch (HttpRequestException) { continue; }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { continue; }
            token.ThrowIfCancellationRequested();
            if (json == null) continue;
            receivedContent = true;
            if (!Matches(json))
            {
                LauncherLog.Warn($"Unexpected profile for {id} from {url}, trying next mirror.");
                continue;
            }
            Directory.CreateDirectory(file.DirectoryName!);
            await AtomicFileWriter.WriteAllTextAsync(path, json, cancellationToken: token).ConfigureAwait(false);
            await AtomicFileWriter.WriteAllTextAsync(receipt.FullName, Fingerprint(json), cancellationToken: token).ConfigureAwait(false);
            return;
        }
        if (!receivedContent) throw new HttpRequestException($"All loader profile mirrors unavailable for {id}.");
        throw new InvalidDataException($"No mirror provided a valid loader profile for {id}.");
    }

    private static async Task<string?> FetchOfficialProfileAsync(string url, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        // SharedHttp has automatic redirects disabled. Never delegate an executable profile to another origin.
        using var response = await LaunchService.SharedHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxLaunchJsonBytes) return null;
        await response.Content.LoadIntoBufferAsync(MaxLaunchJsonBytes, deadline.Token).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
    }

    private static async Task<string> InstallLoaderProfileAsync(string zenithRoot, string loader,
        string gameVersion, string loaderVersion, string[] urls, CancellationToken cancellationToken)
    {
        var targetVersion = $"{loader}-loader-{loaderVersion}-{gameVersion}";
        ValidateArtifactToken(targetVersion, "loader target version");
        var verDir = EnsureSubPath(zenithRoot, "versions", targetVersion);
        var path = EnsureSubPath(verDir, $"{targetVersion}.json");
        await EnsureLoaderProfileAsync(path, loader, gameVersion, loaderVersion, urls,
            FetchOfficialProfileAsync, cancellationToken).ConfigureAwait(false);
        var launcher = MinecraftGameInstaller.CreateLauncher(new MinecraftPath(zenithRoot) { BasePath = zenithRoot });
        await LaunchService.WithManifestRetryAsync(() => launcher.InstallAsync(targetVersion, cancellationToken).AsTask(), cancellationToken).ConfigureAwait(false);
        return targetVersion;
    }

    internal static (string Type, string Patch)? MatchOptiFineBuildFromList(string json, string? requestedLoaderVersion)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
            return null;

        var wantLatest = string.IsNullOrWhiteSpace(requestedLoaderVersion) ||
                         string.Equals(requestedLoaderVersion, "Latest (Auto)", StringComparison.OrdinalIgnoreCase);

        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (!el.TryGetProperty("type", out var typeEl) || !el.TryGetProperty("patch", out var patchEl))
                continue;
            var type = typeEl.GetString();
            var patch = patchEl.GetString();
            if (string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(patch))
                continue;

            if (wantLatest)
                return (type, patch);

            if (string.Equals($"{type}_{patch}", requestedLoaderVersion, StringComparison.OrdinalIgnoreCase))
                return (type, patch);
        }

        return null;
    }

    private static async Task<(string Type, string Patch)> ResolveOptiFineBuildAsync(
        string gameVersion,
        string? requestedLoaderVersion,
        CancellationToken cancellationToken)
    {
        var wantLatest = string.IsNullOrWhiteSpace(requestedLoaderVersion) ||
                         string.Equals(requestedLoaderVersion, "Latest (Auto)", StringComparison.OrdinalIgnoreCase);

        var ofRes = await WebFallback.GetStringFirstAsync(
            [
                $"https://bmclapi2.bangbang93.com/optifine/{gameVersion}",
                $"https://bmclapi.bangbang93.com/optifine/{gameVersion}"
            ],
            cancellationToken).ConfigureAwait(false);

        if (ofRes != null)
        {
            try
            {
                var matched = MatchOptiFineBuildFromList(ofRes, requestedLoaderVersion);
                if (matched != null)
                    return matched.Value;
            }
            catch (JsonException ex)
            {
                LauncherLog.Warn($"Failed to parse OptiFine builds list for {gameVersion}: {ex.Message}");
            }
        }

        if (!wantLatest && !string.IsNullOrWhiteSpace(requestedLoaderVersion))
        {
            var lastUnderscore = requestedLoaderVersion.LastIndexOf('_');
            if (lastUnderscore > 0 && lastUnderscore < requestedLoaderVersion.Length - 1)
                return (requestedLoaderVersion[..lastUnderscore], requestedLoaderVersion[(lastUnderscore + 1)..]);
        }

        if (ofRes is null)
            throw new Exception("Failed to fetch OptiFine versions for " + gameVersion);

        throw new Exception("No OptiFine versions available for " + gameVersion);
    }

    internal static string? ResolveForgeBuildFromList(string json, string gameVersion)
    {
        var prefix = gameVersion + "-";
        try
        {
            var trimmed = json.TrimStart();
            if (trimmed.StartsWith('<'))
            {
                var xmlVersions = ModLoaderService.ParseMavenVersionList(json);
                if (xmlVersions is { Count: > 0 })
                {
                    var xmlBuilds = xmlVersions
                        .Where(s => s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !s.Contains("installer") && !s.Contains("universal"))
                        .Select(s => s[prefix.Length..])
                        .ToList();
                    if (xmlBuilds.Count > 0)
                    {
                        xmlBuilds.Sort((a, b) => ModLoaderService.CompareBuildTokens(b, a));
                        return xmlBuilds[0];
                    }
                }
                return null;
            }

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
        foreach (var coord in BuildForgeCoordinateCandidates(gameVersion, forgeVer))
        {
            var suffix = coord[(gameVersion.Length + 1)..];
            var candidates = new[]
            {
                $"{gameVersion}-forge-{suffix}",
                $"{gameVersion}-Forge{suffix}",
                $"{gameVersion}-forge{coord}"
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

    private static bool IsZipSymlink(ZipArchiveEntry entry) =>
        ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000;

    private static void ExtractZipEntryBounded(ZipArchiveEntry entry, string destPath, long maxBytes)
    {
        if (IsZipSymlink(entry))
            throw new InvalidDataException($"Rejected symlink zip entry '{entry.FullName}'.");
        if (entry.Length > maxBytes)
            throw new InvalidDataException($"Zip entry '{entry.FullName}' exceeds maximum allowed size ({entry.Length} > {maxBytes}).");
        if (entry.Length > RatioCheckThresholdBytes &&
            (entry.CompressedLength <= 0 || (double)entry.Length / entry.CompressedLength > MaxZipCompressionRatio))
            throw new InvalidDataException($"Zip entry '{entry.FullName}' exceeds maximum compression ratio.");

        var tmpPath = destPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var input = entry.Open())
            using (var output = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > maxBytes)
                        throw new InvalidDataException($"Zip entry '{entry.FullName}' exceeds maximum allowed size ({maxBytes} bytes).");
                    if (total > RatioCheckThresholdBytes &&
                        (entry.CompressedLength <= 0 || (double)total / entry.CompressedLength > MaxZipCompressionRatio))
                        throw new InvalidDataException($"Zip entry '{entry.FullName}' exceeds maximum compression ratio.");
                    output.Write(buffer, 0, read);
                }
            }
            File.Move(tmpPath, destPath, overwrite: false);
        }
        finally
        {
            TryDeleteFile(tmpPath);
        }
    }

    private static byte[]? ReadZipEntryBounded(ZipArchiveEntry entry, int maxBytes)
    {
        if (IsZipSymlink(entry))
            throw new InvalidDataException($"Rejected symlink zip entry '{entry.FullName}'.");
        if (entry.Length > maxBytes)
            return null;
        if (entry.Length > RatioCheckThresholdBytes &&
            (entry.CompressedLength <= 0 || (double)entry.Length / entry.CompressedLength > MaxZipCompressionRatio))
            throw new InvalidDataException($"Zip entry '{entry.FullName}' exceeds maximum compression ratio.");

        using var s = entry.Open();
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        long total = 0;
        int read;
        while ((read = s.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
                return null;
            if (total > RatioCheckThresholdBytes &&
                (entry.CompressedLength <= 0 || (double)total / entry.CompressedLength > MaxZipCompressionRatio))
                throw new InvalidDataException($"Zip entry '{entry.FullName}' exceeds maximum compression ratio.");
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
        if (target == null)
            return null;

        var prefix = ModLoaderService.GetNeoForgeVersionPrefix(target.Value);
        var matching = versions.Where(v => v.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matching.Count == 0)
            return null;

        matching.Sort((a, b) => ModLoaderService.CompareBuildTokens(b, a));
        return matching[0];
    }

    private static string[] FabricProfileUrls(string gameVersion, string loaderVer) =>
        [
            $"https://meta.fabricmc.net/v2/versions/loader/{gameVersion}/{loaderVer}/profile/json"
        ];

    private static Task<string?> FetchFabricLoaderListAsync(string gameVersion, CancellationToken cancellationToken = default) =>
        WebFallback.GetStringFirstAsync(
            [
                $"https://meta.fabricmc.net/v2/versions/loader/{gameVersion}",
                $"https://bmclapi2.bangbang93.com/fabric-meta/v2/versions/loader/{gameVersion}"
            ],
            cancellationToken);

    private static string[] QuiltProfileUrls(string gameVersion, string loaderVer) =>
        [
            $"https://meta.quiltmc.org/v3/versions/loader/{gameVersion}/{loaderVer}/profile/json",
            $"https://meta.quiltmc.org/v2/versions/loader/{gameVersion}/{loaderVer}/profile/json"
        ];

    private static Task<string?> FetchQuiltLoaderListAsync(string gameVersion, CancellationToken cancellationToken = default) =>
        WebFallback.GetStringFirstAsync(
            [
                $"https://meta.quiltmc.org/v3/versions/loader/{gameVersion}",
                $"https://meta.quiltmc.org/v2/versions/loader/{gameVersion}",
                $"https://bmclapi2.bangbang93.com/quilt-meta/v3/versions/loader/{gameVersion}"
            ],
            cancellationToken);
}

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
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
    public static async Task<string> InstallForgeAsync(
        InstanceModel instance,
        string zenithRoot,
        string javaExe,
        Action<string>? log,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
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

        var forgeFullVer = $"{instance.Version}-{forgeVer}";
        var targetVersion = $"{instance.Version}-forge-{forgeVer}";

        var targetJson = Path.Combine(zenithRoot, "versions", targetVersion, $"{targetVersion}.json");
        if (!File.Exists(targetJson))
        {
            var profilesJsonPath = Path.Combine(zenithRoot, "launcher_profiles.json");
            if (!File.Exists(profilesJsonPath)) File.WriteAllText(profilesJsonPath, "{\n  \"profiles\": {}\n}");

            log?.Invoke($"Downloading Forge installer {forgeVer}...");
            var tempInstaller = Path.Combine(Path.GetTempPath(), $"forge-{forgeFullVer}-installer.jar");
            try
            {
                await ResilientDownloadService.DownloadFileAsync(new[]
                {
                    $"https://maven.minecraftforge.net/net/minecraftforge/forge/{forgeFullVer}/forge-{forgeFullVer}-installer.jar",
                    $"https://files.minecraftforge.net/maven/net/minecraftforge/forge/{forgeFullVer}/forge-{forgeFullVer}-installer.jar",
                    $"https://bmclapi2.bangbang93.com/maven/net/minecraftforge/forge/{forgeFullVer}/forge-{forgeFullVer}-installer.jar",
                    $"https://mirror.sjtu.edu.cn/bmclapi/net/minecraftforge/forge/{forgeFullVer}/forge-{forgeFullVer}-installer.jar"
                }, tempInstaller, ct: cancellationToken).ConfigureAwait(false);

                log?.Invoke("Installing Forge...");
                await JavaRuntimeService.RunJavaInstallerAsync(javaExe, $"-jar \"{tempInstaller}\" --installClient \"{zenithRoot}\"", log, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                try { if (File.Exists(tempInstaller)) File.Delete(tempInstaller); } catch { }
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
        log?.Invoke("Checking NeoForge version info...");

        string matchedVer;
        if (!string.IsNullOrEmpty(instance.LoaderVersion) && instance.LoaderVersion != "Latest (Auto)")
        {
            matchedVer = instance.LoaderVersion;
        }
        else
        {
            var neoRes = await WebFallback.GetStringFirstAsync(
                "https://maven.neoforged.net/api/maven/versions/releases/net/neoforged/neoforge",
                "https://maven.neoforged.net/api/maven/versions/net/neoforged/neoforge").WaitAsync(cancellationToken).ConfigureAwait(false)
              ?? throw new Exception("Failed to fetch NeoForge versions (all mirrors failed).");

            matchedVer = ResolveNeoForgeBuildFromList(neoRes, instance.Version)
                         ?? throw new Exception("No matching NeoForge version for " + instance.Version);
        }

        var targetVersion = $"neoforge-{matchedVer}";
        var targetJson = Path.Combine(zenithRoot, "versions", targetVersion, $"{targetVersion}.json");
        if (!File.Exists(targetJson))
        {
            var profilesJsonPath = Path.Combine(zenithRoot, "launcher_profiles.json");
            if (!File.Exists(profilesJsonPath)) File.WriteAllText(profilesJsonPath, "{\n  \"profiles\": {}\n}");

            log?.Invoke($"Downloading NeoForge installer {matchedVer}...");
            var tempInstaller = Path.Combine(Path.GetTempPath(), $"neoforge-{matchedVer}-installer.jar");
            try
            {
                await ResilientDownloadService.DownloadFileAsync(new[]
                {
                    $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{matchedVer}/neoforge-{matchedVer}-installer.jar",
                    $"https://bmclapi2.bangbang93.com/maven/net/neoforged/neoforge/{matchedVer}/neoforge-{matchedVer}-installer.jar",
                    $"https://mirror.sjtu.edu.cn/bmclapi/net/neoforged/neoforge/{matchedVer}/neoforge-{matchedVer}-installer.jar",
                    $"https://web.archive.org/web/2id_/https://maven.neoforged.net/releases/net/neoforged/neoforge/{matchedVer}/neoforge-{matchedVer}-installer.jar"
                }, tempInstaller, ct: cancellationToken).ConfigureAwait(false);

                log?.Invoke("Running NeoForge Installer...");
                await JavaRuntimeService.RunJavaInstallerAsync(javaExe, $"-jar \"{tempInstaller}\" --installClient \"{zenithRoot}\"", log, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                try { if (File.Exists(tempInstaller)) File.Delete(tempInstaller); } catch { }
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

        var ofEdition = $"{instance.Version}_{type}_{patch}";
        var targetVersion = $"{instance.Version}-OptiFine_{type}_{patch}";

        var verDir = Path.Combine(zenithRoot, "versions", targetVersion);
        Directory.CreateDirectory(verDir);
        var targetJson = Path.Combine(verDir, $"{targetVersion}.json");

        if (!File.Exists(targetJson))
        {
            log?.Invoke($"Downloading OptiFine {type} {patch}...");
            var ofUrl = $"https://bmclapi2.bangbang93.com/optifine/{instance.Version}/{type}/{patch}";
            var tempInstaller = Path.Combine(Path.GetTempPath(), $"OptiFine_{ofEdition}.jar");
            try
            {
                await ResilientDownloadService.DownloadFileAsync(new[]
                {
                    ofUrl,
                    $"https://bmclapi.bangbang93.com/optifine/{instance.Version}/{type}/{patch}"
                }, tempInstaller, ct: cancellationToken).ConfigureAwait(false);

                var vanillaJar = Path.Combine(zenithRoot, "versions", instance.Version, $"{instance.Version}.jar");
                if (!File.Exists(vanillaJar))
                {
                    var launcher = new MinecraftLauncher(new MinecraftPath(zenithRoot) { BasePath = zenithRoot });
                    await LaunchService.WithManifestRetryAsync(() => launcher.InstallAsync(instance.Version, cancellationToken).AsTask(), cancellationToken).ConfigureAwait(false);
                }

                var mavenLibDir = Path.Combine(zenithRoot, "libraries");
                var ofLibDir = Path.Combine(mavenLibDir, "optifine", "OptiFine", ofEdition);
                Directory.CreateDirectory(ofLibDir);
                var destOptifineJar = Path.Combine(ofLibDir, $"OptiFine-{ofEdition}.jar");

                log?.Invoke("Patching Minecraft with OptiFine (headless)...");
                await JavaRuntimeService.RunJavaInstallerAsync(javaExe, $"-cp \"{tempInstaller}\" optifine.Patcher \"{vanillaJar}\" \"{tempInstaller}\" \"{destOptifineJar}\"", log, cancellationToken: cancellationToken).ConfigureAwait(false);

                string wrapperVersion = "2.3";
                string? versionJson = null;

                using (var archive = ZipFile.OpenRead(tempInstaller))
                {
                    foreach (var entry in archive.Entries)
                    {
                        if (entry.Name.StartsWith("launchwrapper-of-") && entry.Name.EndsWith(".jar"))
                        {
                            wrapperVersion = entry.Name.Replace("launchwrapper-of-", "").Replace(".jar", "");
                            var wrapperDir = Path.Combine(mavenLibDir, "optifine", "launchwrapper-of", wrapperVersion);
                            Directory.CreateDirectory(wrapperDir);
                            var wrapperPath = Path.Combine(wrapperDir, entry.Name);
                            if (!File.Exists(wrapperPath))
                                entry.ExtractToFile(wrapperPath, true);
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
                    versionJson = @"{
  ""id"": """ + targetVersion + @""",
  ""inheritsFrom"": """ + instance.Version + @""",
  ""type"": ""release"",
  ""mainClass"": ""net.minecraft.launchwrapper.Launch"",
  ""arguments"": {
    ""game"": [ ""--tweakClass"", ""optifine.OptiFineTweaker"" ]
  },
  ""libraries"": [
    { ""name"": ""optifine:OptiFine:" + ofEdition + @""" },
    { ""name"": ""optifine:launchwrapper-of:" + wrapperVersion + @""" }
  ]
}";
                }

                await File.WriteAllTextAsync(targetJson, versionJson, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                try { if (File.Exists(tempInstaller)) File.Delete(tempInstaller); } catch { }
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
        var verDir = Path.Combine(zenithRoot, "versions", targetVersion);
        Directory.CreateDirectory(verDir);
        await File.WriteAllTextAsync(Path.Combine(verDir, $"{targetVersion}.json"), profileJson, cancellationToken).ConfigureAwait(false);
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

    private static string? ResolveNeoForgeBuildFromList(string text, string gameVersion)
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

        if (gameVersion.Equals("1.20.1", StringComparison.OrdinalIgnoreCase))
            return "20.1.63";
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

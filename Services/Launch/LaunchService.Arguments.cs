using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CmlLib.Core.Auth;
using CmlLib.Core.ProcessBuilder;
using CmlLib.Core.Version;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services;

public partial class LaunchService
{
    // Safe JVM args for modern Java (17/21) — no deprecated/removed flags
    private static readonly string[] ModernSafeJvmArgs =
    [
        "-XX:+UseG1GC",
        "-XX:MaxGCPauseMillis=50",
        "-Dlog4j2.formatMsgNoLookups=true",
    ];

    // Safe JVM args for legacy Java (8/11) — standard flags, compatible with Java 8
    private static readonly string[] LegacySafeJvmArgs =
    [
        "-XX:+UseG1GC",
        "-Dlog4j2.formatMsgNoLookups=true",
        "-Dsun.java2d.noddraw=true",
        "-Dsun.java2d.d3d=false",
    ];

    private static string[] GetSafeJvmFlags(int javaMajor) =>
        javaMajor <= 11 ? LegacySafeJvmArgs : ModernSafeJvmArgs;

    private static MArgument[] GetSafeJvmArgs(int javaMajor) =>
        GetSafeJvmFlags(javaMajor).Select(flag => new MArgument(flag)).ToArray();

    // The editor reads the same defaults that are appended to the launch command.
    public static string GetDefaultJvmArguments(int javaMajor) =>
        string.Join(" ", GetSafeJvmFlags(javaMajor));

    internal static IEnumerable<MArgument> SanitizeJvmArgs(IEnumerable<MArgument> args, int javaMajor)
    {
        var obsoleteOnModern = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "-XX:+UseConcMarkSweepGC",
            "-XX:+CMSIncrementalMode",
            "-XX:+CMSClassUnloadingEnabled",
            "-XX:+CMSPermGenSweepingEnabled",
            "-XX:+UseParNewGC",
            "-Xincgc",
            "-XX:+AggressiveOpts",
        };

        var modernOnlyPrefixes = new[]
        {
            "--add-opens",
            "--add-exports",
            "--add-modules",
            "--add-reads",
            "--patch-module",
            "--enable-preview",
            "-XX:+UseZGC",
            "-XX:+UseShenandoahGC",
        };

        var seenFlags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var arg in args)
        {
            if (arg.Values == null || arg.Values.Count == 0) continue;

            // Only unconditional args participate in deduplication so OS/feature-gated args cannot shadow unconditional ones.
            bool allowDedup = arg.Rules == null || arg.Rules.Count == 0;
            var values = arg.Values as IReadOnlyList<string> ?? arg.Values.ToList();

            if (values.Count == 1)
            {
                var val = values[0]?.Trim() ?? "";
                if (string.IsNullOrEmpty(val) || ShouldDropJvmFlag(val, javaMajor, obsoleteOnModern, modernOnlyPrefixes, allowDedup ? seenFlags : null))
                    continue;

                yield return arg;
                continue;
            }

            var kept = new List<string>(values.Count);
            bool modified = false;
            for (int i = 0; i < values.Count; i++)
            {
                var val = values[i]?.Trim() ?? "";
                if (string.IsNullOrEmpty(val))
                {
                    modified = true;
                    continue;
                }

                if (ShouldDropJvmFlag(val, javaMajor, obsoleteOnModern, modernOnlyPrefixes, allowDedup ? seenFlags : null))
                {
                    modified = true;
                    if ((val.StartsWith("--add-", StringComparison.OrdinalIgnoreCase) ||
                         val.Equals("--patch-module", StringComparison.OrdinalIgnoreCase)) &&
                        !val.Contains('=') &&
                        i + 1 < values.Count &&
                        !values[i + 1].TrimStart().StartsWith('-'))
                    {
                        i++;
                    }
                    continue;
                }

                kept.Add(values[i]);
            }

            if (kept.Count == 0) continue;

            if (!modified)
            {
                yield return arg;
                continue;
            }

            var rebuilt = new MArgument(kept);
            if (arg.Rules is { Count: > 0 } rules)
                rebuilt.Rules = rules;
            yield return rebuilt;
        }
    }

    private static bool ShouldDropJvmFlag(
        string val,
        int javaMajor,
        HashSet<string> obsoleteOnModern,
        string[] modernOnlyPrefixes,
        HashSet<string>? seenFlags)
    {
        if (javaMajor >= 14)
        {
            if (obsoleteOnModern.Any(o => val.StartsWith(o, StringComparison.OrdinalIgnoreCase)) ||
                val.StartsWith("-XX:PermSize=", StringComparison.OrdinalIgnoreCase) ||
                val.StartsWith("-XX:MaxPermSize=", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        else if (javaMajor <= 11)
        {
            if (modernOnlyPrefixes.Any(p => val.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        if (seenFlags != null && (val.StartsWith("-XX:", StringComparison.Ordinal) || val.StartsWith("-D", StringComparison.Ordinal)))
        {
            if (!seenFlags.Add(val))
                return true;
        }

        return false;
    }

    private static int ResolveDefaultRamMb(LauncherConfigData? config, string version)
    {
        if (config?.RamMb > 0) return config.RamMb;
        return version.StartsWith("1.7") || version.StartsWith("1.8") ? 2048 : 4096;
    }

    internal static MSession CreateSession(AccountModel account)
    {
        if (account.Type == AccountType.Offline)
        {
            var offline = MSession.CreateOfflineSession(account.Username);
            // CmlLib generates a random UUIDv4; Minecraft offline mode uses deterministic UUIDv3(OfflinePlayer:<name>).
            offline.UUID = AccountService.CreateOfflineUuid(account.Username);
            return offline;
        }

        return new MSession
        {
            Username = account.Username,
            UUID = account.Uuid,
            AccessToken = account.AccessToken,
            UserType = account.Type == AccountType.Microsoft ? "msa" : "mojang"
        };
    }

    private static int ResolveRequiredJavaMajor(InstanceModel instance, IVersion version)
    {
        var requiredJava = JavaVersionHelper.InferRequiredJavaMajor(instance.Version);
        if (version.JavaVersion != null)
        {
            var jv = version.JavaVersion.MajorVersion;
            if (!string.IsNullOrEmpty(jv) && int.TryParse(jv, out var parsed))
                requiredJava = parsed;
        }
        return requiredJava;
    }

    private static List<MArgument> BuildConfiguredJvmArgs(
        InstanceModel instance,
        AccountModel account,
        LauncherConfigData? config,
        IReadOnlyList<string>? extraJvmArgs)
    {
        var jvmArgs = new List<MArgument>();

        if (account.Type == AccountType.Offline && instance.Version.StartsWith("1.16"))
        {
            jvmArgs.Add(new MArgument("-Dminecraft.api.session.host=http://localhost"));
            jvmArgs.Add(new MArgument("-Dminecraft.api.secure=false"));
        }

        if (account.Type == AccountType.Offline)
        {
            jvmArgs.Add(new MArgument("-Dminecraft.launcher.brand=vanilla"));
            jvmArgs.Add(new MArgument("-Dminecraft.launcher.version=2.0"));
        }

        var minRam = instance.MinRamMb is > 0 ? instance.MinRamMb.Value : (config?.MinRamMb > 0 ? config.MinRamMb : 512);
        var maxRam = instance.RamMb ?? ResolveDefaultRamMb(config, instance.Version);
        if (maxRam > 0 && minRam > maxRam)
            minRam = maxRam;
        if (minRam > 0)
        {
            jvmArgs.Add(new MArgument($"-Xms{minRam}m"));
        }

        if (!string.IsNullOrWhiteSpace(instance.JvmArgs))
        {
            var args = JvmArgsValidator.SplitArgs(instance.JvmArgs)
                .Select(a => new MArgument(JvmArgsValidator.PrepareTokenForCmlLib(a)))
                .ToArray();
            jvmArgs.AddRange(args);
        }
        else if (config != null && !string.IsNullOrWhiteSpace(config.JvmArgs))
        {
            var args = JvmArgsValidator.SplitArgs(config.JvmArgs)
                .Select(a => new MArgument(JvmArgsValidator.PrepareTokenForCmlLib(a)))
                .ToArray();
            jvmArgs.AddRange(args);
        }

        if (extraJvmArgs is { Count: > 0 })
        {
            foreach (var pluginArg in extraJvmArgs)
            {
                if (!string.IsNullOrWhiteSpace(pluginArg))
                    jvmArgs.Add(new MArgument(JvmArgsValidator.PrepareTokenForCmlLib(pluginArg.Trim())));
            }
        }

        if (instance.LoaderType.Equals("Forge", StringComparison.OrdinalIgnoreCase) ||
            instance.LoaderType.Equals("NeoForge", StringComparison.OrdinalIgnoreCase))
        {
            var versionParts = instance.Version.Split('.');
            if (versionParts.Length >= 2)
            {
                if (int.TryParse(versionParts[0], out var major) && int.TryParse(versionParts[1], out var minor) && (major > 1 || (major == 1 && minor >= 18)))
                {
                    jvmArgs.Add(new MArgument("--add-opens=java.base/java.lang.invoke=ALL-UNNAMED"));
                    jvmArgs.Add(new MArgument("--add-opens=java.base/java.lang.reflect=ALL-UNNAMED"));
                    jvmArgs.Add(new MArgument("--add-opens=java.base/java.io=ALL-UNNAMED"));
                    jvmArgs.Add(new MArgument("--add-opens=java.base/java.util=ALL-UNNAMED"));
                }
            }
        }

        return jvmArgs;
    }

    private void ApplyJava4ShellMitigationIfNeeded(string javaPath, List<MArgument> jvmArgs)
    {
        if (JavaVersionHelper.IsVulnerableToJava4Shell(javaPath, out _, out var currVer, out var minSafeVer))
        {
            EmitLauncherLine($"[SECURITY WARN] Java runtime ({currVer}) is vulnerable to CVE-2026-114938 (Java4Shell). Minimum safe version: {minSafeVer}.");
            if (Environment.Is64BitOperatingSystem)
            {
                EmitLauncherLine("[SECURITY] Applying HotSpot Base64 intrinsics mitigation: -XX:-UseBASE64Intrinsics");
                jvmArgs.Add(new MArgument("-XX:-UseBASE64Intrinsics"));
            }
        }
    }

    private static bool IsExplicitGcSelector(string value)
    {
        var trimmed = value.Trim();
        return trimmed.StartsWith("-XX:+Use", StringComparison.OrdinalIgnoreCase) &&
               trimmed.EndsWith("GC", StringComparison.OrdinalIgnoreCase);
    }

    private static MArgument[] BuildFinalJvmArgumentOverrides(
        IVersion version,
        List<MArgument> jvmArgs,
        MArgument[] safeArgs,
        int targetJavaMajor)
    {
        var versionJvmArgs = version.ConcatInheritedJvmArguments()
            .Where(a => a.Values == null || a.Values.All(v => !v.Contains("sun-misc-unsafe-memory-access")))
            .ToList();

        var sanitizedBase = SanitizeJvmArgs(versionJvmArgs.Concat(jvmArgs), targetJavaMajor).ToList();
        bool hasExplicitGc = sanitizedBase
            .SelectMany(a => a.Values ?? Array.Empty<string>())
            .Any(v => v != null && IsExplicitGcSelector(v));

        var effectiveSafeArgs = hasExplicitGc
            ? safeArgs.Where(a => a.Values == null || a.Values.All(v =>
                !string.Equals(v, "-XX:+UseG1GC", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(v, "-XX:MaxGCPauseMillis=50", StringComparison.OrdinalIgnoreCase)))
            : safeArgs;

        return SanitizeJvmArgs(sanitizedBase.Concat(effectiveSafeArgs), targetJavaMajor).ToArray();
    }

    private static readonly HashSet<string> SensitiveEnvVars = new(StringComparer.OrdinalIgnoreCase)
    {
        "JAVA_TOOL_OPTIONS",
        "_JAVA_OPTIONS",
        "JDK_JAVA_OPTIONS",
        "OPENJ9_JAVA_OPTIONS",
        "IBM_JAVA_OPTIONS",
        "LD_PRELOAD",
        "LD_AUDIT",
        "LD_LIBRARY_PATH",
        "DYLD_INSERT_LIBRARIES",
        "DYLD_LIBRARY_PATH",
        "PATH",
        "PATHEXT",
        "PATH_EXT",
        "COMSPEC",
        "WINDIR",
        "SYSTEMROOT",
        "APPDATA",
        "LOCALAPPDATA",
        "USERPROFILE",
        "HOME",
        "JAVA_HOME",
        "JRE_HOME",
        "JDK_HOME",
        "TEMP",
        "TMP",
        "TMPDIR",
        "COR_ENABLE_PROFILING",
        "COR_PROFILER",
        "CORECLR_ENABLE_PROFILING",
        "CORECLR_PROFILER",
        "DOTNET_STARTUP_HOOKS",
        "CLASSPATH",
        "HTTP_PROXY",
        "HTTPS_PROXY",
        "ALL_PROXY",
        "NO_PROXY"
    };

    private static void ApplyPluginOverrides(
        Process process,
        string? extraGameArgs,
        IReadOnlyDictionary<string, string>? envVars)
    {
        if (!string.IsNullOrWhiteSpace(extraGameArgs))
        {
            if (extraGameArgs.IndexOfAny(['\r', '\n', '\0']) >= 0)
                throw new InvalidDataException("Extra game arguments contain disallowed control characters.");
            process.StartInfo.Arguments = string.IsNullOrWhiteSpace(process.StartInfo.Arguments)
                ? extraGameArgs
                : $"{process.StartInfo.Arguments} {extraGameArgs}";
        }

        if (envVars is { Count: > 0 })
        {
            foreach (var (envKey, envVal) in envVars)
            {
                var key = envKey?.Trim();
                if (string.IsNullOrWhiteSpace(key) || key.Contains('=') || key.Any(c => c < 0x20 || c == 0x7F))
                    continue;
                if (SensitiveEnvVars.Contains(key))
                {
                    LauncherLog.Warn($"Blocked sensitive environment variable override '{key}'.");
                    continue;
                }
                if (envVal != null && envVal.Contains('\0'))
                    continue;
                process.StartInfo.Environment[key] = envVal ?? string.Empty;
            }
        }
    }

    internal const int MinRecommendedAuthlibBuildNumber = 56;
    private static readonly TimeSpan AuthlibUpdateCheckInterval = TimeSpan.FromDays(7);
    private static readonly TimeSpan AuthlibUpdateTimeout = TimeSpan.FromSeconds(10);

    private static readonly HashSet<string> TrustedAuthlibHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "authlib-injector.yushi.moe",
        "bmclapi2.bangbang93.com"
    };

    internal static int? TryReadAuthlibBuildNumber(string jarPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(jarPath);
            var manifest = zip.GetEntry("META-INF/MANIFEST.MF");
            if (manifest == null)
                return null;
            using var reader = new StreamReader(manifest.Open());
            while (reader.ReadLine() is { } line)
            {
                if (!line.StartsWith("Build-Number:", StringComparison.OrdinalIgnoreCase))
                    continue;
                var raw = line["Build-Number:".Length..].Trim();
                return int.TryParse(raw, out var build) && build > 0 ? build : null;
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static bool ShouldCheckAuthlibUpdate(int? installedBuild, DateTime lastWriteUtc, DateTime utcNow) =>
        installedBuild is null ||
        installedBuild < MinRecommendedAuthlibBuildNumber ||
        utcNow - lastWriteUtc > AuthlibUpdateCheckInterval;

    private static async Task PrepareElyByAuthlibAsync(string zenithRoot, List<MArgument> jvmArgs, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var authlibPath = Path.GetFullPath(Path.Combine(zenithRoot, "authlib-injector.jar"));
            if (authlibPath.Any(c => c < 0x20 || c == 0x7F))
                throw new InvalidDataException("authlib-injector.jar path contains disallowed control characters.");
            if (File.Exists(authlibPath) && File.GetAttributes(authlibPath).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("authlib-injector.jar cannot be a reparse point.");

            bool hasExisting = File.Exists(authlibPath) && new FileInfo(authlibPath).Length > 0;
            if (!hasExisting)
            {
                LauncherLog.Info("authlib-injector.jar missing or empty - downloading now...");
                await DownloadAuthlibInjectorAsync(authlibPath, existingBuild: null, allowExistingFallback: false, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var installedBuild = TryReadAuthlibBuildNumber(authlibPath);
                if (ShouldCheckAuthlibUpdate(installedBuild, File.GetLastWriteTimeUtc(authlibPath), DateTime.UtcNow))
                {
                    LauncherLog.Info($"authlib-injector.jar update check triggered (installed build={installedBuild?.ToString() ?? "unknown"}, min={MinRecommendedAuthlibBuildNumber}).");
                    using var updateCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    updateCts.CancelAfter(AuthlibUpdateTimeout);
                    try
                    {
                        await DownloadAuthlibInjectorAsync(authlibPath, installedBuild, allowExistingFallback: true, updateCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        LauncherLog.Warn($"authlib-injector.jar update check failed; continuing with existing jar: {ex.Message}");
                    }
                }
            }

            var authlibFile = new FileInfo(authlibPath);
            if (!authlibFile.Exists || authlibFile.Length <= 0 || authlibFile.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException(
                    $"authlib-injector.jar is not available at {authlibPath} " +
                    $"(exists={authlibFile.Exists}, size={authlibFile.Length}). Ely.by launch aborted.");

            LauncherLog.Info($"authlib-injector.jar verified: {authlibPath} ({authlibFile.Length} bytes) - starting game.");
            jvmArgs.Add(new MArgument($"-javaagent:{authlibPath}=https://authserver.ely.by/api/authlib-injector"));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            LauncherLog.Error("Ely.by launch preparation failed - aborting launch (see log above).");
            throw;
        }
    }

    internal static bool IsTrustedAuthlibDownloadUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            uri.IsUnc ||
            !string.IsNullOrEmpty(uri.UserInfo))
            return false;

        if (TrustedAuthlibHosts.Contains(uri.Host))
            return true;

        return string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) &&
               uri.AbsolutePath.StartsWith("/yushijinhun/authlib-injector/releases/download/", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool TryParseAuthlibMetadata(string json, out string downloadUrl, out string sha256Hex) =>
        TryParseAuthlibMetadata(json, out downloadUrl, out sha256Hex, out _);

    internal static bool TryParseAuthlibMetadata(string json, out string downloadUrl, out string sha256Hex, out int? buildNumber)
    {
        downloadUrl = string.Empty;
        sha256Hex = string.Empty;
        buildNumber = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string? dlUrl = null;
            if (root.TryGetProperty("download_url", out var du) && du.ValueKind == JsonValueKind.String)
                dlUrl = du.GetString();

            if (!IsTrustedAuthlibDownloadUrl(dlUrl) &&
                root.TryGetProperty("urls", out var urlsEl) && urlsEl.ValueKind == JsonValueKind.Array)
            {
                dlUrl = null;
                foreach (var u in urlsEl.EnumerateArray())
                {
                    var s = u.GetString();
                    if (IsTrustedAuthlibDownloadUrl(s))
                    {
                        dlUrl = s;
                        break;
                    }
                }
            }

            if (!IsTrustedAuthlibDownloadUrl(dlUrl))
                return false;

            if (!root.TryGetProperty("checksums", out var checksums) ||
                checksums.ValueKind != JsonValueKind.Object ||
                !checksums.TryGetProperty("sha256", out var shaEl) ||
                shaEl.ValueKind != JsonValueKind.String)
                return false;

            var sha = shaEl.GetString()?.Trim() ?? string.Empty;
            if (sha.Length != 64 || sha.Any(c => !Uri.IsHexDigit(c)))
                return false;

            if (root.TryGetProperty("build_number", out var bnEl) && bnEl.TryGetInt32(out var bn) && bn > 0)
                buildNumber = bn;

            downloadUrl = dlUrl!.Trim();
            sha256Hex = sha;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task DownloadAuthlibInjectorAsync(
        string destPath,
        int? existingBuild,
        bool allowExistingFallback,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var metaUrls = new[]
        {
            "https://authlib-injector.yushi.moe/artifact/latest.json",
            "https://bmclapi2.bangbang93.com/mirrors/authlib-injector/artifact/latest.json"
        };

        foreach (var metaUrl in metaUrls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                LauncherLog.Info($"Fetching authlib-injector metadata: {metaUrl}");
                var json = await GetStringSafeAsync(metaUrl, cancellationToken).ConfigureAwait(false);

                if (!TryParseAuthlibMetadata(json, out var dlUrl, out var sha256Hex, out var remoteBuild))
                {
                    LauncherLog.Error($"authlib-injector metadata rejected from {metaUrl} (missing trusted HTTPS URL or valid SHA-256).");
                    continue;
                }

                if (existingBuild is > 0 && remoteBuild is > 0 && remoteBuild.Value <= existingBuild.Value)
                {
                    TryTouchFileUtc(destPath);
                    LauncherLog.Info($"authlib-injector.jar is up to date (build {existingBuild.Value}).");
                    return;
                }

                if (await TryDownloadAuthlibJarAsync(
                        dlUrl, destPath, sha256Hex, existingBuild, allowExistingFallback, cancellationToken).ConfigureAwait(false))
                {
                    return;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LauncherLog.Error($"Metadata source failed ({metaUrl}): {ex.Message}");
            }
        }

        throw new InvalidOperationException(
            "All verified authlib-injector metadata sources failed; refusing to download an unverified jar.");
    }

    private static async Task<bool> TryDownloadAuthlibJarAsync(
        string url,
        string destPath,
        string sha256Hex,
        int? existingBuild,
        bool allowExistingFallback,
        CancellationToken cancellationToken = default)
    {
        if (!IsTrustedAuthlibDownloadUrl(url) || sha256Hex.Length != 64 || sha256Hex.Any(c => !Uri.IsHexDigit(c)))
            return false;

        var stagedPath = $"{destPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            LauncherLog.Info($"Downloading {url} ...");
            await ResilientDownloadService.DownloadFileAsync(
                new[] { url },
                stagedPath,
                sha256Hex: sha256Hex,
                ct: cancellationToken,
                maxRounds: allowExistingFallback ? 1 : 3).ConfigureAwait(false);

            var fi = new FileInfo(stagedPath);
            if (!fi.Exists || fi.Length < 51200)
            {
                LauncherLog.Error($"Rejected {url}: got {(fi.Exists ? fi.Length : 0)} bytes (too small for the jar).");
                return false;
            }

            var stagedBuild = TryReadAuthlibBuildNumber(stagedPath);
            if (existingBuild is > 0 && stagedBuild is > 0 && stagedBuild.Value <= existingBuild.Value)
            {
                TryTouchFileUtc(destPath);
                LauncherLog.Info($"Downloaded authlib-injector.jar build {stagedBuild.Value} is not newer than installed build {existingBuild.Value}.");
                return true;
            }

            try
            {
                File.Move(stagedPath, destPath, overwrite: true);
                TryTouchFileUtc(destPath);
                LauncherLog.Info($"authlib-injector.jar saved and SHA-256 verified ({fi.Length} bytes, build={stagedBuild?.ToString() ?? "unknown"}).");
                return true;
            }
            catch (Exception ex) when (allowExistingFallback && ex is IOException or UnauthorizedAccessException)
            {
                // Another running Minecraft process may hold authlib-injector.jar open on Windows.
                LauncherLog.Warn($"Could not replace in-use authlib-injector.jar; keeping existing jar: {ex.Message}");
                return true;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Download failed ({url}): {ex.Message}");
            return false;
        }
        finally
        {
            foreach (var artifact in new[] { stagedPath, stagedPath + ".part", stagedPath + ".part.validator" })
            {
                try { if (File.Exists(artifact)) File.Delete(artifact); }
                catch { }
            }
        }
    }

    private static void TryTouchFileUtc(string path)
    {
        try
        {
            if (File.Exists(path))
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch { }
    }
}

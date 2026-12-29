using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using CmlLib.Core.Rules;
using CmlLib.Core.Version;

namespace ZenithLauncher.Services.Launch;

/// <summary>
/// Extracts required Windows x64 native libraries (.dll) into the per-instance natives directory,
/// purges stale natives when the target version changes, and removes incompatible LWJGL 3 binaries
/// for legacy (Java 8 / LWJGL 2) Minecraft versions.
/// </summary>
internal static class NativesExtractor
{
    internal const string VersionMarkerFile = ".zenith_natives_version";
    private const long MaxSingleNativeBytes = 64L * 1024 * 1024;
    private const long MaxTotalNativesBytes = 256L * 1024 * 1024;
    private const long RatioCheckThresholdBytes = 1024L * 1024;
    private const double MaxCompressionRatio = 200.0;

    private static readonly Regex UnsupportedArchRegex = new(
        @"(?:^|[-_./\\])(?:arm64|aarch64|i[3-6]86|win32|32|x86(?![_-]64))(?=$|[-_./\\])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static bool IsWindowsX64NativeToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var lower = value.ToLowerInvariant();
        if (!lower.Contains("windows", StringComparison.Ordinal))
            return false;

        if (UnsupportedArchRegex.IsMatch(lower))
            return false;

        return true;
    }

    public static bool EnsureNativesExtracted(
        IVersion version,
        string zenithRoot,
        string nativesDir,
        string targetVersion,
        string gameVersion,
        Action<string>? log = null)
    {
        try
        {
            Directory.CreateDirectory(nativesDir);
            var markerPath = Path.Combine(nativesDir, VersionMarkerFile);
            var librariesDir = Path.Combine(zenithRoot, "libraries");
            var librariesRootWithSep = Path.TrimEndingDirectorySeparator(Path.GetFullPath(librariesDir)) + Path.DirectorySeparatorChar;
            bool extractionFailed = false;
            long totalExtractedBytes = 0;

            // Wipe stale DLLs whenever the instance switches to a different version ID (e.g. LWJGL version bump).
            var previousVersion = ReadMarker(markerPath);
            if (!string.Equals(previousVersion, targetVersion, StringComparison.Ordinal))
            {
                if (!CleanExistingDlls(nativesDir))
                    extractionFailed = true;
            }

            // 1. Copy from existing versions/.../natives directories if available
            var candidateNativeDirs = new[]
            {
                Path.Combine(zenithRoot, "versions", targetVersion, "natives"),
                Path.Combine(zenithRoot, "versions", gameVersion, "natives")
            };

            foreach (var candidateDir in candidateNativeDirs)
            {
                if (!Directory.Exists(candidateDir))
                    continue;

                foreach (var dll in Directory.EnumerateFiles(candidateDir, "*.dll"))
                {
                    if ((File.GetAttributes(dll) & FileAttributes.ReparsePoint) != 0)
                        continue;

                    var fileName = Path.GetFileName(dll);
                    var dest = Path.Combine(nativesDir, fileName);
                    if (!File.Exists(dest) || new FileInfo(dest).Length == 0)
                    {
                        try { File.Copy(dll, dest, overwrite: true); }
                        catch (Exception ex)
                        {
                            extractionFailed = true;
                            LauncherLog.Error($"Failed to copy native library {dll}", ex);
                        }
                    }
                }
            }

            // 2. Extract from inherited version libraries matching current Windows x64 rules
            var rulesEvaluator = new RulesEvaluator();
            var currentOs = LauncherOSRule.Current;
            var rulesContext = new RulesEvaluatorContext(currentOs);
            var inheritedLibraries = version.ConcatInheritedCollection(static v => v.Libraries)
                .Where(static lib => lib != null)
                .ToList();

            foreach (var lib in inheritedLibraries)
            {
                if (lib.Rules is { Count: > 0 } && !rulesEvaluator.Match(lib.Rules, rulesContext))
                    continue;

                if (lib.Classifiers != null)
                {
                    foreach (var kv in lib.Classifiers)
                    {
                        var key = kv.Key ?? "";
                        var path = kv.Value?.Path;
                        if (string.IsNullOrEmpty(path)) continue;

                        var matchesClassifier = IsWindowsX64NativeToken(key) &&
                                                !UnsupportedArchRegex.IsMatch(path);
                        var matchesPath = (path.Contains("natives-windows", StringComparison.OrdinalIgnoreCase) ||
                                           path.Contains("natives_windows", StringComparison.OrdinalIgnoreCase)) &&
                                          IsWindowsX64NativeToken(path);

                        if (matchesClassifier || matchesPath)
                        {
                            if (TryResolveLibraryPath(librariesRootWithSep, path, out var jarPath) &&
                                !ExtractDllsFromJar(jarPath, nativesDir, ref totalExtractedBytes))
                            {
                                extractionFailed = true;
                            }
                        }
                    }
                }

                var nativeMeta = lib.GetNativeLibrary(currentOs);
                if (!string.IsNullOrEmpty(nativeMeta?.Path))
                {
                    var nativePath = nativeMeta.Path;
                    var classifierId = lib.GetClassifierId(currentOs);
                    if ((IsWindowsX64NativeToken(classifierId) || IsWindowsX64NativeToken(nativePath)) &&
                        !UnsupportedArchRegex.IsMatch(nativePath) &&
                        TryResolveLibraryPath(librariesRootWithSep, nativePath, out var nativeJarPath) &&
                        !ExtractDllsFromJar(nativeJarPath, nativesDir, ref totalExtractedBytes))
                    {
                        extractionFailed = true;
                    }
                }

                if (lib.Artifact?.Path != null)
                {
                    var path = lib.Artifact.Path;
                    if ((path.Contains("natives-windows", StringComparison.OrdinalIgnoreCase) ||
                         path.Contains("natives_windows", StringComparison.OrdinalIgnoreCase)) &&
                        IsWindowsX64NativeToken(path) &&
                        TryResolveLibraryPath(librariesRootWithSep, path, out var jarPath) &&
                        !ExtractDllsFromJar(jarPath, nativesDir, ref totalExtractedBytes))
                    {
                        extractionFailed = true;
                    }
                }
            }

            // Minecraft 1.13-1.16.5 run on Java 8 with LWJGL 3, so decide by library family rather than Java major.
            var isLegacyLwjgl2 = IsLegacyLwjgl2(inheritedLibraries, gameVersion);

            // 3. Only if the version metadata had no libraries at all, avoid scanning unrelated versions globally.
            var hasLwjgl = File.Exists(Path.Combine(nativesDir, "lwjgl64.dll")) || File.Exists(Path.Combine(nativesDir, "lwjgl.dll"));
            if (!hasLwjgl && inheritedLibraries.Count == 0 && Directory.Exists(librariesDir))
            {
                var pattern = isLegacyLwjgl2 ? "*lwjgl-platform*natives-windows*.jar" : "*natives-windows*.jar";
                foreach (var jar in Directory.EnumerateFiles(librariesDir, pattern, SearchOption.AllDirectories))
                {
                    if (!IsWindowsX64NativeToken(jar))
                        continue;
                    if (!ExtractDllsFromJar(jar, nativesDir, ref totalExtractedBytes))
                        extractionFailed = true;
                }
            }

            // 4. For legacy Minecraft (LWJGL 2), purge modern LWJGL 3 binaries that cause white screen display failures
            if (isLegacyLwjgl2)
            {
                var modernDlls = new[]
                {
                    "glfw.dll", "glfw32.dll", "jemalloc.dll", "jemalloc32.dll",
                    "lwjgl_opengl.dll", "lwjgl_stb.dll", "lwjgl_tinyfd.dll"
                };
                foreach (var mDll in modernDlls)
                {
                    var path = Path.Combine(nativesDir, mDll);
                    if (File.Exists(path))
                    {
                        try { File.Delete(path); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            LauncherLog.Warn($"Failed to remove incompatible legacy native '{path}': {ex.Message}");
                        }
                    }
                }

                // If 64-bit lwjgl64.dll exists, check if lwjgl.dll is actually a modern 64-bit LWJGL 3 dll (> 350KB)
                var lwjgl64Path = Path.Combine(nativesDir, "lwjgl64.dll");
                var lwjglPath = Path.Combine(nativesDir, "lwjgl.dll");
                if (File.Exists(lwjgl64Path) && File.Exists(lwjglPath))
                {
                    try
                    {
                        var fi = new FileInfo(lwjglPath);
                        if (fi.Length > 350_000)
                        {
                            File.Delete(lwjglPath);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        LauncherLog.Warn($"Failed to replace LWJGL 3 dll '{lwjglPath}': {ex.Message}");
                    }
                }
            }

            if (!extractionFailed)
            {
                WriteMarker(markerPath, targetVersion);
                log?.Invoke($"Natives verified in: {nativesDir}"); return true;
            }
            else
            {
                log?.Invoke($"[WARN] Natives extraction completed with errors in: {nativesDir}"); return false;
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"[WARN] EnsureNativesExtracted encountered an issue: {ex.Message}"); return false;
        }
    }

    internal static bool IsLegacyLwjgl2(
        System.Collections.Generic.IReadOnlyCollection<MLibrary> libraries,
        string? gameVersion)
    {
        bool hasLwjgl3 = false;
        bool hasLwjgl2 = false;

        foreach (var lib in libraries)
        {
            var name = lib.Name ?? string.Empty;
            if (name.StartsWith("org.lwjgl.lwjgl:", StringComparison.OrdinalIgnoreCase))
            {
                hasLwjgl2 = true;
            }
            else if (name.StartsWith("org.lwjgl:lwjgl-glfw:", StringComparison.OrdinalIgnoreCase) ||
                     name.StartsWith("org.lwjgl:lwjgl:3.", StringComparison.OrdinalIgnoreCase))
            {
                hasLwjgl3 = true;
            }
        }

        if (hasLwjgl3)
            return false;
        if (hasLwjgl2)
            return true;

        return IsPreLwjgl3GameVersion(gameVersion);
    }

    internal static bool IsPreLwjgl3GameVersion(string? gameVersion)
    {
        if (string.IsNullOrWhiteSpace(gameVersion))
            return false;

        var trimmed = gameVersion.Trim();
        var numeric = new string(trimmed.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).TrimEnd('.');
        var parts = numeric.Split('.');
        if (parts.Length >= 2 && int.TryParse(parts[0], out var major) && int.TryParse(parts[1], out var minor))
            return major == 1 && minor <= 12;

        return false;
    }

    private static bool TryResolveLibraryPath(string librariesRootWithSep, string relativePath, out string fullPath)
    {
        fullPath = string.Empty;
        try
        {
            var candidate = Path.GetFullPath(Path.Combine(librariesRootWithSep, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!candidate.StartsWith(librariesRootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                LauncherLog.Warn($"Rejected native library path escaping libraries root: '{relativePath}'");
                return false;
            }
            fullPath = candidate;
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string? ReadMarker(string markerPath)
    {
        try
        {
            if (!File.Exists(markerPath) || (File.GetAttributes(markerPath) & FileAttributes.ReparsePoint) != 0)
                return null;
            return File.ReadAllText(markerPath).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteMarker(string markerPath, string targetVersion)
    {
        try
        {
            File.WriteAllText(markerPath, targetVersion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LauncherLog.Warn($"Failed to update natives version marker '{markerPath}': {ex.Message}");
        }
    }

    private static bool CleanExistingDlls(string nativesDir)
    {
        bool allSucceeded = true;
        foreach (var file in Directory.EnumerateFiles(nativesDir, "*.dll", SearchOption.TopDirectoryOnly))
        {
            try
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    continue;
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                allSucceeded = false;
                LauncherLog.Warn($"Failed to delete stale native library '{file}': {ex.Message}");
            }
        }
        return allSucceeded;
    }

    private static bool MatchesEntry(string path, ZipArchiveEntry entry, byte[] buffer)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length != entry.Length) return false;
        uint crc = uint.MaxValue;
        int n;
        while ((n = stream.Read(buffer)) > 0)
            crc = ResilientDownloadService.UpdateCrc(crc, buffer.AsSpan(0, n));
        return ~crc == entry.Crc32;
    }

    private static bool ExtractDllsFromJar(string jarPath, string destDir, ref long totalExtractedBytes)
    {
        if (!File.Exists(jarPath)) return false;
        var destFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destDir)) + Path.DirectorySeparatorChar;
        var buffer = new byte[81920];
        bool ok = true;
        try
        {
            using var archive = ZipFile.OpenRead(jarPath);
            foreach (var entry in archive.Entries)
            {
                if (!entry.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                {
                    LauncherLog.Warn($"Rejected symlink entry '{entry.FullName}' in native jar '{jarPath}'.");
                    ok = false;
                    continue;
                }

                var fileName = Path.GetFileName(entry.FullName);
                if (string.IsNullOrWhiteSpace(fileName) ||
                    fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    fileName.Contains("..", StringComparison.Ordinal))
                {
                    continue;
                }

                var destFile = Path.GetFullPath(Path.Combine(destFull, fileName));
                if (!destFile.StartsWith(destFull, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (File.Exists(destFile) && (File.GetAttributes(destFile) & FileAttributes.ReparsePoint) != 0)
                    continue;

                if (File.Exists(destFile) && entry.Length > 0 && entry.Length <= MaxSingleNativeBytes && MatchesEntry(destFile, entry, buffer))
                    continue;

                if (entry.Length <= 0 || entry.Length > MaxSingleNativeBytes)
                {
                    LauncherLog.Warn($"Rejected oversized native entry '{entry.FullName}' ({entry.Length} bytes) in '{jarPath}'.");
                    ok = false;
                    continue;
                }

                if (entry.Length > RatioCheckThresholdBytes &&
                    (entry.CompressedLength <= 0 || (double)entry.Length / entry.CompressedLength > MaxCompressionRatio))
                {
                    LauncherLog.Warn($"Rejected high-ratio native entry '{entry.FullName}' in '{jarPath}'.");
                    ok = false;
                    continue;
                }

                var stage = Path.Combine(destFull, "." + Guid.NewGuid().ToString("N") + ".tmp");
                bool created = false;
                try
                {
                    using var input = entry.Open();
                    using var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length);
                    created = true;
                    uint crc = uint.MaxValue;
                    long entryBytes = 0;
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        entryBytes += read;
                        totalExtractedBytes += read;

                        if (entryBytes > MaxSingleNativeBytes)
                            throw new InvalidDataException($"Native entry '{entry.FullName}' exceeds {MaxSingleNativeBytes} bytes.");
                        if (totalExtractedBytes > MaxTotalNativesBytes)
                            throw new InvalidDataException($"Total extracted natives exceed {MaxTotalNativesBytes} bytes.");
                        if (entryBytes > RatioCheckThresholdBytes &&
                            (entry.CompressedLength <= 0 || (double)entryBytes / entry.CompressedLength > MaxCompressionRatio))
                            throw new InvalidDataException($"Native entry '{entry.FullName}' exceeds compression ratio limit.");

                        crc = ResilientDownloadService.UpdateCrc(crc, buffer.AsSpan(0, read));
                        output.Write(buffer, 0, read);
                    }
                    if (entryBytes != entry.Length || ~crc != entry.Crc32) throw new InvalidDataException("Native DLL checksum mismatch.");
                    output.Dispose();
                    File.Move(stage, destFile, true);
                }
                catch (Exception ex)
                {
                    ok = false;
                    if (created)
                    {
                        try { if (File.Exists(stage)) File.Delete(stage); }
                        catch (IOException delEx) { LauncherLog.Warn($"Failed to remove partial native '{destFile}': {delEx.Message}"); }
                    }
                    LauncherLog.Error($"Failed to extract native entry '{entry.FullName}' from {jarPath}", ex);
                }
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to extract native libraries from {jarPath}", ex);
            return false;
        }
        return ok;
    }
}

using System;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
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

    private static readonly Regex UnsupportedArchRegex = new(
        @"(?:^|[-_./\\])(?:arm64|aarch64|i[3-6]86|win32|x86(?![_-]64))(?=$|[-_./\\])",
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

    public static void EnsureNativesExtracted(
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
            var isLegacyVersion = JavaVersionHelper.InferRequiredJavaMajor(gameVersion) <= 8;
            var markerPath = Path.Combine(nativesDir, VersionMarkerFile);

            // Wipe stale DLLs whenever the instance switches to a different version ID (e.g. LWJGL version bump).
            var previousVersion = ReadMarker(markerPath);
            if (!string.Equals(previousVersion, targetVersion, StringComparison.Ordinal))
            {
                CleanExistingDlls(nativesDir);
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
                        catch (Exception ex) { LauncherLog.Error($"Failed to copy native library {dll}", ex); }
                    }
                }
            }

            // 2. Extract from version libraries classifiers and artifacts (Windows x64 only)
            if (version.Libraries != null)
            {
                foreach (var lib in version.Libraries)
                {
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
                                var jarPath = Path.Combine(zenithRoot, "libraries", path.Replace('/', Path.DirectorySeparatorChar));
                                ExtractDllsFromJar(jarPath, nativesDir);
                            }
                        }
                    }

                    if (lib.Artifact?.Path != null)
                    {
                        var path = lib.Artifact.Path;
                        if ((path.Contains("natives-windows", StringComparison.OrdinalIgnoreCase) ||
                             path.Contains("natives_windows", StringComparison.OrdinalIgnoreCase)) &&
                            IsWindowsX64NativeToken(path))
                        {
                            var jarPath = Path.Combine(zenithRoot, "libraries", path.Replace('/', Path.DirectorySeparatorChar));
                            ExtractDllsFromJar(jarPath, nativesDir);
                        }
                    }
                }
            }

            // 3. Fallback for legacy Minecraft (1.12.2, 1.8.9, 1.7.10, etc.) or missing LWJGL natives:
            // Search strictly for matching Windows x64 native jars
            var hasLwjgl = File.Exists(Path.Combine(nativesDir, "lwjgl64.dll")) || File.Exists(Path.Combine(nativesDir, "lwjgl.dll"));
            if (!hasLwjgl)
            {
                var librariesDir = Path.Combine(zenithRoot, "libraries");
                if (Directory.Exists(librariesDir))
                {
                    var pattern = isLegacyVersion ? "*lwjgl-platform*natives-windows*.jar" : "*natives-windows*.jar";
                    foreach (var jar in Directory.EnumerateFiles(librariesDir, pattern, SearchOption.AllDirectories))
                    {
                        if (!IsWindowsX64NativeToken(jar))
                            continue;
                        ExtractDllsFromJar(jar, nativesDir);
                    }
                }
            }

            // 4. For legacy Minecraft (Java 8 / LWJGL 2), purge modern LWJGL 3 binaries that cause white screen display failures
            if (isLegacyVersion)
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
                        try { File.Delete(path); } catch { }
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
                    catch { }
                }
            }

            WriteMarker(markerPath, targetVersion);
            log?.Invoke($"Natives verified in: {nativesDir}");
        }
        catch (Exception ex)
        {
            log?.Invoke($"[WARN] EnsureNativesExtracted encountered an issue: {ex.Message}");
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

    private static void CleanExistingDlls(string nativesDir)
    {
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
                LauncherLog.Warn($"Failed to delete stale native library '{file}': {ex.Message}");
            }
        }
    }

    private static void ExtractDllsFromJar(string jarPath, string destDir)
    {
        if (!File.Exists(jarPath)) return;
        var destFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destDir)) + Path.DirectorySeparatorChar;
        try
        {
            using var archive = ZipFile.OpenRead(jarPath);
            foreach (var entry in archive.Entries)
            {
                if (!entry.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    continue;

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

                if (!File.Exists(destFile) || new FileInfo(destFile).Length == 0)
                {
                    entry.ExtractToFile(destFile, overwrite: true);
                }
            }
        }
        catch (Exception ex) { LauncherLog.Error($"Failed to extract native libraries from {jarPath}", ex); }
    }
}

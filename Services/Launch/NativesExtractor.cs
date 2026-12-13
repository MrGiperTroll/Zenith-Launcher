using System;
using System.IO;
using System.IO.Compression;
using CmlLib.Core.Version;

namespace ZenithLauncher.Services.Launch;

/// <summary>
/// Extracts required Windows native libraries (.dll) into the per-instance natives directory
/// and purges incompatible LWJGL 3 binaries for legacy (Java 8 / LWJGL 2) Minecraft versions.
/// </summary>
internal static class NativesExtractor
{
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

            // 1. Copy from existing versions/.../natives directories if available
            var candidateNativeDirs = new[]
            {
                Path.Combine(zenithRoot, "versions", targetVersion, "natives"),
                Path.Combine(zenithRoot, "versions", gameVersion, "natives")
            };

            foreach (var candidateDir in candidateNativeDirs)
            {
                if (Directory.Exists(candidateDir))
                {
                    foreach (var dll in Directory.EnumerateFiles(candidateDir, "*.dll"))
                    {
                        var dest = Path.Combine(nativesDir, Path.GetFileName(dll));
                        if (!File.Exists(dest) || new FileInfo(dest).Length == 0)
                        {
                            try { File.Copy(dll, dest, overwrite: true); }
                            catch (Exception ex) { LauncherLog.Error($"Failed to copy native library {dll}", ex); }
                        }
                    }
                }
            }

            // 2. Extract from version libraries classifiers and artifacts
            if (version.Libraries != null)
            {
                foreach (var lib in version.Libraries)
                {
                    if (lib.Classifiers != null)
                    {
                        foreach (var kv in lib.Classifiers)
                        {
                            var key = kv.Key?.ToLowerInvariant() ?? "";
                            var path = kv.Value?.Path;
                            if (string.IsNullOrEmpty(path)) continue;

                            if (key.Contains("windows") || path.Contains("natives-windows") || path.Contains("natives_windows"))
                            {
                                var jarPath = Path.Combine(zenithRoot, "libraries", path.Replace('/', Path.DirectorySeparatorChar));
                                ExtractDllsFromJar(jarPath, nativesDir);
                            }
                        }
                    }

                    if (lib.Artifact?.Path != null)
                    {
                        var path = lib.Artifact.Path;
                        if (path.Contains("natives-windows") || path.Contains("natives_windows"))
                        {
                            var jarPath = Path.Combine(zenithRoot, "libraries", path.Replace('/', Path.DirectorySeparatorChar));
                            ExtractDllsFromJar(jarPath, nativesDir);
                        }
                    }
                }
            }

            // 3. Fallback for legacy Minecraft (1.12.2, 1.8.9, 1.7.10, etc.):
            // If lwjgl.dll / lwjgl64.dll is still missing, search strictly for lwjgl-platform native jars
            var hasLwjgl = File.Exists(Path.Combine(nativesDir, "lwjgl64.dll")) || File.Exists(Path.Combine(nativesDir, "lwjgl.dll"));
            if (!hasLwjgl)
            {
                var librariesDir = Path.Combine(zenithRoot, "libraries");
                if (Directory.Exists(librariesDir))
                {
                    var pattern = isLegacyVersion ? "*lwjgl-platform*natives-windows*.jar" : "*natives-windows*.jar";
                    var lwjglJars = Directory.EnumerateFiles(librariesDir, pattern, SearchOption.AllDirectories);
                    foreach (var jar in lwjglJars)
                    {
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

            log?.Invoke($"Natives verified in: {nativesDir}");
        }
        catch (Exception ex)
        {
            log?.Invoke($"[WARN] EnsureNativesExtracted encountered an issue: {ex.Message}");
        }
    }

    private static void ExtractDllsFromJar(string jarPath, string destDir)
    {
        if (!File.Exists(jarPath)) return;
        try
        {
            using var archive = ZipFile.OpenRead(jarPath);
            foreach (var entry in archive.Entries)
            {
                if (entry.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    var fileName = Path.GetFileName(entry.FullName);
                    if (string.IsNullOrEmpty(fileName)) continue;
                    var destFile = Path.Combine(destDir, fileName);
                    if (!File.Exists(destFile) || new FileInfo(destFile).Length == 0)
                    {
                        entry.ExtractToFile(destFile, overwrite: true);
                    }
                }
            }
        }
        catch (Exception ex) { LauncherLog.Error($"Failed to extract native libraries from {jarPath}", ex); }
    }
}

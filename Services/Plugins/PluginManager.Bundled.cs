using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace ZenithLauncher.Services.Plugins;

public sealed partial class PluginManager
{
    /// <summary>
    /// Grants built-in FullTrust AI capabilities strictly to the unaltered bundled crash-doctor.js
    /// distributed with the launcher binary.
    /// </summary>
    internal static bool IsAuthenticBundledCrashDoctorHash(
        string pluginId,
        PluginRuntimeKind runtimeKind,
        string? fileHash)
    {
        if (runtimeKind != PluginRuntimeKind.Js
            || !string.Equals(pluginId, "crash-doctor", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(fileHash))
        {
            return false;
        }

        try
        {
            var bundledPath = Path.Combine(AppContext.BaseDirectory, "BundledPlugins", "crash-doctor.js");
            if (!File.Exists(bundledPath))
                return false;
            var expectedHash = JsPluginRuntime.ComputeFileSha256(bundledPath);
            return string.Equals(expectedHash, fileHash, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[PluginManager] Failed verifying bundled crash-doctor hash: {ex.Message}");
            return false;
        }
    }

    public int SeedBundledPlugins(string? bundledDirOverride = null)
    {
        var sourceRoot = !string.IsNullOrWhiteSpace(bundledDirOverride)
            ? bundledDirOverride
            : Path.Combine(AppContext.BaseDirectory, "BundledPlugins");

        if (!Directory.Exists(sourceRoot))
            return 0;

        var fullSourceRoot = Path.GetFullPath(sourceRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var discovered = DiscoverPluginFiles(fullSourceRoot);
        if (discovered.Count == 0)
            return 0;

        int seededCount = 0;
        BeginSuppressWatcher();
        try
        {
            Directory.CreateDirectory(ZenithPaths.PluginsDir);
            var installedById = ProbeInstalledPluginsById();

            lock (_stateLock)
            {
                _stateStore = LoadStateStore();
                if (_stateStoreLoadFailed)
                {
                    LauncherLog.Warn("[PluginManager] Skipping bundled plugin seeding because plugins_state.json could not be loaded safely.");
                    return 0;
                }

                _pendingBundledUpgradeIds.Clear();
                var seededSet = new HashSet<string>(_stateStore.SeededBundledPluginIds, StringComparer.OrdinalIgnoreCase);
                bool stateDirty = false;

                foreach (var (sourceFile, runtime) in discovered)
                {
                    var srcDir = Path.GetDirectoryName(Path.GetFullPath(sourceFile))!
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    bool inSubfolder = !string.Equals(srcDir, fullSourceRoot, StringComparison.OrdinalIgnoreCase);

                    PluginMetadataProbeResult probe;
                    try
                    {
                        probe = runtime is DotNetPluginRuntime dotNet
                            ? dotNet.ProbeMetadata(sourceFile, inSubfolder)
                            : runtime.ProbeMetadata(sourceFile);
                    }
                    catch (Exception ex)
                    {
                        LauncherLog.Warn($"[PluginManager] Failed probing bundled plugin '{sourceFile}': {ex.Message}");
                        continue;
                    }

                    var manifest = probe.Manifest;
                    if (!string.IsNullOrEmpty(probe.ParseError) || string.IsNullOrWhiteSpace(manifest.Id))
                        continue;

                    bool alreadySeeded = seededSet.Contains(manifest.Id);
                    bool isInstalledOnDisk = installedById.TryGetValue(manifest.Id, out var installedInfo);

                    // Previously seeded plugin removed by the user must never be resurrected.
                    if (alreadySeeded && !isInstalledOnDisk)
                        continue;

                    bool isUpgrade = false;
                    if (alreadySeeded && isInstalledOnDisk)
                    {
                        var cmp = ComparePluginVersions(installedInfo.Version, manifest.Version);
                        if (cmp > 0)
                            continue;

                        if (cmp == 0)
                        {
                            string existingHash;
                            try { existingHash = ComputeInstalledPluginHash(runtime, installedInfo.FilePath); }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                LauncherLog.Warn($"[PluginManager] Cannot verify installed plugin '{manifest.Id}': {ex.Message}");
                                continue;
                            }
                            if (string.IsNullOrWhiteSpace(manifest.FileHash) ||
                                string.Equals(existingHash, manifest.FileHash, StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }
                        }

                        isUpgrade = true;
                    }

                    string destFile;
                    try
                    {
                        destFile = CopyBundledFiles(sourceFile, fullSourceRoot, manifest.RuntimeKind, overwrite: isUpgrade);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Leave trust and seeding state untouched so the next startup can retry.
                        LauncherLog.Warn($"[PluginManager] Could not install bundled plugin '{manifest.Id}': {ex.Message}");
                        continue;
                    }
                    if (isUpgrade)
                        _startupScripts?.Remove(destFile);
                    var installedHash = File.Exists(destFile)
                        ? ComputeInstalledPluginHash(runtime, destFile)
                        : manifest.FileHash;
                    var requestedPerms = PluginPermissions.Normalize(manifest.Permissions);

                    if (!alreadySeeded)
                    {
                        seededSet.Add(manifest.Id);
                        _stateStore.SeededBundledPluginIds.Add(manifest.Id);
                        if (!_stateStore.Plugins.ContainsKey(manifest.Id))
                        {
                            _stateStore.Plugins[manifest.Id] = new PluginStateEntry
                            {
                                Id = manifest.Id,
                                FileName = Path.GetFileName(destFile),
                                Enabled = string.Equals(manifest.Id, "background-particles", StringComparison.OrdinalIgnoreCase),
                                TrustAccepted = string.Equals(installedHash, manifest.FileHash, StringComparison.OrdinalIgnoreCase),
                                AcceptedHash = installedHash,
                                GrantedPermissions = new List<string>(requestedPerms),
                                RequestedPermissions = new List<string>(requestedPerms)
                            };
                        }
                        stateDirty = true;
                        seededCount++;
                        continue;
                    }

                    if (_stateStore.Plugins.TryGetValue(manifest.Id, out var existingState) && existingState.Enabled)
                    {
                        if (!_pendingBundledUpgradeIds.Contains(manifest.Id, StringComparer.OrdinalIgnoreCase))
                            _pendingBundledUpgradeIds.Add(manifest.Id);
                    }

                    LauncherLog.Info($"[PluginManager] Upgraded bundled plugin '{manifest.Id}' from {installedInfo.Version} to {manifest.Version}.");
                    seededCount++;
                }

                if (stateDirty)
                    SaveStateStore(_stateStore);
            }
        }
        finally
        {
            EndSuppressWatcher();
        }

        return seededCount;
    }

    /// <summary>
    /// Prompts user trust confirmation for previously enabled bundled plugins upgraded on startup,
    /// enforcing explicit consent when hashes change or new permissions are requested.
    /// </summary>
    public async Task PromptUpgradedBundledPluginsAsync()
    {
        if (TrustConfirmationHandler == null)
            return;

        List<string> pendingIds;
        lock (_stateLock)
        {
            if (_pendingBundledUpgradeIds.Count == 0)
                return;
            pendingIds = _pendingBundledUpgradeIds.ToList();
            _pendingBundledUpgradeIds.Clear();
        }

        foreach (var id in pendingIds)
            await SetPluginEnabledAsync(id, true);
    }

    public static bool SyncPluginsGuideFile(string? sourceGuideOverride = null)
    {
        try
        {
            var sourcePath = !string.IsNullOrWhiteSpace(sourceGuideOverride)
                ? sourceGuideOverride
                : Path.Combine(AppContext.BaseDirectory, "PLUGINS_AI_GUIDE.md");

            if (!File.Exists(sourcePath))
                return false;

            Directory.CreateDirectory(ZenithPaths.PluginsDir);
            var destPath = Path.Combine(ZenithPaths.PluginsDir, "PLUGINS_AI_GUIDE.md");

            var sourceHash = ComputeStreamSha256(sourcePath);
            if (File.Exists(destPath))
            {
                var existingHash = ComputeStreamSha256(destPath);
                if (string.Equals(sourceHash, existingHash, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            var tempPath = $"{destPath}.{Guid.NewGuid():N}.tmp";
            File.Copy(sourcePath, tempPath, overwrite: true);
            FileRetry.MoveFile(tempPath, destPath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[PluginManager] Failed to sync PLUGINS_AI_GUIDE.md: {ex.Message}");
            return false;
        }
    }

    private Dictionary<string, (string FilePath, string Version)> ProbeInstalledPluginsById()
    {
        var map = new Dictionary<string, (string FilePath, string Version)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (filePath, runtime) in DiscoverPluginFiles(ZenithPaths.PluginsDir))
        {
            try
            {
                var probe = runtime.ProbeMetadata(filePath);
                if (runtime is JsPluginRuntime && _startupScripts != null) _startupScripts[filePath] = probe;
                if (!string.IsNullOrWhiteSpace(probe.Manifest.Id))
                    map.TryAdd(probe.Manifest.Id, (filePath, probe.Manifest.Version));
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"[PluginManager] Failed probing installed plugin '{filePath}': {ex.Message}");
            }
        }
        return map;
    }

    private static string CopyBundledFiles(string sourceFile, string fullSourceRoot, PluginRuntimeKind kind, bool overwrite)
    {
        var fullSource = Path.GetFullPath(sourceFile);
        var srcDir = Path.GetDirectoryName(fullSource)!
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var pluginsRoot = Path.GetFullPath(ZenithPaths.PluginsDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        bool inSubfolder = !string.Equals(srcDir, fullSourceRoot, StringComparison.OrdinalIgnoreCase);

        if (inSubfolder)
        {
            if ((new DirectoryInfo(srcDir).Attributes & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException($"Bundled plugin directory must not be a reparse point: '{srcDir}'.");

            var relFolder = Path.GetRelativePath(fullSourceRoot, srcDir);
            var destSubDir = Path.GetFullPath(Path.Combine(pluginsRoot, relFolder));
            if (!destSubDir.StartsWith(pluginsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException($"Bundled plugin destination escapes plugins directory: '{destSubDir}'.");

            Directory.CreateDirectory(destSubDir);
            var destPrefix = destSubDir + Path.DirectorySeparatorChar;
            var srcFiles = new List<(string Src, string Rel)>();
            var srcRelSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var dirStack = new Stack<(string Dir, int Depth)>();
            dirStack.Push((srcDir, 0));
            while (dirStack.Count > 0)
            {
                var (currentDir, depth) = dirStack.Pop();
                if (depth > 6)
                    continue;
                foreach (var entryFile in Directory.EnumerateFiles(currentDir, "*", SearchOption.TopDirectoryOnly))
                {
                    if ((File.GetAttributes(entryFile) & FileAttributes.ReparsePoint) != 0)
                        continue;
                    var rel = Path.GetRelativePath(srcDir, entryFile);
                    srcFiles.Add((entryFile, rel));
                    srcRelSet.Add(rel.Replace('\\', '/'));
                }
                foreach (var subDir in Directory.EnumerateDirectories(currentDir, "*", SearchOption.TopDirectoryOnly))
                {
                    if ((new DirectoryInfo(subDir).Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                    dirStack.Push((subDir, depth + 1));
                }
            }

            foreach (var (entryFile, rel) in srcFiles)
            {
                var targetEntry = Path.GetFullPath(Path.Combine(destSubDir, rel));
                if (!targetEntry.StartsWith(destPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                var targetParent = Path.GetDirectoryName(targetEntry);
                if (!string.IsNullOrEmpty(targetParent))
                    Directory.CreateDirectory(targetParent);
                if (overwrite || !File.Exists(targetEntry))
                    CopyFileAtomically(entryFile, targetEntry);
            }

            if (overwrite)
            {
                var destStack = new Stack<(string Dir, int Depth)>();
                var dirsToPrune = new List<string>();
                destStack.Push((destSubDir, 0));
                while (destStack.Count > 0)
                {
                    var (currentDir, depth) = destStack.Pop();
                    if (depth > 6)
                        continue;
                    foreach (var existingFile in Directory.EnumerateFiles(currentDir, "*", SearchOption.TopDirectoryOnly))
                    {
                        if ((File.GetAttributes(existingFile) & FileAttributes.ReparsePoint) != 0)
                            continue;
                        var fileName = Path.GetFileName(existingFile);
                        if (!DotNetPluginRuntime.IsPinnedBundleArtifact(fileName))
                            continue;
                        var relNorm = Path.GetRelativePath(destSubDir, existingFile).Replace('\\', '/');
                        if (srcRelSet.Contains(relNorm))
                            continue;
                        try { File.Delete(existingFile); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                    foreach (var subDir in Directory.EnumerateDirectories(currentDir, "*", SearchOption.TopDirectoryOnly))
                    {
                        if ((new DirectoryInfo(subDir).Attributes & FileAttributes.ReparsePoint) != 0)
                            continue;
                        destStack.Push((subDir, depth + 1));
                        dirsToPrune.Add(subDir);
                    }
                }

                for (int i = dirsToPrune.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        if (Directory.Exists(dirsToPrune[i]) && !Directory.EnumerateFileSystemEntries(dirsToPrune[i]).Any())
                            Directory.Delete(dirsToPrune[i], recursive: false);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }

            return Path.Combine(destSubDir, Path.GetFileName(fullSource));
        }

        var destFile = Path.Combine(pluginsRoot, Path.GetFileName(fullSource));
        if (overwrite || !File.Exists(destFile))
        {
            CopyFileAtomically(fullSource, destFile);
            CopySidecarFilesIfManaged(fullSource, destFile, kind);
        }
        return destFile;
    }

    private static void CopyFileAtomically(string sourcePath, string destPath)
    {
        var tempPath = $"{destPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(sourcePath, tempPath, overwrite: true);
            FileRetry.MoveFile(tempPath, destPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static string ComputeInstalledPluginHash(IPluginRuntime runtime, string filePath)
    {
        var fullPath = Path.GetFullPath(filePath);
        return runtime is DotNetPluginRuntime
            ? DotNetPluginRuntime.ComputeManagedPluginBundleHash(fullPath, DotNetPluginRuntime.IsDedicatedSubfolderPath(fullPath))
            : JsPluginRuntime.ComputeFileSha256(fullPath);
    }

    internal static int ComparePluginVersions(string? left, string? right)
    {
        static (int[] Nums, string Pre) Parse(string? raw)
        {
            var text = (raw ?? string.Empty).Trim();
            var plusIdx = text.IndexOf('+');
            if (plusIdx >= 0) text = text[..plusIdx];
            var dashIdx = text.IndexOf('-');
            var pre = dashIdx >= 0 ? text[(dashIdx + 1)..] : string.Empty;
            var core = dashIdx >= 0 ? text[..dashIdx] : text;
            var parts = core.Split('.', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => int.TryParse(p, out var n) ? n : 0)
                .ToArray();
            return (parts.Length == 0 ? [0] : parts, pre);
        }

        var a = Parse(left);
        var b = Parse(right);
        int len = Math.Max(a.Nums.Length, b.Nums.Length);
        for (int i = 0; i < len; i++)
        {
            int va = i < a.Nums.Length ? a.Nums[i] : 0;
            int vb = i < b.Nums.Length ? b.Nums[i] : 0;
            if (va != vb) return va.CompareTo(vb);
        }

        if (a.Pre.Length == 0 && b.Pre.Length == 0) return 0;
        if (a.Pre.Length == 0) return 1;
        if (b.Pre.Length == 0) return -1;
        return string.Compare(a.Pre, b.Pre, StringComparison.OrdinalIgnoreCase);
    }

    private static string ComputeStreamSha256(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(fs));
    }
}

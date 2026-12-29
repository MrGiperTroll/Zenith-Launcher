using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.Services.Instances;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.Services.Catalog;

/// <summary>
/// Unpacks and installs Modrinth (.mrpack) and CurseForge (.zip) modpack archives
/// into managed launcher instances, including overrides and parallel mod downloads.
/// </summary>
public static class ModpackInstallerService
{
    public static Task<InstanceModel?> InstallModpackFromZipAsync(
        ModrinthProjectItemViewModel project,
        string zipPath,
        string tempDir,
        IInstanceService instanceService,
        Func<string>? getCurseForgeApiKey,
        string? fallbackGameVersion,
        Action<string> setStatus,
        string installedVersion = "",
        CancellationToken token = default) =>
        InstallModpackFromZipAsync(CatalogFirstPageCache.Snapshot(project), zipPath, tempDir, instanceService, getCurseForgeApiKey, fallbackGameVersion, setStatus, installedVersion, token);

    internal static async Task<InstanceModel?> InstallModpackFromZipAsync(
        CatalogHit project,
        string zipPath,
        string tempDir,
        IInstanceService instanceService,
        Func<string>? getCurseForgeApiKey,
        string? fallbackGameVersion,
        Action<string> setStatus,
        string installedVersion = "",
        CancellationToken token = default)
    {
        using var mutationScope = instanceService.BeginExternalMutationScope();
        try
        {
            var extractDir = Path.Combine(tempDir, "extracted");
            var (modrinthIndexPath, curseforgeManifestPath) = await Task.Run(() =>
            {
                ZipHelper.SafeExtractZip(zipPath, extractDir, overwriteFiles: true);

                // 1. Check for Modrinth index (modrinth.index.json)
                var modrinthIndexPath = Path.Combine(extractDir, "modrinth.index.json");
                if (!File.Exists(modrinthIndexPath))
                {
                    var indexFiles = Directory.GetFiles(extractDir, "modrinth.index.json", SearchOption.AllDirectories);
                    if (indexFiles.Length > 0) modrinthIndexPath = indexFiles[0];
                }

                // 2. Check for CurseForge manifest (manifest.json)
                var curseforgeManifestPath = Path.Combine(extractDir, "manifest.json");
                if (!File.Exists(curseforgeManifestPath))
                {
                    var manifestFiles = Directory.GetFiles(extractDir, "manifest.json", SearchOption.AllDirectories);
                    if (manifestFiles.Length > 0) curseforgeManifestPath = manifestFiles[0];
                }

                token.ThrowIfCancellationRequested();
                return (modrinthIndexPath, curseforgeManifestPath);
            }, token);

            if (File.Exists(modrinthIndexPath))
            {
                return await InstallModrinthMrpackAsync(
                    project, modrinthIndexPath, extractDir, instanceService,
                    fallbackGameVersion, setStatus, installedVersion, token);
            }

            if (File.Exists(curseforgeManifestPath))
            {
                return await InstallCurseforgePackAsync(
                    project, curseforgeManifestPath, extractDir, instanceService,
                    getCurseForgeApiKey, setStatus, installedVersion, token);
            }

            setStatus(L10n.T("mp_invalid_modpack"));
            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to install modpack from zip", ex);
            setStatus(string.Format(L10n.T("mp_install_failed"), ex.Message));
            return null;
        }
        finally
        {
            try { await Task.Run(() => { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LauncherLog.Warn($"Failed to delete modpack temp directory '{tempDir}': {ex.Message}");
            }
        }
    }

    public static Task<InstanceModel?> InstallModrinthMrpackAsync(
        ModrinthProjectItemViewModel project,
        string indexPath,
        string extractDir,
        IInstanceService instanceService,
        string? fallbackGameVersion,
        Action<string> setStatus,
        string installedVersion = "",
        CancellationToken token = default) =>
        InstallModrinthMrpackAsync(CatalogFirstPageCache.Snapshot(project), indexPath, extractDir, instanceService, fallbackGameVersion, setStatus, installedVersion, token);

    private const long MaxManifestBytes = 16L * 1024 * 1024;

    private static async Task<string> ReadJsonFileBoundedAsync(string path, CancellationToken token)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists)
            throw new FileNotFoundException($"Modpack manifest not found: '{path}'", path);
        if (fi.Length > MaxManifestBytes)
            throw new InvalidDataException($"Modpack manifest exceeds maximum allowed size ({MaxManifestBytes} bytes).");

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        using var ms = new MemoryStream();
        var buffer = new byte[65536];
        int read;
        while ((read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + read > MaxManifestBytes)
                throw new InvalidDataException($"Modpack manifest exceeds maximum allowed size ({MaxManifestBytes} bytes).");
            ms.Write(buffer, 0, read);
        }
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    internal static async Task<InstanceModel?> InstallModrinthMrpackAsync(
        CatalogHit project,
        string indexPath,
        string extractDir,
        IInstanceService instanceService,
        string? fallbackGameVersion,
        Action<string> setStatus,
        string installedVersion = "",
        CancellationToken token = default)
    {
        var jsonText = await ReadJsonFileBoundedAsync(indexPath, token);
        using var doc = JsonDocument.Parse(jsonText);
        var root = doc.RootElement;

        var packName = project.Title;
        if (root.TryGetProperty("name", out var nameProp) && !string.IsNullOrWhiteSpace(nameProp.GetString()))
            packName = nameProp.GetString()!;
        if (string.IsNullOrWhiteSpace(packName))
            packName = project.Slug ?? "Modpack";

        string mcVersion = "";
        string loaderType = "Fabric";
        string loaderVersion = "";

        if (root.TryGetProperty("dependencies", out var deps))
        {
            if (deps.TryGetProperty("minecraft", out var mv))
                mcVersion = mv.GetString() ?? "";

            if (deps.TryGetProperty("fabric-loader", out var fl))
            {
                loaderType = "Fabric";
                loaderVersion = fl.GetString() ?? "";
            }
            else if (deps.TryGetProperty("quilt-loader", out var ql))
            {
                loaderType = "Quilt";
                loaderVersion = ql.GetString() ?? "";
            }
            else if (deps.TryGetProperty("forge", out var fg))
            {
                loaderType = "Forge";
                loaderVersion = fg.GetString() ?? "";
            }
            else if (deps.TryGetProperty("neoforge", out var nf))
            {
                loaderType = "NeoForge";
                loaderVersion = nf.GetString() ?? "";
            }
        }

        if (string.IsNullOrWhiteSpace(mcVersion))
            mcVersion = !string.IsNullOrWhiteSpace(fallbackGameVersion) ? fallbackGameVersion : "1.20.1";

        var finalName = ResolveUniqueInstanceName(packName, instanceService);

        setStatus(string.Format(L10n.T("mp_creating_instance"), finalName));
        using var stage = new ProfileStage(finalName, mcVersion, loaderType, loaderVersion);
        var inst = stage.Profile;
        inst.ModpackId = project.ProjectId;
        inst.ModpackSource = project.Source;
        stage.PreparePack(instanceService);
        inst.ModpackVersion = !string.IsNullOrWhiteSpace(installedVersion)
            ? installedVersion
            : (root.TryGetProperty("versionId", out var vidProp) ? vidProp.GetString() ?? "" : "");

        if (!string.IsNullOrWhiteSpace(project.IconUrl))
        {
            try
            {
                var iconBytes = await ModrinthApiService.GetIconAsync(project.IconUrl);
                if (iconBytes is { Length: > 0 })
                {
                    var iconPath = Path.Combine(inst.Path, "icon.png");
                    await File.WriteAllBytesAsync(iconPath, iconBytes, token);
                    inst.IconPath = iconPath;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { LauncherLog.Warn(ex.Message); }
        }

        var baseDir = Path.GetDirectoryName(indexPath) ?? extractDir;
        var overridesDir = Path.Combine(baseDir, "overrides");
        if (Directory.Exists(overridesDir))
            await Task.Run(() => CopyDirectoryRecursiveCore(overridesDir, inst.Path, inst.Path, skipProtected: true, token), token);

        var clientOverridesDir = Path.Combine(baseDir, "client-overrides");
        if (Directory.Exists(clientOverridesDir))
            await Task.Run(() => CopyDirectoryRecursiveCore(clientOverridesDir, inst.Path, inst.Path, skipProtected: true, token), token);

        var downloadedMr = await RequiredPackFiles.ModrinthAsync(root, inst.Path, token, setStatus, packName: packName);
        var trackedMr = ModpackUpdateService.EnumerateRelativeFiles(inst.Path).Concat(downloadedMr);
        await Task.Run(() => ModpackUpdateService.SaveTrackedFiles(inst.Path, inst.ModpackVersion, trackedMr), token);
        stage.Publish(instanceService, token);
        return inst;
    }

    public static Task<InstanceModel?> InstallCurseforgePackAsync(
        ModrinthProjectItemViewModel project,
        string manifestPath,
        string extractDir,
        IInstanceService instanceService,
        Func<string>? getCurseForgeApiKey,
        Action<string> setStatus,
        string installedVersion = "",
        CancellationToken token = default) =>
        InstallCurseforgePackAsync(CatalogFirstPageCache.Snapshot(project), manifestPath, extractDir, instanceService, getCurseForgeApiKey, setStatus, installedVersion, token);

    internal static async Task<InstanceModel?> InstallCurseforgePackAsync(
        CatalogHit project,
        string manifestPath,
        string extractDir,
        IInstanceService instanceService,
        Func<string>? getCurseForgeApiKey,
        Action<string> setStatus,
        string installedVersion = "",
        CancellationToken token = default)
    {
        var manifestJson = await ReadJsonFileBoundedAsync(manifestPath, token);
        using var manifestDoc = JsonDocument.Parse(manifestJson);
        var manifest = manifestDoc.RootElement;

        var mcVersion = "";
        if (manifest.TryGetProperty("minecraft", out var mc) && mc.TryGetProperty("version", out var mv))
            mcVersion = mv.GetString() ?? "";

        if (string.IsNullOrWhiteSpace(mcVersion))
        {
            setStatus(L10n.T("mp_invalid_modpack_ver"));
            return null;
        }

        var packName = project.Title;
        if (manifest.TryGetProperty("name", out var np) && !string.IsNullOrWhiteSpace(np.GetString()))
            packName = np.GetString()!;
        if (string.IsNullOrWhiteSpace(packName))
            packName = project.Slug ?? "Modpack";

        var finalName = ResolveUniqueInstanceName(packName, instanceService);

        string loaderType = "Forge";
        string loaderVersion = "";
        if (manifest.TryGetProperty("minecraft", out var mc2) && mc2.TryGetProperty("modLoaders", out var mlList) && mlList.GetArrayLength() > 0)
        {
            var primaryLoader = mlList.EnumerateArray().FirstOrDefault(l => l.TryGetProperty("primary", out var prim) && prim.GetBoolean());
            if (primaryLoader.ValueKind == JsonValueKind.Undefined)
                primaryLoader = mlList.EnumerateArray().FirstOrDefault();

            if (primaryLoader.TryGetProperty("id", out var idEl))
            {
                var idStr = idEl.GetString() ?? "";
                if (idStr.Contains("fabric", StringComparison.OrdinalIgnoreCase))
                {
                    loaderType = "Fabric";
                    loaderVersion = idStr.Replace("fabric-", "", StringComparison.OrdinalIgnoreCase);
                }
                else if (idStr.Contains("quilt", StringComparison.OrdinalIgnoreCase))
                {
                    loaderType = "Quilt";
                    loaderVersion = idStr.Replace("quilt-", "", StringComparison.OrdinalIgnoreCase);
                }
                else if (idStr.Contains("neoforge", StringComparison.OrdinalIgnoreCase))
                {
                    loaderType = "NeoForge";
                    loaderVersion = idStr.Replace("neoforge-", "", StringComparison.OrdinalIgnoreCase);
                }
                else if (idStr.Contains("forge", StringComparison.OrdinalIgnoreCase))
                {
                    loaderType = "Forge";
                    loaderVersion = idStr.Replace("forge-", "", StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        setStatus(string.Format(L10n.T("mp_creating_instance"), finalName));
        using var stage = new ProfileStage(finalName, mcVersion, loaderType, loaderVersion);
        var inst = stage.Profile;
        inst.ModpackId = project.ProjectId;
        inst.ModpackSource = project.Source;
        stage.PreparePack(instanceService);
        inst.ModpackVersion = !string.IsNullOrWhiteSpace(installedVersion)
            ? installedVersion
            : (manifest.TryGetProperty("version", out var vProp) ? vProp.GetString() ?? "" : "");

        if (!string.IsNullOrWhiteSpace(project.IconUrl))
        {
            try
            {
                var iconBytes = await ModrinthApiService.GetIconAsync(project.IconUrl);
                if (iconBytes is { Length: > 0 })
                {
                    var iconPath = Path.Combine(inst.Path, "icon.png");
                    await File.WriteAllBytesAsync(iconPath, iconBytes, token);
                    inst.IconPath = iconPath;

                    var cacheDir = Path.GetFullPath(Path.Combine(ZenithPaths.AppDataDir, "cache", "icons"));
                    Directory.CreateDirectory(cacheDir);
                    await File.WriteAllBytesAsync(Path.Combine(cacheDir, $"{SanitizeFileNameComponent(inst.Name, "modpack")}.png"), iconBytes, token);
                    var safeProjectId = SanitizeFileNameComponent(project.ProjectId, string.Empty);
                    if (!string.IsNullOrEmpty(safeProjectId))
                        await File.WriteAllBytesAsync(Path.Combine(cacheDir, $"{safeProjectId}.png"), iconBytes, token);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { LauncherLog.Warn(ex.Message); }
        }

        if (string.IsNullOrWhiteSpace(inst.IconPath) || !File.Exists(inst.IconPath))
        {
            var localIcon = Directory.GetFiles(extractDir, "*icon*.png", SearchOption.AllDirectories)
                .Concat(Directory.GetFiles(extractDir, "*logo*.png", SearchOption.AllDirectories))
                .FirstOrDefault();
            if (localIcon != null && File.Exists(localIcon))
            {
                var destIcon = Path.Combine(inst.Path, "icon.png");
                try
                {
                    File.Copy(localIcon, destIcon, true);
                    inst.IconPath = destIcon;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    LauncherLog.Warn($"Failed to copy local modpack icon '{localIcon}': {ex.Message}");
                }
            }
        }

        var baseDir = Path.GetDirectoryName(manifestPath) ?? extractDir;
        var overridesDir = Path.Combine(baseDir, "overrides");
        if (manifest.TryGetProperty("overrides", out var ovProp) && !string.IsNullOrWhiteSpace(ovProp.GetString()))
            overridesDir = RequiredPackFiles.Under(baseDir, ovProp.GetString()!);

        if (Directory.Exists(overridesDir))
            await Task.Run(() => CopyDirectoryRecursiveCore(overridesDir, inst.Path, inst.Path, skipProtected: true, token), token);

        var downloadedCf = await RequiredPackFiles.CurseForgeAsync(manifest, inst.Path, getCurseForgeApiKey?.Invoke(), token, setStatus, packName: packName);
        var trackedCf = ModpackUpdateService.EnumerateRelativeFiles(inst.Path).Concat(downloadedCf);
        await Task.Run(() => ModpackUpdateService.SaveTrackedFiles(inst.Path, inst.ModpackVersion, trackedCf), token);
        stage.Publish(instanceService, token);
        return inst;
    }

    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static void CopyDirectoryRecursive(string sourceDir, string destDir, CancellationToken token = default) =>
        CopyDirectoryRecursiveCore(sourceDir, destDir, destDir, skipProtected: false, token);

    private static void CopyDirectoryRecursiveCore(
        string sourceDir,
        string destDir,
        string rootDestDir,
        bool skipProtected,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (File.GetAttributes(sourceDir).HasFlag(FileAttributes.ReparsePoint)) throw new IOException(sourceDir);
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            token.ThrowIfCancellationRequested();
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                continue;
            var fileName = Path.GetFileName(file);
            if (!IsSafeEntryName(fileName))
                continue;
            var destFile = Path.Combine(destDir, fileName);
            if (skipProtected && ModpackUpdateService.IsProtectedRelativePath(Path.GetRelativePath(rootDestDir, destFile)))
                continue;
            File.Copy(file, destFile, true);
        }
        foreach (var dir in Directory.GetDirectories(sourceDir))
        {
            token.ThrowIfCancellationRequested();
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                continue;
            var dirName = Path.GetFileName(dir);
            if (string.Equals(dirName, "__MACOSX", StringComparison.OrdinalIgnoreCase) || !IsSafeEntryName(dirName))
                continue;
            var destSub = Path.Combine(destDir, dirName);
            if (skipProtected && ModpackUpdateService.IsProtectedRelativePath(Path.GetRelativePath(rootDestDir, destSub)))
                continue;
            CopyDirectoryRecursiveCore(dir, destSub, rootDestDir, skipProtected, token);
        }
    }

    internal static bool IsSafeEntryName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
            return false;
        if (name.Contains(':') || name.Contains('/') || name.Contains('\\') || name.EndsWith('.') || name.EndsWith(' '))
            return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;
        foreach (var ch in name)
        {
            if (ch < 0x20) return false;
        }
        var dotIdx = name.IndexOf('.');
        var stem = dotIdx >= 0 ? name[..dotIdx] : name;
        return !WindowsReservedNames.Contains(stem);
    }

    internal static string SanitizeFileNameComponent(string? rawName, string fallback)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return fallback;

        var invalid = Path.GetInvalidFileNameChars();
        var chars = rawName.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] < 0x20 || chars[i] is ':' or '/' or '\\' || Array.IndexOf(invalid, chars[i]) >= 0)
                chars[i] = '_';
        }
        var safe = new string(chars).Trim().TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(safe) || safe is "." or "..")
            return fallback;

        var dotIdx = safe.IndexOf('.');
        var stem = dotIdx >= 0 ? safe[..dotIdx] : safe;
        if (WindowsReservedNames.Contains(stem))
            safe = "_" + safe;

        return safe;
    }

    private static string ResolveUniqueInstanceName(string packName, IInstanceService instanceService)
    {
        var safeName = SanitizeFileNameComponent(packName, "Modpack");
        var allNames = instanceService.GetInstances().Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var finalName = safeName;
        int num = 1;
        while (allNames.Contains(finalName))
        {
            finalName = $"{safeName} ({num++})";
        }
        return finalName;
    }
}

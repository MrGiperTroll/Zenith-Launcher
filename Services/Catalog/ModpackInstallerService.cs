using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.Services.Catalog;

/// <summary>
/// Unpacks and installs Modrinth (.mrpack) and CurseForge (.zip) modpack archives
/// into managed launcher instances, including overrides and parallel mod downloads.
/// </summary>
public static class ModpackInstallerService
{
    public static async Task<InstanceModel?> InstallModpackFromZipAsync(
        ModrinthProjectItemViewModel project,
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
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to install modpack from zip", ex);
            setStatus(string.Format(L10n.T("mp_install_failed"), ex.Message));
            return null;
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    public static async Task<InstanceModel?> InstallModrinthMrpackAsync(
        ModrinthProjectItemViewModel project,
        string indexPath,
        string extractDir,
        IInstanceService instanceService,
        string? fallbackGameVersion,
        Action<string> setStatus,
        string installedVersion = "",
        CancellationToken token = default)
    {
        var jsonText = await File.ReadAllTextAsync(indexPath, token);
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
        var inst = await instanceService.CreateInstanceAsync(finalName, mcVersion, loaderType, loaderVersion);
        if (inst == null)
        {
            setStatus(string.Format(L10n.T("mp_create_failed"), packName));
            return null;
        }

        inst.ModpackId = project.ProjectId;
        inst.ModpackSource = project.Source;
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
                    await instanceService.SaveInstanceAsync(inst);
                }
            }
            catch { }
        }

        var baseDir = Path.GetDirectoryName(indexPath) ?? extractDir;
        var overridesDir = Path.Combine(baseDir, "overrides");
        if (Directory.Exists(overridesDir))
            CopyDirectoryRecursive(overridesDir, inst.Path);

        var clientOverridesDir = Path.Combine(baseDir, "client-overrides");
        if (Directory.Exists(clientOverridesDir))
            CopyDirectoryRecursive(clientOverridesDir, inst.Path);

        if (root.TryGetProperty("files", out var filesProp) && filesProp.ValueKind == JsonValueKind.Array)
        {
            var files = filesProp.EnumerateArray().ToList();
            int total = files.Count;
            int done = 0;
            setStatus(string.Format(L10n.T("mp_installing_files_progress"), 0, total));

            using var sem = new SemaphoreSlim(6);

            var tasks = files.Select(async file =>
            {
                await sem.WaitAsync(token);
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (file.TryGetProperty("env", out var env) && env.TryGetProperty("client", out var envClient))
                    {
                        if (envClient.GetString() == "unsupported") return;
                    }

                    if (!file.TryGetProperty("path", out var pathEl)) return;
                    var relPath = pathEl.GetString();
                    if (string.IsNullOrWhiteSpace(relPath)) return;

                    var destPath = Path.Combine(inst.Path, relPath.Replace('/', Path.DirectorySeparatorChar));
                    var dir = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                    if (!file.TryGetProperty("downloads", out var downloads) || downloads.GetArrayLength() == 0) return;

                    var urlList = new List<string>();
                    foreach (var dl in downloads.EnumerateArray())
                    {
                        token.ThrowIfCancellationRequested();
                        var url = dl.GetString();
                        if (!string.IsNullOrWhiteSpace(url))
                            urlList.Add(url);
                    }
                    if (urlList.Count > 0)
                    {
                        try
                        {
                            await ResilientDownloadService.DownloadFileAsync(urlList, destPath, ct: token, maxRounds: 2);
                        }
                        catch (OperationCanceledException)
                        {
                            try { if (File.Exists(destPath + ".part")) File.Delete(destPath + ".part"); } catch { }
                            throw;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    LauncherLog.Error($"Failed to download modpack file for {packName}", ex);
                }
                finally
                {
                    var count = Interlocked.Increment(ref done);
                    setStatus(string.Format(L10n.T("mp_installing_files_progress"), count, total));
                    sem.Release();
                }
            });

            await Task.WhenAll(tasks);
        }

        await instanceService.SaveInstanceAsync(inst);
        return inst;
    }

    public static async Task<InstanceModel?> InstallCurseforgePackAsync(
        ModrinthProjectItemViewModel project,
        string manifestPath,
        string extractDir,
        IInstanceService instanceService,
        Func<string>? getCurseForgeApiKey,
        Action<string> setStatus,
        string installedVersion = "",
        CancellationToken token = default)
    {
        var manifestJson = await File.ReadAllTextAsync(manifestPath);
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
        var inst = await instanceService.CreateInstanceAsync(finalName, mcVersion, loaderType, loaderVersion);
        if (inst == null)
        {
            setStatus(string.Format(L10n.T("mp_create_failed"), packName));
            return null;
        }

        inst.ModpackId = project.ProjectId;
        inst.ModpackSource = project.Source;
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

                    var cacheDir = Path.Combine(ZenithPaths.AppDataDir, "cache", "icons");
                    Directory.CreateDirectory(cacheDir);
                    await File.WriteAllBytesAsync(Path.Combine(cacheDir, $"{inst.Name}.png"), iconBytes, token);
                    await File.WriteAllBytesAsync(Path.Combine(cacheDir, $"{project.ProjectId}.png"), iconBytes, token);
                }
            }
            catch { }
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
                catch { }
            }
        }

        var baseDir = Path.GetDirectoryName(manifestPath) ?? extractDir;
        var overridesDir = Path.Combine(baseDir, "overrides");
        if (manifest.TryGetProperty("overrides", out var ovProp) && !string.IsNullOrWhiteSpace(ovProp.GetString()))
            overridesDir = Path.Combine(baseDir, ovProp.GetString()!);

        if (Directory.Exists(overridesDir))
            CopyDirectoryRecursive(overridesDir, inst.Path);

        if (manifest.TryGetProperty("files", out var filesProp) && filesProp.ValueKind == JsonValueKind.Array)
        {
            var fileIds = new List<long>();
            foreach (var f in filesProp.EnumerateArray())
            {
                if (f.TryGetProperty("fileID", out var fid) && fid.GetInt64() is long id && id > 0)
                    fileIds.Add(id);
            }

            if (fileIds.Count > 0)
            {
                setStatus(string.Format(L10n.T("mp_fetching_pack_files"), fileIds.Count));
                var apiKey = getCurseForgeApiKey?.Invoke() ?? "";
                var filesInfo = await CurseForgeApiService.GetModFilesBatchAsync(fileIds, apiKey, token);
                var modsDir = Path.Combine(inst.Path, "mods");
                Directory.CreateDirectory(modsDir);

                int total = filesInfo.Count;
                int done = 0;
                setStatus(string.Format(L10n.T("mp_downloading_mods_progress"), 0, total));

                using var sem = new SemaphoreSlim(6);
                var tasks = filesInfo.Select(async info =>
                {
                    await sem.WaitAsync(token);
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        var destFile = Path.Combine(modsDir, info.FileName);
                        if (!File.Exists(destFile) && !string.IsNullOrWhiteSpace(info.DownloadUrl))
                        {
                            try
                            {
                                await ResilientDownloadService.DownloadFileAsync(new[] { info.DownloadUrl }, destFile, ct: token, maxRounds: 2);
                            }
                            catch (OperationCanceledException)
                            {
                                try { if (File.Exists(destFile + ".part")) File.Delete(destFile + ".part"); } catch { }
                                throw;
                            }
                        }
                        var count = Interlocked.Increment(ref done);
                        setStatus(string.Format(L10n.T("mp_downloading_mods_progress"), count, total));
                    }
                    finally
                    {
                        sem.Release();
                    }
                });

                await Task.WhenAll(tasks);
            }
        }

        await instanceService.SaveInstanceAsync(inst);
        return inst;
    }

    public static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), true);
        foreach (var dir in Directory.GetDirectories(sourceDir))
            CopyDirectoryRecursive(dir, Path.Combine(destDir, Path.GetFileName(dir)));
    }

    private static string ResolveUniqueInstanceName(string packName, IInstanceService instanceService)
    {
        var safeName = string.Join("_", packName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (string.IsNullOrWhiteSpace(safeName)) safeName = "Modpack";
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

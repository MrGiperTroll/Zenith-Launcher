using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Catalog;

internal sealed record PackTransfer(CatalogHit Project, string Url, string FileName, string Version,
    string? Sha256, string? Sha512, string? Sha1, string Directory, string GameVersion);

internal enum CatalogDestination { Pack, SelectedProfile, TargetFile, TargetWorld, TargetContent }
internal sealed record CatalogInstallation(CatalogDestination Destination, string? Version = null, string? Message = null);

// A separate operation per command: concurrent downloads never share progress or completion callbacks.
internal sealed class CatalogInstallCoordinator(IInstanceService instances, Func<string>? getApiKey,
    Func<string> selectedVersion, Func<string> projectType, Action<string> status,
    Action started, Action<CatalogInstallation> installed, ContentProviders? providers = null, ICatalogDownloadService? downloads = null,
    Func<string, string, IReadOnlyList<string>, CancellationToken, Task<ModrinthVersionDownload?>>? resolveModrinthLatest = null)
{
    internal PackTransfer? Interrupted { get; private set; }
    private readonly ICatalogDownloadService _downloads = downloads ?? new CatalogDownloadService();
    private async Task<bool> StreamDownloadAsync(
        IReadOnlyList<string> urls,
        string destPath,
        string displayName,
        CancellationToken ct,
        int maxRounds = 2,
        string? sha512 = null,
        string? sha1 = null,
        string? sha256 = null)
    {
        var verifyHash = !string.IsNullOrWhiteSpace(sha512) || !string.IsNullOrWhiteSpace(sha1);
        var dir = Path.GetDirectoryName(destPath);
        var downloadTarget = verifyHash
            ? Path.Combine(dir ?? string.Empty, $".{Path.GetFileName(destPath)}.{Guid.NewGuid():N}.tmp")
            : destPath;
        try
        {
            var ok = await _downloads.DownloadAsync(urls, downloadTarget, displayName, sha256, status, ct, maxRounds);
            if (!ok || !verifyHash)
                return ok;
            if (!File.Exists(downloadTarget) || new FileInfo(downloadTarget).Length == 0 ||
                !CatalogDownloadHelper.VerifyExpectedDigest(downloadTarget, sha512, sha1))
            {
                LauncherLog.Warn($"[Catalog] Hash verification failed for '{displayName}'.");
                return false;
            }
            File.Move(downloadTarget, destPath, overwrite: true);
            return true;
        }
        finally
        {
            if (verifyHash && File.Exists(downloadTarget))
            {
                try { File.Delete(downloadTarget); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    LauncherLog.Warn($"[Catalog] Failed cleaning temp download '{downloadTarget}': {ex.Message}");
                }
            }
        }
    }

    private async Task DownloadAndInstallModpackArchiveAsync(
        CatalogHit project,
        string downloadUrl,
        string fileName,
        string installedVersion,
        CancellationToken token,
        string? sha256 = null,
        string? sha512 = null,
        string? sha1 = null)
    {
        var safeFileName = CatalogDownloadHelper.SanitizeFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeFileName) || !WindowsPathSafety.IsSinglePathSegment(safeFileName))
            throw new InvalidDataException($"Invalid modpack file name: '{fileName}'");

        var folder = Path.Combine(ZenithPaths.AppDataDir, "cache", "pack-downloads", Guid.NewGuid().ToString("N"));
        await ResumePackAsync(new(project, downloadUrl, safeFileName, installedVersion, sha256, sha512, sha1,
            folder, selectedVersion()), token);
    }

    internal async Task ResumePackAsync(PackTransfer transfer, CancellationToken token)
    {
        var project = transfer.Project;
        var installedVersion = transfer.Version;
        var folder = transfer.Directory;
        Directory.CreateDirectory(folder);
        var archive = Path.Combine(folder, transfer.FileName);
        Interrupted = transfer;
        PackResumeStore.Save(transfer);
        try
        {
            // The transport keeps .part and its validator beside this stable destination.
            if (!File.Exists(archive) || !HasDigest(transfer) || !await Task.Run(() => Matches(archive, transfer), token))
            {
                var ok = await _downloads.DownloadAsync([transfer.Url], archive, transfer.FileName,
                    transfer.Sha256, status, token, 2);
                token.ThrowIfCancellationRequested();
                if (!ok || !File.Exists(archive) || !await Task.Run(() => Matches(archive, transfer), token))
                {
                    status(L10n.T("mp_download_failed_plain"));
                    return;
                }
            }
            // Extraction owns a separate directory. A dependency failure must not discard the archive.
            var work = Directory.CreateDirectory(Path.Combine(folder, Guid.NewGuid().ToString("N"))).FullName;
            var instance = await ModpackInstallerService.InstallModpackFromZipAsync(project, archive, work,
                instances, getApiKey, transfer.GameVersion, status, installedVersion, token);
            if (instance == null) return;
            Interrupted = null;
            var resolvedVersion = !string.IsNullOrWhiteSpace(instance.ModpackVersion) ? instance.ModpackVersion : installedVersion;
            installed(new(CatalogDestination.Pack, resolvedVersion, Message: string.Format(L10n.T("cb_installed_item"), project.Title)));
        }
        finally
        {
            if (token.IsCancellationRequested || Interrupted == null)
            {
                Interrupted = null;
                PackResumeStore.Complete(transfer);
                await Task.Run(() => CatalogDownloadHelper.SafeDeleteDir(folder));
            }
        }

        static bool HasDigest(PackTransfer t) => !string.IsNullOrWhiteSpace(t.Sha512)
            || !string.IsNullOrWhiteSpace(t.Sha1) || !string.IsNullOrWhiteSpace(t.Sha256);
        static bool Matches(string path, PackTransfer t) => new FileInfo(path).Length > 0
            && (string.IsNullOrWhiteSpace(t.Sha256) || Launch.ModLoaderInstaller.VerifyFileDigest(path, t.Sha256, "SHA256"))
            && ((string.IsNullOrWhiteSpace(t.Sha512) && string.IsNullOrWhiteSpace(t.Sha1))
                || CatalogDownloadHelper.VerifyExpectedDigest(path, t.Sha512, t.Sha1));
    }

    internal async Task InstallAsync(CatalogHit project, ModrinthProjectVersion? selected, CancellationToken token)
    {
        // Capture selected profile synchronously before the first await so switching profiles mid-download cannot retarget the install.
        var targetInstance = instances.GetSelectedInstance();

        if (project.Source == ContentSource.Plugin)
        {
            if (providers == null) throw new OperationCanceledException();
            started();
            if (project.ProjectType == "modpack")
            {
                using var linked = providers.Link(project, token);
                var pack = await ProviderInstall.ResolveAsync(providers, project, selected?.Id, selectedVersion(), null, linked.Token);
                var file = pack.Files.Single();
                await DownloadAndInstallModpackArchiveAsync(project, file.Url, file.Filename, pack.VersionNumber, linked.Token,
                    sha256: file.Sha256, sha512: file.Sha512, sha1: file.Sha1);
            }
            else if (targetInstance != null)
            {
                var mod = await ProviderInstall.ModAsync(providers, _downloads, project, targetInstance, selected?.Id, status, token);
                installed(new(CatalogDestination.SelectedProfile, mod.VersionNumber));
            }
            else status(L10n.T("mp_select_profile_first"));
            return;
        }

        if (!IsModpackProject(project) && IsDataPackProject(project))
        {
            status(L10n.T("cb_select_world_first"));
            return;
        }

        if (selected != null)
        {
            var file = PrimaryFile(selected);
            if (file == null) return;
            if (IsWorldProject(project))
            {
                if (targetInstance == null)
                {
                    status(L10n.T("mp_select_profile_first"));
                    return;
                }
                started();
                status(L10n.T("mp_downloading_map"));
                await DownloadAndExtractWorldAsync(
                    project,
                    targetInstance,
                    file.Url,
                    file.Filename,
                    CatalogDestination.SelectedProfile,
                    selected.VersionNumber,
                    string.Format(L10n.T("mp_installed_to"), project.Title, targetInstance.Name),
                    token,
                    sha512: file.Sha512,
                    sha1: file.Sha1,
                    sha256: file.Sha256);
                return;
            }
            if (!IsModpackProject(project) && IsModProject(project))
            {
                if (targetInstance == null)
                {
                    status(L10n.T("mp_select_profile_first"));
                    return;
                }
                var download = new ModrinthVersionDownload
                {
                    Id = selected.Id,
                    VersionNumber = selected.VersionNumber,
                    FileName = file.Filename,
                    FileUrl = file.Url,
                    Sha512 = file.Sha512,
                    Sha1 = file.Sha1,
                    Sha256 = file.Sha256,
                    GameVersions = selected.GameVersions,
                    Loaders = selected.Loaders,
                    Dependencies = selected.Dependencies
                };
                await InstallModGraphAsync(project, targetInstance, download, token, CatalogDestination.SelectedProfile);
                return;
            }
            await InstallVersionAsync(project, targetInstance, file.Url, file.Filename, selected.VersionNumber, token,
                sha512: file.Sha512, sha1: file.Sha1, sha256: file.Sha256);
            return;
        }
        if (project.Source == ContentSource.CurseForge)
        {
            var apiKey = getApiKey?.Invoke() ?? "";
            started();

            if (IsWorldProject(project))
            {
                await InstallCurseForgeWorldAsync(project, targetInstance, apiKey, token);
                return;
            }
            if (IsModpackProject(project))
            {
                status(string.Format(L10n.T("mp_fetching_modpack"), project.Title));
                var fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, selectedVersion(), null, apiKey, token);
                if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
                {
                    fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, null, null, apiKey, token);
                }
                if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
                {
                    status(string.Format(L10n.T("cb_no_download_file"), project.Title));
                    return;
                }

                var installedVer = !string.IsNullOrWhiteSpace(fileInfo.DisplayName)
                    ? fileInfo.DisplayName
                    : (fileInfo.FileId > 0 ? fileInfo.FileId.ToString() : fileInfo.FileName);
                status(string.Format(L10n.T("mp_downloading"), fileInfo.FileName));
                await DownloadAndInstallModpackArchiveAsync(project, fileInfo.DownloadUrl, fileInfo.FileName, installedVer, token,
                    sha1: fileInfo.Sha1);
                return;
            }

            await InstallCurseForgeContentToSelectedAsync(project, targetInstance, apiKey, token);
            return;
        }

        if (IsWorldProject(project))
        {
            if (targetInstance == null)
            {
                status(L10n.T("mp_select_profile_first"));
                return;
            }
            var worldVersion = await ResolveModrinthLatestAsync(project.ProjectId, selectedVersion(), Array.Empty<string>(), token);
            if (worldVersion == null || string.IsNullOrWhiteSpace(worldVersion.FileUrl))
            {
                status(string.Format(L10n.T("mp_no_compat_ver"), project.Title));
                return;
            }
            started();
            status(L10n.T("mp_downloading_map"));
            await DownloadAndExtractWorldAsync(
                project,
                targetInstance,
                worldVersion.FileUrl,
                worldVersion.FileName,
                CatalogDestination.SelectedProfile,
                worldVersion.VersionNumber,
                string.Format(L10n.T("mp_installed_to"), project.Title, targetInstance.Name),
                token,
                sha512: worldVersion.Sha512,
                sha1: worldVersion.Sha1,
                sha256: worldVersion.Sha256);
            return;
        }

        if (!IsModpackProject(project) && IsModProject(project))
        {
            if (targetInstance == null)
            {
                status(L10n.T("mp_select_profile_first"));
                return;
            }
            await InstallModGraphAsync(project, targetInstance, null, token, CatalogDestination.SelectedProfile);
            return;
        }

        if (IsModpackProject(project))
        {
            started();
            status(string.Format(L10n.T("mp_fetching_modpack"), project.Title));
        }
        var version = await ResolveModrinthLatestAsync(project.ProjectId, selectedVersion(), Array.Empty<string>(), token);
        token.ThrowIfCancellationRequested();
        if (version == null)
        {
            status(string.Format(L10n.T("mp_no_compat_ver"), project.Title));
            return;
        }
        if (!string.IsNullOrWhiteSpace(version.FileUrl))
            await InstallVersionAsync(project, targetInstance, version.FileUrl, version.FileName, version.VersionNumber, token,
                sha512: version.Sha512, sha1: version.Sha1, sha256: version.Sha256);
    }

    private Task<ModrinthVersionDownload?> ResolveModrinthLatestAsync(string projectId, string gameVersion, IReadOnlyList<string> loaders, CancellationToken token) =>
        resolveModrinthLatest != null
            ? resolveModrinthLatest(projectId, gameVersion, loaders, token)
            : ModrinthApiService.GetLatestVersionAsync(projectId, gameVersion, loaders, token);

    private string ResolveProjectType(CatalogHit project) =>
        string.IsNullOrWhiteSpace(project.ProjectType) ? projectType() : project.ProjectType;

    internal bool IsModpackProject(CatalogHit project) =>
        string.Equals(ResolveProjectType(project), "modpack", StringComparison.OrdinalIgnoreCase);

    private bool IsWorldProject(CatalogHit project) =>
        string.Equals(ResolveProjectType(project), "world", StringComparison.OrdinalIgnoreCase);

    private bool IsModProject(CatalogHit project) =>
        CatalogProjectLookup.ResolveTargetContentType(ResolveProjectType(project)) == ContentType.Mod;

    private bool IsDataPackProject(CatalogHit project) =>
        CatalogProjectLookup.ResolveTargetContentType(ResolveProjectType(project)) == ContentType.DataPack;

    private static ModrinthVersionFile? PrimaryFile(ModrinthProjectVersion version)
    {
        var file = version.Files.FirstOrDefault(f => f.IsPrimary) ?? version.Files.FirstOrDefault();
        return string.IsNullOrWhiteSpace(file?.Url) ? null : file;
    }

    private Task InstallVersionAsync(
        CatalogHit project,
        InstanceModel? targetInstance,
        string url,
        string name,
        string version,
        CancellationToken token,
        string? sha512 = null,
        string? sha1 = null,
        string? sha256 = null)
    {
        started();
        status(L10n.T("mi_installing"));
        return IsModpackProject(project)
            ? DownloadAndInstallModpackArchiveAsync(project, url, name, version, token, sha256: sha256, sha512: sha512, sha1: sha1)
            : InstallContentFileToSelectedAsync(project, targetInstance, url, name, version, cacheIcon: false, token,
                sha512: sha512, sha1: sha1, sha256: sha256);
    }

    internal static async Task<string> ExtractWorldArchiveAsync(
        string zipPath,
        string savesDir,
        string mapTitle,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var title = CatalogDownloadHelper.SanitizeFolderName(mapTitle);
        var staging = Path.Combine(savesDir, $".install-{Guid.NewGuid():N}");
        var content = Path.Combine(staging, "content");
        try
        {
            return await Task.Run(() =>
            {
                ZipHelper.SafeExtractZip(zipPath, content);
                token.ThrowIfCancellationRequested();
                var macOsxDir = Path.Combine(content, "__MACOSX");
                if (Directory.Exists(macOsxDir))
                    Directory.Delete(macOsxDir, recursive: true);

                var world = content;
                if (!File.Exists(Path.Combine(content, "level.dat")))
                {
                    // Ignore unrelated files such as a README alongside a wrapped world.
                    var candidates = Directory.EnumerateDirectories(content)
                        .Where(d => File.Exists(Path.Combine(d, "level.dat")))
                        .Take(2).ToArray();
                    if (candidates.Length != 1)
                        throw new InvalidDataException("Expected one Minecraft world containing level.dat.");
                    world = candidates[0];
                }

                // Claim the final name in one move. Another install can win the same title.
                for (int index = 0; ; index++)
                {
                    token.ThrowIfCancellationRequested();
                    var destination = Path.Combine(savesDir, index == 0 ? title : $"{title} ({index})");
                    if (Path.Exists(destination)) continue;
                    try
                    {
                        Directory.Move(world, destination);
                        return destination;
                    }
                    catch (IOException) when (Path.Exists(destination))
                    {
                        continue;
                    }
                }
            }, token);
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
            catch (Exception ex) { LauncherLog.Warn($"Could not clean world staging folder '{staging}': {ex.Message}"); }
        }
    }

    private async Task<bool> DownloadAndExtractWorldAsync(
        CatalogHit project,
        InstanceModel target,
        string downloadUrl,
        string fileName,
        CatalogDestination destination,
        string? installedVersion,
        string successMessage,
        CancellationToken token,
        string? sha512 = null,
        string? sha1 = null,
        string? sha256 = null)
    {
        var savesDir = Path.Combine(target.Path, "saves");
        var safeFileName = SanitizeTempFileName(fileName, "map.zip");
        var tempZip = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_{safeFileName}");
        try
        {
            var downloaded = await StreamDownloadAsync(new[] { downloadUrl }, tempZip, safeFileName, token,
                sha512: sha512, sha1: sha1, sha256: sha256);
            if (token.IsCancellationRequested || !downloaded)
            {
                if (!token.IsCancellationRequested)
                    status(string.Format(L10n.T("cb_failed_map"), project.Title));
                return false;
            }

            status(L10n.T("cb_extracting_map"));
            string destMapDir;
            try
            {
                destMapDir = await ExtractWorldArchiveAsync(tempZip, savesDir, project.Title, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LauncherLog.Error("Failed to extract map", ex);
                status(string.Format(L10n.T("cb_failed_map"), project.Title));
                return false;
            }

            ContentInstalledRegistry.MarkInstalled(target.Path, project.ProjectId, Path.GetFileName(destMapDir), project.Source);
            installed(new(destination, installedVersion, successMessage));
            return true;
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); }
            catch (Exception ex) { LauncherLog.Error($"Failed to clean temp map archive '{tempZip}': {ex.Message}"); }
        }
    }

    private async Task InstallCurseForgeWorldAsync(CatalogHit project, InstanceModel? targetInstance, string apiKey, CancellationToken token)
    {
        if (targetInstance == null)
        {
            status(L10n.T("mp_select_profile_first"));
            return;
        }
        status(L10n.T("cb_fetching_map"));
        var fileInfo = await CurseForgeApiService.GetLatestMapFileAsync(project.ProjectId, selectedVersion(), apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
        {
            status(string.Format(L10n.T("cb_no_map_file"), project.Title));
            return;
        }
        status(L10n.T("mp_downloading_map"));
        await DownloadAndExtractWorldAsync(
            project,
            targetInstance,
            fileInfo.DownloadUrl,
            fileInfo.FileName,
            CatalogDestination.SelectedProfile,
            null,
            string.Format(L10n.T("mp_installed_to"), project.Title, targetInstance.Name),
            token,
            sha1: fileInfo.Sha1);
    }

    internal static string SanitizeTempFileName(string? fileName, string fallback = "download.bin")
    {
        var leaf = Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(leaf) || leaf is "." or "..")
            return fallback;

        return WindowsPathSafety.SanitizeSegment(leaf, fallback);
    }

    private async Task InstallCurseForgeContentToSelectedAsync(CatalogHit project, InstanceModel? targetInstance, string apiKey, CancellationToken token)
    {
        if (targetInstance == null)
        {
            status(L10n.T("mp_select_profile_first"));
            return;
        }

        if (IsDataPackProject(project))
        {
            status(L10n.T("cb_select_world_first"));
            return;
        }

        if (IsModProject(project))
        {
            await InstallModGraphAsync(project, targetInstance, null, token, CatalogDestination.SelectedProfile);
            return;
        }

        status(string.Format(L10n.T("cb_fetching_details"), project.Title));
        var fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, targetInstance.Version, targetInstance.LoaderType, apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
            fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, targetInstance.Version, null, apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
            fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, null, null, apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
        {
            status(string.Format(L10n.T("mp_no_compat_file"), project.Title));
            return;
        }

        var cfVersion = !string.IsNullOrWhiteSpace(fileInfo.DisplayName)
            ? fileInfo.DisplayName
            : (fileInfo.FileId > 0 ? fileInfo.FileId.ToString() : fileInfo.FileName);
        status(string.Format(L10n.T("mp_downloading"), fileInfo.FileName));
        await InstallContentFileToSelectedAsync(project, targetInstance, fileInfo.DownloadUrl, fileInfo.FileName, cfVersion, cacheIcon: true, token,
            sha1: fileInfo.Sha1);
    }

    private async Task InstallContentFileToSelectedAsync(
        CatalogHit project,
        InstanceModel? targetInstance,
        string downloadUrl,
        string fileName,
        string? version,
        bool cacheIcon,
        CancellationToken token,
        string? sha512 = null,
        string? sha1 = null,
        string? sha256 = null)
    {
        if (targetInstance == null)
        {
            status(L10n.T("mp_select_profile_first"));
            return;
        }
        if (IsDataPackProject(project))
        {
            status(L10n.T("cb_select_world_first"));
            return;
        }
        var targetDir = InstanceContentService.ResolveProjectTargetDir(targetInstance, project.ProjectType, projectType());
        var sanitizedFileName = CatalogDownloadHelper.SanitizeFileName(fileName);
        if (string.IsNullOrWhiteSpace(sanitizedFileName) || !WindowsPathSafety.IsSinglePathSegment(sanitizedFileName))
            throw new InvalidDataException($"Invalid target file name: '{fileName}'");
        var operation = Path.GetFileName(targetDir) == "mods" ? Plugins.PluginOperations.BeginMod(targetInstance, project.ProjectId, sanitizedFileName) : null;
        fileName = CatalogDownloadHelper.SanitizeFileName(operation?.Value ?? sanitizedFileName);
        if (string.IsNullOrWhiteSpace(fileName) || !WindowsPathSafety.IsSinglePathSegment(fileName))
            throw new InvalidDataException($"Invalid target file name: '{fileName}'");
        Directory.CreateDirectory(targetDir);
        var destPath = Path.Combine(targetDir, fileName);
        var downloaded = await StreamDownloadAsync(new[] { downloadUrl }, destPath, fileName, token,
            sha512: sha512, sha1: sha1, sha256: sha256);
        if (token.IsCancellationRequested) return;
        if (!downloaded)
        {
            status(L10n.T("mp_download_failed_plain"));
            return;
        }
        targetInstance.Operations?.Complete(operation);
        if (cacheIcon)
        {
            await CatalogDownloadHelper.CacheProjectIconAsync(project.IconUrl, project.ProjectId, destPath, includeFileNameKey: true, token);
        }
        ContentInstalledRegistry.MarkInstalled(targetInstance.Path, project.ProjectId, Path.GetFileName(destPath), project.Source);
        var msg = string.Format(L10n.T("mp_installed_to"), project.Title, targetInstance.Name);
        installed(new(CatalogDestination.SelectedProfile, version, Message: msg));
        status(msg);
    }

    internal async Task InstallToTargetAsync(CatalogHit project, InstanceModel target, string effectiveVersion,
        string world, ModrinthProjectVersion? selected, CancellationToken token)
    {
        if (project.Source == ContentSource.Plugin)
        {
            if (providers == null || project.ProjectType != "mod") throw new OperationCanceledException();
            started();
            var mod = await ProviderInstall.ModAsync(providers, _downloads, project, target, selected?.Id, status, token);
            installed(new(CatalogDestination.TargetFile, mod.VersionNumber));
            return;
        }
        var itemType = CatalogProjectLookup.ResolveTargetContentType(
            string.IsNullOrWhiteSpace(project.ProjectType) ? projectType() : project.ProjectType);
        if (itemType == ContentType.DataPack && string.IsNullOrWhiteSpace(world))
        {
            status(L10n.T("cb_select_world_first"));
            return;
        }

        if (selected != null)
        {
            var file = PrimaryFile(selected);
            if (file == null)
            {
                status(string.Format(L10n.T("cb_no_download_file"), project.Title));
                return;
            }
            started();
            status(L10n.T("mi_installing"));
            var download = new ModrinthVersionDownload
            {
                Id = selected.Id, VersionNumber = selected.VersionNumber, FileName = file.Filename, FileUrl = file.Url,
                Sha512 = file.Sha512, Sha1 = file.Sha1, Sha256 = file.Sha256,
                GameVersions = selected.GameVersions, Loaders = selected.Loaders, Dependencies = selected.Dependencies
            };
            if (itemType == ContentType.Mod)
                await InstallModGraphAsync(project, target, download, token);
            else if (itemType == ContentType.World)
                await DownloadAndExtractWorldAsync(project, target, file.Url, file.Filename, CatalogDestination.TargetWorld, selected.VersionNumber, string.Format(L10n.T("cb_installed_worlds"), project.Title), token,
                    sha512: file.Sha512, sha1: file.Sha1, sha256: file.Sha256);
            else
                await InstallTargetFileAsync(project, target, itemType, world, download, false, token);
            return;
        }

        if (itemType == ContentType.Mod)
        {
            await InstallModGraphAsync(project, target, null, token);
            return;
        }
        var gameVersion = !string.IsNullOrWhiteSpace(effectiveVersion) ? effectiveVersion : (target.Version ?? "");
        if (itemType == ContentType.World)
        {
            if (project.Source == ContentSource.CurseForge)
            {
                await InstallCurseForgeWorldToTargetAsync(project, target, gameVersion, token);
                return;
            }

            started();
            DiscordPresenceService.SetInstallingContent(project.Title);
            status(string.Format(L10n.T("cb_resolving_for"), project.Title));
            var worldVersion = await ResolveModrinthLatestAsync(project.ProjectId, gameVersion, Array.Empty<string>(), token);
            if (worldVersion == null || string.IsNullOrWhiteSpace(worldVersion.FileUrl))
            {
                status(string.Format(L10n.T("mp_no_compat_ver"), project.Title));
                return;
            }
            status(string.Format(L10n.T("cb_downloading_item"), project.Title));
            await DownloadAndExtractWorldAsync(
                project,
                target,
                worldVersion.FileUrl,
                worldVersion.FileName,
                CatalogDestination.TargetWorld,
                worldVersion.VersionNumber,
                string.Format(L10n.T("cb_installed_worlds"), project.Title),
                token,
                sha512: worldVersion.Sha512,
                sha1: worldVersion.Sha1,
                sha256: worldVersion.Sha256);
            return;
        }

        if (project.Source == ContentSource.CurseForge)
        {
            await InstallCurseForgeContentToTargetAsync(project, target, itemType, gameVersion, world, token);
            return;
        }

        started();
        DiscordPresenceService.SetInstallingContent(project.Title);
        status(string.Format(L10n.T("cb_resolving_for"), project.Title));

        var loaders = Array.Empty<string>();
        var version = await ResolveModrinthLatestAsync(project.ProjectId, gameVersion, loaders, token);
        if (version == null || string.IsNullOrWhiteSpace(version.FileUrl))
        {
            status(string.Format(L10n.T("mp_no_compat_ver"), project.Title));
            return;
        }
        await InstallTargetFileAsync(project, target, itemType, world, version, true, token);
    }

    private async Task InstallTargetFileAsync(CatalogHit project, InstanceModel target, ContentType itemType,
        string world, ModrinthVersionDownload version, bool announce, CancellationToken token)
    {
        var targetFolder = itemType.InstallFolder(target.Path, world);
        Directory.CreateDirectory(targetFolder);
        var fileName = CatalogDownloadHelper.SanitizeFileName(version.FileName);
        if (string.IsNullOrWhiteSpace(fileName) || !WindowsPathSafety.IsSinglePathSegment(fileName))
            throw new InvalidDataException($"Invalid target file name: '{version.FileName}'");
        var dest = Path.Combine(targetFolder, fileName);

        if (announce) status(string.Format(L10n.T("mp_downloading"), fileName));
        var downloaded = await StreamDownloadAsync(new[] { version.FileUrl }, dest, fileName, token,
            sha512: version.Sha512, sha1: version.Sha1, sha256: version.Sha256);
        if (token.IsCancellationRequested) return;
        if (!downloaded)
        {
            status(string.Format(L10n.T("cb_download_failed"), version.FileName));
            return;
        }

        if (itemType is ContentType.Shader or ContentType.DataPack)
            await CatalogDownloadHelper.CacheProjectIconAsync(project.IconUrl, project.ProjectId, dest, includeFileNameKey: false, token);

        ContentInstalledRegistry.MarkInstalled(target.Path, project.ProjectId, Path.GetFileName(dest), project.Source,
            itemType == ContentType.DataPack ? world : "");
        installed(new(CatalogDestination.TargetFile, version.VersionNumber,
            string.Format(L10n.T("cb_installed_file"), project.Title, version.FileName)));
    }

    private async Task InstallCurseForgeWorldToTargetAsync(
        CatalogHit project,
        InstanceModel target,
        string gameVersion,
        CancellationToken token)
    {
        var apiKey = getApiKey?.Invoke() ?? "";
        started();
        status(L10n.T("cb_fetching_map"));

        var fileInfo = await CurseForgeApiService.GetLatestMapFileAsync(project.ProjectId, gameVersion, apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
        {
            status(string.Format(L10n.T("cb_no_map_file"), project.Title));
            return;
        }

        status(string.Format(L10n.T("cb_downloading_item"), project.Title));
        await DownloadAndExtractWorldAsync(
            project,
            target,
            fileInfo.DownloadUrl,
            fileInfo.FileName,
            CatalogDestination.TargetWorld,
            null,
            string.Format(L10n.T("cb_installed_worlds"), project.Title),
            token,
            sha1: fileInfo.Sha1);
    }

    private async Task InstallCurseForgeContentToTargetAsync(
        CatalogHit project,
        InstanceModel target,
        ContentType itemType,
        string gameVersion,
        string world, CancellationToken token)
    {
        var apiKey = getApiKey?.Invoke() ?? "";
        started();
        status(string.Format(L10n.T("cb_fetching_details"), project.Title));

        var loader = itemType == ContentType.Mod ? target.LoaderType : null;
        var fileInfo = await CurseForgeApiService.GetLatestProjectFileAsync(project.ProjectId, gameVersion, loader, apiKey, token);
        if (fileInfo == null || string.IsNullOrWhiteSpace(fileInfo.DownloadUrl))
        {
            status(string.Format(L10n.T("cb_no_download_file"), project.Title));
            return;
        }

        status(L10n.T("mi_installing"));
        var targetDir = itemType.InstallFolder(target.Path, world);
        Directory.CreateDirectory(targetDir);
        var safeFileName = CatalogDownloadHelper.SanitizeFileName(fileInfo.FileName);
        if (string.IsNullOrWhiteSpace(safeFileName) || !WindowsPathSafety.IsSinglePathSegment(safeFileName))
            throw new InvalidDataException($"Invalid target file name: '{fileInfo.FileName}'");
        var destPath = Path.Combine(targetDir, safeFileName);

        var downloaded = await StreamDownloadAsync(new[] { fileInfo.DownloadUrl }, destPath, safeFileName, token,
            sha1: fileInfo.Sha1);
        if (token.IsCancellationRequested || !downloaded)
        {
            if (!token.IsCancellationRequested)
                status(string.Format(L10n.T("cb_failed_download"), project.Title));
            return;
        }

        if (itemType is ContentType.Shader or ContentType.DataPack)
            await CatalogDownloadHelper.CacheProjectIconAsync(project.IconUrl, project.ProjectId, destPath, includeFileNameKey: false, token);

        ContentInstalledRegistry.MarkInstalled(target.Path, project.ProjectId, Path.GetFileName(destPath), project.Source,
                itemType == ContentType.DataPack ? world : "");
        installed(new(CatalogDestination.TargetContent, Message: string.Format(L10n.T("cb_installed_item"), project.Title)));
    }

    internal static async Task<(ModInstallResult Result, ModrinthVersionDownload? Version, string Message)> InstallModGraphCoreAsync(
        CatalogHit project,
        InstanceModel target,
        ModrinthVersionDownload? selected,
        Func<string>? getApiKey,
        Action<string> status,
        CancellationToken token,
        Func<ModrinthDependency, CancellationToken, Task<ModrinthVersionDownload?>>? resolveOverride = null,
        Func<ModrinthVersionDownload, string, CancellationToken, Task<bool>>? downloadOverride = null)
    {
        var game = target.Version ?? "";
        var loaders = CatalogMergeHelper.MapLoaders(target.LoaderType);
        var provider = project.Source;
        var key = provider == ContentSource.CurseForge ? getApiKey?.Invoke() : null;
        Task<ModrinthVersionDownload?> Resolve(ModrinthDependency dependency, CancellationToken ct) =>
            resolveOverride != null
                ? resolveOverride(dependency, ct)
                : provider == ContentSource.CurseForge
                    ? CurseForgeApiService.GetCompatibleModAsync(dependency.ProjectId, game, target.LoaderType, key, ct)
                    : ModrinthApiService.GetLatestVersionAsync(dependency.ProjectId, game, loaders, ct, dependency.VersionId);
        Task<bool> Download(ModrinthVersionDownload file, string path, CancellationToken ct) =>
            downloadOverride != null
                ? downloadOverride(file, path, ct)
                : CatalogDownloadHelper.StreamDownloadAsync([file.FileUrl], path, file.FileName, sha256Hex: file.Sha256, status, ct, maxRounds: 2);

        status(string.Format(L10n.T("cb_resolving_for"), project.Title));
        var version = selected ?? await Resolve(new ModrinthDependency { ProjectId = project.ProjectId }, token);
        token.ThrowIfCancellationRequested();
        var result = version == null
            ? new ModInstallResult(ModInstallStatus.Incompatible, project.ProjectId)
            : await RequiredModInstaller.InstallAsync(target.Path, provider, project.ProjectId, version, game, loaders,
                Resolve, Download, token, target);
        version = result.Published ?? version;
        var message = result.Status switch
        {
            ModInstallStatus.FileConflict => L10n.T("cp_duplicate") + ": " + result.ProjectId,
            ModInstallStatus.Cancelled => L10n.T("install_cancelled"),
            ModInstallStatus.MissingRequiredDependency => string.Format(L10n.T("cb_required_missing"), result.ProjectId),
            ModInstallStatus.Incompatible => string.Format(L10n.T("mp_no_compat_ver"), result.ProjectId),
            ModInstallStatus.Installed when result.Dependencies > 0 => string.Format(L10n.T("cb_installed_deps"), project.Title, result.Dependencies),
            ModInstallStatus.Installed => string.Format(L10n.T("cb_installed_item"), project.Title),
            _ => string.Format(L10n.T("cb_download_failed"), result.ProjectId)
        };
        if (result.Status != ModInstallStatus.Installed && !string.IsNullOrWhiteSpace(result.BackupPath))
            message += " (" + result.BackupPath + ")";
        status(message);
        return (result, version, message);
    }

    private async Task InstallModGraphAsync(CatalogHit project, InstanceModel target,
        ModrinthVersionDownload? selected, CancellationToken token,
        CatalogDestination destination = CatalogDestination.TargetFile)
    {
        started();
        DiscordPresenceService.SetInstallingContent(project.Title);
        var (result, version, message) = await InstallModGraphCoreAsync(
            project, target, selected, getApiKey, status, token,
            downloadOverride: (file, path, ct) => StreamDownloadAsync([file.FileUrl], path, file.FileName, ct,
                sha512: file.Sha512, sha1: file.Sha1, sha256: file.Sha256));
        if (result.Status != ModInstallStatus.Installed) return;
        installed(new(destination, version!.VersionNumber, message));
    }
}

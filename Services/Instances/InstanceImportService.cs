using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.Services.Instances;

namespace ZenithLauncher.Services;

public enum ImportSourceKind
{
    None,
    Prism,
    MultiMC,
    CurseForge,
    Modrinth,
    Vanilla,
    Archive,
    Generic,
    Single,
}

public sealed record FoundInstance(
    string Name,
    string McVersion,
    string LoaderType,
    string LoaderBuild,
    int MaxMemMb,
    string JavaPath,
    string JvmArgs,
    string SourceDir,
    string PackRootDir = "");

public sealed record ImportResult(
    int Imported,
    int Skipped,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Universal instance import engine supporting:
/// - Prism Launcher & MultiMC instance folders, root directories, or zip exports
/// - Modrinth modpack archives (.mrpack) and uncompressed folders
/// - CurseForge modpack archives (.zip) and uncompressed folders
/// - Vanilla .minecraft root or version directories
/// - Generic folders or zip archives with mods, config, saves, options
/// Auto-detects Minecraft version and modloader from configs, mod jars, or logs.
/// </summary>
public static class InstanceImportService
{
    private static readonly string[] CopyDirs =
    {
        "mods", "coremods", "config", "defaultconfigs", "saves", "resourcepacks",
        "shaderpacks", "scripts", "kubejs", "datapacks", "openloader", "schematics",
        "journeymap", "xaero", "patchouli_books", "local"
    };

    private static readonly string[] CopyFiles =
    {
        "options.txt", "optionsof.txt", "servers.dat", "servers.dat_old"
    };

    public static ImportSourceKind Detect(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path))
                return ImportSourceKind.None;

            if (File.Exists(path))
            {
                var ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext is ".zip" or ".mrpack")
                    return ImportSourceKind.Archive;
                return ImportSourceKind.None;
            }

            if (!Directory.Exists(path))
                return ImportSourceKind.None;

            if (File.Exists(Path.Combine(path, "prismlauncher.cfg")))
                return ImportSourceKind.Prism;
            if (File.Exists(Path.Combine(path, "multimc.cfg")))
                return ImportSourceKind.MultiMC;
            if (File.Exists(Path.Combine(path, "instance.cfg")) && File.Exists(Path.Combine(path, "mmc-pack.json")))
                return ImportSourceKind.Single;
            if (File.Exists(Path.Combine(path, "modrinth.index.json")))
                return ImportSourceKind.Modrinth;
            if (File.Exists(Path.Combine(path, "manifest.json")))
                return ImportSourceKind.CurseForge;
            if (Directory.Exists(Path.Combine(path, "versions")) || File.Exists(Path.Combine(path, "launcher_profiles.json")))
                return ImportSourceKind.Vanilla;

            if (Directory.Exists(Path.Combine(path, "mods")) ||
                Directory.Exists(Path.Combine(path, "config")) ||
                Directory.Exists(Path.Combine(path, "saves")) ||
                File.Exists(Path.Combine(path, "options.txt")) ||
                File.Exists(Path.Combine(path, "instance.cfg")))
                return ImportSourceKind.Generic;
        }
        catch { }
        return ImportSourceKind.None;
    }

    public static IReadOnlyList<FoundInstance> Scan(string path)
    {
        var out_ = new List<FoundInstance>();
        try
        {
            if (File.Exists(path))
            {
                var inst = ReadArchiveInstance(path);
                if (inst != null) out_.Add(inst);
                return out_;
            }

            var kind = Detect(path);
            var fallbackName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

            switch (kind)
            {
                case ImportSourceKind.Single:
                case ImportSourceKind.Prism when File.Exists(Path.Combine(path, "instance.cfg")):
                case ImportSourceKind.MultiMC when File.Exists(Path.Combine(path, "instance.cfg")):
                    var single = MultiMcPrismImporter.ReadInstanceDir(path, fallbackName);
                    if (single != null) out_.Add(single);
                    break;

                case ImportSourceKind.Prism:
                case ImportSourceKind.MultiMC:
                    var instancesDir = Path.Combine(path, "instances");
                    if (Directory.Exists(instancesDir))
                    {
                        foreach (var dir in Directory.GetDirectories(instancesDir).OrderBy(d => d))
                        {
                            var found = MultiMcPrismImporter.ReadInstanceDir(dir, Path.GetFileName(dir));
                            if (found != null) out_.Add(found);
                        }
                    }
                    break;

                case ImportSourceKind.Modrinth:
                    var mr = ModrinthPackImporter.ReadDir(path, fallbackName);
                    if (mr != null) out_.Add(mr);
                    break;

                case ImportSourceKind.CurseForge:
                    var cf = CurseForgePackImporter.ReadDir(path, fallbackName);
                    if (cf != null) out_.Add(cf);
                    break;

                case ImportSourceKind.Vanilla:
                    out_.AddRange(VanillaAndGenericImporter.ScanVanillaDir(path));
                    break;

                case ImportSourceKind.Generic:
                    var gen = VanillaAndGenericImporter.ReadGenericDir(path, fallbackName);
                    if (gen != null) out_.Add(gen);
                    break;
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"InstanceImportService.Scan error: {ex.Message}");
        }
        return out_;
    }

    public static async Task<ImportResult> ImportFromUrlAsync(
        IInstanceService svc,
        string url,
        CancellationToken ct = default,
        string? customName = null,
        string? customIconPath = null,
        string? group = null,
        IProgress<double>? progress = null,
        string? curseForgeApiKey = null)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(L10n.T("imp_url_invalid"));
        }

        var ext = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        if (ext is not (".zip" or ".mrpack"))
            ext = ".zip";

        var tempArchive = Path.Combine(Path.GetTempPath(), $"ZenithImport_{Guid.NewGuid():N}{ext}");
        try
        {
            await ResilientDownloadService.DownloadFileAsync(new[] { uri.AbsoluteUri }, tempArchive, ct: ct, progress: progress);
            return await ImportAsync(svc, tempArchive, ct, customName, customIconPath, group, curseForgeApiKey);
        }
        finally
        {
            try { if (File.Exists(tempArchive)) File.Delete(tempArchive); } catch { }
        }
    }

    public static async Task<ImportResult> ImportAsync(
        IInstanceService svc,
        string path,
        CancellationToken ct = default,
        string? customName = null,
        string? customIconPath = null,
        string? group = null,
        string? curseForgeApiKey = null)
    {
        string? tempExtractDir = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            var targetPath = path;
            if (File.Exists(path))
            {
                var ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext == ".rar")
                    throw new InvalidOperationException(L10n.T("imp_rar_unsupported"));

                tempExtractDir = Path.Combine(Path.GetTempPath(), "ZenithImport_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempExtractDir);
                ZipHelper.SafeExtractZip(path, tempExtractDir, overwriteFiles: true);
                targetPath = tempExtractDir;
            }

            var found = Scan(targetPath);
            if (found.Count == 0 && tempExtractDir != null)
            {
                // In case archive had a single root folder inside (ignoring macOS resource metadata)
                var subDirs = Directory.GetDirectories(tempExtractDir)
                    .Where(d => !string.Equals(Path.GetFileName(d), "__MACOSX", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (subDirs.Length == 1)
                {
                    found = Scan(subDirs[0]);
                }
            }

            ct.ThrowIfCancellationRequested();
            var warnings = new List<string>();
            if (found.Count == 0)
                return new ImportResult(0, 0, warnings);

            int imported = 0, skipped = 0;
            var normalizedGroup = group?.Trim() ?? "";
            using var mutationScope = svc.BeginExternalMutationScope();
            foreach (var f in found)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var mcVer = !string.IsNullOrWhiteSpace(f.McVersion) ? f.McVersion : "1.20.1";
                    var loaderType = !string.IsNullOrWhiteSpace(f.LoaderType) ? f.LoaderType : "Vanilla";
                    var loaderBuild = f.LoaderBuild ?? "";

                    var baseName = found.Count == 1 && !string.IsNullOrWhiteSpace(customName)
                        ? customName.Trim()
                        : f.Name;
                    var name = UniqueName(svc, baseName);
                    using var stage = new ProfileStage(name, mcVer, loaderType, loaderBuild);
                    var inst = stage.Profile;
                    if (f.MaxMemMb >= 512) inst.RamMb = f.MaxMemMb;
                    if (!string.IsNullOrWhiteSpace(f.JavaPath)) inst.CustomJavaPath = f.JavaPath;
                    if (!string.IsNullOrWhiteSpace(f.JvmArgs)) inst.JvmArgs = f.JvmArgs;
                    if (!string.IsNullOrWhiteSpace(normalizedGroup)) inst.Group = normalizedGroup;

                    if (!Directory.Exists(f.SourceDir)) throw new DirectoryNotFoundException(f.SourceDir);
                    var packRoot = !string.IsNullOrWhiteSpace(f.PackRootDir) ? f.PackRootDir : f.SourceDir;
                    var isPackOverrideDir = !string.IsNullOrWhiteSpace(f.PackRootDir) &&
                        !string.Equals(
                            Path.TrimEndingDirectorySeparator(Path.GetFullPath(f.SourceDir)),
                            Path.TrimEndingDirectorySeparator(Path.GetFullPath(f.PackRootDir)),
                            StringComparison.OrdinalIgnoreCase);

                    if (isPackOverrideDir)
                        Catalog.ModpackInstallerService.CopyDirectoryRecursive(f.SourceDir, inst.Path, ct);
                    else
                        CopyUserContent(f.SourceDir, inst.Path, ct);

                    var clientOverrides = Path.Combine(packRoot, "client-overrides");
                    if (Directory.Exists(clientOverrides) &&
                        !string.Equals(
                            Path.TrimEndingDirectorySeparator(Path.GetFullPath(clientOverrides)),
                            Path.TrimEndingDirectorySeparator(Path.GetFullPath(f.SourceDir)),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        Catalog.ModpackInstallerService.CopyDirectoryRecursive(clientOverrides, inst.Path, ct);
                    }

                    var modrinthIndex = Path.Combine(packRoot, "modrinth.index.json");
                    if (File.Exists(modrinthIndex))
                    {
                        using var index = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(modrinthIndex, ct));
                        var downloaded = await RequiredPackFiles.ModrinthAsync(index.RootElement, inst.Path, ct, packName: name);
                        var packVersion = index.RootElement.TryGetProperty("versionId", out var vid) && vid.ValueKind == System.Text.Json.JsonValueKind.String
                            ? vid.GetString() ?? "" : "";
                        var tracked = Catalog.ModpackUpdateService.EnumerateRelativeFiles(inst.Path).Concat(downloaded);
                        Catalog.ModpackUpdateService.SaveTrackedFiles(inst.Path, packVersion, tracked);
                    }
                    else if (File.Exists(Path.Combine(packRoot, "manifest.json")))
                    {
                        using var index = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(packRoot, "manifest.json"), ct));
                        var downloaded = await RequiredPackFiles.CurseForgeAsync(index.RootElement, inst.Path, curseForgeApiKey, ct, packName: name);
                        var packVersion = index.RootElement.TryGetProperty("version", out var ver) && ver.ValueKind == System.Text.Json.JsonValueKind.String
                            ? ver.GetString() ?? "" : "";
                        var tracked = Catalog.ModpackUpdateService.EnumerateRelativeFiles(inst.Path).Concat(downloaded);
                        Catalog.ModpackUpdateService.SaveTrackedFiles(inst.Path, packVersion, tracked);
                    }

                    ApplyInstanceIcon(inst, f.SourceDir, packRoot, tempExtractDir, customIconPath);
                    stage.Publish(svc, ct);
                    imported++;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    warnings.Add($"{f.Name}: {ex.Message}");
                    skipped++;
                }
            }
            return new ImportResult(imported, skipped, warnings);
        }
        finally
        {
            if (tempExtractDir != null && Directory.Exists(tempExtractDir))
            {
                try { Directory.Delete(tempExtractDir, true); } catch { }
            }
        }
    }

    private static FoundInstance? ReadArchiveInstance(string zipPath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var name = Path.GetFileNameWithoutExtension(zipPath);

            if (ModrinthPackImporter.TryReadArchive(archive, zipPath, name, out var mr))
                return mr;
            if (CurseForgePackImporter.TryReadArchive(archive, zipPath, name, out var cf))
                return cf;
            if (MultiMcPrismImporter.TryReadArchive(archive, zipPath, name, out var mmc))
                return mmc;

            return VanillaAndGenericImporter.ReadArchiveFallback(archive, zipPath, name);
        }
        catch { return null; }
    }

    private static void ApplyInstanceIcon(InstanceModel inst, string sourceDir, string? packRoot, string? extractRoot, string? customIconPath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(customIconPath) && File.Exists(customIconPath))
            {
                var ext = Path.GetExtension(customIconPath);
                if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
                var dest = Path.Combine(inst.Path, $"icon{ext}");
                Directory.CreateDirectory(inst.Path);
                File.Copy(customIconPath, dest, true);
                inst.IconPath = dest;
                return;
            }

            string? candidate = FindIconInCandidates(
                sourceDir,
                packRoot,
                Path.GetDirectoryName(sourceDir),
                extractRoot);
            if (!string.IsNullOrEmpty(candidate))
            {
                var dest = Path.Combine(inst.Path, Path.GetFileName(candidate));
                Directory.CreateDirectory(inst.Path);
                File.Copy(candidate, dest, true);
                inst.IconPath = dest;
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Instance import: failed to copy icon: {ex.Message}");
        }
    }

    private static string? FindIconInCandidates(params string?[] dirs)
    {
        string[] exts = { ".png", ".jpg", ".jpeg", ".webp", ".ico" };
        foreach (var dir in dirs)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            foreach (var ext in exts)
            {
                var path = Path.Combine(dir, "icon" + ext);
                if (File.Exists(path)) return path;
            }
        }
        return null;
    }

    private static void CopyUserContent(string gameDir, string destRoot, CancellationToken ct)
    {
        foreach (var sub in CopyDirs)
        {
            ct.ThrowIfCancellationRequested();
            var src = Path.Combine(gameDir, sub);
            if (Directory.Exists(src)) Catalog.ModpackInstallerService.CopyDirectoryRecursive(src, Path.Combine(destRoot, sub), ct);
        }
        foreach (var file in CopyFiles)
        {
            ct.ThrowIfCancellationRequested();
            var src = Path.Combine(gameDir, file);
            if (File.Exists(src)) File.Copy(src, Path.Combine(destRoot, file), true);
        }
    }

    private static string UniqueName(IInstanceService svc, string baseName)
    {
        var existing = svc.GetInstances().Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(baseName)) return baseName;
        for (var i = 2; ; i++)
        {
            var candidate = $"{baseName} ({i})";
            if (!existing.Contains(candidate)) return candidate;
        }
    }
}

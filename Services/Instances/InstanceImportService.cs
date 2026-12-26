using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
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

    private static readonly HashSet<string> ProtectedImportNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zenith-installed.json",
        ".zenith-modpack-files.json",
        ".zenith_backups",
        "instance.json"
    };

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly Dictionary<string, string> AllowedLoaderTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Vanilla"] = "Vanilla",
        ["Fabric"] = "Fabric",
        ["Forge"] = "Forge",
        ["NeoForge"] = "NeoForge",
        ["Quilt"] = "Quilt",
        ["OptiFine"] = "OptiFine"
    };

    private static readonly Regex SafeVersionTokenRegex = new(@"^[A-Za-z0-9._+-]{1,64}$", RegexOptions.Compiled);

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
        if (!IsSafeHttpsRemoteUrl(url, out var uri))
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
            DeleteTempFileBestEffort(tempArchive);
            DeleteTempFileBestEffort(tempArchive + ".part");
            DeleteTempFileBestEffort(tempArchive + ".part.validator");
        }
    }

    private static void DeleteTempFileBestEffort(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException ex)
        {
            LauncherLog.Warn($"Import temp cleanup failed for '{path}': {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            LauncherLog.Warn($"Import temp cleanup failed for '{path}': {ex.Message}");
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
                    var mcVer = !string.IsNullOrWhiteSpace(f.McVersion) ? f.McVersion.Trim() : "1.20.1";
                    ValidateVersionToken(mcVer, "Minecraft version");

                    var rawLoaderType = !string.IsNullOrWhiteSpace(f.LoaderType) ? f.LoaderType.Trim() : "Vanilla";
                    if (!AllowedLoaderTypes.TryGetValue(rawLoaderType, out var loaderType))
                        throw new InvalidDataException($"Unsupported loader type: '{rawLoaderType}'.");

                    var loaderBuild = (f.LoaderBuild ?? "").Trim();
                    if (loaderBuild.Length > 0)
                        ValidateVersionToken(loaderBuild, "loader version");

                    var baseName = found.Count == 1 && !string.IsNullOrWhiteSpace(customName)
                        ? customName.Trim()
                        : f.Name;
                    var name = UniqueName(svc, baseName);
                    using var stage = new ProfileStage(name, mcVer, loaderType, loaderBuild);
                    var inst = stage.Profile;
                    if (f.MaxMemMb >= 512) inst.RamMb = f.MaxMemMb;
                    if (!string.IsNullOrWhiteSpace(f.JavaPath))
                        warnings.Add($"{f.Name}: Ignored custom Java path from imported profile.");
                    if (!string.IsNullOrWhiteSpace(f.JvmArgs))
                    {
                        var (safeJvmArgs, droppedFlags) = SanitizeImportedJvmArgs(f.JvmArgs);
                        if (!string.IsNullOrWhiteSpace(safeJvmArgs))
                            inst.JvmArgs = safeJvmArgs;
                        if (droppedFlags > 0)
                            warnings.Add($"{f.Name}: Removed {droppedFlags} disallowed JVM argument(s) from imported profile.");
                    }
                    if (!string.IsNullOrWhiteSpace(normalizedGroup)) inst.Group = normalizedGroup;

                    if (!Directory.Exists(f.SourceDir)) throw new DirectoryNotFoundException(f.SourceDir);
                    var packRoot = !string.IsNullOrWhiteSpace(f.PackRootDir) ? f.PackRootDir : f.SourceDir;
                    var isPackOverrideDir = !string.IsNullOrWhiteSpace(f.PackRootDir) &&
                        !string.Equals(
                            Path.TrimEndingDirectorySeparator(Path.GetFullPath(f.SourceDir)),
                            Path.TrimEndingDirectorySeparator(Path.GetFullPath(f.PackRootDir)),
                            StringComparison.OrdinalIgnoreCase);

                    if (isPackOverrideDir)
                        SafeCopyDirectoryRecursive(f.SourceDir, inst.Path, inst.Path, ct);
                    else
                        CopyUserContent(f.SourceDir, inst.Path, ct);

                    var clientOverrides = Path.Combine(packRoot, "client-overrides");
                    if (Directory.Exists(clientOverrides) &&
                        !string.Equals(
                            Path.TrimEndingDirectorySeparator(Path.GetFullPath(clientOverrides)),
                            Path.TrimEndingDirectorySeparator(Path.GetFullPath(f.SourceDir)),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        SafeCopyDirectoryRecursive(clientOverrides, inst.Path, inst.Path, ct);
                    }

                    var modrinthIndex = Path.Combine(packRoot, "modrinth.index.json");
                    if (File.Exists(modrinthIndex))
                    {
                        using var index = System.Text.Json.JsonDocument.Parse(ReadBoundedText(modrinthIndex));
                        var downloaded = await RequiredPackFiles.ModrinthAsync(index.RootElement, inst.Path, ct, packName: name);
                        var packVersion = index.RootElement.TryGetProperty("versionId", out var vid) && vid.ValueKind == System.Text.Json.JsonValueKind.String
                            ? vid.GetString() ?? "" : "";
                        var tracked = Catalog.ModpackUpdateService.EnumerateRelativeFiles(inst.Path).Concat(downloaded);
                        Catalog.ModpackUpdateService.SaveTrackedFiles(inst.Path, packVersion, tracked);
                    }
                    else if (File.Exists(Path.Combine(packRoot, "manifest.json")))
                    {
                        using var index = System.Text.Json.JsonDocument.Parse(ReadBoundedText(Path.Combine(packRoot, "manifest.json")));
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
            if (!string.IsNullOrWhiteSpace(customIconPath))
            {
                var ext = IconGalleryService.ValidateIconSource(customIconPath);
                var dest = Path.Combine(inst.Path, $"icon{ext}");
                inst.IconPath = IconGalleryService.CopyValidatedIcon(customIconPath, dest, inst.Path);
                return;
            }

            string? candidate = FindIconInCandidates(
                sourceDir,
                packRoot,
                Path.GetDirectoryName(sourceDir),
                extractRoot);
            if (!string.IsNullOrEmpty(candidate))
            {
                var ext = IconGalleryService.ValidateIconSource(candidate);
                var dest = Path.Combine(inst.Path, $"icon{ext}");
                inst.IconPath = IconGalleryService.CopyValidatedIcon(candidate, dest, inst.Path);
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
            if (!Directory.Exists(src)) continue;
            if (File.GetAttributes(src).HasFlag(FileAttributes.ReparsePoint))
            {
                LauncherLog.Warn($"Instance import: skipping reparse-point directory '{src}'.");
                continue;
            }
            SafeCopyDirectoryRecursive(src, Path.Combine(destRoot, sub), destRoot, ct);
        }
        foreach (var file in CopyFiles)
        {
            ct.ThrowIfCancellationRequested();
            var src = Path.Combine(gameDir, file);
            if (!File.Exists(src)) continue;
            if (File.GetAttributes(src).HasFlag(FileAttributes.ReparsePoint))
            {
                LauncherLog.Warn($"Instance import: skipping reparse-point file '{src}'.");
                continue;
            }
            File.Copy(src, Path.Combine(destRoot, file), true);
        }
    }

    private static void SafeCopyDirectoryRecursive(string sourceDir, string destDir, string instanceRoot, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (File.GetAttributes(sourceDir).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"Refusing to copy reparse-point directory: '{sourceDir}'");

        var rootWithSep = Path.TrimEndingDirectorySeparator(Path.GetFullPath(instanceRoot)) + Path.DirectorySeparatorChar;
        var destFull = Path.GetFullPath(destDir);
        if (!string.Equals(destFull, Path.TrimEndingDirectorySeparator(Path.GetFullPath(instanceRoot)), StringComparison.OrdinalIgnoreCase) &&
            !destFull.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Import destination escapes profile root: '{destDir}'");

        Directory.CreateDirectory(destFull);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            ct.ThrowIfCancellationRequested();
            var fileName = Path.GetFileName(file);
            if (ProtectedImportNames.Contains(fileName) || !IsSafeSegment(fileName))
                continue;
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
            {
                LauncherLog.Warn($"Instance import: skipping reparse-point file '{file}'.");
                continue;
            }
            var target = Path.GetFullPath(Path.Combine(destFull, fileName));
            if (!target.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Import file escapes profile root: '{fileName}'");
            File.Copy(file, target, true);
        }
        foreach (var dir in Directory.GetDirectories(sourceDir))
        {
            ct.ThrowIfCancellationRequested();
            var dirName = Path.GetFileName(dir);
            if (string.Equals(dirName, "__MACOSX", StringComparison.OrdinalIgnoreCase) ||
                ProtectedImportNames.Contains(dirName) ||
                !IsSafeSegment(dirName))
                continue;
            if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
            {
                LauncherLog.Warn($"Instance import: skipping reparse-point directory '{dir}'.");
                continue;
            }
            SafeCopyDirectoryRecursive(dir, Path.Combine(destFull, dirName), instanceRoot, ct);
        }
    }

    internal static (string SanitizedArgs, int DroppedCount) SanitizeImportedJvmArgs(string rawJvmArgs)
    {
        if (string.IsNullOrWhiteSpace(rawJvmArgs))
            return (string.Empty, 0);

        List<string> tokens;
        try
        {
            tokens = JvmArgsValidator.SplitArgs(rawJvmArgs, preserveSyntax: false);
        }
        catch (FormatException)
        {
            return (string.Empty, 1);
        }

        var kept = new List<string>(tokens.Count);
        int dropped = 0;
        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (string.IsNullOrWhiteSpace(token))
                continue;

            if (ContainsControlChars(token))
            {
                dropped++;
                continue;
            }

            if (IsDisallowedJvmArg(token, out var consumesNext))
            {
                dropped++;
                if (consumesNext && i + 1 < tokens.Count)
                    i++;
                continue;
            }

            kept.Add(QuoteTokenIfNeeded(token));
        }

        return (string.Join(' ', kept), dropped);
    }

    private static bool IsDisallowedJvmArg(string token, out bool consumesNext)
    {
        consumesNext = false;
        var lower = token.ToLowerInvariant();
        if (lower.StartsWith('@'))
            return true;

        if (lower is "-javaagent" or "-agentlib" or "-agentpath" or "-cp" or "-classpath" or "--class-path" or "-p" or "--module-path" or "--upgrade-module-path" or "--patch-module")
        {
            consumesNext = true;
            return true;
        }

        return lower.StartsWith("-javaagent:", StringComparison.Ordinal) ||
               lower.StartsWith("-agentlib:", StringComparison.Ordinal) ||
               lower.StartsWith("-agentpath:", StringComparison.Ordinal) ||
               lower.StartsWith("-cp=", StringComparison.Ordinal) ||
               lower.StartsWith("-classpath=", StringComparison.Ordinal) ||
               lower.StartsWith("--class-path=", StringComparison.Ordinal) ||
               lower.StartsWith("-p=", StringComparison.Ordinal) ||
               lower.StartsWith("--module-path=", StringComparison.Ordinal) ||
               lower.StartsWith("--upgrade-module-path=", StringComparison.Ordinal) ||
               lower.StartsWith("--patch-module=", StringComparison.Ordinal) ||
               lower.StartsWith("-xlog:", StringComparison.Ordinal) ||
               lower.StartsWith("-xloggc:", StringComparison.Ordinal) ||
               lower.Equals("-xrunjdwp", StringComparison.Ordinal) ||
               lower.StartsWith("-xrunjdwp:", StringComparison.Ordinal) ||
               lower.StartsWith("-xshare:dump", StringComparison.Ordinal) ||
               lower.StartsWith("-xx:startflightrecording", StringComparison.Ordinal) ||
               lower.StartsWith("-xx:flightrecorderoptions", StringComparison.Ordinal) ||
               lower.StartsWith("-xx:onerror=", StringComparison.Ordinal) ||
               lower.StartsWith("-xx:onoutofmemoryerror=", StringComparison.Ordinal) ||
               lower.StartsWith("-xx:flags=", StringComparison.Ordinal) ||
               lower.StartsWith("-xx:compilecommandfile=", StringComparison.Ordinal) ||
               lower.StartsWith("-xx:errorfile=", StringComparison.Ordinal) ||
               lower.StartsWith("-xx:heapdumppath", StringComparison.Ordinal) ||
               lower.StartsWith("-xx:+heapdumponoutofmemoryerror", StringComparison.Ordinal) ||
               lower.StartsWith("-xx:logfile", StringComparison.Ordinal) ||
               lower.StartsWith("-xx:archiveclassesatexit=", StringComparison.Ordinal) ||
               lower.StartsWith("-xx:sharedarchivefile=", StringComparison.Ordinal) ||
               lower.StartsWith("-xx:+unlockdiagnosticvmoptions", StringComparison.Ordinal) ||
               lower.StartsWith("-xx:diagnosticcommand=", StringComparison.Ordinal) ||
               lower.Equals("-xbootclasspath", StringComparison.Ordinal) ||
               lower.StartsWith("-xbootclasspath:", StringComparison.Ordinal) ||
               lower.StartsWith("-xbootclasspath/", StringComparison.Ordinal) ||
               lower.StartsWith("-djava.library.path=", StringComparison.Ordinal) ||
               lower.StartsWith("-dorg.lwjgl.librarypath=", StringComparison.Ordinal) ||
               lower.StartsWith("-djava.system.class.loader=", StringComparison.Ordinal) ||
               lower.StartsWith("-djava.ext.dirs", StringComparison.Ordinal) ||
               lower.StartsWith("-djava.endorsed.dirs", StringComparison.Ordinal) ||
               lower.StartsWith("-djava.util.logging.config.", StringComparison.Ordinal) ||
               lower.StartsWith("-djavax.net.ssl.truststore", StringComparison.Ordinal) ||
               lower.StartsWith("-djava.security.", StringComparison.Ordinal) ||
               lower.StartsWith("-dfabric.addmods", StringComparison.Ordinal) ||
               lower.StartsWith("-dfabric.modsfolder", StringComparison.Ordinal) ||
               lower.StartsWith("-dlog4j.configurationfile", StringComparison.Ordinal) ||
               (lower.StartsWith("-dlog4j2.", StringComparison.Ordinal) &&
                !string.Equals(lower, "-dlog4j2.formatmsgnolookups=true", StringComparison.Ordinal)) ||
               lower.StartsWith("-dorg.apache.logging.log4j.configurationfile", StringComparison.Ordinal) ||
               lower.StartsWith("-djava.rmi.server.codebase", StringComparison.Ordinal) ||
               lower.StartsWith("-dcom.sun.jndi.rmi.object.trusturlcodebase", StringComparison.Ordinal);
    }

    private static string QuoteTokenIfNeeded(string token)
    {
        if (!token.Any(c => char.IsWhiteSpace(c) || c == '"'))
            return token;
        var sb = new StringBuilder(token.Length + 4);
        sb.Append('"');
        int slashes = 0;
        foreach (var ch in token)
        {
            if (ch == '\\')
            {
                slashes++;
            }
            else if (ch == '"')
            {
                sb.Append('\\', slashes * 2 + 1).Append('"');
                slashes = 0;
            }
            else
            {
                if (slashes > 0) sb.Append('\\', slashes);
                slashes = 0;
                sb.Append(ch);
            }
        }
        if (slashes > 0) sb.Append('\\', slashes * 2);
        sb.Append('"');
        return sb.ToString();
    }

    internal static void ValidateVersionToken(string value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !SafeVersionTokenRegex.IsMatch(value) ||
            value.Contains("..", StringComparison.Ordinal) ||
            value.StartsWith('.') ||
            value.EndsWith('.') ||
            !IsSafeSegment(value))
        {
            throw new InvalidDataException($"Invalid {fieldName}: '{value}'.");
        }
    }

    private static bool IsSafeSegment(string segment) =>
        WindowsPathSafety.IsSinglePathSegment(segment);

    private static bool ContainsControlChars(string s) => s.Any(c => c < 0x20 || c == 0x7F);

    internal const int MaxManifestBytes = 8 * 1024 * 1024;

    internal static byte[] ReadBoundedStream(Stream stream, int maxBytes = MaxManifestBytes)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[65536];
        long total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException($"Manifest exceeds maximum allowed size of {maxBytes} bytes.");
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    internal static string ReadBoundedText(string path, int maxBytes = MaxManifestBytes)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Length > maxBytes)
            throw new InvalidDataException($"Manifest '{Path.GetFileName(path)}' exceeds maximum allowed size of {maxBytes} bytes.");
        var bytes = ReadBoundedStream(fs, maxBytes);
        using var ms = new MemoryStream(bytes, writable: false);
        using var sr = new StreamReader(ms, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return sr.ReadToEnd();
    }

    internal static ZipArchiveEntry? FindManifestEntry(ZipArchive archive, string fileName)
    {
        ZipArchiveEntry? wrapperMatch = null;
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue;
            var normalized = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (normalized.EndsWith('/'))
                continue;

            var slash = normalized.IndexOf('/');
            if (slash < 0)
            {
                if (normalized.Equals(fileName, StringComparison.OrdinalIgnoreCase))
                    return entry;
            }
            else if (wrapperMatch == null && normalized.IndexOf('/', slash + 1) < 0)
            {
                var topFolder = normalized[..slash];
                var entryName = normalized[(slash + 1)..];
                if (!topFolder.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase) &&
                    entryName.Equals(fileName, StringComparison.OrdinalIgnoreCase))
                {
                    wrapperMatch = entry;
                }
            }
        }
        return wrapperMatch;
    }

    internal static bool IsSafeHttpsRemoteUrl(string? url, out Uri uri)
    {
        if (NetworkUrlSafety.IsSafePublicHttpsUrl(url, out var parsed, allowLoopback: false) && parsed != null)
        {
            uri = parsed;
            return true;
        }
        uri = null!;
        return false;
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

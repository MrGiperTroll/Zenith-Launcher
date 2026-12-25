using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services.Instances;

public sealed record ModrinthOptionalFile(
    string RelativePath,
    string FileName,
    long? FileSize,
    string FolderLabel,
    string[] Urls,
    string? Sha512,
    string? Sha1);

public sealed record CurseForgeManualFile(
    long ProjectId,
    long FileId,
    string FileName,
    string DisplayName,
    string TargetFolder,
    string BrowserUrl,
    long FileLength,
    string? Sha1);

public enum ManualDownloadAction
{
    RetryMatched,
    SkipRemaining,
    Cancel
}

public sealed record ManualDownloadResolution(
    ManualDownloadAction Action,
    IReadOnlyDictionary<long, string> MatchedLocalPaths);

/// <summary>
/// Shared UI prompt hooks and helper logic for modpack installation:
/// CurseForge classId folder routing, browser download links, Downloads/drop matching,
/// and optional Modrinth (.mrpack) file selection.
/// </summary>
public static class PackInstallPrompts
{
    public static Func<string, IReadOnlyList<ModrinthOptionalFile>, CancellationToken, Task<IReadOnlySet<string>?>>? SelectOptionalFilesAsync { get; set; }
    public static Func<string, IReadOnlyList<CurseForgeManualFile>, CancellationToken, Task<ManualDownloadResolution>>? ResolveManualDownloadsAsync { get; set; }

    public static string ResolveCurseForgeFolder(int classId) => classId switch
    {
        6 => "mods",
        12 => "resourcepacks",
        6552 => "shaderpacks",
        6945 => "datapacks",
        17 => "saves",
        _ => "mods"
    };

    public static string GetCurseForgeBrowserUrl(long projectId, long fileId, string? slug = null, int classId = 6)
    {
        if (!string.IsNullOrWhiteSpace(slug))
        {
            var section = classId switch
            {
                6 => "mc-mods",
                12 => "texture-packs",
                6552 => "shaders",
                6945 => "data-packs",
                17 => "worlds",
                _ => "mc-mods"
            };
            return $"https://www.curseforge.com/minecraft/{section}/{Uri.EscapeDataString(slug)}/files/{fileId}";
        }
        return projectId > 0
            ? $"https://www.curseforge.com/projects/{projectId}/files/{fileId}"
            : $"https://www.curseforge.com/minecraft/mc-mods";
    }

    public static string GetUserDownloadsFolder()
    {
        try
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(profile))
            {
                var downloads = Path.Combine(profile, "Downloads");
                if (Directory.Exists(downloads))
                    return downloads;
            }
        }
        catch { }
        return string.Empty;
    }

    public static Dictionary<long, string> TryMatchFilesInDirectory(
        IReadOnlyList<CurseForgeManualFile> missing,
        string? directoryPath = null)
    {
        var dir = string.IsNullOrWhiteSpace(directoryPath) ? GetUserDownloadsFolder() : directoryPath;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return new Dictionary<long, string>();

        try
        {
            var candidates = Directory.GetFiles(dir, "*", SearchOption.TopDirectoryOnly);
            return TryMatchLocalFiles(missing, candidates);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LauncherLog.Warn($"[PackInstall] Cannot scan directory '{dir}': {ex.Message}");
            return new Dictionary<long, string>();
        }
    }

    public static Dictionary<long, string> TryMatchLocalFiles(
        IReadOnlyList<CurseForgeManualFile> missing,
        IEnumerable<string> localPaths)
    {
        var matched = new Dictionary<long, string>();
        var files = localPaths.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count == 0 || files.Count == 0)
            return matched;

        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in files)
        {
            var name = Path.GetFileName(path);
            if (!string.IsNullOrWhiteSpace(name))
                byName.TryAdd(name, path);
        }

        var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unmatched = new List<CurseForgeManualFile>();
        foreach (var item in missing)
        {
            if (!string.IsNullOrWhiteSpace(item.FileName) &&
                byName.TryGetValue(item.FileName, out var exactPath) &&
                !usedPaths.Contains(exactPath))
            {
                if (VerifyOptionalSha1(exactPath, item.Sha1))
                {
                    matched[item.FileId] = exactPath;
                    usedPaths.Add(exactPath);
                    continue;
                }
            }
            // Handle browser duplicate naming like "mod (1).jar"
            if (!string.IsNullOrWhiteSpace(item.FileName))
            {
                var stem = Path.GetFileNameWithoutExtension(item.FileName);
                var ext = Path.GetExtension(item.FileName);
                var alt = files.FirstOrDefault(p =>
                {
                    if (usedPaths.Contains(p)) return false;
                    var fn = Path.GetFileNameWithoutExtension(p);
                    return string.Equals(Path.GetExtension(p), ext, StringComparison.OrdinalIgnoreCase) &&
                           fn.StartsWith(stem + " (", StringComparison.OrdinalIgnoreCase) &&
                           fn.EndsWith(')');
                });
                if (alt != null && VerifyOptionalSha1(alt, item.Sha1))
                {
                    matched[item.FileId] = alt;
                    usedPaths.Add(alt);
                    continue;
                }
            }
            unmatched.Add(item);
        }

        if (unmatched.Any(m => !string.IsNullOrWhiteSpace(m.Sha1)))
        {
            var remainingFiles = files.Where(f => !usedPaths.Contains(f)).ToList();
            var hashCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var sizeCache = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in unmatched)
            {
                if (string.IsNullOrWhiteSpace(item.Sha1)) continue;
                var expectedExt = Path.GetExtension(item.FileName);
                foreach (var candidate in remainingFiles)
                {
                    if (!string.IsNullOrEmpty(expectedExt) &&
                        !string.Equals(Path.GetExtension(candidate), expectedExt, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (item.FileLength > 0)
                    {
                        if (!sizeCache.TryGetValue(candidate, out var len))
                        {
                            try { len = new FileInfo(candidate).Length; }
                            catch { continue; }
                            sizeCache[candidate] = len;
                        }
                        if (len != item.FileLength)
                            continue;
                    }

                    if (!hashCache.TryGetValue(candidate, out var sha1))
                    {
                        try
                        {
                            using var fs = File.OpenRead(candidate);
                            sha1 = Convert.ToHexString(SHA1.HashData(fs));
                            hashCache[candidate] = sha1;
                        }
                        catch { continue; }
                    }

                    if (string.Equals(sha1, item.Sha1, StringComparison.OrdinalIgnoreCase))
                    {
                        matched[item.FileId] = candidate;
                        remainingFiles.Remove(candidate);
                        break;
                    }
                }
            }
        }

        return matched;
    }

    internal static bool VerifyOptionalSha1(string filePath, string? expectedSha1)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length == 0 || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return false;
            if (string.IsNullOrWhiteSpace(expectedSha1))
            {
                LauncherLog.Warn($"[PackInstall] Skipping SHA-1 verification for '{info.Name}': manifest did not provide a hash.");
                return true;
            }
            var trimmed = expectedSha1.Trim();
            if (trimmed.Length != 40 || trimmed.Any(c => !Uri.IsHexDigit(c)))
                return false;
            using var fs = File.OpenRead(filePath);
            var actual = Convert.ToHexString(SHA1.HashData(fs));
            return string.Equals(actual, trimmed, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
}

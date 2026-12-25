using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

/// <summary>
/// Encapsulates instance queries, mod toggling, settings mutations, and safe folder/file access
/// on behalf of <see cref="PluginHostBridge"/>.
/// </summary>
internal sealed class PluginHostInstanceOperations
{
    private static readonly HashSet<string> AllowedOpenFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".log", ".txt", ".json", ".toml"
    };

    private readonly IInstanceService _instanceService;
    private readonly Action<string>? _onInstanceMutated;
    private readonly Func<string, bool>? _openFile;

    public PluginHostInstanceOperations(
        IInstanceService instanceService,
        Action<string>? onInstanceMutated = null,
        Func<string, bool>? openFile = null)
    {
        _instanceService = instanceService ?? throw new ArgumentNullException(nameof(instanceService));
        _onInstanceMutated = onInstanceMutated;
        _openFile = openFile;
    }

    public IReadOnlyList<PluginInstanceInfo> GetInstances() =>
        _instanceService.GetInstances().Select(PluginInstanceMapper.FromModel).ToList();

    public PluginInstanceInfo? GetSelectedInstance()
    {
        var selected = _instanceService.GetSelectedInstance();
        return selected == null ? null : PluginInstanceMapper.FromModel(selected);
    }

    public PluginInstanceInfo? GetInstanceById(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            return null;

        var match = _instanceService.GetInstances()
            .FirstOrDefault(i => string.Equals(i.Id, instanceId, StringComparison.OrdinalIgnoreCase));
        return match == null ? null : PluginInstanceMapper.FromModel(match);
    }

    public InstanceModel? FindInstanceModel(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            return null;

        return _instanceService.GetInstances()
            .FirstOrDefault(i => string.Equals(i.Id, instanceId.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public void OpenInstanceFolder(string instanceId, string? subfolder = null)
    {
        var targetPath = ResolveSafeInstanceFolderPath(instanceId, subfolder);
        FolderOpener.EnsureAndOpen(targetPath);
    }

    public bool OpenInstanceFile(string instanceId, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            throw new ArgumentException("Instance ID cannot be empty.", nameof(instanceId));
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new ArgumentException("Relative path cannot be empty.", nameof(relativePath));

        var rel = relativePath.Trim();
        if (Path.IsPathRooted(rel) || rel.StartsWith("~", StringComparison.Ordinal) || rel.Contains(':'))
            throw new UnauthorizedAccessException($"Absolute or anchored path '{relativePath}' is forbidden.");

        var segments = rel.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            throw new ArgumentException("Relative path cannot be empty.", nameof(relativePath));
        if (segments.Any(s => s == ".."))
            throw new UnauthorizedAccessException($"Path traversal in '{relativePath}' is forbidden.");

        var instanceRoot = ResolveSafeInstanceFolderPath(instanceId, null);
        var fullTarget = Path.GetFullPath(Path.Combine(instanceRoot, rel));
        var rootPrefix = instanceRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!fullTarget.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException($"Path '{relativePath}' escapes instance directory.");

        var ext = Path.GetExtension(fullTarget);
        if (string.IsNullOrEmpty(ext) || !AllowedOpenFileExtensions.Contains(ext))
            throw new UnauthorizedAccessException($"Opening files with extension '{ext}' is not permitted.");

        EnsureNoSymlinkEscape(fullTarget, instanceRoot);

        if (!File.Exists(fullTarget))
            return false;

        if (_openFile != null)
            return _openFile(fullTarget);

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = fullTarget,
                UseShellExecute = true,
                Verb = "open"
            });
            return true;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Plugins] Failed to open instance file '{fullTarget}': {ex.Message}");
            return false;
        }
    }

    public IReadOnlyList<PluginModInfo> GetInstanceMods(string instanceId)
    {
        var modsDir = ResolveSafeInstanceFolderPath(instanceId, "mods");
        if (!Directory.Exists(modsDir))
            return Array.Empty<PluginModInfo>();

        var result = new List<PluginModInfo>();
        foreach (var file in Directory.EnumerateFiles(modsDir, "*", SearchOption.TopDirectoryOnly)
                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                continue;
            var fileName = Path.GetFileName(file);
            bool isDisabled = fileName.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase);
            bool isJar = fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
            if (!isJar && !isDisabled)
                continue;

            var fallbackName = isDisabled
                ? fileName[..^".jar.disabled".Length]
                : fileName[..^".jar".Length];

            ModMetaReader.TryReadModInfo(file, out var modId, out var modName, out var modVersion);
            result.Add(new PluginModInfo
            {
                FileName = fileName,
                Id = modId,
                Name = !string.IsNullOrWhiteSpace(modName) ? modName! : (!string.IsNullOrWhiteSpace(modId) ? modId : fallbackName),
                Version = modVersion ?? string.Empty,
                IsEnabled = !isDisabled
            });
        }

        return result;
    }

    public PluginInstanceSettingsInfo? GetInstanceSettings(string instanceId)
    {
        var inst = FindInstanceModel(instanceId);
        if (inst == null)
            return null;

        var globalCfg = LauncherConfigData.Load();
        return new PluginInstanceSettingsInfo
        {
            InstanceId = inst.Id,
            GameVersion = inst.Version ?? string.Empty,
            LoaderType = string.IsNullOrWhiteSpace(inst.LoaderType) ? "Vanilla" : inst.LoaderType,
            LoaderVersion = inst.LoaderVersion ?? string.Empty,
            EffectiveRamMb = inst.RamMb ?? (globalCfg.RamMb > 0 ? globalCfg.RamMb : 4096),
            InstanceRamMb = inst.RamMb,
            GlobalRamMb = globalCfg.RamMb > 0 ? globalCfg.RamMb : 4096,
            MinRamMb = inst.MinRamMb ?? (globalCfg.MinRamMb > 0 ? globalCfg.MinRamMb : 512),
            JavaMode = !string.IsNullOrWhiteSpace(inst.JavaMode) ? inst.JavaMode! : (globalCfg.JavaMode ?? "Recommended"),
            CustomJavaPath = inst.CustomJavaPath ?? globalCfg.CustomJavaPath ?? string.Empty,
            EffectiveJvmArgs = !string.IsNullOrWhiteSpace(inst.JvmArgs) ? inst.JvmArgs! : (globalCfg.JvmArgs ?? string.Empty),
            InstanceJvmArgs = inst.JvmArgs,
            SystemMemoryMb = GetSystemMemoryMb()
        };
    }

    public async Task<bool> UpdateInstanceSettingsAsync(
        string instanceId,
        PluginInstanceSettingsUpdate update,
        bool allowAdvancedJvmArgs = true,
        Action<string>? onJvmArgsFiltered = null)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || update == null)
            return false;

        var inst = FindInstanceModel(instanceId);
        if (inst == null)
            return false;

        bool changed = false;

        if (!string.IsNullOrWhiteSpace(update.GameVersion))
        {
            var nextVersion = update.GameVersion.Trim();
            if (!string.Equals(inst.Version, nextVersion, StringComparison.Ordinal))
            {
                inst.Version = nextVersion;
                changed = true;
            }
        }

        if (!string.IsNullOrWhiteSpace(update.LoaderType))
        {
            var normalizedLoader = NormalizeLoaderType(update.LoaderType)
                ?? throw new ArgumentException($"Unsupported loader type '{update.LoaderType}'.", nameof(update));
            if (!string.Equals(inst.LoaderType, normalizedLoader, StringComparison.Ordinal))
            {
                inst.LoaderType = normalizedLoader;
                changed = true;
            }
        }

        if (update.LoaderVersion != null)
        {
            var nextLoaderVer = update.LoaderVersion.Trim();
            if (!string.Equals(inst.LoaderVersion ?? string.Empty, nextLoaderVer, StringComparison.Ordinal))
            {
                inst.LoaderVersion = nextLoaderVer;
                changed = true;
            }
        }

        int maxAllowed = Math.Max(4096, Math.Min(65536, GetSystemMemoryMb()));
        if (update.MinRamMb.HasValue)
        {
            int clampedMin = Math.Clamp(update.MinRamMb.Value, 256, maxAllowed);
            if (inst.MinRamMb != clampedMin)
            {
                inst.MinRamMb = clampedMin;
                changed = true;
            }
        }

        if (update.RamMb.HasValue)
        {
            int clampedRam = Math.Clamp(update.RamMb.Value, 512, maxAllowed);
            if (inst.RamMb != clampedRam)
            {
                inst.RamMb = clampedRam;
                changed = true;
            }
        }

        // JavaMode and CustomJavaPath are updated only when explicitly provided.
        if (update.ResetJavaToRecommended)
        {
            inst.CustomJavaPath = null;
            inst.JavaMode = "Recommended";
            changed = true;
        }
        else
        {
            if (update.JavaMode != null)
            {
                var nextJavaMode = update.JavaMode.Trim();
                var storedMode = string.IsNullOrEmpty(nextJavaMode) ? null : nextJavaMode;
                if (!string.Equals(inst.JavaMode, storedMode, StringComparison.Ordinal))
                {
                    inst.JavaMode = storedMode;
                    changed = true;
                }
            }

            if (update.CustomJavaPath != null)
            {
                var nextCustomJava = update.CustomJavaPath.Trim();
                var storedPath = string.IsNullOrEmpty(nextCustomJava)
                    ? null
                    : ValidateCustomJavaExecutablePath(nextCustomJava);
                if (!string.Equals(inst.CustomJavaPath, storedPath, StringComparison.Ordinal))
                {
                    inst.CustomJavaPath = storedPath;
                    changed = true;
                }
            }
        }

        if (update.ClearInstanceJvmArgs)
        {
            if (inst.JvmArgs != null)
            {
                inst.JvmArgs = null;
                changed = true;
            }
        }
        else if (update.JvmArgs != null)
        {
            var nextArgs = FilterJvmArgs(update.JvmArgs, allowAdvancedJvmArgs, onJvmArgsFiltered);
            if (!string.Equals(inst.JvmArgs, nextArgs, StringComparison.Ordinal))
            {
                inst.JvmArgs = nextArgs;
                changed = true;
            }
        }
        else if (update.RemoveJvmArgTokens is { Count: > 0 } && !string.IsNullOrWhiteSpace(inst.JvmArgs))
        {
            var removals = update.RemoveJvmArgTokens
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim())
                .ToArray();
            if (removals.Length > 0)
            {
                var tokens = inst.JvmArgs
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Where(tok => !removals.Any(r => string.Equals(tok, r, StringComparison.OrdinalIgnoreCase)))
                    .ToArray();
                var nextArgs = tokens.Length == 0 ? null : string.Join(' ', tokens);
                if (!string.Equals(inst.JvmArgs, nextArgs, StringComparison.Ordinal))
                {
                    inst.JvmArgs = nextArgs;
                    changed = true;
                }
            }
        }

        if (!changed)
            return false;

        try { await _instanceService.SaveInstanceAsync(inst).ConfigureAwait(false); }
        catch (OperationCanceledException) { return false; }
        _onInstanceMutated?.Invoke(inst.Id);
        return true;
    }

    public async Task<bool> SetModEnabledAsync(string instanceId, string modFileName, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || string.IsNullOrWhiteSpace(modFileName))
            return false;

        var cleanFile = modFileName.Trim();
        if (cleanFile.Contains('/') || cleanFile.Contains('\\') || cleanFile.Contains(':') || cleanFile.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("Invalid mod file name.", nameof(modFileName));

        var modsDir = ResolveSafeInstanceFolderPath(instanceId, "mods");
        if (!Directory.Exists(modsDir))
            return false;

        var baseJarName = cleanFile.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
            ? cleanFile[..^".disabled".Length]
            : cleanFile;
        if (!baseJarName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            return false;

        var enabledPath = Path.Combine(modsDir, baseJarName);
        var disabledPath = Path.Combine(modsDir, baseJarName + ".disabled");
        var destPath = enabled ? enabledPath : disabledPath;
        var sourcePath = File.Exists(Path.Combine(modsDir, cleanFile))
            ? Path.Combine(modsDir, cleanFile)
            : (File.Exists(disabledPath) ? disabledPath : enabledPath);

        if (!File.Exists(sourcePath))
            return false;

        EnsureNoSymlinkEscape(sourcePath, ResolveSafeInstanceFolderPath(instanceId, null));
        EnsureNoSymlinkEscape(destPath, ResolveSafeInstanceFolderPath(instanceId, null));

        if (string.Equals(sourcePath, destPath, StringComparison.OrdinalIgnoreCase))
            return true;

        FileRetry.MoveFile(sourcePath, destPath, overwrite: true);
        _onInstanceMutated?.Invoke(instanceId.Trim());
        await Task.CompletedTask;
        return true;
    }

    public string ResolveSafeInstanceFolderPath(string instanceId, string? subfolder)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            throw new ArgumentException("Instance ID cannot be empty.", nameof(instanceId));

        var inst = _instanceService.GetInstances()
            .FirstOrDefault(i => string.Equals(i.Id, instanceId, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"Instance '{instanceId}' not found.");

        if (string.IsNullOrWhiteSpace(inst.Path))
            throw new InvalidOperationException($"Instance '{inst.Name}' has no valid directory path.");

        var root = Path.GetFullPath(inst.Path.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(subfolder))
            return root;

        var combined = Path.GetFullPath(Path.Combine(root, subfolder.Trim().TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!string.Equals(combined, root, StringComparison.OrdinalIgnoreCase) &&
            !combined.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException($"Subfolder '{subfolder}' escapes instance directory.");
        }

        EnsureNoSymlinkEscape(combined, root);
        return combined;
    }

    private static string? FilterJvmArgs(string rawArgs, bool allowAdvancedJvmArgs, Action<string>? onFiltered)
    {
        var tokens = SplitJvmArgsPreservingQuotes(rawArgs);
        if (tokens.Count == 0)
            return null;

        if (allowAdvancedJvmArgs)
            return string.Join(' ', tokens);

        var safeTokens = new List<string>(tokens.Count);
        var filteredTokens = new List<string>();
        foreach (var token in tokens)
        {
            if (PluginManager.IsAdvancedJvmArg(token))
                filteredTokens.Add(token);
            else
                safeTokens.Add(token);
        }

        if (filteredTokens.Count > 0)
            onFiltered?.Invoke($"Filtered advanced JVM args without '{PluginPermissions.JvmAdvanced}': {string.Join(", ", filteredTokens)}");

        return safeTokens.Count == 0 ? null : string.Join(' ', safeTokens);
    }

    private static List<string> SplitJvmArgsPreservingQuotes(string rawArgs)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(rawArgs))
            return tokens;

        int i = 0;
        while (i < rawArgs.Length)
        {
            while (i < rawArgs.Length && char.IsWhiteSpace(rawArgs[i]))
                i++;
            if (i >= rawArgs.Length)
                break;

            int start = i;
            char? quote = null;
            while (i < rawArgs.Length)
            {
                char ch = rawArgs[i];
                if (quote.HasValue)
                {
                    if (ch == quote.Value)
                        quote = null;
                }
                else if (ch is '"' or '\'')
                {
                    quote = ch;
                }
                else if (char.IsWhiteSpace(ch))
                {
                    break;
                }
                i++;
            }

            tokens.Add(rawArgs[start..i]);
        }

        return tokens;
    }

    internal static string ValidateCustomJavaExecutablePath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || !Path.IsPathFullyQualified(rawPath))
            throw new ArgumentException($"CustomJavaPath must be a full path to an existing java.exe or javaw.exe executable: '{rawPath}'.", nameof(rawPath));

        var trimmed = rawPath.Trim();
        if (IsUncOrDevicePath(trimmed))
            throw new ArgumentException($"CustomJavaPath must not be a UNC or device path: '{rawPath}'.", nameof(rawPath));

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException($"Invalid CustomJavaPath: '{rawPath}'.", nameof(rawPath), ex);
        }

        if (IsUncOrDevicePath(fullPath) || !File.Exists(fullPath) || !IsAllowedJavaExecutableFileName(Path.GetFileName(fullPath)))
            throw new ArgumentException($"CustomJavaPath must point to an existing java.exe or javaw.exe executable: '{rawPath}'.", nameof(rawPath));

        var resolvedTarget = PluginScopedHost.ResolveLinkTargetIfPresent(fullPath);
        if (resolvedTarget != null &&
            (IsUncOrDevicePath(resolvedTarget) || !File.Exists(resolvedTarget) || !IsAllowedJavaExecutableFileName(Path.GetFileName(resolvedTarget))))
        {
            throw new ArgumentException($"CustomJavaPath link target must point to an existing java.exe or javaw.exe executable: '{rawPath}'.", nameof(rawPath));
        }

        return fullPath;
    }

    private static bool IsUncOrDevicePath(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal) ||
        path.StartsWith("//", StringComparison.Ordinal) ||
        (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsUnc);

    private static bool IsAllowedJavaExecutableFileName(string? fileName) =>
        string.Equals(fileName, "java.exe", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(fileName, "javaw.exe", StringComparison.OrdinalIgnoreCase);

    private static void EnsureNoSymlinkEscape(string targetFullPath, string instanceRoot)
    {
        var normalizedRoot = instanceRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootPrefix = normalizedRoot + Path.DirectorySeparatorChar;
        var current = Path.GetFullPath(targetFullPath);

        while (!string.IsNullOrEmpty(current) && current.Length >= normalizedRoot.Length)
        {
            var resolved = PluginScopedHost.ResolveLinkTargetIfPresent(current);
            if (resolved != null &&
                !string.Equals(resolved, normalizedRoot, StringComparison.OrdinalIgnoreCase) &&
                !resolved.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException($"Symlink target '{resolved}' escapes instance directory.");
            }

            if (string.Equals(current, normalizedRoot, StringComparison.OrdinalIgnoreCase))
                break;

            current = Path.GetDirectoryName(current) ?? string.Empty;
        }
    }

    private static string? NormalizeLoaderType(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim();
        if (trimmed.Equals("fabric-loader", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("fabricloader", StringComparison.OrdinalIgnoreCase))
            return "Fabric";
        if (trimmed.Equals("quilt-loader", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("quilt_loader", StringComparison.OrdinalIgnoreCase))
            return "Quilt";
        if (trimmed.Equals("neoforged", StringComparison.OrdinalIgnoreCase))
            return "NeoForge";

        return ModLoaderService.AllLoaders.FirstOrDefault(l => string.Equals(l, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    private static int GetSystemMemoryMb()
    {
        try
        {
            var bytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            if (bytes > 0)
                return (int)Math.Clamp(bytes / (1024L * 1024L), 2048, 131072);
        }
        catch { /* fallback */ }
        return 8192;
    }
}

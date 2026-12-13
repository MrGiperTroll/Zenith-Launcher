using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Services.Instances;

public sealed record InstanceVersionChangeRequest(
    InstanceModel SourceInstance,
    string NewVersion,
    string NewLoaderType,
    string NewLoaderVersion,
    bool MigrateMods,
    bool DisableIncompatibleMods,
    bool CreateAsNewInstance);

public sealed record InstanceVersionChangeResult(
    InstanceModel TargetInstance,
    bool CreatedAsNew,
    int MigratedModsCount,
    int DisabledModsCount);

/// <summary>
/// Executes instance Minecraft version/loader changes both in-place and in
/// "Create as new profile" clone mode, including full world/config/registry copy,
/// automatic mod migration via <see cref="ContentUpdateService"/>, and safe
/// post-migration disabling of remaining incompatible mods.
/// </summary>
public sealed class InstanceVersionMigrationService
{
    private static readonly HashSet<string> SkippedCloneTopDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "logs",
        "crash-reports",
        "natives",
        ".zenith_backups"
    };

    private readonly IInstanceService _instanceService;
    private readonly ContentUpdateService _contentUpdateService;

    public InstanceVersionMigrationService(
        IInstanceService instanceService,
        ContentUpdateService contentUpdateService)
    {
        _instanceService = instanceService ?? throw new ArgumentNullException(nameof(instanceService));
        _contentUpdateService = contentUpdateService ?? throw new ArgumentNullException(nameof(contentUpdateService));
    }

    public static (int TotalMods, IReadOnlyList<string> IncompatiblePaths) EvaluateModCompatibility(
        string modsDir,
        string targetVersion,
        string targetLoader,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(modsDir) || !Directory.Exists(modsDir))
            return (0, Array.Empty<string>());

        var activeJars = Directory.GetFiles(modsDir, "*.jar")
            .Where(f => !f.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (activeJars.Count == 0)
            return (0, Array.Empty<string>());

        if (targetLoader.Equals("Vanilla", StringComparison.OrdinalIgnoreCase))
            return (activeJars.Count, activeJars);

        cancellationToken.ThrowIfCancellationRequested();
        var report = ModCompatibilityAuditService.AnalyzeDirectory(modsDir, targetVersion, targetLoader);
        var incompatiblePaths = report.Issues
            .Where(i => i.Kind is CompatibilityIssueKind.WrongLoader
                or CompatibilityIssueKind.IncompatibleMinecraftVersion
                or CompatibilityIssueKind.IncompatibleModConflict)
            .Select(i =>
            {
                var targetFile = i.Kind == CompatibilityIssueKind.IncompatibleModConflict &&
                                 !string.IsNullOrWhiteSpace(i.ConflictingFileName)
                    ? i.ConflictingFileName
                    : i.FileName;
                return Path.Combine(modsDir, targetFile);
            })
            .Where(File.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return (report.TotalEnabledMods > 0 ? report.TotalEnabledMods : activeJars.Count, incompatiblePaths);
    }

    public async Task<InstanceVersionChangeResult> ApplyAsync(
        InstanceVersionChangeRequest request,
        Action? beginSuppressWatcher = null,
        Action? endSuppressWatcher = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.SourceInstance);

        var newVersion = request.NewVersion.Trim();
        var newLoader = string.IsNullOrWhiteSpace(request.NewLoaderType) ? "Vanilla" : request.NewLoaderType.Trim();
        var isVanilla = newLoader.Equals("Vanilla", StringComparison.OrdinalIgnoreCase);
        var newLoaderVersion = isVanilla ? string.Empty : request.NewLoaderVersion.Trim();

        if (request.CreateAsNewInstance)
        {
            return await ApplyAsNewProfileAsync(
                request.SourceInstance,
                newVersion,
                newLoader,
                newLoaderVersion,
                request.MigrateMods,
                request.DisableIncompatibleMods,
                cancellationToken).ConfigureAwait(false);
        }

        // In-place update: update ONLY version/loader fields; CustomJavaPath and JavaMode are strictly preserved.
        var target = request.SourceInstance;
        target.Version = newVersion;
        target.LoaderType = newLoader;
        target.LoaderVersion = newLoaderVersion;
        _instanceService.SaveInstance(target);

        var (migratedCount, disabledCount) = await RunModMigrationAndDisableAsync(
            target,
            newVersion,
            newLoader,
            isVanilla,
            request.MigrateMods,
            request.DisableIncompatibleMods,
            beginSuppressWatcher,
            endSuppressWatcher,
            cancellationToken).ConfigureAwait(false);

        return new InstanceVersionChangeResult(target, CreatedAsNew: false, migratedCount, disabledCount);
    }

    private async Task<InstanceVersionChangeResult> ApplyAsNewProfileAsync(
        InstanceModel source,
        string newVersion,
        string newLoader,
        string newLoaderVersion,
        bool migrateMods,
        bool disableIncompatibleMods,
        CancellationToken cancellationToken)
    {
        var isVanilla = newLoader.Equals("Vanilla", StringComparison.OrdinalIgnoreCase);
        InstanceModel created;
        int migratedCount;
        int disabledCount;

        using (_instanceService.BeginExternalMutationScope())
        {
            var uniqueName = BuildUniqueProfileName(source.Name, newVersion);
            created = await _instanceService.CreateInstanceAsync(uniqueName, newVersion, newLoader, newLoaderVersion)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Failed to create profile '{uniqueName}'.");

            await Task.Run(
                () => CopyInstanceContent(source.Path, created.Path, cancellationToken),
                cancellationToken).ConfigureAwait(false);

            CopyContentInstalledRegistry(source.Path, created.Path);
            CopyProfileSettings(source, created);

            _instanceService.SaveInstance(created);

            (migratedCount, disabledCount) = await RunModMigrationAndDisableAsync(
                created,
                newVersion,
                newLoader,
                isVanilla,
                migrateMods,
                disableIncompatibleMods,
                beginSuppressWatcher: null,
                endSuppressWatcher: null,
                cancellationToken).ConfigureAwait(false);
        }

        // Notify subscribers AFTER exiting BeginExternalMutationScope so UI lists sync immediately.
        _instanceService.NotifyInstancesChanged();
        return new InstanceVersionChangeResult(created, CreatedAsNew: true, migratedCount, disabledCount);
    }

    private async Task<(int MigratedCount, int DisabledCount)> RunModMigrationAndDisableAsync(
        InstanceModel target,
        string newVersion,
        string newLoader,
        bool isVanilla,
        bool migrateMods,
        bool disableIncompatibleMods,
        Action? beginSuppressWatcher,
        Action? endSuppressWatcher,
        CancellationToken cancellationToken)
    {
        var modsDir = Path.Combine(target.Path ?? string.Empty, "mods");
        var migratedCount = 0;
        var disabledCount = 0;

        if (migrateMods && !isVanilla && Directory.Exists(modsDir) &&
            Directory.EnumerateFiles(modsDir, "*.jar").Any())
        {
            beginSuppressWatcher?.Invoke();
            try
            {
                var candidates = await _contentUpdateService
                    .CheckUpdatesAsync(target, "mod", null, cancellationToken)
                    .ConfigureAwait(false);

                if (candidates.Count > 0)
                {
                    var results = await _contentUpdateService
                        .ApplyUpdatesAsync(target, "mod", candidates, null, cancellationToken)
                        .ConfigureAwait(false);
                    migratedCount = results.Count(r => r.Success);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"[VersionChange] Mod migration skipped due to error: {ex.Message}");
            }
            finally
            {
                endSuppressWatcher?.Invoke();
            }
        }

        if (disableIncompatibleMods)
        {
            var (_, incompatiblePaths) = await Task.Run(
                () => EvaluateModCompatibility(modsDir, newVersion, newLoader, cancellationToken),
                cancellationToken).ConfigureAwait(false);

            if (incompatiblePaths.Count > 0)
            {
                beginSuppressWatcher?.Invoke();
                try
                {
                    foreach (var jarPath in incompatiblePaths)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!File.Exists(jarPath))
                            continue;

                        var disabledPath = jarPath + ".disabled";
                        if (File.Exists(disabledPath))
                            continue;

                        try
                        {
                            File.Move(jarPath, disabledPath);
                            disabledCount++;
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            LauncherLog.Warn($"[VersionChange] Could not disable '{jarPath}': {ex.Message}");
                        }
                    }
                }
                finally
                {
                    endSuppressWatcher?.Invoke();
                }
            }
        }

        return (migratedCount, disabledCount);
    }

    private string BuildUniqueProfileName(string sourceName, string newVersion)
    {
        var baseClean = string.IsNullOrWhiteSpace(sourceName) ? "Profile" : sourceName.Trim();
        var candidateBase = $"{baseClean} ({newVersion})";
        var existingNames = new HashSet<string>(
            _instanceService.GetInstances().Select(i => i.Name ?? string.Empty),
            StringComparer.OrdinalIgnoreCase);

        if (!existingNames.Contains(candidateBase))
            return candidateBase;

        for (var i = 2; i < 1000; i++)
        {
            var numbered = $"{candidateBase} ({i})";
            if (!existingNames.Contains(numbered))
                return numbered;
        }

        return $"{candidateBase} ({Guid.NewGuid():N}"[..Math.Min(candidateBase.Length + 10, 64)] + ")";
    }

    private static void CopyInstanceContent(string sourceRoot, string destRoot, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sourceRoot) || !Directory.Exists(sourceRoot))
            return;

        Directory.CreateDirectory(destRoot);

        foreach (var file in Directory.GetFiles(sourceRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileName = Path.GetFileName(file);
            if (string.Equals(fileName, "instance.json", StringComparison.OrdinalIgnoreCase))
                continue;

            var destFile = Path.Combine(destRoot, fileName);
            File.Copy(file, destFile, overwrite: true);
        }

        foreach (var dir in Directory.GetDirectories(sourceRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dirName = Path.GetFileName(dir);
            if (SkippedCloneTopDirs.Contains(dirName))
                continue;

            CopyDirectoryRecursive(dir, Path.Combine(destRoot, dirName), cancellationToken);
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destDir);

        foreach (var file in Directory.GetFiles(sourceDir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var destFile = Path.Combine(destDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
        }

        foreach (var subDir in Directory.GetDirectories(sourceDir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            CopyDirectoryRecursive(subDir, Path.Combine(destDir, Path.GetFileName(subDir)), cancellationToken);
        }
    }

    private static void CopyContentInstalledRegistry(string sourcePath, string destPath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(destPath))
            return;

        var map = ContentInstalledRegistry.LoadMap(sourcePath);
        if (map.Count > 0)
        {
            ContentInstalledRegistry.SaveMap(
                destPath,
                new Dictionary<string, string>(map, StringComparer.OrdinalIgnoreCase));
        }
    }

    private static void CopyProfileSettings(InstanceModel source, InstanceModel dest)
    {
        dest.Group = source.Group;
        dest.MaxMemoryMb = source.MaxMemoryMb;
        dest.MinRamMb = source.MinRamMb;
        dest.RamMb = source.RamMb;
        dest.GameWidth = source.GameWidth;
        dest.GameHeight = source.GameHeight;
        dest.IsFullscreen = source.IsFullscreen;
        dest.JavaMode = source.JavaMode;
        dest.CustomJavaPath = source.CustomJavaPath;
        dest.JvmArgs = source.JvmArgs;
        dest.LogsFollowOutput = source.LogsFollowOutput;
        dest.LogsWrapLines = source.LogsWrapLines;
        dest.LogsShowSystemMessages = source.LogsShowSystemMessages;
        dest.LogsFullJava = source.LogsFullJava;

        if (!string.IsNullOrWhiteSpace(source.IconPath))
        {
            if (!string.IsNullOrWhiteSpace(source.Path) &&
                source.IconPath.StartsWith(source.Path, StringComparison.OrdinalIgnoreCase))
            {
                var relIcon = Path.GetRelativePath(source.Path, source.IconPath);
                var clonedIcon = Path.Combine(dest.Path, relIcon);
                dest.IconPath = File.Exists(clonedIcon) ? clonedIcon : null;
            }
            else
            {
                dest.IconPath = source.IconPath;
            }
        }
    }
}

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
                or CompatibilityIssueKind.MissingDependency
                or CompatibilityIssueKind.BrokenDependencyConstraint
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
            cancellationToken.ThrowIfCancellationRequested();
            using var sourceLease = _instanceService.BeginProfileUse(request.SourceInstance, editing: true);
            return await ApplyAsNewProfileAsync(
                request.SourceInstance,
                newVersion,
                newLoader,
                newLoaderVersion,
                request.MigrateMods,
                request.DisableIncompatibleMods,
                cancellationToken).ConfigureAwait(false);
        }

        var target = request.SourceInstance;
        cancellationToken.ThrowIfCancellationRequested();
        using var usage = _instanceService.BeginProfileUse(target, editing: true);
        using var stage = new ProfileStage(target.Name, newVersion, newLoader, newLoaderVersion, target.Path);
        var mods = Path.Combine(target.Path, "mods");
        var stagedMods = Path.Combine(stage.Profile.Path, "mods");
        if ((request.MigrateMods || request.DisableIncompatibleMods) && Directory.Exists(mods))
        {
            await Task.Run(() => CopyDirectoryRecursive(mods, stagedMods, cancellationToken), cancellationToken);
            CopyContentInstalledRegistry(target.Path, stage.Profile.Path);
        }

        var (migrated, disabled) = await RunModMigrationAndDisableAsync(stage.Profile, newVersion, newLoader,
            isVanilla, request.MigrateMods, request.DisableIncompatibleMods, null, null, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        beginSuppressWatcher?.Invoke();
        try
        {
            CommitVersion(target, stage.Profile, migrated > 0 || disabled > 0, cancellationToken);
            stage.Committed = true;
        }
        finally { endSuppressWatcher?.Invoke(); }
        return new InstanceVersionChangeResult(target, CreatedAsNew: false, migrated, disabled);
    }

    private void CommitVersion(InstanceModel target, InstanceModel staged, bool replaceMods, CancellationToken ct)
    {
        var previous = (target.Version, target.LoaderType, target.LoaderVersion);
        var undo = new Stack<Action>();
        void Move(string source, string dest, bool folder = false)
        {
            ct.ThrowIfCancellationRequested();
            if (folder) FileRetry.MoveDirectory(source, dest);
            else FileRetry.MoveFile(source, dest, overwrite: false);
            undo.Push(() =>
            {
                if (folder) FileRetry.MoveDirectory(dest, source);
                else FileRetry.MoveFile(dest, source, overwrite: false);
            });
        }

        using var mutation = _instanceService.BeginExternalMutationScope();
        try
        {
            if (replaceMods)
            {
                var mods = Path.Combine(target.Path, "mods");
                Move(mods, Path.Combine(staged.Path, "previous-mods"), true);
                Move(Path.Combine(staged.Path, "mods"), mods, true);
                var registry = ContentInstalledRegistry.GetRegistryPath(target.Path);
                var updated = ContentInstalledRegistry.GetRegistryPath(staged.Path);
                if (File.Exists(updated))
                {
                    if (File.Exists(registry)) Move(registry, Path.Combine(staged.Path, "previous-registry"));
                    Move(updated, registry);
                }
                var backups = Path.Combine(staged.Path, ".zenith_backups", "mods");
                if (Directory.Exists(backups))
                {
                    var dest = Directory.CreateDirectory(Path.Combine(target.Path, ".zenith_backups", "mods"));
                    foreach (var file in Directory.GetFiles(backups)) Move(file, Path.Combine(dest.FullName, Path.GetFileName(file)));
                }
            }
            ct.ThrowIfCancellationRequested();
            (target.Version, target.LoaderType, target.LoaderVersion) = (staged.Version, staged.LoaderType, staged.LoaderVersion);
            undo.Push(() =>
            {
                (target.Version, target.LoaderType, target.LoaderVersion) = previous;
                _instanceService.SaveInstance(target);
            });
            _instanceService.SaveInstance(target);
        }
        catch (Exception failure)
        {
            var errors = new List<Exception> { failure };
            while (undo.TryPop(out var restore))
            {
                try { restore(); }
                catch (Exception ex) { errors.Add(ex); }
            }
            if (errors.Count > 1) throw new AggregateException(errors);
            throw;
        }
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
            using var stage = new ProfileStage(uniqueName, newVersion, newLoader, newLoaderVersion);
            created = stage.Profile;

            await Task.Run(
                () => CopyInstanceContent(source.Path, created.Path, cancellationToken),
                cancellationToken).ConfigureAwait(false);

            CopyContentInstalledRegistry(source.Path, created.Path);
            CopyProfileSettings(source, created);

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
            stage.Publish(_instanceService, cancellationToken, source.Id);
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
                    .CheckUpdatesAsync(target, "mod", null, cancellationToken, strict: true)
                    .ConfigureAwait(false);

                if (candidates.Count > 0)
                {
                    var results = await _contentUpdateService
                        .ApplyUpdatesAsync(target, "mod", candidates, null, cancellationToken)
                        .ConfigureAwait(false);
                    var failure = results.FirstOrDefault(r => !r.Success);
                    if (failure != null) throw new IOException(failure.Error);
                    var missing = results.SelectMany(r => r.MissingDependencies ?? []).Distinct().ToArray();
                    if (missing.Length > 0)
                        throw new IOException(string.Format(L10n.T("cb_required_missing"), string.Join(", ", missing)));
                    migratedCount = results.Count;
                }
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
                        {
                            var backupDir = Directory.CreateDirectory(Path.Combine(target.Path ?? string.Empty, ".zenith_backups", "mods")).FullName;
                            var backupPath = Path.Combine(backupDir, $"{Path.GetFileName(disabledPath)}.{Guid.NewGuid():N}.bak");
                            FileRetry.MoveFile(disabledPath, backupPath, overwrite: false);
                        }
                        FileRetry.MoveFile(jarPath, disabledPath, overwrite: false);
                        disabledCount++;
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

    internal static void CopyInstanceContent(string sourceRoot, string destRoot, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(sourceRoot) || !Directory.Exists(sourceRoot))
            throw new DirectoryNotFoundException(sourceRoot);
        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceRoot)) + Path.DirectorySeparatorChar;
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destRoot)) + Path.DirectorySeparatorChar;
        if (source.StartsWith(destination, StringComparison.OrdinalIgnoreCase) || destination.StartsWith(source, StringComparison.OrdinalIgnoreCase))
            throw new IOException(L10n.T("rename_error"));

        Directory.CreateDirectory(destRoot);

        foreach (var file in Directory.GetFiles(sourceRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileName = Path.GetFileName(file);
            if (string.Equals(fileName, "instance.json", StringComparison.OrdinalIgnoreCase))
                continue;
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
            {
                LauncherLog.Warn($"Instance migration: skipping reparse-point file '{file}'.");
                continue;
            }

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
        if (File.GetAttributes(sourceDir).HasFlag(FileAttributes.ReparsePoint)) throw new IOException(sourceDir);
        Directory.CreateDirectory(destDir);

        foreach (var file in Directory.GetFiles(sourceDir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
            {
                LauncherLog.Warn($"Instance migration: skipping reparse-point file '{file}'.");
                continue;
            }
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

    internal static void CopyProfileSettings(InstanceModel source, InstanceModel dest)
    {
        dest.Group = source.Group;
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
            if (!string.IsNullOrWhiteSpace(source.Path))
            {
                var sourcePrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source.Path)) + Path.DirectorySeparatorChar;
                var fullIcon = Path.GetFullPath(source.IconPath);
                if (fullIcon.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    var relIcon = Path.GetRelativePath(source.Path, fullIcon);
                    var clonedIcon = Path.Combine(dest.Path, relIcon);
                    dest.IconPath = File.Exists(clonedIcon) ? clonedIcon : null;
                }
                else
                {
                    dest.IconPath = source.IconPath;
                }
            }
            else
            {
                dest.IconPath = source.IconPath;
            }
        }
    }
}

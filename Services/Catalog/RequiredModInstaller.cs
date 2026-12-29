using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Catalog;

internal enum ModInstallStatus { Installed, MissingRequiredDependency, Incompatible, DownloadFailed, Cancelled, FileConflict }
internal sealed record ModInstallResult(ModInstallStatus Status, string ProjectId, int Dependencies = 0)
{
    internal ModrinthVersionDownload? Published { get; init; }
    internal string? BackupPath { get; init; }
}

internal static class RequiredModInstaller
{
    internal static async Task<ModInstallResult> InstallAsync(string root, ContentSource source, string id,
        ModrinthVersionDownload version, string game, string[] loaders,
        Func<ModrinthDependency, CancellationToken, Task<ModrinthVersionDownload?>> resolve,
        Func<ModrinthVersionDownload, string, CancellationToken, Task<bool>> download, CancellationToken token, InstanceModel? target = null)
    {
        var selected = new Dictionary<string, string>(StringComparer.Ordinal);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plan = new List<(string Id, ModrinthVersionDownload Version)>();
        var operations = new List<PluginApi.PluginOperation>();
        var current = id;
        async Task<ModInstallResult?> Visit(string project, ModrinthVersionDownload file)
        {
            token.ThrowIfCancellationRequested();
            if (target?.Operations != null)
            {
                var op = Plugins.PluginOperations.BeginMod(target, project, file.FileName,
                    ContentInstalledRegistry.HasMod(root, project, source))!;
                operations.Add(op);
                if (op.Value != file.FileName) file = file.WithFileName(op.Value);
            }
            if ((game.Length > 0 && file.GameVersions.Length > 0 && !file.GameVersions.Contains(game, StringComparer.OrdinalIgnoreCase)) ||
                (loaders.Length > 0 && file.Loaders.Length > 0 && !file.Loaders.Intersect(loaders, StringComparer.OrdinalIgnoreCase).Any()))
                return new(ModInstallStatus.Incompatible, project);
            if (string.IsNullOrWhiteSpace(file.FileUrl) || string.IsNullOrWhiteSpace(file.FileName) ||
                !WindowsPathSafety.IsSinglePathSegment(file.FileName) ||
                !file.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                !files.Add(file.FileName))
                return new(ModInstallStatus.DownloadFailed, project);

            selected.Add(project, file.Id); // Mark before descending: A -> B -> A terminates.
            foreach (var dep in file.Dependencies.Where(d => string.Equals(d.DependencyType, "required", StringComparison.OrdinalIgnoreCase)))
            {
                token.ThrowIfCancellationRequested();
                current = dep.ProjectId;
                if (string.IsNullOrWhiteSpace(current) && dep.VersionId.Length > 0 && source == ContentSource.Modrinth)
                    current = await ModrinthApiService.ResolveVersionProjectAsync(dep.VersionId, token);
                if (string.IsNullOrWhiteSpace(current)) return new(ModInstallStatus.MissingRequiredDependency, dep.VersionId);
                if (selected.TryGetValue(current, out var chosen))
                {
                    if (dep.VersionId.Length > 0 && dep.VersionId != chosen) return new(ModInstallStatus.Incompatible, current);
                    continue;
                }
                var child = await resolve(new ModrinthDependency
                {
                    ProjectId = current, VersionId = dep.VersionId, DependencyType = dep.DependencyType
                }, token);
                token.ThrowIfCancellationRequested();
                if (child == null) return new(ModInstallStatus.MissingRequiredDependency, current);
                if (dep.VersionId.Length > 0 && child.Id != dep.VersionId) return new(ModInstallStatus.Incompatible, current);
                var error = await Visit(current, child);
                if (error != null) return error;
            }
            plan.Add((project, file));
            return null;
        }

        var staging = Path.Combine(root, $".mod-install-{Guid.NewGuid():N}");
        var backupsDir = Path.Combine(root, ".zenith_backups", "mods");
        bool retain = false;
        var backupPaths = new List<string>();
        try
        {
            var failure = await Visit(id, version);
            if (failure != null) return failure;
            foreach (var (project, artifact) in plan)
            {
                var destination = ProfileContentPath.Check(root, Path.Combine(root, "mods", artifact.FileName));
                var prior = ContentInstalledRegistry.FindTrackedModFile(root, project, source);
                if (prior != null)
                {
                    var basename = prior.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? prior[..^".disabled".Length] : prior;
                    var priorPath = ProfileContentPath.Check(root, Path.Combine(root, "mods", basename));
                    if (File.Exists(priorPath) && File.Exists(priorPath + ".disabled"))
                        return new(ModInstallStatus.FileConflict, basename);
                }
                if ((File.Exists(destination) || File.Exists(destination + ".disabled")) &&
                    !string.Equals(prior, artifact.FileName, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(prior, artifact.FileName + ".disabled", StringComparison.OrdinalIgnoreCase))
                    return new(ModInstallStatus.FileConflict, artifact.FileName);
            }
            Directory.CreateDirectory(staging);
            for (int i = 0; i < plan.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                current = plan[i].Id;
                var path = Path.Combine(staging, i.ToString());
                bool ok = await download(plan[i].Version, path, token);
                token.ThrowIfCancellationRequested();
                if (!ok || !File.Exists(path) || new FileInfo(path).Length == 0)
                    return new(ModInstallStatus.DownloadFailed, current);
                if (!VerifyExpectedDigest(path, plan[i].Version.Sha512, plan[i].Version.Sha1, plan[i].Version.Sha256))
                    return new(ModInstallStatus.DownloadFailed, current);
                if (plan[i].Version.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
                    !HasZipMagic(path))
                    return new(ModInstallStatus.DownloadFailed, current);
            }
            ProfileContentPath.Check(root, backupsDir);
            var mods = Directory.CreateDirectory(ProfileContentPath.Check(root, Path.Combine(root, "mods"))).FullName;
            var journal = new Stack<(string From, string To)>();
            var backedUp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Move(string from, string to)
            {
                File.Move(from, to);
                journal.Push((from, to));
            }
            void BackupIfPresent(string candidate)
            {
                if (!WindowsPathSafety.IsDirectChildOf(candidate, mods) ||
                    !File.Exists(candidate) ||
                    !backedUp.Add(candidate))
                    return;

                Directory.CreateDirectory(backupsDir);
                var backupTarget = Path.Combine(backupsDir, $"{Path.GetFileName(candidate)}.{DateTime.UtcNow:yyyyMMddHHmmssfff}.{Guid.NewGuid():N}.bak");
                Move(candidate, backupTarget);
                backupPaths.Add(backupTarget);
            }
            try
            {
                for (int i = 0; i < plan.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    current = plan[i].Id;
                    var priorName = ContentInstalledRegistry.FindTrackedModFile(root, current, source);
                    if (priorName != null)
                    {
                        var basePrior = priorName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                            ? priorName[..^".disabled".Length]
                            : priorName;
                        if (WindowsPathSafety.IsSinglePathSegment(basePrior))
                        {
                            var priorPath = Path.Combine(mods, basePrior);
                            if (File.Exists(priorPath) && File.Exists(priorPath + ".disabled"))
                                throw new IOException($"Ambiguous installed mod: '{priorPath}'.");
                            BackupIfPresent(priorPath);
                            BackupIfPresent(priorPath + ".disabled");
                        }
                    }

                    var destination = Path.Combine(mods, plan[i].Version.FileName);
                    if (File.Exists(destination) || File.Exists(destination + ".disabled"))
                        throw new IOException($"Mod filename already belongs to another installation: '{destination}'.");
                    Move(Path.Combine(staging, i.ToString()), destination);
                }
                token.ThrowIfCancellationRequested();
                ContentInstalledRegistry.MarkModsInstalled(root, source, plan);
            }
            catch
            {
                var summary = backupPaths.Count > 0 ? string.Join(", ", backupPaths) : staging;
                while (journal.TryPop(out var move))
                {
                    try { File.Move(move.To, move.From); }
                    catch (Exception ex)
                    {
                        retain = true;
                        LauncherLog.Error($"Mod rollback failed; check {summary}", ex);
                    }
                }
                throw;
            }
            foreach (var op in operations) target?.Operations?.Complete(op);
            var lastBackup = backupPaths.Count > 0 ? backupPaths[^1] : null;
            return new(ModInstallStatus.Installed, id, plan.Count - 1) { Published = plan[^1].Version, BackupPath = lastBackup };
        }
        catch (OperationCanceledException) { return new(ModInstallStatus.Cancelled, current) { BackupPath = retain ? (backupPaths.Count > 0 ? string.Join(", ", backupPaths) : staging) : null }; }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound && current != id)
        {
            return new(ModInstallStatus.MissingRequiredDependency, current);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Mod installation failed for {current}", ex);
            return new(ModInstallStatus.DownloadFailed, current) { BackupPath = retain ? (backupPaths.Count > 0 ? string.Join(", ", backupPaths) : staging) : null };
        }
        finally
        {
            try { if (!retain && Directory.Exists(staging)) Directory.Delete(staging, true); }
            catch (Exception ex) { LauncherLog.Error($"Failed to clean {staging}", ex); }
        }
    }

    private static bool HasZipMagic(string path)
    {
        using var fs = File.OpenRead(path);
        Span<byte> header = stackalloc byte[4];
        return fs.Read(header) == 4 && header[0] == (byte)'P' && header[1] == (byte)'K' &&
               ((header[2] == 3 && header[3] == 4) || (header[2] == 5 && header[3] == 6) || (header[2] == 7 && header[3] == 8));
    }

    private static bool VerifyExpectedDigest(string path, string? expectedSha512, string? expectedSha1, string? expectedSha256 = null) =>
        CatalogDownloadHelper.VerifyExpectedDigest(path, expectedSha512, expectedSha1, expectedSha256);
}

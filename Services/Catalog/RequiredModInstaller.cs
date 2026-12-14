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

internal enum ModInstallStatus { Installed, MissingRequiredDependency, Incompatible, DownloadFailed, Cancelled }
internal sealed record ModInstallResult(ModInstallStatus Status, string ProjectId, int Dependencies = 0)
{
    internal ModrinthVersionDownload? Published { get; init; }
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
                Path.GetFileName(file.FileName) != file.FileName || file.FileName is "." or ".." ||
                file.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !files.Add(file.FileName))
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
        bool retain = false;
        try
        {
            var failure = await Visit(id, version);
            if (failure != null) return failure;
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
            }
            var mods = Directory.CreateDirectory(Path.Combine(root, "mods")).FullName;
            var journal = new Stack<(string From, string To)>();
            void Move(string from, string to)
            {
                File.Move(from, to);
                journal.Push((from, to));
            }
            try
            {
                for (int i = 0; i < plan.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    current = plan[i].Id;
                    var destination = Path.Combine(mods, plan[i].Version.FileName);
                    if (File.Exists(destination)) Move(destination, Path.Combine(staging, $"old-{i}"));
                    Move(Path.Combine(staging, i.ToString()), destination);
                }
                token.ThrowIfCancellationRequested();
                ContentInstalledRegistry.MarkModsInstalled(root, source, plan);
            }
            catch
            {
                while (journal.TryPop(out var move))
                {
                    try { File.Move(move.To, move.From); }
                    catch (Exception ex)
                    {
                        retain = true;
                        LauncherLog.Error($"Mod rollback failed; check {staging}", ex);
                    }
                }
                throw;
            }
            foreach (var op in operations) target?.Operations?.Complete(op);
            return new(ModInstallStatus.Installed, id, plan.Count - 1) { Published = plan[^1].Version };
        }
        catch (OperationCanceledException) { return new(ModInstallStatus.Cancelled, current); }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound && current != id)
        {
            return new(ModInstallStatus.MissingRequiredDependency, current);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Mod installation failed for {current}", ex);
            return new(ModInstallStatus.DownloadFailed, current);
        }
        finally
        {
            try { if (!retain && Directory.Exists(staging)) Directory.Delete(staging, true); }
            catch (Exception ex) { LauncherLog.Error($"Failed to clean {staging}", ex); }
        }
    }
}

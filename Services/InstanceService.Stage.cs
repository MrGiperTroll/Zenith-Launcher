using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using ZenithLauncher.PluginApi;
using System.Threading;
using ZenithLauncher.Models;
using ZenithLauncher.Services.Plugins;
using static ZenithLauncher.PluginApi.PluginOperationKind;

namespace ZenithLauncher.Services;

/// <summary>A profile under construction, outside the directory watched for new instances.</summary>
internal sealed class ProfileStage : IDisposable
{
    private readonly string _root;
    internal InstanceModel Profile { get; }
    private PluginOperation? _pack;

    internal void PreparePack(IInstanceService service)
    {
        var hooks = PluginOperations.For(service);
        if (hooks == null) return;
        var update = service.GetInstances().Any(i => i.ModpackId == Profile.ModpackId && i.ModpackSource == Profile.ModpackSource);
        _pack = hooks.Begin(update ? ModpackUpdate : ModpackInstall, Profile.Id, Profile.ModpackId, Profile.Name);
        Profile.Name = _pack.Value.Trim();
    }

    internal ProfileStage(string name, string version, string loader, string build, string? targetVolumeHint = null)
    {
        _root = Path.Combine(ZenithPaths.StagingParentFor(targetVolumeHint), $".install-{Guid.NewGuid():N}");
        Profile = new InstanceModel
        {
            Name = name.Trim(), Version = version, LoaderType = loader, LoaderVersion = build, Path = _root
        };
        Directory.CreateDirectory(_root);
    }

    internal InstanceModel Publish(IInstanceService service, CancellationToken token, string? cloneSource = null)
    {
        token.ThrowIfCancellationRequested();
        var hooks = PluginOperations.For(service);
        var op = hooks?.Begin(cloneSource != null ? ProfileClone : ProfileCreate, Profile.Id, cloneSource ?? Profile.Version, Profile.Name);
        if (op != null) Profile.Name = op.Value.Trim();
        Profile.Operations = hooks;
        service.PublishStagedInstance(Profile, token);
        hooks?.Complete(op);
        if (_pack != null) hooks?.Complete(_pack with { Value = Profile.Name });
        return Profile;
    }

    internal bool Committed { get; set; }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path.Combine(_root, "previous-mods")) && !Committed)
            {
                LauncherLog.Warn($"Migration rollback incomplete; originals retained at {_root}");
                return;
            }
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) { LauncherLog.Error($"Failed to clean staging folder '{_root}'", ex); }
    }
}

public partial class InstanceService
{
    // Imported packs and clones must never merge into another profile's shared game tree.
    void IInstanceService.PublishStagedInstance(InstanceModel profile, CancellationToken token)
    {
        lock (_lock)
        {
            token.ThrowIfCancellationRequested();
            var stage = DirectoryKey(profile.Path);
            var expectedDefault = DirectoryKey(ZenithPaths.AppDataDir);
            var expectedCustom = DirectoryKey(ZenithPaths.StagingParentFor(_instancesDir));
            if ((!WindowsPathSafety.IsDirectChildOf(stage, expectedDefault) &&
                 !WindowsPathSafety.IsDirectChildOf(stage, expectedCustom)) ||
                !Path.GetFileName(stage).StartsWith(".install-", StringComparison.Ordinal) ||
                File.GetAttributes(stage).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException(stage);
            if (!WindowsPathSafety.IsValidInstanceId(profile.Id))
                throw new InvalidDataException($"Invalid profile ID: '{profile.Id}'");
            if (string.IsNullOrWhiteSpace(profile.Name) || _instances.Any(i =>
                string.Equals(i.Id, profile.Id, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(i.Name, profile.Name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(i.Id, profile.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(string.Format(L10n.T("mp_create_failed"), profile.Name));

            var name = WindowsPathSafety.SanitizeSegment(profile.Name, profile.Id);
            var destination = Path.Combine(_instancesDir, name);
            if (Directory.Exists(destination) || _instances.Any(i =>
                !string.IsNullOrWhiteSpace(i.Path) &&
                string.Equals(DirectoryKey(i.Path), DirectoryKey(destination), StringComparison.OrdinalIgnoreCase)))
            {
                destination += "-" + profile.Id;
            }
            if (!WindowsPathSafety.IsDirectChildOf(destination, _instancesDir))
                throw new InvalidDataException($"Staged destination escapes instances directory: '{destination}'");
            var previous = _selectedInstanceId;
            var originalPath = profile.Path;
            var originalIconPath = profile.IconPath;
            using var mutation = BeginExternalMutationScope();
            if (profile.IconPath?.StartsWith(stage + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) == true)
                profile.IconPath = Path.Combine(destination, Path.GetRelativePath(stage, profile.IconPath));
            profile.Path = destination;
            try
            {
                AtomicFileWriter.WriteAllText(Path.Combine(stage, "instance.json"),
                    JsonSerializer.Serialize(profile, LauncherJsonContext.Default.InstanceModel));
                token.ThrowIfCancellationRequested();
                FileRetry.MoveDirectory(stage, destination);
            }
            catch
            {
                profile.Path = originalPath;
                profile.IconPath = originalIconPath;
                throw;
            }
            try
            {
                token.ThrowIfCancellationRequested();
                _instances.Add(profile);
                _selectedInstanceId = profile.Id;
                SaveInstances(requireSuccess: true);
            }
            catch (Exception failure)
            {
                _instances.Remove(profile);
                _selectedInstanceId = previous;
                profile.Path = originalPath;
                profile.IconPath = originalIconPath;
                try
                {
                    if (Directory.Exists(destination))
                        FileRetry.MoveDirectory(destination, stage);
                }
                catch (Exception rollback)
                {
                    LauncherLog.Error($"Staged profile rollback failed; files remain at '{destination}'", rollback);
                    throw new AggregateException(failure, rollback);
                }
                throw;
            }
        }
        try { InstanceCreated?.Invoke(profile); }
        catch (Exception ex) { LauncherLog.Error("Profile creation notification failed", ex); }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services;

/// <summary>A profile under construction, outside the directory watched for new instances.</summary>
internal sealed class ProfileStage : IDisposable
{
    private readonly string _root = Path.Combine(ZenithPaths.AppDataDir, $".install-{Guid.NewGuid():N}");
    internal InstanceModel Profile { get; }

    internal ProfileStage(string name, string version, string loader, string build)
    {
        Profile = new InstanceModel
        {
            Name = name.Trim(), Version = version, LoaderType = loader, LoaderVersion = build, Path = _root
        };
        Directory.CreateDirectory(_root);
    }

    internal InstanceModel Publish(IInstanceService service, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        service.PublishStagedInstance(Profile, token);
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
            if (!string.Equals(Path.GetDirectoryName(stage), DirectoryKey(ZenithPaths.AppDataDir), StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(stage).StartsWith(".install-", StringComparison.Ordinal) ||
                File.GetAttributes(stage).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException(stage);
            if (string.IsNullOrWhiteSpace(profile.Name) || _instances.Any(i => i.Id == profile.Id ||
                string.Equals(i.Name, profile.Name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(i.Id, profile.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(string.Format(L10n.T("mp_create_failed"), profile.Name));

            var name = string.Concat(profile.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).TrimEnd('.', ' ');
            if (name.Length == 0) name = profile.Id;
            var destination = Path.Combine(_instancesDir, name);
            if (Directory.Exists(destination) || _instances.Any(i => string.Equals(i.Path, destination, StringComparison.OrdinalIgnoreCase)))
                destination += "-" + profile.Id;
            var previous = _selectedInstanceId;
            using var mutation = BeginExternalMutationScope();
            if (profile.IconPath?.StartsWith(stage + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) == true)
                profile.IconPath = Path.Combine(destination, Path.GetRelativePath(stage, profile.IconPath));
            profile.Path = destination;
            AtomicFileWriter.WriteAllText(Path.Combine(stage, "instance.json"),
                JsonSerializer.Serialize(profile, LauncherJsonContext.Default.InstanceModel));
            token.ThrowIfCancellationRequested();
            Directory.Move(stage, destination);
            try
            {
                token.ThrowIfCancellationRequested();
                _instances.Add(profile);
                _selectedInstanceId = profile.Id;
                SaveInstances(requireSuccess: true);
            }
            catch
            {
                _instances.Remove(profile);
                _selectedInstanceId = previous;
                Directory.Move(destination, stage);
                throw;
            }
        }
        try { InstanceCreated?.Invoke(profile); }
        catch (Exception ex) { LauncherLog.Error("Profile creation notification failed", ex); }
    }
}

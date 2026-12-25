using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using static ZenithLauncher.PluginApi.PluginOperationKind;

namespace ZenithLauncher.Services;

public enum DirectoryMode
{
    Separate,
    Family,
    Shared
}

public partial class InstanceService : IInstanceService, IDisposable
{
    private readonly string _instancesFilePath;
    private readonly string _instancesDir;
    private readonly string _instancesDirFullPrefix;
    private List<InstanceModel> _instances = new();
    private string? _selectedInstanceId;
    private readonly object _lock = new();
    private bool _indexReadFailed;
    internal Plugins.PluginOperations? Operations
    {
        get;
        set
        {
            lock (_lock)
            {
                field = value;
                foreach (var instance in _instances) instance.Operations = value;
            }
        }
    }

    public InstanceService()
    {
        var zenithDir = ZenithPaths.AppDataDir;
        _instancesDir = ZenithPaths.InstancesDir;
        _instancesDirFullPrefix = Path.GetFullPath(_instancesDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        _instancesFilePath = Path.Combine(zenithDir, "instances.json");

        Directory.CreateDirectory(zenithDir);
        Directory.CreateDirectory(_instancesDir);

        LoadInstances();
        StartWatchers();
    }

    public event Action? InstancesChanged;
    public event Action<InstanceModel>? InstanceCreated;
    public event Action<string>? InstanceDeleted;

    public void NotifyInstancesChanged()
    {
        if (!_disposed)
            InstancesChanged?.Invoke();
    }

    public IReadOnlyList<InstanceModel> GetInstances() { lock (_lock) return _instances.ToList().AsReadOnly(); }

    public InstanceModel? GetSelectedInstance() { lock (_lock) return _instances.FirstOrDefault(i => i.Id == _selectedInstanceId); }

    public void SetSelectedInstance(string instanceId)
    {
        lock (_lock)
        {
            _selectedInstanceId = instanceId;
            foreach (var inst in _instances)
                inst.IsSelected = inst.Id == instanceId;
            SaveInstances();
        }
    }

    public string? SelectedInstanceId
    {
        get { lock (_lock) return _selectedInstanceId; }
    }

    public Task<InstanceModel?> CreateInstanceAsync(string name, string version, string loaderType = "Vanilla", string loaderBuild = "")
    {
        PluginOperation? operation;
        try { operation = Operations?.Begin(ProfileCreate, subject: version, value: name.Trim()); }
        catch (OperationCanceledException) { return Task.FromResult<InstanceModel?>(null); }
        var trimmedName = (operation?.Value ?? name).Trim();

        var zenithDir = ZenithPaths.AppDataDir;
        var dirMode = GetSelectedDirectoryMode();

        var safeName = Regex.Replace(trimmedName, @"[\\/:*?""<>|]", "_").TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(safeName))
            safeName = "Profile_" + Guid.NewGuid().ToString("N")[..6];

        var instanceId = Guid.NewGuid().ToString("N");
        string folderPath;
        if (dirMode == DirectoryMode.Family)
        {
            var split = version.Split('.');
            var familyName = split.Length >= 2 ? $"{split[0]}.{split[1]}x" : $"{version}x";
            folderPath = Path.Combine(ZenithPaths.SharedRootDir, "families", familyName);
        }
        else if (dirMode == DirectoryMode.Shared)
        {
            folderPath = Path.Combine(ZenithPaths.SharedRootDir, "shared_game");
        }
        else
        {
            folderPath = Path.Combine(_instancesDir, safeName);
        }

        var instance = new InstanceModel
        {
            Id = instanceId,
            Operations = Operations,
            Name = trimmedName,
            Version = version,
            LoaderType = loaderType,
            LoaderVersion = loaderBuild,
            Path = folderPath
        };

        lock (_lock)
        {
            if (_indexReadFailed || _instances.Any(i => i.Name.Equals(trimmedName, StringComparison.OrdinalIgnoreCase) ||
                i.Id.Equals(trimmedName, StringComparison.OrdinalIgnoreCase)))
                return Task.FromResult<InstanceModel?>(null);

            using var mutation = BeginExternalMutationScope();
            var previous = _selectedInstanceId;
            var dedicated = dirMode == DirectoryMode.Separate;
            if (dedicated && (Directory.Exists(folderPath) || _instances.Any(i =>
                string.Equals(DirectoryKey(i.Path), DirectoryKey(folderPath), StringComparison.OrdinalIgnoreCase))))
            {
                folderPath += "-" + instanceId;
                instance.Path = folderPath;
            }
            bool created = false;
            try
            {
                Directory.CreateDirectory(folderPath);
                created = true;
                _instances.Add(instance);
                _selectedInstanceId = instance.Id;
                SaveInstances(requireSuccess: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _instances.Remove(instance);
                _selectedInstanceId = previous;
                LauncherLog.Error($"Failed to create profile '{trimmedName}'", ex);
                if (dedicated && created)
                {
                    try { Directory.Delete(folderPath, recursive: false); }
                    catch (Exception cleanup) { LauncherLog.Error($"Failed to remove empty folder '{folderPath}'", cleanup); }
                }
                return Task.FromResult<InstanceModel?>(null);
            }
        }

        if (operation != null) Operations?.Complete(operation with { InstanceId = instanceId, Value = trimmedName });
        InstanceCreated?.Invoke(instance);
        return Task.FromResult<InstanceModel?>(instance);
    }

    private static string DirectoryKey(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    // Only a dedicated, direct child of instances/ is owned by a single profile.
    // Never infer ownership from the current preference (it may have changed).
    private bool OwnsDirectory(InstanceModel instance)
    {
        if (!Directory.Exists(instance.Path)) return false;
        var path = DirectoryKey(instance.Path);
        if (!string.Equals(Path.GetDirectoryName(path), DirectoryKey(_instancesDir), StringComparison.OrdinalIgnoreCase) ||
            File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            return false;

        foreach (var other in _instances)
        {
            if (other.Id == instance.Id) continue;
            var otherPath = DirectoryKey(other.Path);
            if (Directory.Exists(otherPath) && File.GetAttributes(otherPath).HasFlag(FileAttributes.ReparsePoint) &&
                Directory.ResolveLinkTarget(otherPath, true) is { } target)
                otherPath = DirectoryKey(target.FullName);
            if (string.Equals(otherPath, path, StringComparison.OrdinalIgnoreCase) ||
                otherPath.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    public void DeleteInstance(string instanceId)
    {
        var profile = GetInstances().FirstOrDefault(i => i.Id == instanceId);
        if (profile == null) throw new InvalidOperationException(string.Format(L10n.T("cb_delete_not_found"), instanceId));
        var pack = string.IsNullOrEmpty(profile.ModpackId) ? null : Operations?.Begin(ModpackDelete, instanceId, profile.ModpackId, "delete");
        var operation = Operations?.Begin(ProfileDelete, instanceId, profile.Name, pack?.Value ?? "delete");
        Exception? cleanupFailure = null;
        lock (_lock)
        {
            var inst = _instances.FirstOrDefault(i => i.Id == instanceId);
            if (inst == null) throw new InvalidOperationException(string.Format(L10n.T("cb_delete_not_found"), instanceId));
            if (IsBusy(inst)) throw new InvalidOperationException(L10n.T("instance_running_locked"));

            using var mutation = BeginExternalMutationScope();
            // Move out of discovery first. A failed index commit can still restore the entire folder.
            string? staged = null;
            if (OwnsDirectory(inst))
            {
                staged = Path.Combine(ZenithPaths.StagingParentFor(inst.Path), $".deleting-{Guid.NewGuid():N}");
                FileRetry.MoveDirectory(DirectoryKey(inst.Path), staged);
            }

            var index = _instances.IndexOf(inst);
            var previousSelection = _selectedInstanceId;
            _instances.RemoveAt(index);
            if (_selectedInstanceId == instanceId)
                _selectedInstanceId = _instances.FirstOrDefault()?.Id;
            try
            {
                SaveInstances(requireSuccess: true);
            }
            catch (Exception failure)
            {
                _instances.Insert(index, inst);
                _selectedInstanceId = previousSelection;
                try
                {
                    if (staged != null && Directory.Exists(staged)) FileRetry.MoveDirectory(staged, inst.Path);
                }
                catch (Exception rollback)
                {
                    LauncherLog.Error($"Profile rollback failed; check '{staged}'", rollback);
                    throw new AggregateException(failure, rollback);
                }
                throw;
            }

            if (staged != null)
            {
                try
                {
                    if (operation?.Value == "backup")
                    {
                        var backup = Directory.CreateDirectory(Path.Combine(ZenithPaths.AppDataDir, ".zenith_backups", "profiles"));
                        FileRetry.MoveDirectory(staged, Path.Combine(backup.FullName, Guid.NewGuid().ToString("N")));
                    }
                    else FileRetry.DeleteDirectory(staged, recursive: true);
                }
                catch (Exception failure)
                {
                    // Do not restore a partially deleted staged directory back into the index.
                    LauncherLog.Error($"Profile '{instanceId}' removed from index, but failed to delete staged directory '{staged}'", failure);
                    cleanupFailure = failure;
                }
            }
        }
        InstanceDeleted?.Invoke(instanceId);
        if (cleanupFailure != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cleanupFailure).Throw();
        Operations?.Complete(operation);
        if (pack != null) Operations?.Complete(pack with { Value = operation!.Value });
    }

    public Task DeleteInstanceAsync(string instanceId) => Task.Run(() => DeleteInstance(instanceId));

    public void SaveInstance(InstanceModel instance)
    {
        PluginOperation? operation;
        try { operation = Operations?.Begin(ProfileEdit, instance.Id, "group", instance.Group); }
        catch (OperationCanceledException)
        {
            // The editor updates the live object before requesting persistence. Restore it
            // so a later selection or reorder cannot silently commit a vetoed edit.
            lock (_lock)
            {
                if (!_indexReadFailed && File.Exists(_instancesFilePath))
                {
                    var saved = JsonSerializer.Deserialize(File.ReadAllText(_instancesFilePath), LauncherJsonContext.Default.InstancesStore);
                    if (saved?.Instances.FirstOrDefault(i => i.Id == instance.Id) is { } snapshot)
                        Shell.ProfileSyncCoordinator.ApplyPersistedMetadata(instance, snapshot);
                }
            }
            throw;
        }
        lock (_lock)
        {
            // A watcher reload may have replaced the object still held by the editor.
            // Explicit saves win by ID, but cannot resurrect or relocate a profile.
            var index = _instances.FindIndex(i => string.Equals(i.Id, instance.Id, StringComparison.OrdinalIgnoreCase));
            if (index < 0) return;
            var current = _instances[index];
            if (!string.Equals(DirectoryKey(current.Path), DirectoryKey(instance.Path), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(L10n.T("rename_error"));

            if (operation != null) instance.Group = operation.Value;
            instance.Operations = Operations;
            var json = JsonSerializer.Serialize(instance, LauncherJsonContext.Default.InstanceModel);
            var snapshot = JsonSerializer.Deserialize(json, LauncherJsonContext.Default.InstanceModel)!;
            _instances[index] = snapshot;
            try { SaveInstances(requireSuccess: true); }
            catch
            {
                _instances[index] = current;
                throw;
            }
            _instances[index] = instance;

            // The index is authoritative. Only dedicated folders have a discovery mirror.
            if (OwnsDirectory(snapshot))
                AtomicFileWriter.WriteAllText(Path.Combine(snapshot.Path, "instance.json"), json);
        }
        Operations?.Complete(operation);
    }

    public Task SaveInstanceAsync(InstanceModel instance) => Task.Run(() => SaveInstance(instance));

    public static DirectoryMode GetSelectedDirectoryMode()
    {
        try
        {
            var cfg = LauncherConfigData.Load();
            var modeStr = cfg.SelectedDirectoryMode ?? "";
            if (modeStr.Contains("Family", StringComparison.OrdinalIgnoreCase))
                return DirectoryMode.Family;
            if (modeStr.Contains("Do not use", StringComparison.OrdinalIgnoreCase) || modeStr.Contains("shared", StringComparison.OrdinalIgnoreCase))
                return DirectoryMode.Shared;
        }
        catch (Exception ex) { LauncherLog.Error("Failed to read profile directory mode; using separate directories", ex); }
        return DirectoryMode.Separate;
    }

    private void LoadInstances()
    {
        lock (_lock)
        {
            bool needsCleanupSave = false;
            if (File.Exists(_instancesFilePath))
            {
                try
                {
                    var json = File.ReadAllText(_instancesFilePath);
                    var store = JsonSerializer.Deserialize(json, LauncherJsonContext.Default.InstancesStore);
                    if (store?.Instances is { } raw)
                    {
                        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        _instances = new List<InstanceModel>(raw.Count);
                        foreach (var inst in raw)
                        {
                            if (inst == null || string.IsNullOrWhiteSpace(inst.Path) || string.IsNullOrWhiteSpace(inst.Name))
                            {
                                needsCleanupSave = true;
                                continue;
                            }
                            if (string.IsNullOrWhiteSpace(inst.Id))
                            {
                                inst.Id = Guid.NewGuid().ToString("N");
                                needsCleanupSave = true;
                            }
                            if (!seenIds.Add(inst.Id))
                            {
                                needsCleanupSave = true;
                                continue;
                            }
                            _instances.Add(inst);
                        }
                        _selectedInstanceId = store.SelectedInstanceId;
                        if (string.IsNullOrWhiteSpace(_selectedInstanceId) || !_instances.Any(i => i.Id == _selectedInstanceId))
                            _selectedInstanceId = _instances.FirstOrDefault()?.Id;
                    }
                    else throw new JsonException();
                }
                catch (Exception ex)
                {
                    _indexReadFailed = true;
                    LauncherLog.Error("Failed to load instances.json", ex);
                    return; // Never overwrite an unreadable index with discovered folders.
                }
            }

            _indexReadFailed = false;
            // Auto-discovery of manually dragged profile folders
            if (Directory.Exists(_instancesDir))
            {
                bool discovered = false;
                var indexedPaths = _instances.Select(i => DirectoryKey(i.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var dir in Directory.EnumerateDirectories(_instancesDir))
                {
                    var key = DirectoryKey(dir);
                    var dirLeaf = Path.GetFileName(dir);
                    if (dirLeaf.StartsWith(".zenith_", StringComparison.OrdinalIgnoreCase) ||
                        dirLeaf.StartsWith(".install-", StringComparison.OrdinalIgnoreCase) ||
                        dirLeaf.StartsWith(".deleting-", StringComparison.OrdinalIgnoreCase) ||
                        indexedPaths.Contains(key) ||
                        new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint))
                        continue;

                    var instName = Path.GetFileName(dir);
                    var instJsonPath = Path.Combine(dir, "instance.json");
                    InstanceModel? newInst = null;
                    try
                    {
                        using var metadata = JsonDocument.Parse(File.ReadAllText(instJsonPath));
                        // InstanceModel supplies defaults for absent fields, including a new ID and version.
                        var root = metadata.RootElement;
                        if (root.ValueKind != JsonValueKind.Object || !root.EnumerateObject().Any(p =>
                            p.Name.Equals(nameof(InstanceModel.Version), StringComparison.OrdinalIgnoreCase)))
                            throw new JsonException();
                        newInst = root.Deserialize(LauncherJsonContext.Default.InstanceModel);
                        if (newInst == null || string.IsNullOrWhiteSpace(newInst.Id) || string.IsNullOrWhiteSpace(newInst.Version))
                            throw new JsonException();
                    }
                    catch (FileNotFoundException) { /* Plain folders without metadata still support discovery. */ }
                    catch (Exception ex)
                    {
                        LauncherLog.Error($"Failed to read discovered profile metadata: {instJsonPath}", ex);
                        continue;
                    }

                    if (newInst == null)
                    {
                        newInst = new InstanceModel
                        {
                            Id = Guid.NewGuid().ToString("N"),
                            Name = instName,
                            Version = "1.20.1",
                            LoaderType = "Vanilla",
                            Path = dir,
                            CreatedAt = Directory.GetCreationTime(dir)
                        };
                    }
                    else
                    {
                        var copied = _instances.Any(i => string.Equals(i.Id, newInst.Id, StringComparison.OrdinalIgnoreCase));
                        var moved = !string.Equals(newInst.Path, dir, StringComparison.Ordinal);
                        newInst.Path = dir;
                        if (copied)
                        {
                            newInst.Id = Guid.NewGuid().ToString("N");
                            newInst.Name = instName;
                            // A folder copy is not the catalog installation of the original.
                            newInst.ModpackId = "";
                            newInst.ModpackSource = null;
                            newInst.ModpackVersion = "";
                        }
                        if (string.IsNullOrWhiteSpace(newInst.Name)) newInst.Name = instName;
                        if (copied || moved)
                        {
                            try
                            {
                                AtomicFileWriter.WriteAllText(instJsonPath,
                                    JsonSerializer.Serialize(newInst, LauncherJsonContext.Default.InstanceModel));
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                LauncherLog.Error($"Cannot persist discovered profile in '{dir}'", ex);
                                continue;
                            }
                        }
                    }
                    _instances.Add(newInst);
                    discovered = true;
                }
                if (discovered || needsCleanupSave)
                {
                    // Save them back immediately so they persist cleanly
                    if (string.IsNullOrWhiteSpace(_selectedInstanceId) || !_instances.Any(i => i.Id == _selectedInstanceId))
                        _selectedInstanceId = _instances.FirstOrDefault()?.Id;
                    SaveInstances();
                }
            }
            else if (needsCleanupSave)
            {
                SaveInstances();
            }
            foreach (var loaded in _instances) loaded.Operations = Operations;
            CaptureDiskSnapshotLocked();
        }
    }

    private void SaveInstances(bool requireSuccess = false)
    {
        try
        {
            if (_indexReadFailed) throw new IOException(string.Format(L10n.T("cs_save_error"), _instancesFilePath));
            var store = new InstancesStore
            {
                Instances = _instances,
                SelectedInstanceId = _selectedInstanceId
            };
            var json = JsonSerializer.Serialize(store, LauncherJsonContext.Default.InstancesStore);
            BeginSuppressWatcher();
            try
            {
                AtomicFileWriter.WriteAllText(_instancesFilePath, json);
            }
            finally
            {
                EndSuppressWatcher();
            }
            CaptureDiskSnapshotLocked();
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to save instances.json", ex);
            if (requireSuccess) throw;
        }
    }

    public Task<(bool ok, string? error)> RenameInstanceAsync(InstanceModel instance, string newName)
    {
        try
        {
            var edit = Operations?.Begin(ProfileEdit, instance.Id, "name", newName);
            var result = RenameInstance(instance, edit?.Value ?? newName);
            if (result.ok) Operations?.Complete(edit);
            return Task.FromResult(result);
        }
        catch (OperationCanceledException ex) { return Task.FromResult<(bool, string?)>((false, ex.Message)); }
    }

    private (bool ok, string? error) RenameInstance(InstanceModel instance, string newName)
    {
        var trimmed = newName.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return (false, L10n.T("rename_empty"));

        var safeName = Regex.Replace(trimmed, @"[\\/:*?""<>|]", "_").TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(safeName))
            return (false, L10n.T("rename_empty"));

        lock (_lock)
        {
            if (_instances.Any(i => i.Id != instance.Id &&
                i.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
                return (false, L10n.T("rename_conflict"));
            var index = _instances.FindIndex(i => i.Id == instance.Id);
            if (index < 0 || !string.Equals(DirectoryKey(_instances[index].Path), DirectoryKey(instance.Path), StringComparison.OrdinalIgnoreCase))
                return (false, L10n.T("rename_error"));

            var current = _instances[index];
            if (IsBusy(current) || instance.IsRunning || instance.IsLaunching)
                return (false, L10n.T("instance_running_locked"));
            var oldPath = current.Path;
            var dedicated = OwnsDirectory(current);
            var destination = dedicated ? Path.Combine(_instancesDir, safeName) : oldPath;
            var move = !string.Equals(DirectoryKey(destination), DirectoryKey(oldPath), StringComparison.OrdinalIgnoreCase);
            if (move && Directory.Exists(destination)) return (false, L10n.T("rename_folder_exists"));

            var updatedIconPath = instance.IconPath;
            if (move && !string.IsNullOrWhiteSpace(updatedIconPath))
            {
                try
                {
                    var normalizedOldRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(oldPath)) + Path.DirectorySeparatorChar;
                    var fullIcon = Path.GetFullPath(updatedIconPath);
                    if (fullIcon.StartsWith(normalizedOldRoot, StringComparison.OrdinalIgnoreCase))
                        updatedIconPath = Path.Combine(destination, fullIcon[normalizedOldRoot.Length..]);
                }
                catch { }
            }

            using var mutation = BeginExternalMutationScope();
            var snapshot = JsonSerializer.Deserialize(JsonSerializer.Serialize(instance, LauncherJsonContext.Default.InstanceModel),
                LauncherJsonContext.Default.InstanceModel)!;
            snapshot.Path = destination;
            snapshot.Name = trimmed;
            snapshot.IconPath = updatedIconPath;
            var moved = false;
            try
            {
                if (move)
                {
                    Catalog.ContentInstalledRegistry.MigrateLegacy(oldPath, oldPath);
                    FileRetry.MoveDirectory(oldPath, destination);
                    moved = true;
                }
                _instances[index] = snapshot;
                SaveInstances(requireSuccess: true);
            }
            catch (Exception ex)
            {
                _instances[index] = current;
                LauncherLog.Error($"Failed to rename profile '{oldPath}' to '{destination}'", ex);
                if (moved)
                {
                    try { FileRetry.MoveDirectory(destination, oldPath); }
                    catch (Exception rollback) { LauncherLog.Error($"Profile rollback failed; files remain at '{destination}'", rollback); }
                }
                return (false, L10n.T("rename_error"));
            }

            _instances[index] = instance;
            instance.Path = destination;
            instance.Name = trimmed;
            instance.IconPath = updatedIconPath;
            if (dedicated)
            {
                try { AtomicFileWriter.WriteAllText(Path.Combine(destination, "instance.json"),
                    JsonSerializer.Serialize(snapshot, LauncherJsonContext.Default.InstanceModel)); }
                catch (Exception ex) { LauncherLog.Error($"Failed to update discovery mirror in '{destination}'", ex); }
            }
            return (true, null);
        }
    }

    public void ReorderInstances(string movedId, string targetId, bool dropAfter, bool save = true)
    {
        lock (_lock)
        {
            var moved = _instances.FirstOrDefault(i => i.Id == movedId);
            var target = _instances.FirstOrDefault(i => i.Id == targetId);
            if (moved == null || target == null || moved == target) return;

            _instances.Remove(moved);
            var idx = _instances.IndexOf(target);
            if (dropAfter) idx++;
            if (idx < 0) idx = 0;
            if (idx > _instances.Count) idx = _instances.Count;
            _instances.Insert(idx, moved);
            if (save) SaveInstances();
        }
    }

    public void SetInstanceOrder(IReadOnlyList<string> orderedIds)
    {
        lock (_lock)
        {
            var byId = _instances.ToDictionary(i => i.Id);
            _instances.Clear();
            foreach (var id in orderedIds)
            {
                if (byId.TryGetValue(id, out var inst))
                    _instances.Add(inst);
            }
            SaveInstances();
        }
    }
}



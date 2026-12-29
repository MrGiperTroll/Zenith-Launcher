using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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
    internal Action<string> DeleteStagedProfile { get; init; } = path => FileRetry.DeleteDirectory(path, recursive: true);
    private readonly string _instancesFilePath;
    private readonly string _instancesDir;
    private List<InstanceModel> _instances = new();
    private string? _selectedInstanceId;
    private readonly object _lock = new();
    private bool _indexReadFailed;
    private List<InstanceModel> _committedProfiles = new();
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
        _instancesFilePath = Path.Combine(zenithDir, "instances.json");

        Directory.CreateDirectory(zenithDir);
        Directory.CreateDirectory(_instancesDir);

        LoadInstances();
        foreach (var profile in GetInstances())
        {
            try { Catalog.PackUpdateJournal.RecoverAtStartup(this, profile); }
            catch (Exception ex) { LauncherLog.Error($"Pending pack recovery failed for '{profile.Name}'; profile use is blocked.", ex); }
        }
        RepairDiscoveryMirrorsAtStartup();
        StartWatchers();
    }

    private void RepairDiscoveryMirrorsAtStartup()
    {
        if (_indexReadFailed || !File.Exists(_instancesFilePath)) return;
        try
        {
            // Only the durable index can authorize a mirror update, not an unsaved or
            // partially recovered in-memory profile.
            var persisted = JsonSerializer.Deserialize(File.ReadAllText(_instancesFilePath), LauncherJsonContext.Default.InstancesStore);
            if (persisted?.Instances == null) return;
            foreach (var profile in persisted.Instances)
            {
                if (profile == null || !OwnsDirectory(profile)) continue;
                var mirror = Path.Combine(profile.Path, "instance.json");
                try
                {
                    if (File.Exists(mirror) && File.GetAttributes(mirror).HasFlag(FileAttributes.ReparsePoint))
                        continue;
                    var json = JsonSerializer.Serialize(profile, LauncherJsonContext.Default.InstanceModel);
                    if (File.Exists(mirror) && new FileInfo(mirror).Length <= 2 * 1024 * 1024 &&
                        File.ReadAllText(mirror) == json) continue;
                    AtomicFileWriter.WriteAllText(mirror, json);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    LauncherLog.Warn($"Discovery mirror retry failed for {profile.Id}: {ex.GetType().Name}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LauncherLog.Warn($"Discovery mirror reconciliation skipped: {ex.GetType().Name}");
        }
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

        var safeName = WindowsPathSafety.SanitizeSegment(trimmedName, "Profile_" + Guid.NewGuid().ToString("N")[..6]);

        var instanceId = Guid.NewGuid().ToString("N");
        string folderPath;
        if (dirMode == DirectoryMode.Family)
        {
            var split = version.Split('.');
            var rawFamilyName = split.Length >= 2 ? $"{split[0]}.{split[1]}x" : $"{version}x";
            var familyName = WindowsPathSafety.SanitizeSegment(rawFamilyName, "unknownx");
            var familiesRoot = Path.Combine(ZenithPaths.SharedRootDir, "families");
            folderPath = Path.Combine(familiesRoot, familyName);
            if (!WindowsPathSafety.IsDirectChildOf(folderPath, familiesRoot))
                return Task.FromResult<InstanceModel?>(null);
        }
        else if (dirMode == DirectoryMode.Shared)
        {
            folderPath = Path.Combine(ZenithPaths.SharedRootDir, "shared_game");
        }
        else
        {
            folderPath = Path.Combine(_instancesDir, safeName);
            if (!WindowsPathSafety.IsDirectChildOf(folderPath, _instancesDir))
                return Task.FromResult<InstanceModel?>(null);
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
                !string.IsNullOrWhiteSpace(i.Path) &&
                string.Equals(DirectoryKey(i.Path), DirectoryKey(folderPath), StringComparison.OrdinalIgnoreCase))))
            {
                folderPath += "-" + instanceId;
                if (!WindowsPathSafety.IsDirectChildOf(folderPath, _instancesDir))
                    return Task.FromResult<InstanceModel?>(null);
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
        if (string.IsNullOrWhiteSpace(instance.Path) || !Directory.Exists(instance.Path)) return false;
        try
        {
            if (WindowsPathSafety.HasAlternateDataStream(instance.Path) ||
                File.GetAttributes(instance.Path).HasFlag(FileAttributes.ReparsePoint))
                return false;

            var rawPath = DirectoryKey(instance.Path);
            if (!WindowsPathSafety.IsDirectChildOf(rawPath, _instancesDir))
                return false;

            var resolvedPath = WindowsPathSafety.ResolveFinalPathWithAncestors(rawPath);
            var resolvedInstancesDir = WindowsPathSafety.ResolveFinalPathWithAncestors(_instancesDir);
            if (!WindowsPathSafety.IsDirectChildOf(resolvedPath, resolvedInstancesDir))
                return false;

            foreach (var other in _instances)
            {
                if (string.Equals(other.Id, instance.Id, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrWhiteSpace(other.Path)) continue;
                var otherResolved = WindowsPathSafety.ResolveFinalPathWithAncestors(other.Path);
                if (string.Equals(otherResolved, resolvedPath, StringComparison.OrdinalIgnoreCase) ||
                    WindowsPathSafety.IsUnderDirectory(otherResolved, resolvedPath, allowEqual: true))
                    return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Cannot verify directory ownership for '{instance.Path}': {ex.Message}");
            return false;
        }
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
            ThrowIfPendingPackRecovery(DirectoryKey(inst.Path));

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
                        var backup = Directory.CreateDirectory(Path.Combine(ZenithPaths.StagingParentFor(staged), ".zenith_backups", "profiles"));
                        FileRetry.MoveDirectory(staged, Path.Combine(backup.FullName, Guid.NewGuid().ToString("N")));
                    }
                    else DeleteStagedProfile(staged);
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
                RestoreCommittedMetadata(instance);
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
                RestoreCommittedMetadata(current);
                if (!ReferenceEquals(current, instance)) RestoreCommittedMetadata(instance);
                throw;
            }
            _instances[index] = instance;

            // The index is authoritative. Only dedicated folders have a discovery mirror.
            if (OwnsDirectory(snapshot))
            {
                try { AtomicFileWriter.WriteAllText(Path.Combine(snapshot.Path, "instance.json"), json); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    LauncherLog.Warn($"Profile index saved, discovery mirror pending for {snapshot.Id}: {ex.GetType().Name}");
                }
            }
        }
        Operations?.Complete(operation);
    }

    private void RestoreCommittedMetadata(InstanceModel instance)
    {
        if (_committedProfiles.FirstOrDefault(i => string.Equals(i.Id, instance.Id, StringComparison.OrdinalIgnoreCase)) is { } committed)
            Shell.ProfileSyncCoordinator.ApplyPersistedMetadata(instance, committed);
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
                        _committedProfiles = JsonSerializer.Deserialize(json, LauncherJsonContext.Default.InstancesStore)!.Instances.Where(i => i != null).ToList();
                        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        _instances = new List<InstanceModel>(raw.Count);
                        foreach (var inst in raw)
                        {
                            if (inst == null || string.IsNullOrWhiteSpace(inst.Path) || string.IsNullOrWhiteSpace(inst.Name))
                            {
                                needsCleanupSave = true;
                                continue;
                            }
                            if (!WindowsPathSafety.IsValidInstanceId(inst.Id))
                            {
                                LauncherLog.Warn($"Replacing invalid instance ID '{inst.Id}' for profile '{inst.Name}'.");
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
                var indexedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var inst in _instances)
                {
                    if (string.IsNullOrWhiteSpace(inst.Path) || WindowsPathSafety.HasAlternateDataStream(inst.Path))
                        continue;
                    try { indexedPaths.Add(DirectoryKey(inst.Path)); }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                        LauncherLog.Warn($"Skipping malformed profile path '{inst.Path}' while indexing: {ex.Message}");
                    }
                }
                foreach (var dir in Directory.EnumerateDirectories(_instancesDir))
                {
                    var key = DirectoryKey(dir);
                    var dirLeaf = Path.GetFileName(dir);
                    if (IsLauncherReservedSubdir(dirLeaf) ||
                        indexedPaths.Contains(key) ||
                        new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint))
                        continue;

                    var instName = Path.GetFileName(dir);
                    var instJsonPath = Path.Combine(dir, "instance.json");
                    InstanceModel? newInst = null;
                    bool invalidDiscoveredId = false;
                    if (WindowsPathSafety.HasAlternateDataStream(instJsonPath))
                        continue;
                    if (File.Exists(instJsonPath))
                    {
                        try
                        {
                            if (File.GetAttributes(instJsonPath).HasFlag(FileAttributes.ReparsePoint))
                            {
                                LauncherLog.Error($"Refusing to read reparse-point profile metadata: {instJsonPath}");
                                continue;
                            }
                            using var metadata = JsonDocument.Parse(InstanceImportService.ReadBoundedText(instJsonPath));
                            // InstanceModel supplies defaults for absent fields, including a new ID and version.
                            var root = metadata.RootElement;
                            if (root.ValueKind != JsonValueKind.Object || !root.EnumerateObject().Any(p =>
                                p.Name.Equals(nameof(InstanceModel.Version), StringComparison.OrdinalIgnoreCase)))
                                throw new JsonException();
                            newInst = root.Deserialize(LauncherJsonContext.Default.InstanceModel);
                            if (newInst == null || string.IsNullOrWhiteSpace(newInst.Version))
                                throw new JsonException();
                            if (!WindowsPathSafety.IsValidInstanceId(newInst.Id))
                            {
                                LauncherLog.Warn($"Replacing invalid discovered profile ID '{newInst.Id}' in '{dir}'.");
                                newInst.Id = Guid.NewGuid().ToString("N");
                                invalidDiscoveredId = true;
                            }
                        }
                        catch (FileNotFoundException) { /* Plain folders without metadata still support discovery. */ }
                        catch (Exception ex)
                        {
                            LauncherLog.Error($"Failed to read discovered profile metadata: {instJsonPath}", ex);
                            continue;
                        }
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
                        var existingById = _instances.FirstOrDefault(i => string.Equals(i.Id, newInst.Id, StringComparison.OrdinalIgnoreCase));
                        if (existingById != null && !Directory.Exists(existingById.Path))
                        {
                            var previousPath = existingById.Path;
                            var previousIconPath = existingById.IconPath;
                            var reboundIconPath = previousIconPath;
                            if (!string.IsNullOrWhiteSpace(previousIconPath) && !string.IsNullOrWhiteSpace(previousPath))
                            {
                                try
                                {
                                    var prevRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(previousPath)) + Path.DirectorySeparatorChar;
                                    var fullIcon = Path.GetFullPath(previousIconPath);
                                    if (fullIcon.StartsWith(prevRoot, StringComparison.OrdinalIgnoreCase))
                                        reboundIconPath = Path.Combine(dir, fullIcon[prevRoot.Length..]);
                                }
                                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                                {
                                    LauncherLog.Warn($"Could not remap icon path '{previousIconPath}' while rebinding '{dir}': {ex.Message}");
                                }
                            }

                            existingById.Path = dir;
                            existingById.IconPath = reboundIconPath;
                            if (string.IsNullOrWhiteSpace(existingById.Name)) existingById.Name = instName;
                            try
                            {
                                AtomicFileWriter.WriteAllText(instJsonPath,
                                    JsonSerializer.Serialize(existingById, LauncherJsonContext.Default.InstanceModel));
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                existingById.Path = previousPath;
                                existingById.IconPath = previousIconPath;
                                LauncherLog.Error($"Cannot persist rebound profile in '{dir}'", ex);
                                continue;
                            }
                            indexedPaths.Add(key);
                            discovered = true;
                            continue;
                        }

                        var copied = existingById != null;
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
                        if (copied || moved || invalidDiscoveredId)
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
                    indexedPaths.Add(key);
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
            var committed = JsonSerializer.Deserialize(json, LauncherJsonContext.Default.InstancesStore)!.Instances;
            BeginSuppressWatcher();
            try
            {
                AtomicFileWriter.WriteAllText(_instancesFilePath, json);
                _committedProfiles = committed;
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

        var safeName = WindowsPathSafety.SanitizeSegment(trimmed, "");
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
            try { ThrowIfPendingPackRecovery(DirectoryKey(current.Path)); }
            catch (IOException ex) { return (false, ex.Message); }
            var oldPath = current.Path;
            var dedicated = OwnsDirectory(current);
            var destination = dedicated ? Path.Combine(_instancesDir, safeName) : oldPath;
            if (dedicated && !WindowsPathSafety.IsDirectChildOf(destination, _instancesDir))
                return (false, L10n.T("rename_error"));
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
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    LauncherLog.Warn($"Could not remap icon path '{updatedIconPath}' during profile rename: {ex.Message}");
                }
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
        if (orderedIds == null) return;
        lock (_lock)
        {
            var original = _instances.ToList();
            var byId = new Dictionary<string, InstanceModel>(original.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var inst in original)
                byId.TryAdd(inst.Id, inst);

            var reordered = new List<InstanceModel>(original.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in orderedIds)
            {
                if (string.IsNullOrEmpty(id) || !seen.Add(id))
                    continue;
                if (byId.TryGetValue(id, out var inst))
                    reordered.Add(inst);
            }

            foreach (var inst in original)
            {
                if (seen.Add(inst.Id))
                    reordered.Add(inst);
            }

            _instances = reordered;
            SaveInstances();
        }
    }
}



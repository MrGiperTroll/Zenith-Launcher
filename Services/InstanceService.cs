using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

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
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _instanceWriteLocks = new(StringComparer.OrdinalIgnoreCase);

    public InstanceService()
    {
        var zenithDir = ZenithPaths.AppDataDir;
        _instancesDir = Path.Combine(zenithDir, "instances");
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
        var trimmedName = name.Trim();

        lock (_lock)
        {
            if (_instances.Any(i => i.Name.Equals(trimmedName, StringComparison.OrdinalIgnoreCase)))
                return Task.FromResult<InstanceModel?>(null);

            if (_instances.Any(i => i.Id.Equals(trimmedName, StringComparison.OrdinalIgnoreCase)))
                return Task.FromResult<InstanceModel?>(null);
        }

        var zenithDir = ZenithPaths.AppDataDir;
        var dirMode = GetSelectedDirectoryMode();

        var safeName = Regex.Replace(trimmedName, @"[\\/:*?""<>|]", "_");
        if (string.IsNullOrWhiteSpace(safeName))
            safeName = "Profile_" + Guid.NewGuid().ToString("N")[..6];

        var instanceId = Guid.NewGuid().ToString("N");
        string folderPath;
        if (dirMode == DirectoryMode.Family)
        {
            var split = version.Split('.');
            var familyName = split.Length >= 2 ? $"{split[0]}.{split[1]}x" : $"{version}x";
            folderPath = Path.Combine(zenithDir, "families", familyName);
        }
        else if (dirMode == DirectoryMode.Shared)
        {
            folderPath = Path.Combine(zenithDir, "shared_game");
        }
        else
        {
            folderPath = Path.Combine(_instancesDir, safeName);
        }

        var instance = new InstanceModel
        {
            Id = instanceId,
            Name = trimmedName,
            Version = version,
            LoaderType = loaderType,
            LoaderVersion = loaderBuild,
            Path = folderPath,
            MaxMemoryMb = 4096
        };

        lock (_lock)
        {
            using var mutation = BeginExternalMutationScope();
            Directory.CreateDirectory(folderPath);
            _instances.Add(instance);
            _selectedInstanceId = instance.Id;
            SaveInstances();
        }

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
        lock (_lock)
        {
            var inst = _instances.FirstOrDefault(i => i.Id == instanceId);
            if (inst == null) return;

            using var mutation = BeginExternalMutationScope();
            if (OwnsDirectory(inst))
                Directory.Delete(DirectoryKey(inst.Path), recursive: true);

            _instances.Remove(inst);
            if (_selectedInstanceId == instanceId)
                _selectedInstanceId = _instances.FirstOrDefault()?.Id;
            SaveInstances();
        }
        InstanceDeleted?.Invoke(instanceId);
    }

    public Task DeleteInstanceAsync(string instanceId) => Task.Run(() => DeleteInstance(instanceId));

    private SemaphoreSlim GetInstanceWriteGate(InstanceModel instance)
    {
        var lockKey = !string.IsNullOrWhiteSpace(instance.Id)
            ? instance.Id
            : (!string.IsNullOrWhiteSpace(instance.Path) ? Path.GetFullPath(instance.Path) : "default");
        return _instanceWriteLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
    }

    public void SaveInstance(InstanceModel instance)
    {
        if (instance == null) return;

        var writeGate = GetInstanceWriteGate(instance);
        writeGate.Wait();
        try
        {
            if (!string.IsNullOrEmpty(instance.Path) && Directory.Exists(instance.Path))
            {
                var jsonPath = Path.Combine(instance.Path, "instance.json");
                var json = JsonSerializer.Serialize(instance, LauncherJsonContext.Default.InstanceModel);
                AtomicFileWriter.WriteAllText(jsonPath, json);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to save instance.json for '{instance.Name}'", ex);
        }
        finally
        {
            writeGate.Release();
        }

        lock (_lock) { SaveInstances(); }
    }

    public async Task SaveInstanceAsync(InstanceModel instance)
    {
        if (instance == null) return;

        var writeGate = GetInstanceWriteGate(instance);

        await writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrEmpty(instance.Path) && Directory.Exists(instance.Path))
            {
                var jsonPath = Path.Combine(instance.Path, "instance.json");
                var json = JsonSerializer.Serialize(instance, LauncherJsonContext.Default.InstanceModel);
                await AtomicFileWriter.WriteAllTextAsync(jsonPath, json).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to save instance.json for '{instance.Name}'", ex);
        }
        finally
        {
            writeGate.Release();
        }

        lock (_lock) { SaveInstances(); }
    }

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
        catch { }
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
                    if (store != null)
                    {
                        var raw = store.Instances ?? new();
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
                    else
                    {
                        _instances = new();
                    }
                }
                catch (Exception ex)
                {
                    LauncherLog.Error("Failed to load instances.json", ex);
                    _instances = new();
                }
            }

            // Auto-discovery of manually dragged profile folders
            if (Directory.Exists(_instancesDir))
            {
                bool discovered = false;
                foreach (var dir in Directory.GetDirectories(_instancesDir))
                {
                    var key = DirectoryKey(dir);
                    if (_instances.Any(i => string.Equals(DirectoryKey(i.Path), key, StringComparison.OrdinalIgnoreCase)) ||
                        new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint))
                        continue;

                    var instName = Path.GetFileName(dir);
                    var instJsonPath = Path.Combine(dir, "instance.json");
                    InstanceModel? newInst = null;
                    if (File.Exists(instJsonPath))
                    {
                        try
                        {
                            var jsonText = File.ReadAllText(instJsonPath);
                            var parsed = JsonSerializer.Deserialize(jsonText, LauncherJsonContext.Default.InstanceModel);
                            if (parsed != null && !string.IsNullOrWhiteSpace(parsed.Id))
                                newInst = parsed;
                        }
                        catch { }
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
            CaptureDiskSnapshotLocked();
        }
    }

    private void SaveInstances()
    {
        try
        {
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
        }
    }

    public async Task<(bool ok, string? error)> RenameInstanceAsync(InstanceModel instance, string newName)
    {
        var trimmed = newName.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return (false, L10n.T("rename_empty"));

        var safeName = Regex.Replace(trimmed, @"[\\/:*?""<>|]", "_");
        if (string.IsNullOrWhiteSpace(safeName))
            return (false, L10n.T("rename_empty"));

        lock (_lock)
        {
            if (_instances.Any(i => i.Id != instance.Id &&
                i.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
                return (false, L10n.T("rename_conflict"));
        }

        bool canMove;
        lock (_lock) canMove = OwnsDirectory(instance);
        if (canMove)
        {
            var parentDir = Path.GetDirectoryName(instance.Path);
            if (parentDir == null)
                return (false, L10n.T("rename_error"));

            var newFolderPath = Path.Combine(parentDir, safeName);
            if (Directory.Exists(newFolderPath) &&
                !string.Equals(newFolderPath, instance.Path, StringComparison.OrdinalIgnoreCase))
                return (false, L10n.T("rename_folder_exists"));

            if (!string.Equals(newFolderPath, instance.Path, StringComparison.OrdinalIgnoreCase))
            {
                BeginSuppressWatcher();
                try
                {
                    Directory.Move(instance.Path, newFolderPath);
                }
                catch (Exception ex)
                {
                    LauncherLog.Error($"Failed to rename instance folder: {instance.Path} -> {newFolderPath}", ex);
                    return (false, L10n.T("rename_error"));
                }
                finally
                {
                    EndSuppressWatcher();
                }
                instance.Path = newFolderPath;
            }
        }

        instance.Name = trimmed;
        await SaveInstanceAsync(instance).ConfigureAwait(false);
        return (true, null);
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



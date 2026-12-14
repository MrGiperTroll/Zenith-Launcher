using System.Collections.Generic;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services;

public interface IInstanceService
{
    event System.Action? InstancesChanged;
    event System.Action<InstanceModel>? InstanceCreated;
    event System.Action<string>? InstanceDeleted;
    IReadOnlyList<InstanceModel> GetInstances();
    InstanceModel? GetSelectedInstance();
    void SetSelectedInstance(string instanceId);
    string? SelectedInstanceId { get; }
    Task SaveInstanceAsync(InstanceModel instance);
    internal System.IDisposable BeginProfileUse(InstanceModel instance, bool editing = false) => throw new System.NotSupportedException();
    internal void PublishStagedInstance(InstanceModel profile, System.Threading.CancellationToken token) => throw new System.NotSupportedException();
    void SaveInstance(InstanceModel instance);
    Task<InstanceModel?> CreateInstanceAsync(string name, string version, string loaderType = "Vanilla", string loaderBuild = "");
    void DeleteInstance(string instanceId);
    Task DeleteInstanceAsync(string instanceId);
    Task<(bool ok, string? error)> RenameInstanceAsync(InstanceModel instance, string newName);
    void ReorderInstances(string movedId, string targetId, bool dropAfter, bool save = true);
    void SetInstanceOrder(IReadOnlyList<string> orderedIds);
    System.IDisposable BeginExternalMutationScope();
    bool SyncFromDiskIfChanged();
    void NotifyInstancesChanged();
}




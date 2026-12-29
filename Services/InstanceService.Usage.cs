using System;
using System.Collections.Generic;
using System.Linq;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services;

public partial class InstanceService
{
    // Watcher reloads replace models, so runtime ownership must outlive object identity.
    private readonly HashSet<ProfileUse> _activeUses = new();

    private sealed class ProfileUse(InstanceService owner, string id, string path, bool editing) : IDisposable
    {
        public string Id { get; } = id;
        public string Path { get; } = path;
        public bool Editing { get; } = editing;

        public void Dispose()
        {
            lock (owner._lock) owner._activeUses.Remove(this);
        }
    }

    private bool IsBusy(InstanceModel instance) => instance.IsLaunching || instance.IsRunning ||
        _activeUses.Any(use => string.Equals(use.Id, instance.Id, StringComparison.OrdinalIgnoreCase));

    private void ThrowIfPendingPackRecovery(string path)
    {
        foreach (var owner in _instances.Where(p => string.Equals(DirectoryKey(p.Path), path, StringComparison.OrdinalIgnoreCase)))
        {
            var pending = Catalog.PackUpdateJournal.Marker(owner);
            if (System.IO.Path.Exists(pending))
                throw new System.IO.IOException($"Unresolved modpack update: '{pending}'. Restart the launcher to retry recovery.");
        }
    }

    IDisposable IInstanceService.BeginProfileUse(InstanceModel instance, bool editing)
    {
        lock (_lock)
        {
            var current = _instances.FirstOrDefault(i => i.Id == instance.Id);
            var path = DirectoryKey(instance.Path);
            if (current == null || !string.Equals(DirectoryKey(current.Path), path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(string.Format(L10n.T("cb_delete_not_found"), instance.Name));

            if ((editing && (IsBusy(current) || instance.IsLaunching || instance.IsRunning)) ||
                _activeUses.Any(use => (use.Editing || editing) &&
                    (use.Id == instance.Id || string.Equals(use.Path, path, StringComparison.OrdinalIgnoreCase))))
                throw new InvalidOperationException(L10n.T("instance_running_locked"));

            ThrowIfPendingPackRecovery(path);
            var lease = new ProfileUse(this, instance.Id, path, editing);
            _activeUses.Add(lease);
            return lease;
        }
    }
}

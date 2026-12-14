using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Shell;

internal sealed class ProfileSyncCoordinator(IInstanceService instances, Func<bool> disposed)
{
    private long _lastDiskSyncTicks;

    public InstanceModel? Find(string id) => instances.GetInstances()
        .FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));

    public void RequestDiskSync(int cooldownMs, Action refreshEditor)
    {
        long now = Environment.TickCount64;
        long prev = System.Threading.Interlocked.Read(ref _lastDiskSyncTicks);
        if (prev != 0 && now - prev < cooldownMs)
            return;

        if (System.Threading.Interlocked.CompareExchange(ref _lastDiskSyncTicks, now, prev) != prev)
            return;

        refreshEditor();
        _ = Task.Run(() =>
        {
            if (disposed())
                return;
            try
            {
                instances.SyncFromDiskIfChanged();
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"Background instance disk sync failed: {ex.Message}");
            }
        });
    }

    public InstanceModel? Reconcile(ObservableCollection<InstanceModel> items,
        Func<string> selectedId, Action refreshGroups)
    {
        var latest = instances.GetInstances();
        var latestIds = latest.Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (!latestIds.Contains(items[i].Id))
                items.RemoveAt(i);
        }

        var existingById = items.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < latest.Count; i++)
        {
            var src = latest[i];
            if (existingById.TryGetValue(src.Id, out var existing))
            {
                if (!ReferenceEquals(existing, src))
                    ApplyPersistedMetadata(existing, src);

                int currentIdx = items.IndexOf(existing);
                if (currentIdx >= 0 && currentIdx != i)
                    items.Move(currentIdx, i);
            }
            else
            {
                src.IsSelected = string.Equals(src.Id, selectedId(), StringComparison.OrdinalIgnoreCase);
                items.Insert(i, src);
                existingById[src.Id] = src;
            }
        }

        refreshGroups();

        var targetId = !string.IsNullOrEmpty(selectedId()) && existingById.ContainsKey(selectedId())
            ? selectedId()
            : instances.GetSelectedInstance()?.Id;

        InstanceModel? resolvedSelected = null;
        if (!string.IsNullOrEmpty(targetId) && existingById.TryGetValue(targetId, out var found))
            resolvedSelected = found;
        else if (items.Count > 0)
            resolvedSelected = items[0];

        foreach (var inst in items)
            inst.IsSelected = resolvedSelected != null && ReferenceEquals(inst, resolvedSelected);

        return resolvedSelected;
    }

    internal static void ApplyPersistedMetadata(InstanceModel target, InstanceModel source)
    {
        target.Name = source.Name;
        target.Version = source.Version;
        target.LoaderType = source.LoaderType;
        target.LoaderVersion = source.LoaderVersion;
        target.Path = source.Path;
        target.IconPath = source.IconPath;
        target.Group = source.Group;
        target.ModpackId = source.ModpackId;
        target.ModpackSource = source.ModpackSource;
        target.ModpackVersion = source.ModpackVersion;
        target.GameWidth = source.GameWidth;
        target.GameHeight = source.GameHeight;
        target.IsFullscreen = source.IsFullscreen;
        target.JavaMode = source.JavaMode;
        target.CustomJavaPath = source.CustomJavaPath;
        target.JvmArgs = source.JvmArgs;
        target.MinRamMb = source.MinRamMb;
        target.RamMb = source.RamMb;
        target.LogsFollowOutput = source.LogsFollowOutput;
        target.LogsWrapLines = source.LogsWrapLines;
        target.LogsShowSystemMessages = source.LogsShowSystemMessages;
        target.LogsFullJava = source.LogsFullJava;
        target.PlaytimeSeconds = source.PlaytimeSeconds;
        target.LastPlayed = source.LastPlayed;
        target.CreatedAt = source.CreatedAt;
    }
}

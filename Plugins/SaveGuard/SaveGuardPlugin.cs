using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ZenithLauncher.PluginApi;

namespace Zenith.SaveGuard;

[ZenithPlugin(
    "save-guard",
    "SaveGuard",
    "1.0.0",
    Author = "Zenith Team",
    Description = "Automatic and one-click ZIP snapshots of Minecraft worlds and configs with safe restore and retention.")]
public sealed class SaveGuardPlugin : IZenithPlugin, ICustomSettingsViewPlugin
{
    private const string PluginId = "save-guard";
    private const string SidebarSlotId = "saveguard-sidebar";
    private const string InstanceTabSlotId = "saveguard-tab";
    private const string ActionSlotId = "saveguard-quick-backup";

    internal const string InstanceTabNavKey = $"plugin:{PluginId}:{InstanceTabSlotId}";

    private const string WorldIconSvg =
        "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm-1 17.93c-3.95-.49-7-3.85-7-7.93 0-.62.08-1.21.21-1.79L9 15v1c0 1.1.9 2 2 2v1.93zm6.9-2.54c-.26-.81-1-1.39-1.9-1.39h-1v-3c0-.55-.45-1-1-1H8v-2h2c.55 0 1-.45 1-1V7h2c1.1 0 2-.9 2-2v-.41c2.93 1.19 5 4.06 5 7.41 0 2.08-.8 3.97-2.1 5.39z";

    private IPluginHost? _host;
    private bool _autoBackupOnLaunch = true;
    private int _maxSnapshotsPerTarget = 5;
    private string _lang = "en";
    private readonly List<Action> _liveViewRefreshers = new();
    private readonly object _uiLock = new();
    private readonly SaveGuardSnapshotService _snapshots;
    private readonly SaveGuardUiBuilder _uiBuilder;

    public SaveGuardPlugin()
    {
        _snapshots = new SaveGuardSnapshotService(PluginId, () => _host, () => _maxSnapshotsPerTarget);
        _uiBuilder = new SaveGuardUiBuilder(this, _snapshots);
    }

    internal IPluginHost? Host => _host;
    internal bool AutoBackupOnLaunch => _autoBackupOnLaunch;
    internal int MaxSnapshotsPerTarget => _maxSnapshotsPerTarget;

    internal string T(string key, params object[] args) =>
        SaveGuardLocalization.Translate(_lang, key, args);

    internal void SetAutoBackupOnLaunch(bool value)
    {
        _autoBackupOnLaunch = value;
        SaveSettings();
    }

    internal void SetMaxSnapshotsPerTarget(int value)
    {
        _maxSnapshotsPerTarget = Math.Clamp(value, 1, 50);
        SaveSettings();
    }

    public void Initialize(IPluginHost host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _lang = SaveGuardLocalization.NormalizeLang(host.CurrentLanguage);

        LoadSettings(host);

        host.RegisterSidebarPage(new PluginSidebarPageDescriptor
        {
            Id = SidebarSlotId,
            Title = T("nav_title"),
            IconSvgData = WorldIconSvg,
            Order = 190,
            Factory = _uiBuilder.BuildSidebarControl
        });

        host.RegisterInstanceTab(new PluginInstanceTabDescriptor
        {
            Id = InstanceTabSlotId,
            Title = T("tab_title"),
            IconSvgData = WorldIconSvg,
            Order = 190,
            Factory = inst => _uiBuilder.BuildInstanceControl(inst)
        });

        host.RegisterInstanceAction(new PluginInstanceActionDescriptor
        {
            Id = ActionSlotId,
            Title = T("action_backup"),
            Placement = InstanceActionPlacement.OverviewToolbar,
            Order = 190,
            ExecuteAsync = inst =>
            {
                var count = _snapshots.BackupAllWorldsAndConfigs(inst, isAuto: false);
                _host?.ShowToast(count > 0
                    ? T("toast_backup_done", count, inst.Name)
                    : T("toast_nothing_to_backup", inst.Name));
                DispatchRefreshViews();
                return Task.CompletedTask;
            }
        });
    }

    public Task OnBeforeGameLaunchAsync(BeforeLaunchContext context, CancellationToken ct = default)
    {
        if (!_autoBackupOnLaunch || _host == null || ct.IsCancellationRequested)
            return Task.CompletedTask;

        try
        {
            var count = _snapshots.BackupAllWorldsAndConfigs(context.Instance, isAuto: true);
            if (count > 0)
            {
                _host.LogInfo(PluginId, $"Created {count} pre-launch snapshot(s) for '{context.Instance.Name}'.");
                DispatchRefreshViews();
            }
        }
        catch (Exception ex)
        {
            _host.LogWarn(PluginId, $"Pre-launch backup skipped: {ex.Message}");
        }

        return Task.CompletedTask;
    }

    public Task OnLanguageChangedAsync(string languageCode)
    {
        _lang = SaveGuardLocalization.NormalizeLang(languageCode);
        _host?.UpdateSlotTitle(SidebarSlotId, T("nav_title"));
        _host?.UpdateSlotTitle(InstanceTabSlotId, T("tab_title"));
        _host?.UpdateSlotTitle(ActionSlotId, T("action_backup"));
        DispatchRefreshViews();
        return Task.CompletedTask;
    }

    public Task OnInstanceCreatedAsync(PluginInstanceInfo instance)
    {
        DispatchRefreshViews();
        return Task.CompletedTask;
    }

    public Task OnInstanceDeletedAsync(string instanceId)
    {
        DispatchRefreshViews();
        return Task.CompletedTask;
    }

    public Task OnInstanceSelectedAsync(PluginInstanceInfo? instance)
    {
        DispatchRefreshViews();
        return Task.CompletedTask;
    }

    public Control CreateSettingsView() => _uiBuilder.BuildSettingsView();

    public int BackupAllWorldsAndConfigs(PluginInstanceInfo inst, bool isAuto) =>
        _snapshots.BackupAllWorldsAndConfigs(inst, isAuto);

    public bool BackupWorld(PluginInstanceInfo inst, string worldName, bool isAuto) =>
        _snapshots.BackupWorld(inst, worldName, isAuto);

    public bool BackupConfigs(PluginInstanceInfo inst, bool isAuto) =>
        _snapshots.BackupConfigs(inst, isAuto);

    public bool RestoreSnapshot(SnapshotRecord snap) =>
        _snapshots.RestoreSnapshot(snap);

    internal void RegisterViewRefresher(Action refresher)
    {
        lock (_uiLock)
        {
            _liveViewRefreshers.Add(refresher);
        }
    }

    private void DispatchRefreshViews()
    {
        List<Action> snapshot;
        lock (_uiLock)
        {
            snapshot = _liveViewRefreshers.ToList();
        }

        if (snapshot.Count == 0)
            return;

        if (Application.Current == null || Dispatcher.UIThread.CheckAccess())
        {
            foreach (var r in snapshot)
            {
                try { r(); } catch { }
            }
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            foreach (var r in snapshot)
            {
                try { r(); } catch { }
            }
        });
    }

    private void LoadSettings(IPluginHost host)
    {
        try
        {
            var cfg = host.LoadPluginConfig(PluginId);
            if (cfg.TryGetValue("autoBackupOnLaunch", out var autoEl) &&
                (autoEl.ValueKind == JsonValueKind.True || autoEl.ValueKind == JsonValueKind.False))
            {
                _autoBackupOnLaunch = autoEl.GetBoolean();
            }

            if (cfg.TryGetValue("maxSnapshots", out var maxEl) && maxEl.ValueKind == JsonValueKind.Number && maxEl.TryGetInt32(out int m))
                _maxSnapshotsPerTarget = Math.Clamp(m, 1, 50);
        }
        catch { }
    }

    private void SaveSettings()
    {
        if (_host == null) return;
        try
        {
            var cfg = _host.LoadPluginConfig(PluginId);
            cfg["autoBackupOnLaunch"] = JsonSerializer.SerializeToElement(_autoBackupOnLaunch);
            cfg["maxSnapshots"] = JsonSerializer.SerializeToElement(_maxSnapshotsPerTarget);
            _host.SavePluginConfig(PluginId, cfg);
        }
        catch { }
    }

    public void Dispose()
    {
        if (_host != null)
        {
            _host.UnregisterUiSlot(SidebarSlotId);
            _host.UnregisterUiSlot(InstanceTabSlotId);
            _host.UnregisterUiSlot(ActionSlotId);
        }

        lock (_uiLock)
        {
            _liveViewRefreshers.Clear();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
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

    private const string WorldIconSvg =
        "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm-1 17.93c-3.95-.49-7-3.85-7-7.93 0-.62.08-1.21.21-1.79L9 15v1c0 1.1.9 2 2 2v1.93zm6.9-2.54c-.26-.81-1-1.39-1.9-1.39h-1v-3c0-.55-.45-1-1-1H8v-2h2c.55 0 1-.45 1-1V7h2c1.1 0 2-.9 2-2v-.41c2.93 1.19 5 4.06 5 7.41 0 2.08-.8 3.97-2.1 5.39z";

    private IPluginHost? _host;
    private bool _autoBackupOnLaunch = true;
    private int _maxSnapshotsPerTarget = 5;
    private string _lang = "en";
    private readonly List<Action> _liveViewRefreshers = new();
    private readonly object _uiLock = new();

    public void Initialize(IPluginHost host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _lang = NormalizeLang(host.CurrentLanguage);

        LoadSettings(host);

        host.RegisterSidebarPage(new PluginSidebarPageDescriptor
        {
            Id = SidebarSlotId,
            Title = T("nav_title"),
            IconSvgData = WorldIconSvg,
            Order = 190,
            Factory = BuildSidebarControl
        });

        host.RegisterInstanceTab(new PluginInstanceTabDescriptor
        {
            Id = InstanceTabSlotId,
            Title = T("tab_title"),
            IconSvgData = WorldIconSvg,
            Order = 190,
            Factory = inst => BuildInstanceControl(inst)
        });

        host.RegisterInstanceAction(new PluginInstanceActionDescriptor
        {
            Id = ActionSlotId,
            Title = T("action_backup"),
            Placement = InstanceActionPlacement.OverviewToolbar,
            Order = 190,
            ExecuteAsync = inst =>
            {
                var count = BackupAllWorldsAndConfigs(inst, isAuto: false);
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
            var count = BackupAllWorldsAndConfigs(context.Instance, isAuto: true);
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
        _lang = NormalizeLang(languageCode);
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

    public Control CreateSettingsView()
    {
        var container = new StackPanel { Spacing = 10 };

        void Rebuild()
        {
            container.Children.Clear();

            var autoGrid = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
                ColumnSpacing = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            var autoLeft = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            autoLeft.Children.Add(MakeTitleText(T("set_auto_title")));
            autoLeft.Children.Add(MakeMutedText(T("set_auto_desc")));

            var autoToggle = new ToggleSwitch
            {
                IsChecked = _autoBackupOnLaunch,
                OnContent = null,
                OffContent = null,
                VerticalAlignment = VerticalAlignment.Center
            };
            autoToggle.IsCheckedChanged += (_, _) =>
            {
                _autoBackupOnLaunch = autoToggle.IsChecked == true;
                SaveSettings();
            };
            Grid.SetColumn(autoToggle, 1);
            autoGrid.Children.Add(autoLeft);
            autoGrid.Children.Add(autoToggle);

            var retentionGrid = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
                ColumnSpacing = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            var retLeft = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            retLeft.Children.Add(MakeTitleText(T("set_keep_title")));
            retLeft.Children.Add(MakeMutedText(T("set_keep_desc")));

            var retOptions = new[] { "3", "5", "10", "20" };
            var retCombo = new ComboBox
            {
                ItemsSource = retOptions,
                SelectedItem = _maxSnapshotsPerTarget.ToString(CultureInfo.InvariantCulture),
                Width = 110,
                Height = 32,
                VerticalAlignment = VerticalAlignment.Center
            };
            retCombo.Classes.Add("darkCombo");
            retCombo.SelectionChanged += (_, _) =>
            {
                if (retCombo.SelectedItem is string s && int.TryParse(s, out int val) && val > 0)
                {
                    _maxSnapshotsPerTarget = val;
                    SaveSettings();
                }
            };
            Grid.SetColumn(retCombo, 1);
            retentionGrid.Children.Add(retLeft);
            retentionGrid.Children.Add(retCombo);

            container.Children.Add(autoGrid);
            container.Children.Add(retentionGrid);
        }

        Rebuild();
        RegisterViewRefresher(Rebuild);
        return container;
    }

    private Control BuildSidebarControl()
    {
        var root = new ScrollViewer();
        var hostPanel = new StackPanel { Spacing = 14, Margin = new Thickness(0, 0, 6, 12) };
        root.Content = hostPanel;

        void Rebuild()
        {
            hostPanel.Children.Clear();
            if (_host == null) return;

            var header = new StackPanel { Spacing = 3 };
            header.Children.Add(MakeHeadingText(T("nav_title")));
            header.Children.Add(MakeMutedText(T("sidebar_subtitle")));
            hostPanel.Children.Add(header);

            var selected = _host.GetSelectedInstance();
            var quickCard = MakeCardPanel();
            var quickStack = new StackPanel { Spacing = 10 };
            quickStack.Children.Add(MakeTitleText(selected != null
                ? T("quick_profile_fmt", selected.Name)
                : T("no_selected_profile")));

            var btnRow = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
            var backupBtn = new Button
            {
                Content = T("btn_backup_selected"),
                IsEnabled = selected != null,
                Height = 32,
                Padding = new Thickness(14, 0)
            };
            backupBtn.Classes.Add("primaryBtn");
            backupBtn.Click += (_, _) =>
            {
                if (selected == null) return;
                var count = BackupAllWorldsAndConfigs(selected, isAuto: false);
                _host.ShowToast(count > 0
                    ? T("toast_backup_done", count, selected.Name)
                    : T("toast_nothing_to_backup", selected.Name));
                Rebuild();
            };

            var openTabBtn = new Button
            {
                Content = T("btn_open_worlds_tab"),
                IsEnabled = selected != null,
                Height = 32,
                Padding = new Thickness(12, 0)
            };
            openTabBtn.Classes.Add("subBtn");
            openTabBtn.Click += (_, _) =>
            {
                if (selected != null)
                    _host.OpenInstanceSettings(selected.Id, $"plugin:{PluginId}:{InstanceTabSlotId}");
            };

            btnRow.Children.Add(backupBtn);
            btnRow.Children.Add(openTabBtn);
            quickStack.Children.Add(btnRow);
            quickCard.Child = quickStack;
            hostPanel.Children.Add(quickCard);

            var allSnapshots = CollectAllSnapshots();
            var listCard = MakeCardPanel();
            var listStack = new StackPanel { Spacing = 10 };
            listStack.Children.Add(MakeTitleText(T("recent_snapshots_title")));

            if (allSnapshots.Count == 0)
            {
                listStack.Children.Add(MakeMutedText(T("empty_snapshots")));
            }
            else
            {
                foreach (var snap in allSnapshots.Take(15))
                {
                    listStack.Children.Add(BuildSnapshotRow(snap, Rebuild));
                }
            }

            listCard.Child = listStack;
            hostPanel.Children.Add(listCard);
        }

        Rebuild();
        RegisterViewRefresher(Rebuild);
        return root;
    }

    private Control BuildInstanceControl(PluginInstanceInfo instance)
    {
        var hostPanel = new StackPanel { Spacing = 12 };

        void Rebuild()
        {
            hostPanel.Children.Clear();
            if (_host == null) return;

            var topBar = MakeCardPanel();
            var topStack = new StackPanel { Spacing = 8 };
            topStack.Children.Add(MakeTitleText(T("tab_header_fmt", instance.Name)));
            topStack.Children.Add(MakeMutedText(T("tab_desc")));

            var topActions = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
            var backupAllBtn = new Button
            {
                Content = T("btn_backup_all"),
                Height = 32,
                Padding = new Thickness(14, 0)
            };
            backupAllBtn.Classes.Add("primaryBtn");
            backupAllBtn.Click += (_, _) =>
            {
                int count = BackupAllWorldsAndConfigs(instance, isAuto: false);
                _host.ShowToast(count > 0
                    ? T("toast_backup_done", count, instance.Name)
                    : T("toast_nothing_to_backup", instance.Name));
                Rebuild();
            };

            var backupCfgBtn = new Button
            {
                Content = T("btn_backup_configs"),
                Height = 32,
                Padding = new Thickness(12, 0)
            };
            backupCfgBtn.Classes.Add("subBtn");
            backupCfgBtn.Click += (_, _) =>
            {
                bool ok = BackupConfigs(instance, isAuto: false);
                _host.ShowToast(ok
                    ? T("toast_config_backed_up", instance.Name)
                    : T("toast_nothing_to_backup", instance.Name));
                Rebuild();
            };

            topActions.Children.Add(backupAllBtn);
            topActions.Children.Add(backupCfgBtn);
            topStack.Children.Add(topActions);
            topBar.Child = topStack;
            hostPanel.Children.Add(topBar);

            // Worlds quick list
            var worldsCard = MakeCardPanel();
            var worldsStack = new StackPanel { Spacing = 8 };
            worldsStack.Children.Add(MakeTitleText(T("worlds_section")));

            var worldDirs = GetWorldDirs(instance.Path);
            if (worldDirs.Count == 0)
            {
                worldsStack.Children.Add(MakeMutedText(T("no_worlds_found")));
            }
            else
            {
                foreach (var wDir in worldDirs)
                {
                    var worldName = Path.GetFileName(wDir);
                    var row = new Grid
                    {
                        ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
                        ColumnSpacing = 12,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    row.Children.Add(MakeTitleText(worldName));
                    var snapWorldBtn = new Button
                    {
                        Content = T("btn_snapshot_world"),
                        Height = 28,
                        Padding = new Thickness(12, 0)
                    };
                    snapWorldBtn.Classes.Add("subBtn");
                    snapWorldBtn.Click += (_, _) =>
                    {
                        BackupWorld(instance, worldName, isAuto: false);
                        _host.ShowToast(T("toast_world_backed_up", worldName));
                        Rebuild();
                    };
                    Grid.SetColumn(snapWorldBtn, 1);
                    row.Children.Add(snapWorldBtn);
                    worldsStack.Children.Add(row);
                }
            }
            worldsCard.Child = worldsStack;
            hostPanel.Children.Add(worldsCard);

            // Snapshot archive list
            var snapshotsCard = MakeCardPanel();
            var snapStack = new StackPanel { Spacing = 8 };
            snapStack.Children.Add(MakeTitleText(T("snapshots_section")));
            var snaps = CollectInstanceSnapshots(instance);
            if (snaps.Count == 0)
            {
                snapStack.Children.Add(MakeMutedText(T("empty_snapshots")));
            }
            else
            {
                foreach (var snap in snaps)
                {
                    snapStack.Children.Add(BuildSnapshotRow(snap, Rebuild));
                }
            }
            snapshotsCard.Child = snapStack;
            hostPanel.Children.Add(snapshotsCard);
        }

        Rebuild();
        RegisterViewRefresher(Rebuild);
        return hostPanel;
    }

    private Control BuildSnapshotRow(SnapshotRecord snap, Action onMutated)
    {
        var rowCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8)
        };
        rowCard[!Border.BackgroundProperty] = new DynamicResourceExtension("CardAltBrush");
        rowCard[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderCardSoftBrush");

        var grid = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
            ColumnSpacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };

        var infoStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var title = snap.Kind == SnapshotKind.Configs
            ? T("snap_kind_configs", snap.InstanceName)
            : T("snap_kind_world", snap.TargetName, snap.InstanceName);
        infoStack.Children.Add(MakeTitleText(title));
        infoStack.Children.Add(MakeMutedText($"{snap.CreatedLocal:yyyy-MM-dd HH:mm}  ·  {snap.SizeMbText}"));

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        var restoreBtn = new Button
        {
            Content = T("btn_restore"),
            Height = 28,
            Padding = new Thickness(10, 0)
        };
        restoreBtn.Classes.Add("subBtn");
        restoreBtn.Click += (_, _) =>
        {
            if (RestoreSnapshot(snap))
                _host?.ShowToast(T("toast_restored", snap.TargetName));
            else
                _host?.ShowToast(T("toast_restore_failed"));
            onMutated();
        };

        var delBtn = new Button
        {
            Content = T("btn_delete"),
            Height = 28,
            Padding = new Thickness(10, 0)
        };
        delBtn.Classes.Add("dangerBtn");
        delBtn.Click += (_, _) =>
        {
            try
            {
                _host?.DeleteFile(snap.FilePath);
            }
            catch { }
            onMutated();
        };

        actions.Children.Add(restoreBtn);
        actions.Children.Add(delBtn);
        Grid.SetColumn(actions, 1);

        grid.Children.Add(infoStack);
        grid.Children.Add(actions);
        rowCard.Child = grid;
        return rowCard;
    }

    public int BackupAllWorldsAndConfigs(PluginInstanceInfo inst, bool isAuto)
    {
        int count = 0;
        foreach (var wDir in GetWorldDirs(inst.Path))
        {
            var worldName = Path.GetFileName(wDir);
            if (!string.IsNullOrWhiteSpace(worldName) && BackupWorld(inst, worldName, isAuto))
                count++;
        }

        if (BackupConfigs(inst, isAuto))
            count++;

        return count;
    }

    public bool BackupWorld(PluginInstanceInfo inst, string worldName, bool isAuto)
    {
        if (_host == null || string.IsNullOrWhiteSpace(inst.Path) || string.IsNullOrWhiteSpace(worldName))
            return false;

        var worldDir = Path.Combine(inst.Path, "saves", worldName);
        if (!Directory.Exists(worldDir))
            return false;

        var bucketDir = GetSnapshotBucketDir(inst.Id);
        _host.CreateDirectory(bucketDir);
        var safeTarget = SanitizeToken(worldName);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var tag = isAuto ? "auto" : "manual";
        var zipName = $"world__{safeTarget}__{stamp}__{tag}.zip";
        var destZip = Path.Combine(bucketDir, zipName);
        _host.ZipDirectory(worldDir, destZip);

        SaveSidecarIndexMeta(bucketDir, zipName, worldName);
        PruneOldSnapshots(bucketDir, $"world__{safeTarget}__");
        return true;
    }

    public bool BackupConfigs(PluginInstanceInfo inst, bool isAuto)
    {
        if (_host == null || string.IsNullOrWhiteSpace(inst.Path))
            return false;

        var cfgDir = Path.Combine(inst.Path, "config");
        var optionsTxt = Path.Combine(inst.Path, "options.txt");
        if (!Directory.Exists(cfgDir) && !File.Exists(optionsTxt))
            return false;

        var staging = Path.Combine(_host.GetPluginDataDir(PluginId), "_staging_" + Guid.NewGuid().ToString("N"));
        try
        {
            _host.CreateDirectory(staging);
            if (Directory.Exists(cfgDir))
                _host.CopyDirectory(cfgDir, Path.Combine(staging, "config"), true);
            if (File.Exists(optionsTxt))
                File.Copy(optionsTxt, Path.Combine(staging, "options.txt"), true);

            var bucketDir = GetSnapshotBucketDir(inst.Id);
            _host.CreateDirectory(bucketDir);
            var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var tag = isAuto ? "auto" : "manual";
            var zipName = $"configs__all__{stamp}__{tag}.zip";
            var destZip = Path.Combine(bucketDir, zipName);
            _host.ZipDirectory(staging, destZip);

            PruneOldSnapshots(bucketDir, "configs__all__");
            return true;
        }
        finally
        {
            try { _host.DeleteDirectory(staging, true); } catch { }
        }
    }

    public bool RestoreSnapshot(SnapshotRecord snap)
    {
        if (_host == null || !File.Exists(snap.FilePath))
            return false;

        var inst = _host.GetInstanceById(snap.InstanceId);
        if (inst == null || string.IsNullOrWhiteSpace(inst.Path))
            return false;

        try
        {
            if (snap.Kind == SnapshotKind.Configs)
            {
                _host.UnzipArchive(snap.FilePath, inst.Path, overwrite: true);
                return true;
            }

            var worldDir = Path.Combine(inst.Path, "saves", snap.TargetName);
            var safetyStamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            if (Directory.Exists(worldDir))
            {
                // Preserve a pre-restore safety archive before replacing target world
                var bucketDir = GetSnapshotBucketDir(inst.Id);
                var safeTarget = SanitizeToken(snap.TargetName);
                _host.ZipDirectory(worldDir, Path.Combine(bucketDir, $"world__{safeTarget}__{safetyStamp}__prerestore.zip"));
                _host.DeleteDirectory(worldDir, true);
            }

            _host.CreateDirectory(worldDir);
            _host.UnzipArchive(snap.FilePath, worldDir, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            _host.LogError(PluginId, $"Restore failed: {ex.Message}");
            return false;
        }
    }

    private void PruneOldSnapshots(string bucketDir, string prefix)
    {
        if (_host == null) return;
        int limit = Math.Clamp(_maxSnapshotsPerTarget, 1, 50);
        var matching = Directory.EnumerateFiles(bucketDir, "*.zip", SearchOption.TopDirectoryOnly)
            .Where(f => Path.GetFileName(f).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        for (int i = limit; i < matching.Count; i++)
        {
            try { _host.DeleteFile(matching[i]); } catch { }
        }
    }

    private string GetSnapshotBucketDir(string instanceId) =>
        Path.Combine(_host!.GetPluginDataDir(PluginId), "snapshots", instanceId);

    private static List<string> GetWorldDirs(string? instancePath)
    {
        if (string.IsNullOrWhiteSpace(instancePath))
            return new List<string>();
        var savesDir = Path.Combine(instancePath, "saves");
        if (!Directory.Exists(savesDir))
            return new List<string>();
        return Directory.EnumerateDirectories(savesDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private List<SnapshotRecord> CollectAllSnapshots()
    {
        if (_host == null) return new List<SnapshotRecord>();
        var list = new List<SnapshotRecord>();
        foreach (var inst in _host.GetInstances())
            list.AddRange(CollectInstanceSnapshots(inst));
        return list.OrderByDescending(s => s.CreatedUtc).ToList();
    }

    private List<SnapshotRecord> CollectInstanceSnapshots(PluginInstanceInfo inst)
    {
        if (_host == null) return new List<SnapshotRecord>();
        var bucket = GetSnapshotBucketDir(inst.Id);
        if (!Directory.Exists(bucket))
            return new List<SnapshotRecord>();

        var metaMap = LoadSidecarIndexMeta(bucket);
        var result = new List<SnapshotRecord>();

        foreach (var zip in Directory.EnumerateFiles(bucket, "*.zip", SearchOption.TopDirectoryOnly))
        {
            var fi = new FileInfo(zip);
            var parts = Path.GetFileNameWithoutExtension(fi.Name).Split("__");
            if (parts.Length < 2)
                continue;

            var kind = string.Equals(parts[0], "configs", StringComparison.OrdinalIgnoreCase)
                ? SnapshotKind.Configs
                : SnapshotKind.World;

            var targetName = kind == SnapshotKind.Configs
                ? "config + options.txt"
                : (metaMap.TryGetValue(fi.Name, out var exact) ? exact : parts[1]);

            result.Add(new SnapshotRecord
            {
                InstanceId = inst.Id,
                InstanceName = inst.Name,
                FilePath = fi.FullName,
                Kind = kind,
                TargetName = targetName,
                CreatedUtc = fi.LastWriteTimeUtc,
                CreatedLocal = fi.LastWriteTime,
                SizeBytes = fi.Length
            });
        }

        return result.OrderByDescending(r => r.CreatedUtc).ToList();
    }

    private static Dictionary<string, string> LoadSidecarIndexMeta(string bucketDir)
    {
        var metaPath = Path.Combine(bucketDir, "targets.json");
        if (!File.Exists(metaPath))
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var json = File.ReadAllText(metaPath);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void SaveSidecarIndexMeta(string bucketDir, string zipName, string originalWorldName)
    {
        try
        {
            var map = LoadSidecarIndexMeta(bucketDir);
            map[zipName] = originalWorldName;
            File.WriteAllText(Path.Combine(bucketDir, "targets.json"), JsonSerializer.Serialize(map));
        }
        catch { }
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

    private void RegisterViewRefresher(Action refresher)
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

    private static string SanitizeToken(string raw)
    {
        var chars = raw.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray();
        var s = new string(chars).Trim('_');
        return string.IsNullOrEmpty(s) ? "world" : s;
    }

    private static Border MakeCardPanel()
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14)
        };
        b[!Border.BackgroundProperty] = new DynamicResourceExtension("CardBrush");
        b[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderDarkBrush");
        return b;
    }

    private static TextBlock MakeHeadingText(string text)
    {
        var tb = new TextBlock { Text = text, FontSize = 16, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
        tb[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextPrimaryBrush");
        tb[!TextBlock.FontFamilyProperty] = new DynamicResourceExtension("AppFontFamily");
        return tb;
    }

    private static TextBlock MakeTitleText(string text)
    {
        var tb = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        tb[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextPrimaryBrush");
        tb[!TextBlock.FontFamilyProperty] = new DynamicResourceExtension("AppFontFamily");
        return tb;
    }

    private static TextBlock MakeMutedText(string text)
    {
        var tb = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        tb[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextMutedBrush");
        tb[!TextBlock.FontFamilyProperty] = new DynamicResourceExtension("AppFontFamily");
        return tb;
    }

    private static string NormalizeLang(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "en";
        var shortCode = code.Trim().ToLowerInvariant().Split('-', '_')[0];
        return shortCode is "ru" or "en" or "uk" or "de" or "fr" or "tr" ? shortCode : "en";
    }

    private string T(string key, params object[] args)
    {
        var dict = I18N.TryGetValue(_lang, out var loc) ? loc : I18N["en"];
        var template = dict.TryGetValue(key, out var val) ? val : (I18N["en"].TryGetValue(key, out var fb) ? fb : key);
        return args.Length > 0 ? string.Format(CultureInfo.CurrentCulture, template, args) : template;
    }

    private static readonly Dictionary<string, Dictionary<string, string>> I18N = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = new()
        {
            ["nav_title"] = "SaveGuard",
            ["tab_title"] = "World Snapshots",
            ["action_backup"] = "Backup Worlds",
            ["sidebar_subtitle"] = "Automatic and on-demand ZIP backups for Minecraft worlds and configuration files.",
            ["quick_profile_fmt"] = "Selected profile: {0}",
            ["no_selected_profile"] = "Select a profile to create a snapshot.",
            ["btn_backup_selected"] = "Create snapshot now",
            ["btn_open_worlds_tab"] = "Open profile tab",
            ["recent_snapshots_title"] = "Saved Snapshots",
            ["empty_snapshots"] = "No snapshots saved yet.",
            ["tab_header_fmt"] = "World & Config Protection · {0}",
            ["tab_desc"] = "Create compressed ZIP backups of saves and config folders with safe pre-restore protection.",
            ["btn_backup_all"] = "Backup all worlds + configs",
            ["btn_backup_configs"] = "Backup configs only",
            ["worlds_section"] = "Profile Worlds",
            ["no_worlds_found"] = "No saved worlds in saves/ yet.",
            ["btn_snapshot_world"] = "Snapshot",
            ["snapshots_section"] = "Archive History",
            ["snap_kind_configs"] = "Configs & options.txt · {0}",
            ["snap_kind_world"] = "World «{0}» · {1}",
            ["btn_restore"] = "Restore",
            ["btn_delete"] = "Delete",
            ["toast_backup_done"] = "Created {0} snapshot(s) for {1}.",
            ["toast_nothing_to_backup"] = "No worlds or configs found in {0}.",
            ["toast_world_backed_up"] = "Snapshot saved for world «{0}».",
            ["toast_config_backed_up"] = "Configs saved for {0}.",
            ["toast_restored"] = "Restored «{0}» cleanly.",
            ["toast_restore_failed"] = "Failed to restore snapshot.",
            ["set_auto_title"] = "Auto-backup worlds before game launch",
            ["set_auto_desc"] = "Automatically archives worlds and configs before starting Minecraft.",
            ["set_keep_title"] = "Retention per world / config",
            ["set_keep_desc"] = "Maximum number of ZIP snapshots kept per target before older ones are pruned."
        },
        ["ru"] = new()
        {
            ["nav_title"] = "Бэкапы миров",
            ["tab_title"] = "Снимки миров",
            ["action_backup"] = "Бэкап миров",
            ["sidebar_subtitle"] = "Автоматические и ручные ZIP-снимки миров Minecraft и конфигов с безопасным откатом.",
            ["quick_profile_fmt"] = "Выбран профиль: {0}",
            ["no_selected_profile"] = "Выберите профиль для создания снимка.",
            ["btn_backup_selected"] = "Создать снимок сейчас",
            ["btn_open_worlds_tab"] = "Открыть вкладку профиля",
            ["recent_snapshots_title"] = "Сохранённые снимки",
            ["empty_snapshots"] = "Снимков пока нет.",
            ["tab_header_fmt"] = "Защита миров и конфигов · {0}",
            ["tab_desc"] = "Сжатые ZIP-резервные копии папок saves и config. Перед восстановлением создаётся защитный снимок.",
            ["btn_backup_all"] = "Сохранить все миры + конфиги",
            ["btn_backup_configs"] = "Только конфиги",
            ["worlds_section"] = "Миры профиля",
            ["no_worlds_found"] = "В папке saves/ пока нет миров.",
            ["btn_snapshot_world"] = "Снимок",
            ["snapshots_section"] = "История снимков",
            ["snap_kind_configs"] = "Конфиги и options.txt · {0}",
            ["snap_kind_world"] = "Мир «{0}» · {1}",
            ["btn_restore"] = "Восстановить",
            ["btn_delete"] = "Удалить",
            ["toast_backup_done"] = "Создано снимков ({0}) для профиля {1}.",
            ["toast_nothing_to_backup"] = "В профиле {0} не найдено миров или конфигов.",
            ["toast_world_backed_up"] = "Снимок мира «{0}» сохранён.",
            ["toast_config_backed_up"] = "Конфиги профиля {0} сохранены.",
            ["toast_restored"] = "Снимок «{0}» восстановлен.",
            ["toast_restore_failed"] = "Не удалось восстановить снимок.",
            ["set_auto_title"] = "Автобэкап миров перед запуском игры",
            ["set_auto_desc"] = "Создаёт ZIP-снимки миров и конфигов перед стартом Minecraft.",
            ["set_keep_title"] = "Хранить копий на цель",
            ["set_keep_desc"] = "Максимум архивов для каждого мира или конфига перед автоматической очисткой старых."
        },
        ["uk"] = new()
        {
            ["nav_title"] = "Бекапи світів",
            ["tab_title"] = "Знімки світів",
            ["action_backup"] = "Бекап світів",
            ["sidebar_subtitle"] = "Автоматичні та ручні ZIP-знімки світів Minecraft і конфігів із безпечним відновленням.",
            ["quick_profile_fmt"] = "Вибраний профіль: {0}",
            ["no_selected_profile"] = "Виберіть профіль для створення знімка.",
            ["btn_backup_selected"] = "Створити знімок зараз",
            ["btn_open_worlds_tab"] = "Відкрити вкладку профілю",
            ["recent_snapshots_title"] = "Збережені знімки",
            ["empty_snapshots"] = "Знімків поки немає.",
            ["tab_header_fmt"] = "Захист світів і конфігів · {0}",
            ["tab_desc"] = "Стислі ZIP-копії папок saves і config із захисним знімком перед відновленням.",
            ["btn_backup_all"] = "Зберегти всі світи + конфіги",
            ["btn_backup_configs"] = "Лише конфіги",
            ["worlds_section"] = "Світи профілю",
            ["no_worlds_found"] = "У папці saves/ ще немає світів.",
            ["btn_snapshot_world"] = "Знімок",
            ["snapshots_section"] = "Історія знімків",
            ["snap_kind_configs"] = "Конфіги та options.txt · {0}",
            ["snap_kind_world"] = "Світ «{0}» · {1}",
            ["btn_restore"] = "Відновити",
            ["btn_delete"] = "Видалити",
            ["toast_backup_done"] = "Створено знімків ({0}) для {1}.",
            ["toast_nothing_to_backup"] = "У {0} не знайдено світів чи конфігів.",
            ["toast_world_backed_up"] = "Знімок світу «{0}» збережено.",
            ["toast_config_backed_up"] = "Конфіги {0} збережено.",
            ["toast_restored"] = "«{0}» відновлено.",
            ["toast_restore_failed"] = "Не вдалося відновити знімок.",
            ["set_auto_title"] = "Автобекап світів перед запуском гри",
            ["set_auto_desc"] = "Архівує світи та конфіги перед запуском Minecraft.",
            ["set_keep_title"] = "Зберігати копій на об'єкт",
            ["set_keep_desc"] = "Максимальна кількість архівів для кожного світу перед очищенням старих."
        },
        ["de"] = new()
        {
            ["nav_title"] = "SaveGuard",
            ["tab_title"] = "Weltsicherungen",
            ["action_backup"] = "Welten sichern",
            ["sidebar_subtitle"] = "Automatische und manuelle ZIP-Schnappschüsse für Minecraft-Welten und Konfigurationen.",
            ["quick_profile_fmt"] = "Ausgewähltes Profil: {0}",
            ["no_selected_profile"] = "Wähle ein Profil für eine Sicherung aus.",
            ["btn_backup_selected"] = "Jetzt sichern",
            ["btn_open_worlds_tab"] = "Profil-Tab öffnen",
            ["recent_snapshots_title"] = "Gespeicherte Sicherungen",
            ["empty_snapshots"] = "Noch keine Sicherungen vorhanden.",
            ["tab_header_fmt"] = "Welt- & Config-Schutz · {0}",
            ["tab_desc"] = "Komprimierte ZIP-Sicherungen für saves- und config-Ordner mit automatischem Rückfallschutz.",
            ["btn_backup_all"] = "Alle Welten + Configs sichern",
            ["btn_backup_configs"] = "Nur Configs sichern",
            ["worlds_section"] = "Profilwelten",
            ["no_worlds_found"] = "Noch keine Welten in saves/ gefunden.",
            ["btn_snapshot_world"] = "Sichern",
            ["snapshots_section"] = "Archivverlauf",
            ["snap_kind_configs"] = "Configs & options.txt · {0}",
            ["snap_kind_world"] = "Welt «{0}» · {1}",
            ["btn_restore"] = "Wiederherstellen",
            ["btn_delete"] = "Löschen",
            ["toast_backup_done"] = "{0} Sicherung(en) für {1} erstellt.",
            ["toast_nothing_to_backup"] = "Keine Welten oder Configs in {0} gefunden.",
            ["toast_world_backed_up"] = "Sicherung für Welt «{0}» gespeichert.",
            ["toast_config_backed_up"] = "Configs für {0} gespeichert.",
            ["toast_restored"] = "«{0}» sauber wiederhergestellt.",
            ["toast_restore_failed"] = "Wiederherstellung fehlgeschlagen.",
            ["set_auto_title"] = "Welten vor Spielstart sichern",
            ["set_auto_desc"] = "Archiviert Welten und Konfigurationen automatisch vor dem Start.",
            ["set_keep_title"] = "Aufbewahrung pro Ziel",
            ["set_keep_desc"] = "Maximale Anzahl gespeicherter ZIP-Sicherungen pro Welt oder Config."
        },
        ["fr"] = new()
        {
            ["nav_title"] = "SaveGuard",
            ["tab_title"] = "Sauvegardes",
            ["action_backup"] = "Sauvegarder mondes",
            ["sidebar_subtitle"] = "Instantanés ZIP automatiques et manuels pour vos mondes Minecraft et configurations.",
            ["quick_profile_fmt"] = "Profil sélectionné : {0}",
            ["no_selected_profile"] = "Sélectionnez un profil pour créer un instantané.",
            ["btn_backup_selected"] = "Sauvegarder maintenant",
            ["btn_open_worlds_tab"] = "Ouvrir l'onglet du profil",
            ["recent_snapshots_title"] = "Instantanés enregistrés",
            ["empty_snapshots"] = "Aucun instantané enregistré.",
            ["tab_header_fmt"] = "Protection mondes & configs · {0}",
            ["tab_desc"] = "Archives ZIP de vos dossiers saves et config avec sauvegarde de sécurité avant restauration.",
            ["btn_backup_all"] = "Tout sauvegarder (mondes + configs)",
            ["btn_backup_configs"] = "Configs uniquement",
            ["worlds_section"] = "Mondes du profil",
            ["no_worlds_found"] = "Aucun monde trouvé dans saves/.",
            ["btn_snapshot_world"] = "Instantané",
            ["snapshots_section"] = "Historique des archives",
            ["snap_kind_configs"] = "Configs & options.txt · {0}",
            ["snap_kind_world"] = "Monde « {0} » · {1}",
            ["btn_restore"] = "Restaurer",
            ["btn_delete"] = "Supprimer",
            ["toast_backup_done"] = "{0} instantané(s) créé(s) pour {1}.",
            ["toast_nothing_to_backup"] = "Aucun monde ou config trouvé dans {0}.",
            ["toast_world_backed_up"] = "Instantané enregistré pour « {0} ».",
            ["toast_config_backed_up"] = "Configurations sauvegardées pour {0}.",
            ["toast_restored"] = "« {0} » restauré avec succès.",
            ["toast_restore_failed"] = "Échec de la restauration.",
            ["set_auto_title"] = "Sauvegarde automatique avant lancement",
            ["set_auto_desc"] = "Archive automatiquement les mondes et configurations avant de lancer Minecraft.",
            ["set_keep_title"] = "Conservation par élément",
            ["set_keep_desc"] = "Nombre maximal d'archives ZIP conservées par monde ou configuration."
        },
        ["tr"] = new()
        {
            ["nav_title"] = "SaveGuard",
            ["tab_title"] = "Dünya Yedekleri",
            ["action_backup"] = "Dünyaları Yedekle",
            ["sidebar_subtitle"] = "Minecraft dünyaları ve yapılandırmaları için otomatik ve tek tıkla ZIP yedeklemeleri.",
            ["quick_profile_fmt"] = "Seçili profil: {0}",
            ["no_selected_profile"] = "Yedek almak için bir profil seçin.",
            ["btn_backup_selected"] = "Şimdi yedek al",
            ["btn_open_worlds_tab"] = "Profil sekmesini aç",
            ["recent_snapshots_title"] = "Kayıtlı Yedekler",
            ["empty_snapshots"] = "Henüz kayıtlı yedek yok.",
            ["tab_header_fmt"] = "Dünya ve Yapılandırma Koruması · {0}",
            ["tab_desc"] = "saves ve config klasörleri için geri yükleme öncesi korumalı sıkıştırılmış ZIP yedekleri.",
            ["btn_backup_all"] = "Tüm dünyaları + ayarları yedekle",
            ["btn_backup_configs"] = "Yalnızca ayarları yedekle",
            ["worlds_section"] = "Profil Dünyaları",
            ["no_worlds_found"] = "saves/ klasöründe dünya bulunamadı.",
            ["btn_snapshot_world"] = "Yedekle",
            ["snapshots_section"] = "Arşiv Geçmişi",
            ["snap_kind_configs"] = "Ayarlar & options.txt · {0}",
            ["snap_kind_world"] = "Dünya «{0}» · {1}",
            ["btn_restore"] = "Geri yükle",
            ["btn_delete"] = "Sil",
            ["toast_backup_done"] = "{1} için {0} yedek oluşturuldu.",
            ["toast_nothing_to_backup"] = "{0} içinde dünya veya ayar bulunamadı.",
            ["toast_world_backed_up"] = "«{0}» dünyası için yedek kaydedildi.",
            ["toast_config_backed_up"] = "{0} ayarları kaydedildi.",
            ["toast_restored"] = "«{0}» başarıyla geri yüklendi.",
            ["toast_restore_failed"] = "Yedek geri yüklenemedi.",
            ["set_auto_title"] = "Oyundan önce dünyaları otomatik yedekle",
            ["set_auto_desc"] = "Minecraft başlatılmadan önce dünyaları ve ayarları otomatik arşivler.",
            ["set_keep_title"] = "Hedef başına arşiv limiti",
            ["set_keep_desc"] = "Eskiler temizlenmeden önce her dünya/ayar için tutulan maksimum ZIP yedek sayısı."
        }
    };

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

    public enum SnapshotKind
    {
        World,
        Configs
    }

    public sealed class SnapshotRecord
    {
        public string InstanceId { get; init; } = string.Empty;
        public string InstanceName { get; init; } = string.Empty;
        public string FilePath { get; init; } = string.Empty;
        public SnapshotKind Kind { get; init; }
        public string TargetName { get; init; } = string.Empty;
        public DateTime CreatedUtc { get; init; }
        public DateTime CreatedLocal { get; init; }
        public long SizeBytes { get; init; }
        public string SizeMbText => SizeBytes >= 1024 * 1024
            ? $"{SizeBytes / (1024.0 * 1024.0):F1} MB"
            : $"{Math.Max(1, SizeBytes / 1024.0):F0} KB";
    }
}

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using ZenithLauncher.PluginApi;

namespace Zenith.SaveGuard;

internal sealed class SaveGuardUiBuilder
{
    private readonly SaveGuardPlugin _plugin;
    private readonly SaveGuardSnapshotService _snapshots;

    public SaveGuardUiBuilder(SaveGuardPlugin plugin, SaveGuardSnapshotService snapshots)
    {
        _plugin = plugin;
        _snapshots = snapshots;
    }

    public Control BuildSettingsView()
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
            autoLeft.Children.Add(MakeTitleText(_plugin.T("set_auto_title")));
            autoLeft.Children.Add(MakeMutedText(_plugin.T("set_auto_desc")));

            var autoToggle = new ToggleSwitch
            {
                IsChecked = _plugin.AutoBackupOnLaunch,
                OnContent = null,
                OffContent = null,
                VerticalAlignment = VerticalAlignment.Center
            };
            autoToggle.IsCheckedChanged += (_, _) => _plugin.SetAutoBackupOnLaunch(autoToggle.IsChecked == true);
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
            retLeft.Children.Add(MakeTitleText(_plugin.T("set_keep_title")));
            retLeft.Children.Add(MakeMutedText(_plugin.T("set_keep_desc")));

            var retOptions = new[] { "3", "5", "10", "20" };
            var retCombo = new ComboBox
            {
                ItemsSource = retOptions,
                SelectedItem = _plugin.MaxSnapshotsPerTarget.ToString(CultureInfo.InvariantCulture),
                Width = 110,
                Height = 32,
                VerticalAlignment = VerticalAlignment.Center
            };
            retCombo.Classes.Add("darkCombo");
            retCombo.SelectionChanged += (_, _) =>
            {
                if (retCombo.SelectedItem is string s && int.TryParse(s, out int val) && val > 0)
                    _plugin.SetMaxSnapshotsPerTarget(val);
            };
            Grid.SetColumn(retCombo, 1);
            retentionGrid.Children.Add(retLeft);
            retentionGrid.Children.Add(retCombo);

            container.Children.Add(autoGrid);
            container.Children.Add(retentionGrid);
        }

        Rebuild();
        _plugin.RegisterViewRefresher(Rebuild);
        return container;
    }

    public Control BuildSidebarControl()
    {
        var root = new ScrollViewer();
        var hostPanel = new StackPanel { Spacing = 14, Margin = new Thickness(0, 0, 6, 12) };
        root.Content = hostPanel;

        void Rebuild()
        {
            hostPanel.Children.Clear();
            var host = _plugin.Host;
            if (host == null) return;

            var header = new StackPanel { Spacing = 3 };
            header.Children.Add(MakeHeadingText(_plugin.T("nav_title")));
            header.Children.Add(MakeMutedText(_plugin.T("sidebar_subtitle")));
            hostPanel.Children.Add(header);

            var selected = host.GetSelectedInstance();
            var quickCard = MakeCardPanel();
            var quickStack = new StackPanel { Spacing = 10 };
            quickStack.Children.Add(MakeTitleText(selected != null
                ? _plugin.T("quick_profile_fmt", selected.Name)
                : _plugin.T("no_selected_profile")));

            var btnRow = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
            var backupBtn = new Button
            {
                Content = _plugin.T("btn_backup_selected"),
                IsEnabled = selected != null,
                Height = 32,
                Padding = new Thickness(14, 0)
            };
            backupBtn.Classes.Add("primaryBtn");
            backupBtn.Click += (_, _) =>
            {
                if (selected == null) return;
                var count = _snapshots.BackupAllWorldsAndConfigs(selected, isAuto: false);
                host.ShowToast(count > 0
                    ? _plugin.T("toast_backup_done", count, selected.Name)
                    : _plugin.T("toast_nothing_to_backup", selected.Name));
                Rebuild();
            };

            var openTabBtn = new Button
            {
                Content = _plugin.T("btn_open_worlds_tab"),
                IsEnabled = selected != null,
                Height = 32,
                Padding = new Thickness(12, 0)
            };
            openTabBtn.Classes.Add("subBtn");
            openTabBtn.Click += (_, _) =>
            {
                if (selected != null)
                    host.OpenInstanceSettings(selected.Id, SaveGuardPlugin.InstanceTabNavKey);
            };

            btnRow.Children.Add(backupBtn);
            btnRow.Children.Add(openTabBtn);
            quickStack.Children.Add(btnRow);
            quickCard.Child = quickStack;
            hostPanel.Children.Add(quickCard);

            var allSnapshots = _snapshots.CollectAllSnapshots();
            var listCard = MakeCardPanel();
            var listStack = new StackPanel { Spacing = 10 };
            listStack.Children.Add(MakeTitleText(_plugin.T("recent_snapshots_title")));

            if (allSnapshots.Count == 0)
            {
                listStack.Children.Add(MakeMutedText(_plugin.T("empty_snapshots")));
            }
            else
            {
                foreach (var snap in allSnapshots.Take(15))
                    listStack.Children.Add(BuildSnapshotRow(snap, Rebuild));
            }

            listCard.Child = listStack;
            hostPanel.Children.Add(listCard);
        }

        Rebuild();
        _plugin.RegisterViewRefresher(Rebuild);
        return root;
    }

    public Control BuildInstanceControl(PluginInstanceInfo instance)
    {
        var hostPanel = new StackPanel { Spacing = 12 };

        void Rebuild()
        {
            hostPanel.Children.Clear();
            var host = _plugin.Host;
            if (host == null) return;

            var topBar = MakeCardPanel();
            var topStack = new StackPanel { Spacing = 8 };
            topStack.Children.Add(MakeTitleText(_plugin.T("tab_header_fmt", instance.Name)));
            topStack.Children.Add(MakeMutedText(_plugin.T("tab_desc")));

            var topActions = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
            var backupAllBtn = new Button
            {
                Content = _plugin.T("btn_backup_all"),
                Height = 32,
                Padding = new Thickness(14, 0)
            };
            backupAllBtn.Classes.Add("primaryBtn");
            backupAllBtn.Click += (_, _) =>
            {
                int count = _snapshots.BackupAllWorldsAndConfigs(instance, isAuto: false);
                host.ShowToast(count > 0
                    ? _plugin.T("toast_backup_done", count, instance.Name)
                    : _plugin.T("toast_nothing_to_backup", instance.Name));
                Rebuild();
            };

            var backupCfgBtn = new Button
            {
                Content = _plugin.T("btn_backup_configs"),
                Height = 32,
                Padding = new Thickness(12, 0)
            };
            backupCfgBtn.Classes.Add("subBtn");
            backupCfgBtn.Click += (_, _) =>
            {
                bool ok = _snapshots.BackupConfigs(instance, isAuto: false);
                host.ShowToast(ok
                    ? _plugin.T("toast_config_backed_up", instance.Name)
                    : _plugin.T("toast_nothing_to_backup", instance.Name));
                Rebuild();
            };

            topActions.Children.Add(backupAllBtn);
            topActions.Children.Add(backupCfgBtn);
            topStack.Children.Add(topActions);
            topBar.Child = topStack;
            hostPanel.Children.Add(topBar);

            var worldsCard = MakeCardPanel();
            var worldsStack = new StackPanel { Spacing = 8 };
            worldsStack.Children.Add(MakeTitleText(_plugin.T("worlds_section")));

            var worldDirs = SaveGuardSnapshotService.GetWorldDirs(instance.Path);
            if (worldDirs.Count == 0)
            {
                worldsStack.Children.Add(MakeMutedText(_plugin.T("no_worlds_found")));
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
                        Content = _plugin.T("btn_snapshot_world"),
                        Height = 28,
                        Padding = new Thickness(12, 0)
                    };
                    snapWorldBtn.Classes.Add("subBtn");
                    snapWorldBtn.Click += (_, _) =>
                    {
                        _snapshots.BackupWorld(instance, worldName, isAuto: false);
                        host.ShowToast(_plugin.T("toast_world_backed_up", worldName));
                        Rebuild();
                    };
                    Grid.SetColumn(snapWorldBtn, 1);
                    row.Children.Add(snapWorldBtn);
                    worldsStack.Children.Add(row);
                }
            }
            worldsCard.Child = worldsStack;
            hostPanel.Children.Add(worldsCard);

            var snapshotsCard = MakeCardPanel();
            var snapStack = new StackPanel { Spacing = 8 };
            snapStack.Children.Add(MakeTitleText(_plugin.T("snapshots_section")));
            var snaps = _snapshots.CollectInstanceSnapshots(instance);
            if (snaps.Count == 0)
            {
                snapStack.Children.Add(MakeMutedText(_plugin.T("empty_snapshots")));
            }
            else
            {
                foreach (var snap in snaps)
                    snapStack.Children.Add(BuildSnapshotRow(snap, Rebuild));
            }
            snapshotsCard.Child = snapStack;
            hostPanel.Children.Add(snapshotsCard);
        }

        Rebuild();
        _plugin.RegisterViewRefresher(Rebuild);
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
            ? _plugin.T("snap_kind_configs", snap.InstanceName)
            : _plugin.T("snap_kind_world", snap.TargetName, snap.InstanceName);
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
            Content = _plugin.T("btn_restore"),
            Height = 28,
            Padding = new Thickness(10, 0)
        };
        restoreBtn.Classes.Add("subBtn");
        restoreBtn.Click += (_, _) =>
        {
            if (_snapshots.RestoreSnapshot(snap))
                _plugin.Host?.ShowToast(_plugin.T("toast_restored", snap.TargetName));
            else
                _plugin.Host?.ShowToast(_plugin.T("toast_restore_failed"));
            onMutated();
        };

        var delBtn = new Button
        {
            Content = _plugin.T("btn_delete"),
            Height = 28,
            Padding = new Thickness(10, 0)
        };
        delBtn.Classes.Add("dangerBtn");
        delBtn.Click += (_, _) =>
        {
            try
            {
                _plugin.Host?.DeleteFile(snap.FilePath);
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
}

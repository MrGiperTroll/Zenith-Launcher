using System;
using Avalonia;
using Avalonia.Controls;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels.Pages;

namespace ZenithLauncher.Views;

public partial class LauncherSettingsView : UserControl
{
    private LauncherSettingsViewModel? _boundVm;
    private string? _lastAnimatedTab;
    private int _lastTabIndex;

    public LauncherSettingsView()
    {
        InitializeComponent();
        SmoothScrollBehavior.Attach(SettingsContentScroll, wheelStep: 78.0, damping: 16.0);

        TabGamePanel.PropertyChanged += OnTabPanelPropertyChanged;
        TabJavaPanel.PropertyChanged += OnTabPanelPropertyChanged;
        TabGeneralPanel.PropertyChanged += OnTabPanelPropertyChanged;
        TabAppearancePanel.PropertyChanged += OnTabPanelPropertyChanged;
        TabPluginsPanel.PropertyChanged += OnTabPanelPropertyChanged;

        DataContextChanged += OnViewDataContextChanged;
        DetachedFromVisualTree += (_, _) =>
        {
            _boundVm = null;
            ZenithMotion.CancelControl(TabGamePanel);
            ZenithMotion.CancelControl(TabJavaPanel);
            ZenithMotion.CancelControl(TabGeneralPanel);
            ZenithMotion.CancelControl(TabAppearancePanel);
            ZenithMotion.CancelControl(TabPluginsPanel);
        };
    }

    private void OnViewDataContextChanged(object? sender, EventArgs e)
    {
        _boundVm = DataContext as LauncherSettingsViewModel;
        _lastAnimatedTab = _boundVm?.CurrentSettingsTab;
        _lastTabIndex = GetSettingsTabIndex(_lastAnimatedTab);
    }

    private void OnTabPanelPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Visual.IsVisibleProperty || sender is not Control panel)
            return;

        if (!e.GetNewValue<bool>())
        {
            ZenithMotion.CancelControl(panel);
            return;
        }

        if (_boundVm != null && _boundVm.CurrentSettingsTab != _lastAnimatedTab)
        {
            int newIndex = GetSettingsTabIndex(_boundVm.CurrentSettingsTab);
            int dir = newIndex >= _lastTabIndex ? 1 : -1;
            _lastAnimatedTab = _boundVm.CurrentSettingsTab;
            _lastTabIndex = newIndex;
            if (SettingsContentScroll != null)
            {
                SettingsContentScroll.Offset = Vector.Zero;
            }
            ZenithMotion.AnimateDirectionalTab(panel, dir, distance: 48.0, durationMs: 285);
        }
    }

    private static int GetSettingsTabIndex(string? tab) => (tab ?? "").ToLowerInvariant() switch
    {
        "game" => 0,
        "java" => 1,
        "general" or "launcher" => 2,
        "appearance" => 3,
        "plugins" => 4,
        _ => 0
    };
}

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
        _boundVm?.EnsureAuthorAvatarLoaded();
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
            _lastAnimatedTab = _boundVm.CurrentSettingsTab;
            if (SettingsContentScroll != null)
            {
                SettingsContentScroll.Offset = Vector.Zero;
            }
            ZenithMotion.AnimateEntrance(panel, startScale: 1.0, durationMs: 200, category: MotionCategory.InternalTabs);
        }
    }
}

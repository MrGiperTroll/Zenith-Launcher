using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Views;

public partial class EditInstanceView : UserControl
{
    private EditInstanceViewModel? _boundVm;
    private string? _lastAnimatedTab;
    private int _lastAnimatedTabIndex;

    public EditInstanceView()
    {
        InitializeComponent();

        foreach (var tab in TabContentGrid.Children.OfType<Control>())
        {
            tab.PropertyChanged += OnTabControlPropertyChanged;
        }

        DataContextChanged += OnDataContextChanged;
        DetachedFromVisualTree += (_, _) =>
        {
            _boundVm?.FlushSettings(syncToDisk: true);
            _boundVm = null;
        };
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        _boundVm = null;

        if (DataContext is EditInstanceViewModel vm)
        {
            _boundVm = vm;
            _lastAnimatedTab = vm.SelectedTab;
            _lastAnimatedTabIndex = GetEditTabIndex(vm.SelectedTab);
        }
    }

    private void OnTabControlPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Visual.IsVisibleProperty || sender is not Control tab)
            return;

        if (!e.GetNewValue<bool>())
        {
            ZenithMotion.CancelControl(tab);
            return;
        }

        if (_boundVm != null && _boundVm.SelectedTab != _lastAnimatedTab)
        {
            int newIndex = GetEditTabIndex(_boundVm.SelectedTab);
            int dir = newIndex >= _lastAnimatedTabIndex ? 1 : -1;
            _lastAnimatedTab = _boundVm.SelectedTab;
            _lastAnimatedTabIndex = newIndex;
            ZenithMotion.AnimateDirectionalTab(tab, dir, distance: 32.0, durationMs: 275);
        }
    }

    private static int GetEditTabIndex(string? tab) => (tab ?? "").ToLowerInvariant() switch
    {
        "overview" => 0,
        "logs" => 1,
        "mods" => 2,
        "resource packs" => 3,
        "shader packs" => 4,
        "data packs" => 5,
        "worlds" => 6,
        "servers" => 7,
        "settings" => 8,
        _ => 0
    };

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is EditInstanceViewModel escapeVm && escapeVm.IsChangeVersionDialogOpen)
        {
            escapeVm.CancelChangeVersionDialogCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (DataContext is EditInstanceViewModel vm)
            {
                var view = vm.SelectedTab switch
                {
                    "Mods" => ModView,
                    "Resource Packs" => ResourceView,
                    "Shader Packs" => ShaderView,
                    "Screenshots" => ScreenshotView,
                    _ => null
                };
                view?.FocusSearch();
                e.Handled = true;
            }
        }
    }
}

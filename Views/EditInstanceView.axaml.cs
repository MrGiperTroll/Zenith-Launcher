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

    public EditInstanceView()
    {
        InitializeComponent();

        _ = new SwipeTrack(TabContentGrid);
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
        }
    }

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

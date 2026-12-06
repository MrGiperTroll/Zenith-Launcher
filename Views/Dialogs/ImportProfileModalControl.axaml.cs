using Avalonia.Controls;
using Avalonia.Interactivity;
using System;
using System.ComponentModel;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Views.Dialogs;

public partial class ImportProfileModalControl : UserControl
{
    private MainWindowViewModel? _subscribedVm;
    private INotifyPropertyChanged? _subscribedInstances;
    private int _lastImportTabIndex;

    public ImportProfileModalControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        DetachedFromVisualTree += (_, _) => UnsubscribeAll();
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        UnsubscribeAll();

        if (DataContext is not MainWindowViewModel vm) return;
        _subscribedVm = vm;
        _subscribedInstances = vm.InstancesManager;
        _lastImportTabIndex = GetImportTabIndex(vm.InstancesManager.ImportSourceTab);
        _subscribedInstances.PropertyChanged += OnInstancesPropertyChanged;
    }

    private void UnsubscribeAll()
    {
        if (_subscribedInstances != null)
        {
            _subscribedInstances.PropertyChanged -= OnInstancesPropertyChanged;
            _subscribedInstances = null;
        }

        _subscribedVm = null;
    }

    private void OnInstancesPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModels.Components.InstancesViewModel.ImportSourceTab) &&
            _subscribedVm != null)
        {
            int newIndex = GetImportTabIndex(_subscribedVm.InstancesManager.ImportSourceTab);
            int dir = newIndex >= _lastImportTabIndex ? 1 : -1;
            _lastImportTabIndex = newIndex;
            if (_subscribedVm.IsImportPickerOpen)
            {
                ZenithMotion.AnimateDirectionalTab(ImportTabContentInner, dir, distance: 52.0, durationMs: 280);
            }
        }
    }

    private static int GetImportTabIndex(string? tab) => (tab ?? "").ToLowerInvariant() switch
    {
        "single" => 0,
        "modrinth" => 1,
        "curseforge" => 2,
        "multimc" => 3,
        "prism" => 4,
        _ => 0
    };

    private void OnImportGroupOptionClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && sender is Button btn)
        {
            vm.InstancesManager.PickImportGroupCommand.Execute(btn.Tag as string ?? "");
        }
        this.FindControl<Button>("ImportGroupFlyoutBtn")?.Flyout?.Hide();
    }
}

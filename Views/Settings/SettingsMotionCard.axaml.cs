using Avalonia.Controls;
using Avalonia.Threading;
using ZenithLauncher.Services;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels.Pages;

namespace ZenithLauncher.Views.Settings;

public partial class SettingsMotionCard : UserControl
{
    public SettingsMotionCard()
    {
        InitializeComponent();
        SizeChanged += OnMotionCardSizeChanged;
        AttachedToVisualTree += (_, _) =>
        {
            ZenithMotion.MotionConfigChanged += RefreshEffectiveMotion;
            L10n.LanguageChanged += RefreshPresetLabels;
            RefreshEffectiveMotion();
            RefreshPresetLabels();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            ZenithMotion.MotionConfigChanged -= RefreshEffectiveMotion;
            L10n.LanguageChanged -= RefreshPresetLabels;
        };
        DataContextChanged += (_, _) =>
        {
            RefreshEffectiveMotion();
            RefreshPresetLabels();
        };
    }

    private void RefreshEffectiveMotion()
    {
        if (DataContext is LauncherSettingsViewModel vm) vm.NotifyMotionState();
    }

    private void RefreshPresetLabels()
    {
        if (DataContext is LauncherSettingsViewModel vm) vm.RefreshMotionPresetLanguage();
    }

    private void OnPresetSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        // Avalonia can accept a direct programmatic selection of a disabled
        // item. Restore the derived profile after its selection batch finishes,
        // without replacing the two-way binding or modifying the item list.
        if (sender is not ComboBox selector || DataContext is not LauncherSettingsViewModel vm ||
            selector.SelectedItem is not MotionPresetOption { IsSelectable: false })
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(DataContext, vm) && selector.SelectedItem is MotionPresetOption { IsSelectable: false })
                selector.SetCurrentValue(ComboBox.SelectedItemProperty, vm.SelectedMotionPreset);
        });
    }

    private void OnMotionCardSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var columns = e.NewSize.Width < 440 ? 1 : 2;
        if (Grid.GetColumn(FeedbackGroups) != columns - 1)
        {
            AdvancedGroups.ColumnDefinitions = new ColumnDefinitions(columns == 1 ? "*" : "*,*");
            AdvancedGroups.RowDefinitions = new RowDefinitions(columns == 1 ? "Auto,Auto" : "Auto");
            Grid.SetColumn(FeedbackGroups, columns - 1);
            Grid.SetRow(FeedbackGroups, columns == 1 ? 1 : 0);
        }
    }
}
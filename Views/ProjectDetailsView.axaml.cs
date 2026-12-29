using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.Views.Catalog;

namespace ZenithLauncher.Views;

public partial class ProjectDetailsView : UserControl
{
    private INotifyPropertyChanged? _boundVm;
    private bool _lastVersionDetailActive;
    private string _lastDetailTab = string.Empty;

    public ProjectDetailsView()
    {
        InitializeComponent();
        SmoothScrollBehavior.Attach(DetailsScroll, wheelStep: 90.0, damping: 14.0);

        VersionDetailPanel.PropertyChanged += OnVersionSectionPropertyChanged;
        RegularTabsPanel.PropertyChanged += OnVersionSectionPropertyChanged;
        DescriptionPanel.PropertyChanged += OnDetailTabPanelPropertyChanged;
        GalleryPanel.PropertyChanged += OnDetailTabPanelPropertyChanged;
        ChangelogPanel.PropertyChanged += OnDetailTabPanelPropertyChanged;
        VersionsPanel.PropertyChanged += OnDetailTabPanelPropertyChanged;

        GalleryOverlay.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            if (GalleryOverlay.IsVisible) GalleryClose.Focus();
            else GalleryPanel.RestoreGalleryFocus();
        };
        DataContextChanged += OnDataContextChanged;
        DetachedFromVisualTree += (_, _) => UnsubscribeVm();
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        UnsubscribeVm();
        if (DataContext is INotifyPropertyChanged npc)
        {
            _boundVm = npc;
            _lastVersionDetailActive = CatalogViewHelper.GetIsVersionDetailActive(DataContext);
            _lastDetailTab = CatalogViewHelper.GetSelectedDetailTab(DataContext);
        }
    }

    private void UnsubscribeVm()
    {
        _boundVm = null;
    }

    private void OnVersionSectionPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Visual.IsVisibleProperty || sender is not Control panel)
            return;

        if (!e.GetNewValue<bool>())
        {
            ZenithMotion.CancelControl(panel);
            return;
        }

        if (_boundVm == null) return;
        bool isVersion = CatalogViewHelper.GetIsVersionDetailActive(DataContext);
        if (isVersion == _lastVersionDetailActive) return;

        _lastVersionDetailActive = isVersion;
        if (ReferenceEquals(panel, VersionDetailPanel) && isVersion)
        {
            ZenithMotion.AnimateEntrance(VersionDetailPanel, offsetX: 0, offsetY: 8, startScale: 1.0, startOpacity: 0.0, durationMs: 160, category: MotionCategory.InternalTabs);
        }
        else if (ReferenceEquals(panel, RegularTabsPanel) && !isVersion)
        {
            ZenithMotion.AnimateEntrance(RegularTabsPanel, offsetX: 0, offsetY: 8, startScale: 1.0, startOpacity: 0.0, durationMs: 160, category: MotionCategory.InternalTabs);
        }
    }

    private void OnDetailTabPanelPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Visual.IsVisibleProperty || sender is not Control panel)
            return;

        if (!e.GetNewValue<bool>())
        {
            ZenithMotion.CancelControl(panel);
            return;
        }

        if (_boundVm == null || CatalogViewHelper.GetIsVersionDetailActive(DataContext)) return;
        string currentTab = CatalogViewHelper.GetSelectedDetailTab(DataContext);
        if (!string.Equals(currentTab, _lastDetailTab, StringComparison.OrdinalIgnoreCase))
        {
            _lastDetailTab = currentTab;
            DetailsScroll.Offset = Vector.Zero;
            ZenithMotion.AnimateEntrance(panel, offsetX: 0, offsetY: 6, startScale: 1.0, startOpacity: 0.0, durationMs: 150, category: MotionCategory.InternalTabs);
        }
    }

    private void OnGalleryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not ZenithLauncher.ViewModels.ModpacksBrowserViewModel vm || !vm.IsGalleryModalOpen) return;
        vm.CloseGalleryModalCommand.Execute(null);
        e.Handled = true;
    }

    private void OnGalleryViewerPointerWheel(object? sender, PointerWheelEventArgs e)
    {
        CatalogViewHelper.ZoomGalleryModal(DataContext, e);
    }
}

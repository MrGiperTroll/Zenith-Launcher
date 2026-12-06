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
    private int _lastDetailTabIndex;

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
            _lastDetailTabIndex = GetDetailTabIndex(_lastDetailTab);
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
            ZenithMotion.AnimateEntrance(VersionDetailPanel, offsetX: 46, offsetY: 0, startScale: 0.98, startOpacity: 0.0, durationMs: 290, category: MotionCategory.InternalTabs);
        }
        else if (ReferenceEquals(panel, RegularTabsPanel) && !isVersion)
        {
            ZenithMotion.AnimateEntrance(RegularTabsPanel, offsetX: -38, offsetY: 0, startScale: 0.985, startOpacity: 0.0, durationMs: 265, category: MotionCategory.InternalTabs);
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
            int newIndex = GetDetailTabIndex(currentTab);
            int dir = newIndex >= _lastDetailTabIndex ? 1 : -1;
            _lastDetailTab = currentTab;
            _lastDetailTabIndex = newIndex;
            ZenithMotion.AnimateDirectionalTab(panel, dir, distance: 46.0, durationMs: 280);
        }
    }

    private static int GetDetailTabIndex(string? tab) => (tab ?? "").Trim().ToLowerInvariant() switch
    {
        "description" => 0,
        "gallery" => 1,
        "changelog" => 2,
        "versions" => 3,
        _ => 0
    };

    private void OnGalleryViewerPointerWheel(object? sender, PointerWheelEventArgs e)
    {
        CatalogViewHelper.ZoomGalleryModal(DataContext, e);
    }
}

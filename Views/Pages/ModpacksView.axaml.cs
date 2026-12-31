using System;
using System.ComponentModel;
using System.Linq;
using System.Collections.ObjectModel;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using ZenithLauncher.Views.Components;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ZenithLauncher.Services.Plugins.Ui;
using SnowCollider = ZenithLauncher.Controls.SnowCollider;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.Views.Pages;

public partial class ModpacksView : UserControl
{
    private readonly SwipeTrack _pages;
    private readonly SwipeTrack _results;
    private Panel _activeResults;
    private ListBox ActiveList => (ListBox)_activeResults.Children[0];
    private CatalogSkeletonList Skeleton => (CatalogSkeletonList)_activeResults.Children[1];
    private ModpacksBrowserViewModel? _boundBrowser;
    private int _lastProjectTypeIndex;
    private bool _wasInitialLoading, _restoreQueued, _awaitingResultPresentation;
    private long _retiredSequence;
    private sealed record DepartingResults(int Category, string? QueryKey, ObservableCollection<ModrinthProjectItemViewModel> Rows)
    {
        public long LastUsed { get; set; }
    }

    public ModpacksView()
    {
        InitializeComponent();
        _pages = new SwipeTrack(CatalogPages, MotionCategory.Catalog, bind: false);
        _pages.Retired += page =>
        {
            if (page == DetailsHost) _boundBrowser?.ReleaseDetailPage();
            if (page == AuthorHost || (page == DetailsHost && _boundBrowser?.IsDetailsOpen != true))
                ClearHost((Panel)page);
        };
        _results = new SwipeTrack(ResultPages, MotionCategory.Catalog, bind: false);
        _results.Retired += ReleaseResults;
        _activeResults = FirstResults;
        PrepareList(ModpacksList);
        _results.Show(FirstResults);
        DataContextChanged += OnDataContextChanged;
        DetachedFromVisualTree += OnDetached;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        DetachBrowser();
        if (DataContext is MainWindowViewModel vm)
        {
            _boundBrowser = vm.ModpacksBrowser;
            _lastProjectTypeIndex = GetProjectTypeIndex(_boundBrowser.SelectedProjectType);
            _awaitingResultPresentation = false;
            _wasInitialLoading = _boundBrowser.IsInitialLoading;
            SnowCollider.SetPageKey(_activeResults, _boundBrowser.ResultsWeatherKey);
            ActiveList.ItemsSource = _boundBrowser.Results;
            SetPreviewInteraction(_activeResults, enabled: true);
            Skeleton.IsVisible = _wasInitialLoading;
            _boundBrowser.PropertyChanging += BeforeSelectionChange;
            _boundBrowser.PropertyChanged += OnBrowserPropertyChanged;
            SyncOverlays();
        }
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        DetachBrowser();
        _awaitingResultPresentation = false;
        ZenithMotion.CancelControl(ActiveList);
        ClearHost(DetailsHost);
        ClearHost(AuthorHost);
        foreach (var panel in ResultPages.Children.OfType<Panel>())
            if (panel.Tag is DepartingResults) ClearResults(panel);
    }

    private void DetachBrowser()
    {
        if (_boundBrowser != null)
        {
            _boundBrowser.PropertyChanging -= BeforeSelectionChange;
            _boundBrowser.ReleaseDetailPage();
            _boundBrowser.PropertyChanged -= OnBrowserPropertyChanged;
            _boundBrowser = null;
        }
    }

    private void BeforeSelectionChange(object? sender, PropertyChangingEventArgs e)
    {
        if (e.PropertyName == nameof(ModpacksBrowserViewModel.SelectedProject) &&
            _boundBrowser is { IsDetailsOpen: true } browser && DetailsHost.IsEffectivelyVisible)
            browser.RetainDetailPage();
    }

    private void OnBrowserPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ModpacksBrowserViewModel.SelectedProjectType) && _boundBrowser != null)
        {
            int newIndex = GetProjectTypeIndex(_boundBrowser.SelectedProjectType);
            if (newIndex != _lastProjectTypeIndex)
            {
                var previousIndex = _lastProjectTypeIndex;
                _lastProjectTypeIndex = newIndex;
                SwitchResults(previousIndex, newIndex);
            }
        }
        else if (e.PropertyName == nameof(ModpacksBrowserViewModel.IsInitialLoading) && _boundBrowser != null)
        {
            bool nowLoading = _boundBrowser.IsInitialLoading;
            // A reversing pane keeps the already visible cards until the seam settles.
            if (!_awaitingResultPresentation && _activeResults.Tag is not DepartingResults)
                Skeleton.IsVisible = nowLoading;
            if (!_awaitingResultPresentation && _wasInitialLoading && !nowLoading && ZenithMotion.IsCategoryEnabled(MotionCategory.Catalog) && _activeResults.Tag is not DepartingResults)
            {
                ZenithMotion.AnimateOpacityReveal(_boundBrowser.Results.Count > 0 ? ActiveList : EmptyResults, durationMs: 70);
            }
            _wasInitialLoading = nowLoading;
        }
        else if (e.PropertyName is nameof(ModpacksBrowserViewModel.IsDetailsOpen)
            or nameof(ModpacksBrowserViewModel.IsAuthorProfileOpen)
            or nameof(ModpacksBrowserViewModel.CurrentAuthorProfileVm))
        {
            SyncOverlays();
        }
    }

    private static int GetProjectTypeIndex(string? type) => (type ?? "").ToLowerInvariant() switch
    {
        "modpack" => 0,
        "mod" => 1,
        "resourcepack" => 2,
        "datapack" => 3,
        "shader" => 4,
        "world" => 5,
        _ => 0
    };

    private void PrepareList(ListBox list)
    {
        SmoothScrollBehavior.Attach(list, wheelStep: 90.0, damping: 14.0);
        list.AddHandler(ScrollViewer.ScrollChangedEvent, OnModpacksScrollChanged);
        list.AddHandler(KeyDownEvent, GuardPreviewKey, RoutingStrategies.Tunnel);
        list.AddHandler(KeyUpEvent, GuardPreviewKey, RoutingStrategies.Tunnel);
    }

    private static void GuardPreviewKey(object? sender, KeyEventArgs args)
    {
        if (sender is ListBox list && !list.IsHitTestVisible && args.Key != Key.Tab)
            args.Handled = true;
    }

    private void SetPreviewInteraction(Panel page, bool enabled)
    {
        var list = (ListBox)page.Children[0];
        list.IsHitTestVisible = enabled;
        if (enabled)
            list.ClearValue(KeyboardNavigation.TabNavigationProperty);
        else
        {
            KeyboardNavigation.SetTabNavigation(list, KeyboardNavigationMode.None);
            if (TopLevel.GetTopLevel(page)?.FocusManager?.GetFocusedElement() is Visual focus &&
                (ReferenceEquals(focus, list) || list.IsVisualAncestorOf(focus)) &&
                _boundBrowser is { } vm)
            {
                var selectedTab = this.GetVisualDescendants().OfType<Button>().FirstOrDefault(b =>
                    b.Command == vm.SelectProjectTypeCommand && Equals(b.CommandParameter, vm.SelectedProjectType));
                if (selectedTab != null) selectedTab.Focus();
            }
        }
    }

    private void SwitchResults(int previousIndex, int nextIndex)
    {
        if (_boundBrowser == null) return;
        if (!IsEffectivelyVisible || !ZenithMotion.IsCategoryEnabled(MotionCategory.Catalog))
        {
            PresentCurrentResults();
            SnowCollider.SetPageKey(_activeResults, _boundBrowser.ResultsWeatherKey);
            if (ActiveList.FindDescendantOfType<ScrollViewer>() is { } scroll) scroll.Offset = Vector.Zero;
            return;
        }

        // Keep the actual virtualized list and scroll offset alive while the next query loads.
        // Prefer matching parked lists with already loaded cards and icons.
        var surfaces = ResultPages.Children.OfType<Panel>();
        var returning = surfaces.FirstOrDefault(p => p != _activeResults &&
            p.Tag is DepartingResults previous && previous.Category == nextIndex &&
            (p.IsVisible || (previous.Rows.Count > 0 && previous.QueryKey != null &&
                previous.QueryKey == _boundBrowser.CurrentPresentationKey)));
        var next = returning ?? surfaces.FirstOrDefault(p => !p.IsVisible && p != _activeResults && p.Tag == null);
        if (next == null && surfaces.Count() >= 3)
            next = surfaces.Where(p => !p.IsVisible && p != _activeResults)
                .OrderBy(p => (p.Tag as DepartingResults)?.LastUsed ?? 0).FirstOrDefault();
        if (next != null && returning == null)
            ClearResults(next);
        if (next == null)
        {
            var list = new ListBox
            {
                ItemTemplate = ModpacksList.ItemTemplate,
                ItemContainerTheme = ModpacksList.ItemContainerTheme,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0)
            };
            ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Visible);
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            PrepareList(list);
            next = new Panel { IsVisible = false, Children = { list, new CatalogSkeletonList { IsHitTestVisible = false } } };
            ResultPages.Children.Add(next);
        }
        var outgoingKey = _boundBrowser.ParkablePresentationKey;
        var outgoingRows = _boundBrowser.TakeOutgoingResults();
        if (_activeResults.Tag is DepartingResults)
            DisposeRows(outgoingRows); // A second reversal superseded a query not yet shown.
        else
            _activeResults.Tag = new DepartingResults(previousIndex, outgoingKey, outgoingRows);
        SetPreviewInteraction(_activeResults, enabled: false);
        SnowCollider.SetPageKey(next, _boundBrowser.ResultsWeatherKey);
        _activeResults = next;
        SetPreviewInteraction(next, enabled: false);
        _awaitingResultPresentation = true;
        if (returning == null)
        {
            // The query may resolve from memory or disk before the first frame.
            // Avoid creating expensive item templates, tag panels and thumbnails
            // while two pages are moving. Show the real incoming loading surface.
            ActiveList.ItemsSource = null;
            Skeleton.IsPulseSuppressed = true;
            Skeleton.IsVisible = true;
        }
        // The retained rows are visual-only until the current request is rebound.
        // They may come from an older filter/source selection.
        _results.Show(next, nextIndex > previousIndex ? 1 : -1);
        if (returning != null)
            next.IsHitTestVisible = false;
        if (!_restoreQueued)
        {
            _restoreQueued = true;
            _results.AfterArrival(PresentCurrentResults);
        }
    }

    private void PresentCurrentResults()
    {
        _restoreQueued = false;
        if (!_awaitingResultPresentation || _boundBrowser == null) return;
        _awaitingResultPresentation = false;
        // Retained reverse pages keep their real cards until first arrival, before the rebound settles.
        var previous = _activeResults.Tag as DepartingResults;
        var adopted = previous != null && ReferenceEquals(ActiveList.ItemsSource, previous.Rows)
            && _boundBrowser.TryAdoptIdenticalPresentation(previous.Rows, previous.QueryKey);
        _activeResults.Tag = null;
        if (!adopted)
            ActiveList.ItemsSource = _boundBrowser.Results;
        SetPreviewInteraction(_activeResults, enabled: true);
        _activeResults.IsHitTestVisible = true;
        if (previous != null)
        {
            if (!adopted)
                DisposeRows(previous.Rows);
        }
        else if (ActiveList.FindDescendantOfType<ScrollViewer>() is { } viewer) viewer.Offset = Vector.Zero;
        Skeleton.IsPulseSuppressed = false;
        Skeleton.IsVisible = _boundBrowser.IsInitialLoading;
        // A page slide already explains the change; do not chain another reveal after arrival.
        // A third rapid destination may temporarily reserve an extra panel.
        // Once travel ends retain only the two newest parked row collections.
        foreach (var parked in ResultPages.Children.OfType<Panel>()
                     .Where(p => p != _activeResults && !p.IsVisible && p.Tag is DepartingResults)
                     .OrderByDescending(p => ((DepartingResults)p.Tag!).LastUsed).Skip(2))
            ClearResults(parked);
    }

    private static void DisposeRows(ObservableCollection<ModrinthProjectItemViewModel> rows)
    {
        foreach (var item in rows) item.Dispose();
    }

    private void ReleaseResults(Control page)
    {
        var panel = (Panel)page;
        var list = (ListBox)panel.Children[0];
        var skeleton = (CatalogSkeletonList)panel.Children[1];
        ZenithMotion.CancelControl(list);
        skeleton.IsVisible = false;
        skeleton.IsPulseSuppressed = false;
        // Keep a bounded pool of previously rendered pages, including their
        // realized rows and icons. Only an identical query can reuse a parked
        // page and its controls remain non-interactive until fresh rows bind.
        if (panel.Tag is DepartingResults previous && previous.Rows.Count > 0 &&
            previous.QueryKey != null && ReferenceEquals(list.ItemsSource, previous.Rows))
            previous.LastUsed = ++_retiredSequence;
        else
            ClearResults(panel);
    }

    private static void ClearResults(Panel panel)
    {
        var list = (ListBox)panel.Children[0];
        ZenithMotion.CancelControl(list);
        list.ItemsSource = null;
        ((CatalogSkeletonList)panel.Children[1]).IsVisible = false;
        if (panel.Tag is DepartingResults previous)
            DisposeRows(previous.Rows);
        panel.Tag = null;
    }

    private void SyncOverlays()
    {
        if (_boundBrowser == null) return;
        if (_boundBrowser.IsDetailsOpen) _boundBrowser.ReleaseDetailPage();
        if (_boundBrowser.IsDetailsOpen && DetailsHost.Children.Count == 0)
        {
            var view = new Border { DataContext = _boundBrowser, Child = new ProjectDetailsView() };
            PluginSurface.SetTarget(view, "catalog/project");
            DetailsHost.Children.Add(view);
        }
        if (_boundBrowser.CurrentAuthorProfileVm is { } author)
        {
            if (AuthorHost.Children.Count == 0)
                AuthorHost.Children.Add(new AuthorProfileView { DataContext = author });
            else
                AuthorHost.Children[0].DataContext = author;
            _pages.Show(AuthorHost);
        }
        else
        {
            _pages.Show(_boundBrowser.IsDetailsOpen ? DetailsHost : CatalogContentRoot);
        }
    }

    private static void ClearHost(Panel? host)
    {
        if (host == null || host.Children.Count == 0) return;
        foreach (var child in host.Children)
            child.DataContext = null;
        host.Children.Clear();
    }

    private void OnModpackButtonHover(object? sender, PointerEventArgs e)
    {
        if (sender is Button { DataContext: ModrinthProjectItemViewModel p })
            p.IsHovered = true;
    }

    private void OnModpackButtonHoverOut(object? sender, PointerEventArgs e)
    {
        if (sender is Button { DataContext: ModrinthProjectItemViewModel p })
            p.IsHovered = false;
    }

    private void OnModpackCardTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) != null)
        {
            e.Handled = true;
            return;
        }

        if (sender is Control { DataContext: ModrinthProjectItemViewModel p } && DataContext is MainWindowViewModel vm)
            vm.ModpacksBrowser.OpenProjectPageCommand.Execute(p);
    }

    private void OnModpackButtonTapped(object? sender, TappedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnWorldOptionClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: string world } && DataContext is MainWindowViewModel vm)
        {
            vm.ModpacksBrowser.SelectTargetWorldCommand.Execute(world);
            WorldDropdownBtn.Flyout?.Hide();
        }
    }

    private void OnModpacksScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_awaitingResultPresentation || sender != ActiveList || _activeResults.Tag is DepartingResults || e.Source is not ScrollViewer sv) return;
        if (DataContext is not MainWindowViewModel vm) return;
        if (sv.Extent.Height <= 0 || sv.Viewport.Height <= 0) return;
        if (sv.Extent.Height - sv.Offset.Y - sv.Viewport.Height < 450)
            _ = vm.ModpacksBrowser.LoadMoreAsync();
    }
}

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
    private bool _wasInitialLoading;

    public ModpacksView()
    {
        InitializeComponent();
        _pages = new SwipeTrack(CatalogPages, MotionCategory.PageAndCatalog, bind: false);
        _pages.Retired += page =>
        {
            if (page == DetailsHost) _boundBrowser?.ReleaseDetailPage();
            if (page == AuthorHost || (page == DetailsHost && _boundBrowser?.IsDetailsOpen != true))
                ClearHost((Panel)page);
        };
        _results = new SwipeTrack(ResultPages, MotionCategory.PageAndCatalog, bind: false);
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
            _wasInitialLoading = _boundBrowser.IsInitialLoading;
            ActiveList.ItemsSource = _boundBrowser.Results;
            Skeleton.IsVisible = _wasInitialLoading;
            _boundBrowser.PropertyChanging += BeforeSelectionChange;
            _boundBrowser.PropertyChanged += OnBrowserPropertyChanged;
            SyncOverlays();
        }
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        DetachBrowser();
        ZenithMotion.CancelControl(ActiveList);
        ClearHost(DetailsHost);
        ClearHost(AuthorHost);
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
                int dir = newIndex > _lastProjectTypeIndex ? 1 : -1;
                _lastProjectTypeIndex = newIndex;
                SwitchResults(dir);
            }
        }
        else if (e.PropertyName == nameof(ModpacksBrowserViewModel.IsInitialLoading) && _boundBrowser != null)
        {
            bool nowLoading = _boundBrowser.IsInitialLoading;
            Skeleton.IsVisible = nowLoading;
            if (_wasInitialLoading && !nowLoading)
            {
                ZenithMotion.AnimateOpacityReveal(_boundBrowser.Results.Count > 0 ? ActiveList : EmptyResults, durationMs: 180);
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
    }

    private void SwitchResults(int direction)
    {
        if (_boundBrowser == null) return;
        if (!IsEffectivelyVisible || !ZenithMotion.IsCategoryEnabled(MotionCategory.PageAndCatalog))
        {
            if (ActiveList.FindDescendantOfType<ScrollViewer>() is { } scroll) scroll.Offset = Vector.Zero;
            return;
        }

        // Keep the actual virtualized list and scroll offset alive while the next query loads.
        // Reuse hidden lists after outgoing cards have released their icons.
        var next = ResultPages.Children.OfType<Panel>().FirstOrDefault(p => !p.IsVisible && p != _activeResults);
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
        _activeResults.Tag = _boundBrowser.TakeOutgoingResults();
        _activeResults = next;
        ActiveList.ItemsSource = _boundBrowser.Results;
        if (ActiveList.FindDescendantOfType<ScrollViewer>() is { } viewer) viewer.Offset = Vector.Zero;
        Skeleton.IsVisible = true;
        _results.Show(next, direction);
    }

    private static void ReleaseResults(Control page)
    {
        var panel = (Panel)page;
        var list = (ListBox)panel.Children[0];
        ZenithMotion.CancelControl(list);
        list.ItemsSource = null;
        panel.Children[1].IsVisible = false;
        if (panel.Tag is ObservableCollection<ModrinthProjectItemViewModel> items)
            foreach (var item in items) item.Dispose();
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
        if (sender != ActiveList || e.Source is not ScrollViewer sv) return;
        if (DataContext is not MainWindowViewModel vm) return;
        if (sv.Extent.Height <= 0 || sv.Viewport.Height <= 0) return;
        if (sv.Extent.Height - sv.Offset.Y - sv.Viewport.Height < 450)
            _ = vm.ModpacksBrowser.LoadMoreAsync();
    }
}

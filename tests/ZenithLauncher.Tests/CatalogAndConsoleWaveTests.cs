using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Components;
using ZenithLauncher.ViewModels.Items;
using ZenithLauncher.Views.Pages;

namespace ZenithLauncher.Tests;

public class CatalogAndConsoleWaveTests
{
    private static CatalogHit Hit(string id, ContentSource source = ContentSource.Modrinth) =>
        new() { Source = source, ProjectId = id, Title = id, Slug = id };

    [AvaloniaFact]
    public async Task CatalogThumbnailShowsPendingMissingAndDecodedImageAndTintedSourceBadge()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        using var main = new MainWindowViewModel(new FakeLaunchService(), service, new FakeAccountService(), initializeDiscordRpc: false);
        var vm = main.ModpacksBrowser;
        CatalogFirstPageCache.Clear();
        vm.SearchService = new CatalogResponses();
        var project = new ModrinthProjectItemViewModel { ProjectId = "thumbnail", Title = "Preview", Source = ContentSource.CurseForge, IconUrl = "https://example.invalid/icon.png" };
        vm.Results.Add(project);
        var view = new ModpacksView { DataContext = main };
        var window = new Window { DataContext = main, Content = view, Width = 900, Height = 540 };
        try
        {
            ZenithLauncher.UI.Theming.ZenithTheme.Apply(new LauncherConfigData());
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var card = Assert.Single(view.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("catalogResult") && ReferenceEquals(b.DataContext, project));
            var missing = Assert.Single(card.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>(), p => p.Classes.Contains("catalogMissingThumbnail"));
            var loading = Assert.Single(card.GetVisualDescendants().OfType<PathIcon>(), p => p.Classes.Contains("catalogLoadingThumbnail"));
            var badge = Assert.Single(card.GetVisualDescendants().OfType<Border>(), b => Equals(ToolTip.GetTip(b), "CurseForge"));
            Assert.Equal(Avalonia.Media.Color.Parse("#14F16436"), Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(badge.Background).Color);
            Assert.Equal(Avalonia.Media.Color.Parse("#33F16436"), Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(badge.BorderBrush).Color);
            Assert.Same(LoaderIconService.CurseForgeCatalogMarker, Assert.Single(badge.GetVisualDescendants().OfType<Image>()).Source);
            Assert.True(missing.IsVisible);
            Assert.False(loading.IsVisible);
            var old = project.BeginIconLoad();
            var current = project.BeginIconLoad();
            project.CompleteIconLoad(old, null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(loading.IsVisible);
            Assert.False(missing.IsVisible);
            project.CompleteIconLoad(current, null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(missing.IsVisible);
            Assert.False(loading.IsVisible);
            var invalid = project.BeginIconLoad();
            project.CompleteIconLoad(invalid, [1, 2, 3]);
            for (int i = 0; i < 200 && project.IsIconLoading; i++) await Task.Delay(10);
            Assert.True(project.ShowMissingIcon);
            var valid = project.BeginIconLoad();
            project.CompleteIconLoad(valid, System.IO.File.ReadAllBytes(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Loaders", "forge.png")));
            for (int i = 0; i < 200 && project.IsIconLoading; i++) await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
            Assert.True(project.HasIcon);
            Assert.False(project.IsIconLoading);
            Assert.False(missing.IsVisible);
            Assert.False(loading.IsVisible);
        }
        finally { window.Close(); CatalogFirstPageCache.Clear(); }
    }

    [AvaloniaFact]
    public void CardsDoNotSubscribeToStaticLanguageEventAndBrowserDetaches()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        static Delegate[] Listeners() => (typeof(L10n).GetField("LanguageChanged",
            BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null) as Action)?.GetInvocationList() ?? [];
        using var vm = new ModpacksBrowserViewModel(service, new ModLoaderService());
        var count = Listeners().Length;
        for (int i = 0; i < 100; i++) vm.Results.Add(new ModrinthProjectItemViewModel());
        Assert.Equal(count, Listeners().Length);
        Assert.Contains(Listeners(), d => ReferenceEquals(d.Target, vm));
        vm.Dispose();
        Assert.DoesNotContain(Listeners(), d => ReferenceEquals(d.Target, vm));
        Assert.Empty(vm.Results);
    }

    private sealed class CatalogResponses : ICatalogSearchService
    {
        public CatalogPage? Modrinth { get; set; }
        public CatalogPage? CurseForge { get; set; }
        public Task<CatalogPage?> SearchAsync(CatalogQuery query, int offset, int limit, CancellationToken token) =>
            Task.FromResult(query.Source == ContentSource.Modrinth ? Modrinth : CurseForge);
    }

    [AvaloniaFact]
    public async Task IdenticalParkedPresentationCanStayMountedButChangedMetadataCannot()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        using var vm = new ModpacksBrowserViewModel(service, new ModLoaderService());
        CatalogFirstPageCache.Clear();
        try
        {
            var responses = new CatalogResponses { Modrinth = new CatalogPage([Hit("same")], 1, 1) };
            vm.SearchService = responses;
            await vm.Search();
            var key = vm.LoadedPresentationKey;
            var parked = vm.TakeOutgoingResults();
            await vm.ReloadAsync(bypassCache: true);
            Assert.True(vm.TryAdoptIdenticalPresentation(parked, key));
            Assert.Same(parked, vm.Results);

            parked = vm.TakeOutgoingResults();
            responses.Modrinth = new CatalogPage([Hit("changed")], 1, 1);
            await vm.ReloadAsync(bypassCache: true);
            Assert.False(vm.TryAdoptIdenticalPresentation(parked, key));
            Assert.Equal("changed", Assert.Single(vm.Results).ProjectId);
            foreach (var row in parked) row.Dispose();
        }
        finally { CatalogFirstPageCache.Clear(); }
    }

    [AvaloniaFact]
    public void CategoryBackBeforeSettling_ReusesVisibleCardsThenBindsLatestQuery()
    {
        using var systemMotion = new TestSystemMotionScope(allowed: true);
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        using var main = new MainWindowViewModel(new FakeLaunchService(), service, new FakeAccountService(), initializeDiscordRpc: false);
        var vm = main.ModpacksBrowser;
        CatalogFirstPageCache.Clear();
        var responses = new CatalogResponses { Modrinth = new CatalogPage([Hit("fresh")], 1, 1) };
        vm.SearchService = responses;
        vm.Results.Add(new ModrinthProjectItemViewModel { ProjectId = "on-screen", Title = "Already visible" });
        var shownRows = vm.Results;
        var view = new ModpacksView { DataContext = main };
        var window = new Window { DataContext = main, Content = view, Width = 820, Height = 540 };
        try
        {
            ZenithLauncher.UI.Animations.ZenithMotion.Configure(true, true, true, true, true, true, true);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var pages = view.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "ResultPages");
            var first = Assert.IsType<Panel>(Assert.Single(pages.Children));
            var list = Assert.IsType<ListBox>(first.Children[0]);
            void Click(string type)
            {
                var tab = view.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.Command == vm.SelectProjectTypeCommand && Equals(b.CommandParameter, type));
                tab.Command!.Execute(tab.CommandParameter);
            }
            Click("mod");
            Assert.False(first.IsHitTestVisible);
            Click("modpack");
            Assert.Equal(2, pages.Children.Count); // Reversing must not create or queue a third surface.
            Assert.True(first.IsVisible);
            Assert.False(first.IsHitTestVisible);
            Assert.Same(shownRows, list.ItemsSource);
            Assert.NotSame(vm.Results, shownRows); // Current request must not clear the moving cards.
            Assert.Equal("on-screen", Assert.Single(shownRows).ProjectId);

            // Redirect again while those same two surfaces are still traveling.
            Click("mod");
            Click("modpack");
            Assert.Equal(2, pages.Children.Count);
            ZenithLauncher.UI.Animations.ZenithMotion.SetEnabled(false);
            Assert.Same(first, Assert.Single(pages.Children, p => p.IsVisible));
            Assert.Same(vm.Results, list.ItemsSource);
            Assert.True(first.IsHitTestVisible);
            Assert.Equal("fresh", Assert.Single(vm.Results).ProjectId);
        }
        finally
        {
            window.Close();
            ZenithLauncher.UI.Animations.ZenithMotion.SetEnabled(true);
            CatalogFirstPageCache.Clear();
        }
    }

    [AvaloniaFact]
    public async Task CategoryTravel_ColdDefersMountAndWarmKeepsRealCardsUntilFreshResults()
    {
        using var systemMotion = new TestSystemMotionScope(allowed: true);
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        using var main = new MainWindowViewModel(new FakeLaunchService(), service, new FakeAccountService(), initializeDiscordRpc: false);
        var vm = main.ModpacksBrowser;
        CatalogFirstPageCache.Clear();
        vm.SearchService = new CatalogResponses { Modrinth = new CatalogPage([Hit("first-page")], 1, 1) };
        await vm.Search();
        var view = new ModpacksView { DataContext = main };
        var win = new Window { DataContext = main, Content = view, Width = 820, Height = 540 };
        try
        {
            ZenithLauncher.UI.Animations.ZenithMotion.Configure(true, true, true, true, true, true, true);
            win.Show();
            Dispatcher.UIThread.RunJobs();
            var pages = view.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "ResultPages");
            var first = Assert.IsType<Panel>(Assert.Single(pages.Children));
            var list = Assert.IsType<ListBox>(first.Children[0]);
            var previouslyReady = vm.Results;
            vm.SelectProjectType("mod");
            var next = Assert.IsType<Panel>(pages.Children.Single(p => p != first));
            var nextList = Assert.IsType<ListBox>(next.Children[0]);
            Assert.Null(nextList.ItemsSource);
            Assert.NotEmpty(vm.Results); // query finished, no costly mounting during travel
            Assert.True(next.Children[1].IsVisible);
            ZenithLauncher.UI.Animations.ZenithMotion.SetEnabled(false);
            Assert.Same(vm.Results, nextList.ItemsSource);
            Assert.Same(previouslyReady, list.ItemsSource);
            Assert.False(first.IsVisible);

            ZenithLauncher.UI.Animations.ZenithMotion.SetEnabled(true);
            vm.SelectProjectType("modpack");
            Assert.True(first.IsVisible);
            Assert.Same(previouslyReady, list.ItemsSource);
            Assert.False(first.IsHitTestVisible); // stale controls never actionable
            Assert.False(list.IsHitTestVisible);
            Assert.Equal(KeyboardNavigationMode.None, KeyboardNavigation.GetTabNavigation(list));
            Assert.False(first.Children[1].IsVisible);
            ZenithLauncher.UI.Animations.ZenithMotion.SetEnabled(false);
            Assert.Same(vm.Results, list.ItemsSource);
            Assert.True(first.IsHitTestVisible);
            Assert.True(list.IsHitTestVisible);
            Assert.NotEqual(KeyboardNavigationMode.None, KeyboardNavigation.GetTabNavigation(list));

            // Changing filters invalidates an otherwise matching parked category.
            ZenithLauncher.UI.Animations.ZenithMotion.SetEnabled(true);
            vm.SelectProjectType("mod");
            ZenithLauncher.UI.Animations.ZenithMotion.SetEnabled(false);
            vm.SearchQuery = "different query";
            ZenithLauncher.UI.Animations.ZenithMotion.SetEnabled(true);
            vm.SelectProjectType("modpack");
            var incoming = Assert.IsType<Panel>(pages.Children.Single(p => p.IsVisible && p != next));
            Assert.Null(Assert.IsType<ListBox>(incoming.Children[0]).ItemsSource);
            Assert.True(incoming.Children[1].IsVisible);
        }
        finally
        {
            win.Close();
            ZenithLauncher.UI.Animations.ZenithMotion.SetEnabled(true);
            CatalogFirstPageCache.Clear();
        }
    }

    [AvaloniaFact]
    public async Task EmptyModSearch_DistinguishesOfflineFromNoMatchesAndRetriesSameQuery()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        CatalogFirstPageCache.Clear();
        using var main = new MainWindowViewModel(new FakeLaunchService(), service, new FakeAccountService(), initializeDiscordRpc: false);
        var vm = main.ModpacksBrowser;
        var responses = new CatalogResponses();
        vm.SearchService = responses;
        vm.SelectedProjectType = "mod";
        vm.SelectedSource = ContentSource.All;
        vm.SearchQuery = "sodium";
        var view = new ModpacksView { DataContext = main };
        var window = new Window { DataContext = main, Content = view, Width = 820, Height = 540 };
        bool Visible(string text) => view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == text);
        try
        {
            await vm.Search();
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.IsEmpty);
            Assert.True(Visible(L10n.T("mp_status_unreachable")));
            Assert.False(Visible(L10n.T("mp_empty")));
            Assert.Empty(vm.StatusText);
            var retry = view.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Command == vm.SearchCommand);
            Assert.True(retry.Focus(Avalonia.Input.NavigationMethod.Tab));
            responses.Modrinth = responses.CurseForge = new CatalogPage([], 0, 0);
            await vm.SearchCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("sodium", vm.SearchQuery);
            Assert.True(vm.IsModsTab);
            Assert.True(vm.IsEmpty);
            Assert.True(Visible(L10n.T("mp_empty")));
            Assert.True(Visible(L10n.T("mp_status_none")));
            Assert.False(retry.IsEffectivelyVisible);
            Assert.Empty(vm.SearchError);
            Assert.Empty(vm.StatusText);

            responses.Modrinth = new CatalogPage([Hit("sodium")], 1, 1);
            responses.CurseForge = null;
            await vm.ReloadAsync(bypassCache: true);
            Dispatcher.UIThread.RunJobs();
            Assert.False(vm.IsEmpty);
            Assert.True(Visible(L10n.T("mp_status_unreachable")));
            Assert.False(Visible(L10n.T("mp_empty")));
            Assert.Equal("sodium", Assert.Single(vm.Results).ProjectId);
        }
        finally
        {
            window.Close();
            CatalogFirstPageCache.Clear();
        }
    }

    [AvaloniaFact]
    public async Task BothCursors_SurviveFilteredHitsDuplicatePagesAndCache()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        CatalogFirstPageCache.Clear();
        var calls = new List<(ContentSource, int)>();
        const ContentSource mr = ContentSource.Modrinth, cf = ContentSource.CurseForge;
        using var vm = new ModpacksBrowserViewModel(service, new ModLoaderService())
        {
            SelectedSource = ContentSource.All,
            PageReader = (source, start, _) =>
            {
                calls.Add((source, start));
                CatalogPage page = (source, start) switch
                {
                    (mr, 0) => new(Enumerable.Range(0, 16).Select(i => Hit($"m{i}")).ToArray(), 20, 23),
                    (cf, 0) => new([Hit("m1", cf), Hit("unique", cf)], 2, 3),
                    (mr, 20) => new([Hit("m1")], 1, 23),
                    (cf, 2) => new([Hit("unique", cf)], 1, 3),
                    (mr, 21) => new([Hit("last")], 2, 23),
                    _ => throw new InvalidOperationException()
                };
                return Task.FromResult<CatalogPage?>(page);
            }
        };
        try
        {
            await vm.ReloadAsync(bypassCache: true);
            Assert.Equal(17, vm.Results.Count);
            await vm.ReloadAsync();
            Assert.Equal(17, vm.Results.Count);
            Assert.Equal(2, calls.Count);
            await vm.LoadMoreAsync();
            Assert.Equal(new[] { (mr, 0), (cf, 0), (mr, 20), (cf, 2), (mr, 21) }, calls);
            Assert.Equal(18, vm.Results.Count);
            Assert.Equal("last", vm.Results.Last().ProjectId);
            Assert.False(vm.HasMore);
        }
        finally { CatalogFirstPageCache.Clear(); }
    }

    [AvaloniaFact]
    public async Task ReloadReleasesOldLoadMoreWithoutResettingNewRequest()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var old = new TaskCompletionSource<CatalogPage?>();
        var current = new TaskCompletionSource<CatalogPage?>();
        var turn = 0;
        using var vm = new ModpacksBrowserViewModel(service, new ModLoaderService())
        {
            PageReader = (_, offset, _) => offset == 0
                ? Task.FromResult<CatalogPage?>(new([Hit("first")], 1, 2))
                : ++turn == 1 ? old.Task : current.Task
        };
        await vm.ReloadAsync(bypassCache: true);
        var a = vm.LoadMoreAsync();
        Assert.True(vm.IsLoadingMore);
        await vm.ReloadAsync(bypassCache: true);
        Assert.False(vm.IsLoadingMore);
        var b = vm.LoadMoreAsync();
        old.SetResult(new([Hit("obsolete")], 1, 2));
        await a;
        Assert.True(vm.IsLoadingMore);
        current.SetResult(new([Hit("current")], 1, 2));
        await b;
        Assert.False(vm.IsLoadingMore);
        Assert.Equal(new[] { "first", "current" }, vm.Results.Select(x => x.ProjectId));
        CatalogFirstPageCache.Clear();
    }

    [AvaloniaFact]
    public async Task CancellationReleasesFlagEvenIfProviderDoesNotObserveToken()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        using var cancel = new CancellationTokenSource();
        var blocked = new TaskCompletionSource<CatalogPage?>();
        using var vm = new ModpacksBrowserViewModel(service, new ModLoaderService())
        {
            PageReader = (_, offset, _) => offset == 0
                ? Task.FromResult<CatalogPage?>(new([Hit("first")], 1, 2)) : blocked.Task
        };
        try
        {
            await vm.ReloadAsync(cancel.Token, bypassCache: true);
            var work = vm.LoadMoreAsync();
            Assert.True(vm.IsLoadingMore);
            cancel.Cancel();
            await work.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            Assert.False(vm.IsLoadingMore);
            Assert.Single(vm.Results);
        }
        finally
        {
            blocked.TrySetResult(null);
            CatalogFirstPageCache.Clear();
        }
    }

    [AvaloniaFact]
    public void Console_BoundedFifoDrainsOneBatchAndWraps()
    {
        var vm = new ConsoleViewModel();
        const int cap = ConsoleViewModel.MaxConsoleLines;
        for (int i = 0; i < cap + 50; i++) vm.AppendLog($"line {i}");
        Assert.Equal(cap, vm.PendingCount);
        vm.FlushConsolePending();
        Assert.Equal(ConsoleViewModel.BatchSize, vm.ConsoleLogLines.Count);
        Assert.Equal("line 50", vm.ConsoleLogLines[0].Text);
        for (int i = 0; i < cap; i += ConsoleViewModel.BatchSize) vm.FlushConsolePending();
        vm.AppendLog("tail");
        vm.FlushConsolePending();
        Assert.Equal(cap, vm.ConsoleLogLines.Count);
        Assert.Equal("line 51", vm.ConsoleLogLines[0].Text);
        Assert.Equal("tail", vm.ConsoleLogLines[^1].Text);
        vm.AppendLog("pending");
        vm.ClearLogs();
        vm.FlushConsolePending();
        Assert.Empty(vm.ConsoleLogLines);
    }
}

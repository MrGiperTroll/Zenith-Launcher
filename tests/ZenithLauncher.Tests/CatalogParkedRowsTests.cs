using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views.Pages;

namespace ZenithLauncher.Tests;

public class CatalogParkedRowsTests
{
    private sealed class Pages : ICatalogSearchService
    {
        public Task<CatalogPage?> SearchAsync(CatalogQuery query, int offset, int limit, CancellationToken token)
        {
            var hits = Enumerable.Range(offset, limit).Select(n => new CatalogHit
            {
                Source = query.Source, ProjectId = $"{query.ProjectType}-{n}", Title = $"Project {n}",
                ProjectType = query.ProjectType
            }).ToArray();
            return Task.FromResult<CatalogPage?>(new CatalogPage(hits, limit, 2 * limit));
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParkOnlyAnActualFirstPageAndReleaseDeepRowsAfterTravel(bool loadSecondPage)
    {
        using var systemMotion = new TestSystemMotionScope(allowed: true);
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        using var main = new MainWindowViewModel(new FakeLaunchService(), instances,
            new FakeAccountService(), initializeDiscordRpc: false);
        var browser = main.ModpacksBrowser;
        CatalogFirstPageCache.Clear();
        browser.SearchService = new Pages();
        await browser.Search();
        var firstPageSize = browser.Results.Count;
        Assert.True(firstPageSize > 0);
        if (loadSecondPage) await browser.LoadMoreAsync();
        var rows = browser.Results;
        Assert.Equal(firstPageSize * (loadSecondPage ? 2 : 1), rows.Count);
        var row = rows[^1];
        using var icon = new RenderTargetBitmap(new PixelSize(72, 72));
        row.Icon = icon;
        var view = new ModpacksView { DataContext = main };
        var window = new Window { DataContext = main, Content = view, Width = 820, Height = 540 };
        try
        {
            ZenithMotion.Configure(true, true, true, true, true, true, true);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var pages = view.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "ResultPages");
            var outgoing = Assert.IsType<Panel>(Assert.Single(pages.Children));
            var list = Assert.IsType<ListBox>(outgoing.Children[0]);
            browser.SelectProjectType("mod");
            Assert.Same(rows, list.ItemsSource);
            Assert.Same(icon, row.Icon);
            Assert.NotSame(rows, browser.Results);
            ZenithMotion.SetEnabled(false); // Finish the real transition deterministically.
            Assert.False(outgoing.IsVisible);
            Assert.NotEmpty(browser.Results);
            if (loadSecondPage)
            {
                Assert.Null(list.ItemsSource);
                Assert.Null(outgoing.Tag);
                Assert.Null(row.Icon);
            }
            else
            {
                Assert.Same(rows, list.ItemsSource);
                Assert.Same(icon, row.Icon);
            }
        }
        finally
        {
            window.Close();
            ZenithMotion.SetEnabled(true);
            CatalogFirstPageCache.Clear();
        }
    }
}

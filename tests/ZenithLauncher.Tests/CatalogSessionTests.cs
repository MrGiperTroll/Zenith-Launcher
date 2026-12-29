using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Tests;

public sealed class CatalogSessionTests
{
    private static CatalogQuery Query(ContentSource source) =>
        new(source, "mod", "Relevance", "session-test", "", [], "", [], "");

    [Fact]
    public async Task EmptyFilteredBatchBudgetLeavesCursorAvailableForExplicitLoadMore()
    {
        var calls = new List<int>();
        var session = new CatalogSearchSession(Query(ContentSource.CurseForge), null, (_, offset, _) =>
        {
            calls.Add(offset);
            return Task.FromResult<CatalogPage?>(new CatalogPage(
                offset < 80 ? [] : [new CatalogHit { Source = ContentSource.CurseForge, ProjectId = "match" }], 20, 100));
        });
        var first = await session.NextAsync([], false, TestContext.Current.CancellationToken);
        Assert.Empty(first.Hits);
        Assert.Equal(new[] { 0, 20, 40, 60 }, calls);
        Assert.True(session.HasMore);
        var more = await session.NextAsync([], false, TestContext.Current.CancellationToken);
        Assert.Equal("match", Assert.Single(more.Hits).ProjectId);
        Assert.False(session.HasMore);
    }
    [Fact]
    public async Task RetryOnlyReadsTheFailedSourceWithoutAdvancingItsCursor()
    {
        var calls = new List<(ContentSource, int)>();
        var session = new CatalogSearchSession(Query(ContentSource.All), null, (source, offset, _) =>
        {
            calls.Add((source, offset));
            if (source == ContentSource.CurseForge && calls.Count == 2)
                return Task.FromResult<CatalogPage?>(null);
            var hit = new CatalogHit { Source = source, ProjectId = "same-id", Title = source.ToString() };
            return Task.FromResult<CatalogPage?>(new CatalogPage([hit], 1, 1));
        });
        var first = await session.NextAsync([], false, CancellationToken.None);
        Assert.True(first.Failed);
        Assert.Equal(ContentSource.Modrinth, Assert.Single(first.Hits).Source);
        var retry = await session.NextAsync(first.Hits, false, CancellationToken.None);
        Assert.False(retry.Failed);
        Assert.Equal(ContentSource.CurseForge, Assert.Single(retry.Hits).Source);
        Assert.False(session.HasMore);
        Assert.Equal(new[] { (ContentSource.Modrinth, 0), (ContentSource.CurseForge, 0), (ContentSource.CurseForge, 0) }, calls);
    }

    [Fact]
    public async Task CancellationDuringReadDoesNotConsumeRawPage()
    {
        using var cts = new CancellationTokenSource();
        var session = new CatalogSearchSession(Query(ContentSource.Modrinth), null, (_, offset, _) =>
        {
            Assert.Equal(0, offset);
            cts.Cancel();
            return Task.FromResult<CatalogPage?>(new CatalogPage([], 20, 20));
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.NextAsync([], false, cts.Token));
        Assert.True(session.HasMore);
        await session.NextAsync([], false, CancellationToken.None);
        Assert.False(session.HasMore);
    }

    [Fact]
    public async Task DatapackRequiresWorldBeforeStartingProviderResolution()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var messages = new List<string>();
        var started = false;
        var operation = new CatalogInstallCoordinator(instances, () => throw new InvalidOperationException(),
            () => "", () => "mod", messages.Add, () => started = true, _ => Assert.Fail("Unexpected installation"));
        var project = new CatalogHit { ProjectType = "datapack", Source = ContentSource.CurseForge };
        await operation.InstallToTargetAsync(project, new InstanceModel(), "", "", null, CancellationToken.None);
        Assert.False(started);
        Assert.Equal(L10n.T("cb_select_world_first"), Assert.Single(messages));
    }

    [Fact]
    public async Task SourceExceptionOrTimeoutStillReturnsOtherSourceAndResetsLoading()
    {
        var session = new CatalogSearchSession(Query(ContentSource.All), null, (source, _, token) =>
        {
            if (source == ContentSource.Modrinth)
                throw new System.Net.Http.HttpRequestException("Modrinth 503");
            return Task.FromResult<CatalogPage?>(new CatalogPage(
                [new CatalogHit { Source = ContentSource.CurseForge, ProjectId = "cf-1", Title = "CF Mod" }], 1, 1));
        });

        var page = await session.NextAsync([], false, CancellationToken.None);
        Assert.True(page.Failed);
        Assert.Equal("cf-1", Assert.Single(page.Hits).ProjectId);
        Assert.True(session.HasMore); // Modrinth cursor preserved for retry

        var hangingSession = new CatalogSearchSession(Query(ContentSource.All), null, async (source, _, token) =>
        {
            if (source == ContentSource.Modrinth)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return null;
            }
            return new CatalogPage(
                [new CatalogHit { Source = ContentSource.CurseForge, ProjectId = "cf-2", Title = "CF Fast" }], 1, 1);
        }, sourceTimeout: TimeSpan.FromMilliseconds(120));

        var fastPage = await hangingSession.NextAsync([], false, CancellationToken.None);
        Assert.True(fastPage.Failed);
        Assert.Equal("cf-2", Assert.Single(fastPage.Hits).ProjectId);

        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        CatalogFirstPageCache.Clear();
        try
        {
            using var vm = new ViewModels.ModpacksBrowserViewModel(instances, new ModLoaderService())
            {
                PageReader = (source, _, _) =>
                {
                    if (source == ContentSource.Modrinth)
                        throw new System.Net.Http.HttpRequestException("Modrinth unreachable");
                    return Task.FromResult<CatalogPage?>(new CatalogPage(
                        [new CatalogHit { Source = ContentSource.CurseForge, ProjectId = "cf-3", Title = "CF Visible" }], 1, 1));
                }
            };
            vm.SelectedSource = ContentSource.All;
            vm.SelectedProjectType = "modpack";

            await vm.ReloadAsync(TestContext.Current.CancellationToken, bypassCache: true);

            Assert.False(vm.IsBusy);
            Assert.False(vm.IsInitialLoading);
            Assert.Equal("cf-3", Assert.Single(vm.Results).ProjectId);
            Assert.Equal(L10n.T("mp_status_unreachable"), vm.SearchError);
        }
        finally
        {
            CatalogFirstPageCache.Clear();
        }
    }

    [Fact]
    public async Task ProgressiveSearchEmitsFastSourceBeforeSlowSourceCompletes()
    {
        var releaseSlow = new TaskCompletionSource<CatalogPage?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var partials = new List<CatalogHit>();
        var sawFastBeforeSlow = false;

        var session = new CatalogSearchSession(Query(ContentSource.All), null, (source, _, _) =>
        {
            if (source == ContentSource.Modrinth)
            {
                return Task.FromResult<CatalogPage?>(new CatalogPage(
                    [new CatalogHit { Source = ContentSource.Modrinth, ProjectId = "mr-fast", Title = "Fast Pack" }], 1, 1));
            }
            return releaseSlow.Task;
        });

        var nextTask = session.NextAsync([], false, CancellationToken.None, hits =>
        {
            partials.AddRange(hits);
            if (!releaseSlow.Task.IsCompleted && partials.Count == 1 && partials[0].ProjectId == "mr-fast")
            {
                sawFastBeforeSlow = true;
                releaseSlow.SetResult(new CatalogPage(
                [
                    new CatalogHit { Source = ContentSource.CurseForge, ProjectId = "cf-dup", Title = "Fast Pack" },
                    new CatalogHit { Source = ContentSource.CurseForge, ProjectId = "cf-slow", Title = "Slow Pack" }
                ], 2, 2));
            }
        });

        var (remaining, failed) = await nextTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(sawFastBeforeSlow);
        Assert.False(failed);
        Assert.Empty(remaining);
        Assert.Equal(["mr-fast", "cf-slow"], partials.ConvertAll(h => h.ProjectId));
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Tests;

public class AuthorProfileLifetimeTests
{
    [AvaloniaFact]
    public async Task SupersededAuthorDoesNotClearLoadingOrPublishCards()
    {
        var oldResponse = new TaskCompletionSource<List<CatalogHit>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var nextResponse = new TaskCompletionSource<List<CatalogHit>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var vm = new AuthorProfileViewModel(
            (name, _) => Task.FromResult<ModrinthAuthorData?>(new() { Username = name }),
            (name, _) => name == "old" ? oldResponse.Task : nextResponse.Task,
            _ => Task.FromResult<byte[]?>(null));

        var old = vm.LoadAuthorAsync("old");
        var next = vm.LoadAuthorAsync("next");
        oldResponse.SetResult([new CatalogHit { ProjectId = "stale" }]);
        await old;
        Assert.True(vm.IsLoading);
        Assert.Empty(vm.AllProjects);
        nextResponse.SetResult([new CatalogHit { ProjectId = "current", Title = "Correct", Downloads = 42 }]);
        await next;
        Assert.False(vm.IsLoading);
        Assert.Equal("next", vm.Username);
        Assert.Equal("current", Assert.Single(vm.AllProjects).ProjectId);
        Assert.Equal("Correct", Assert.Single(vm.FilteredProjects).Title);
    }

    [AvaloniaFact]
    public async Task ClosedAuthorDoesNotMaterializePendingNetworkResponse()
    {
        var profile = new TaskCompletionSource<ModrinthAuthorData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queriedProjects = false;
        using var vm = new AuthorProfileViewModel(
            (_, _) => profile.Task,
            (_, _) => { queriedProjects = true; return Task.FromResult(new List<CatalogHit>()); },
            _ => throw new InvalidOperationException("Disposed author must not request icons."));
        var load = vm.LoadAuthorAsync("closed");
        vm.Dispose();
        profile.SetResult(new ModrinthAuthorData { Username = "closed" });
        await load;
        Assert.Null(vm.Profile);
        Assert.Empty(vm.AllProjects);
        Assert.False(queriedProjects);
    }

    [AvaloniaFact]
    public async Task ImagesAreBoundedAndClosingStopsQueuedRequests()
    {
        var firstBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingImages = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        using var vm = new AuthorProfileViewModel(
            (name, _) => Task.FromResult<ModrinthAuthorData?>(new() { Username = name }),
            (_, _) => Task.FromResult(Enumerable.Range(0, 20).Select(i =>
                new CatalogHit { ProjectId = i.ToString(), IconUrl = $"https://example.invalid/{i}" }).ToList()),
            _ =>
            {
                if (Interlocked.Increment(ref started) == 4) firstBatch.TrySetResult();
                return pendingImages.Task;
            });
        await vm.LoadAuthorAsync("author");
        await firstBatch.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(4, Volatile.Read(ref started));
        vm.Dispose();
        pendingImages.SetResult(null);
        Assert.Empty(vm.AllProjects);
        Assert.Null(vm.Profile);
    }
}

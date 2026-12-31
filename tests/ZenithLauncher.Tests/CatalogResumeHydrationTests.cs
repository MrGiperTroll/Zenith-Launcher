using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.Tests;

public class CatalogResumeHydrationTests
{
    [AvaloniaFact]
    public async Task BlockedResumeProbeDoesNotBlockDispatcherOrUpdateOldPage()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var token = TestContext.Current.CancellationToken;
        var staleSeen = false;
        using var browser = new ModpacksBrowserViewModel(instances, new ModLoaderService())
        {
            ReadPackResumes = (hits, stale) =>
            {
                Assert.False(Dispatcher.UIThread.CheckAccess());
                if (hits[0].ProjectId == "old")
                {
                    entered.TrySetResult();
                    Assert.True(release.Wait(TimeSpan.FromSeconds(8), token));
                    staleSeen = stale();
                }
                return new Dictionary<int, PackTransfer> { [0] = Pending(hits[0], scope.Dir) };
            }
        };
        using var oldCard = Card("old");
        using var newCard = Card("new");
        browser.Results.Add(oldCard);
        var oldRead = browser.UpdateInstalledFlagsAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(8), token);
            browser.ReleasePage();
            browser.Results.Add(newCard);
            await browser.UpdateInstalledFlagsAsync();
            Assert.Equal("new", newCard.InterruptedPack?.Project.ProjectId);
            Assert.Null(oldCard.InterruptedPack);
        }
        finally { release.Set(); }
        await oldRead;
        Assert.True(staleSeen);
        Assert.Null(oldCard.InterruptedPack);
        Assert.Equal("new", newCard.InterruptedPack?.Project.ProjectId);
    }

    [AvaloniaFact]
    public async Task FreshSaveAndDeleteAreObservedWithoutCachingMissesOrOldTransfers()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        using var browser = new ModpacksBrowserViewModel(instances, new ModLoaderService());
        using var card = Card("pack");
        browser.Results.Add(card);
        var hit = CatalogFirstPageCache.Snapshot(card);
        var directory = Directory.CreateDirectory(Path.Combine(scope.Dir, "cache", "pack-downloads", Guid.NewGuid().ToString("N")));
        var transfer = Pending(hit, directory.FullName);
        await browser.UpdateInstalledFlagsAsync();
        Assert.Null(card.InterruptedPack);
        PackResumeStore.Save(transfer);
        await browser.UpdateInstalledFlagsAsync();
        Assert.Equal(directory.FullName, card.InterruptedPack?.Directory);
        PackResumeStore.Complete(transfer);
        await browser.UpdateInstalledFlagsAsync();
        Assert.Null(card.InterruptedPack);
    }

    private static ModrinthProjectItemViewModel Card(string id) =>
        new() { ProjectId = id, Title = id, ProjectType = "modpack", Source = ContentSource.Modrinth };

    private static PackTransfer Pending(CatalogHit hit, string dir) =>
        new(hit, "https://example.invalid/file.mrpack", "file.mrpack", "1.0", null, null, null, dir, "1.21");
}

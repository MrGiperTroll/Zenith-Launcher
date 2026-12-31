using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Tests;

public class CatalogVersionOptionsSchedulingTests
{
    [AvaloniaFact]
    public async Task SynchronousProviderWorkRunsOffUiAndResultsReturnUnchanged()
    {
        Assert.True(Dispatcher.UIThread.CheckAccess());
        var versions = new List<string> { "1.21.1", "1.20.1", "1.8.9" };
        bool ranOnUi = true;
        var result = await CatalogVersionOptions.RunOnWorkerAsync(() =>
        {
            ranOnUi = Dispatcher.UIThread.CheckAccess();
            return Task.FromResult((versions, true));
        });

        Assert.False(ranOnUi);
        Assert.True(Dispatcher.UIThread.CheckAccess());
        Assert.Same(versions, result.Versions);
        Assert.True(result.FromCatalog);
    }

    [Fact]
    public async Task CanceledProviderTaskPropagatesThroughWorkerBoundary()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CatalogVersionOptions.RunOnWorkerAsync(() =>
                Task.FromCanceled<(List<string> Versions, bool FromCatalog)>(cancellation.Token)));
    }
}
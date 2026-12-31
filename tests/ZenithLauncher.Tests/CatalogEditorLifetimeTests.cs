using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels.Items;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Tests;

public class CatalogEditorLifetimeTests
{
    [AvaloniaFact]
    public async Task CatalogAndHistoryDoNotKeepEditorAndRefreshOnlyTheLiveMatchingProfile()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var a = Assert.IsType<InstanceModel>(await instances.CreateInstanceAsync("Editor A", "1.21", "Fabric"));
        var b = Assert.IsType<InstanceModel>(await instances.CreateInstanceAsync("Editor B", "1.21", "Fabric"));
        using var main = new MainWindowViewModel(new FakeLaunchService(), instances,
            new FakeAccountService(), initializeDiscordRpc: false);
        main.Navigation.AutoReloadCatalog = false;
        var (retired, notifyA) = OpenCatalogFromEditor(main, a);
        for (var i = 0; i < 8 && retired.IsAlive; ++i)
        {
            Dispatcher.UIThread.RunJobs();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Assert.False(retired.IsAlive);
        Assert.Null(main.ModpacksBrowser.CaptureTargetRefresh(b));

        main.Navigation.GoBack();
        Dispatcher.UIThread.RunJobs();
        var activeA = Assert.IsType<EditInstanceViewModel>(main.CurrentEditInstanceVm);
        Assert.Same(a, activeA.Instance);
        Directory.CreateDirectory(Path.Combine(a.Path, "saves", "added-after-return", "datapacks"));
        notifyA();
        Assert.Contains("added-after-return", activeA.AvailableWorlds);

        main.NavigateToEditInstance(b);
        Dispatcher.UIThread.RunJobs();
        var activeB = Assert.IsType<EditInstanceViewModel>(main.CurrentEditInstanceVm);
        Assert.Same(b, activeB.Instance);
        Directory.CreateDirectory(Path.Combine(b.Path, "saves", "not-from-A", "datapacks"));
        notifyA();
        Assert.DoesNotContain("not-from-A", activeB.AvailableWorlds);
    }

    private sealed class GateDownload : ICatalogDownloadService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<bool> DownloadAsync(IReadOnlyList<string> urls, string destination, string fileName,
            string? sha256, Action<string> status, CancellationToken token, int maxRounds = 2)
        {
            Started.TrySetResult();
            await Resume.Task.WaitAsync(token);
            await File.WriteAllTextAsync(destination, "fixture", token);
            return true;
        }
    }

    [AvaloniaFact]
    public async Task TargetInstallWhichFinishesAfterContextSwitchNotifiesOriginalDestination()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        using var browser = new ModpacksBrowserViewModel(service, new ModLoaderService());
        var a = Assert.IsType<InstanceModel>(await service.CreateInstanceAsync("Install A", "1.21", "Fabric"));
        var b = Assert.IsType<InstanceModel>(await service.CreateInstanceAsync("Install B", "1.21", "Fabric"));
        var gate = new GateDownload();
        browser.DownloadService = gate;
        var completed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        browser.EnterInstanceContext(a, "resourcepack", onInstanceContentChanged: () => completed.TrySetResult("A"), reload: false);

        // Existing details page with a selected version; don't request remote project metadata.
        using var card = new ModrinthProjectItemViewModel { ProjectId = "rp", Title = "Pack", ProjectType = "resourcepack" };
        var loadingFlag = typeof(ModpacksBrowserViewModel)
            .GetField("_isLoadingByProjectId", BindingFlags.Instance | BindingFlags.NonPublic)!;
        loadingFlag.SetValue(browser, true);
        try { browser.SelectedProject = card; }
        finally { loadingFlag.SetValue(browser, false); }
        browser.InstallSelectedVersionCommand.Execute(new ModrinthProjectVersion
        {
            Id = "v1", VersionNumber = "1",
            Files = [new ModrinthVersionFile { Filename = "one.zip", Url = "https://example.invalid/one.zip", IsPrimary = true }]
        });
        var token = TestContext.Current.CancellationToken;
        try
        {
            await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            browser.EnterInstanceContext(b, "resourcepack", onInstanceContentChanged: () => completed.TrySetResult("B"), reload: false);
        }
        finally { gate.Resume.TrySetResult(); }
        Assert.Equal("A", await completed.Task.WaitAsync(TimeSpan.FromSeconds(5), token));
        Assert.True(File.Exists(Path.Combine(a.Path, "resourcepacks", "one.zip")));
        Assert.False(File.Exists(Path.Combine(b.Path, "resourcepacks", "one.zip")));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Old, Action Notify) OpenCatalogFromEditor(MainWindowViewModel main, InstanceModel instance)
    {
        main.NavigateToEditInstance(instance);
        Dispatcher.UIThread.RunJobs();
        var editor = Assert.IsType<EditInstanceViewModel>(main.CurrentEditInstanceVm);
        editor.OpenContentBrowserCommand.Execute("Mods");
        Dispatcher.UIThread.RunJobs();
        Assert.True(editor.IsDisposed);
        return (new WeakReference(editor), Assert.IsType<Action>(main.ModpacksBrowser.CaptureTargetRefresh(instance)));
    }
}

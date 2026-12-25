using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Instances;

namespace ZenithLauncher.Tests;

public class InstallStagingTests
{
    [Fact]
    public async Task ImportRejectsRequiredFileWithoutUrlsAndDoesNotPublish()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var pack = Directory.CreateDirectory(Path.Combine(scope.Dir, "pack")).FullName;
        File.WriteAllText(Path.Combine(pack, "modrinth.index.json"), """
            {"name":"test","dependencies":{"minecraft":"1.20.1"},"files":[{"path":"mods/a.jar","downloads":[]}]}
            """);
        var result = await InstanceImportService.ImportAsync(service, pack, TestContext.Current.CancellationToken);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(0, result.Imported);
        Assert.Empty(service.GetInstances());
        Assert.Empty(Directory.GetDirectories(scope.Dir, ".install-*"));
        using var reopened = new InstanceService();
        Assert.Empty(reopened.GetInstances());
    }

    [Fact]
    public async Task MissingCurseForgeDescriptionIsNotCountedAsSuccess()
    {
        var prevManual = PackInstallPrompts.ResolveManualDownloadsAsync;
        PackInstallPrompts.ResolveManualDownloadsAsync = null;
        try
        {
            using var scope = new TempAppDataScope();
            using var doc = JsonDocument.Parse("""{"files":[{"fileID":10},{"fileID":11,"required":true},{"fileID":12,"required":false}]}""");
            await Assert.ThrowsAsync<InvalidDataException>(() => RequiredPackFiles.CurseForgeAsync(doc.RootElement, scope.Dir, null,
                TestContext.Current.CancellationToken, resolve: (ids, _, _) =>
                {
                    Assert.Equal(new long[] { 10, 11 }, ids);
                    return Task.FromResult<System.Collections.Generic.List<CurseForgeFileInfo>>([new(10, "a.jar", "https://example.test/file")]);
                }));
        }
        finally
        {
            PackInstallPrompts.ResolveManualDownloadsAsync = prevManual;
        }
    }

    [Fact]
    public async Task ImportCancellationIsNotAWarning()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => InstanceImportService.ImportAsync(service, scope.Dir, cts.Token));
        Assert.Empty(service.GetInstances());
    }

    [Fact]
    public void CloneRejectsSharedOrNestedFolder()
    {
        using var scope = new TempAppDataScope();
        Assert.Throws<IOException>(() => InstanceVersionMigrationService.CopyInstanceContent(scope.Dir, Path.Combine(scope.Dir, "."), TestContext.Current.CancellationToken));
        Assert.Throws<IOException>(() => InstanceVersionMigrationService.CopyInstanceContent(scope.Dir, Path.Combine(scope.Dir, "child"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CancelBeforeSwapRetainsOriginalVersionAndMods()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var instance = (await service.CreateInstanceAsync("before", "1.20.1", "Fabric", "v1"))!;
        var mods = Directory.CreateDirectory(Path.Combine(instance.Path, "mods")).FullName;
        var jar = Path.Combine(mods, "a.jar");
        File.WriteAllText(jar, "old");
        var migration = new InstanceVersionMigrationService(service, new ContentUpdateService(new ContentIntegrityTests.Handler(_ => new(HttpStatusCode.InternalServerError))));
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => migration.ApplyAsync(
            new(instance, "1.21.4", "Vanilla", "", false, false, false), () => cts.Cancel(), cancellationToken: cts.Token));
        Assert.Equal("1.20.1", instance.Version);
        Assert.Equal("old", File.ReadAllText(jar));
        Assert.Empty(Directory.GetDirectories(scope.Dir, ".install-*"));
        using var reopened = new InstanceService();
        Assert.Equal("1.20.1", Assert.Single(reopened.GetInstances()).Version);
    }

    [Fact]
    public async Task FailedMigrationQueryLeavesLiveFilesAndMetadataAlone()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var instance = (await service.CreateInstanceAsync("test", "1.20.1", "Fabric", "v1"))!;
        var mods = Directory.CreateDirectory(Path.Combine(instance.Path, "mods")).FullName;
        var jar = Path.Combine(mods, "a.jar");
        File.WriteAllText(jar, "old");
        var migration = new InstanceVersionMigrationService(service, new ContentUpdateService(new ContentIntegrityTests.Handler(_ => new(HttpStatusCode.InternalServerError))));
        await Assert.ThrowsAsync<HttpRequestException>(() => migration.ApplyAsync(
            new(instance, "1.21.4", "Forge", "changed", true, false, false), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("Fabric", instance.LoaderType);
        Assert.Equal("old", File.ReadAllText(jar));
        Assert.Empty(Directory.GetDirectories(scope.Dir, ".install-*"));
        using var reopened = new InstanceService();
        Assert.Equal("1.20.1", Assert.Single(reopened.GetInstances()).Version);
    }

    [Fact]
    public void FailedIndexCommitDoesNotPublishOrNotify()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        bool notified = false;
        service.InstanceCreated += _ => notified = true;
        using var locked = File.Open(Path.Combine(scope.Dir, "instances.json"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        using (var stage = new ProfileStage("new", "1.20.1", "Fabric", ""))
        {
            var error = Record.Exception(() => stage.Publish(service, TestContext.Current.CancellationToken));
            Assert.True(error is IOException or UnauthorizedAccessException);
        }
        Assert.False(notified);
        Assert.Empty(service.GetInstances());
        Assert.False(Directory.Exists(Path.Combine(scope.Dir, "instances", "new")));
        Assert.Empty(Directory.GetDirectories(scope.Dir, ".install-*"));
    }
}

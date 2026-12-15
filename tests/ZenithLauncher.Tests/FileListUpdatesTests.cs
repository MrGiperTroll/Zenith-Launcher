using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views;

namespace ZenithLauncher.Tests;

public class FileListUpdatesTests
{
    private sealed class MockHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public MockHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _responder(request, cancellationToken);
    }

    private static string Sha512Hex(byte[] data) =>
        Convert.ToHexString(SHA512.HashData(data)).ToLowerInvariant();

    private static InstanceModel CreateInstance(string rootDir, string name = "VmUpdateTest")
    {
        var instDir = Path.Combine(rootDir, "instances", name);
        Directory.CreateDirectory(Path.Combine(instDir, "mods"));
        return new InstanceModel
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Version = "1.20.1",
            LoaderType = "Fabric",
            Path = instDir
        };
    }

    private static FileListViewModel CreateModsVm(
        InstanceModel instance,
        ContentUpdateService updateService,
        List<(string Message, string Kind)> toasts)
    {
        var vm = new FileListViewModel(
            "Mods",
            Path.Combine(instance.Path, "mods"),
            supportsDisable: true,
            emptyHint: "No mods",
            reportError: _ => { },
            allowedExtensions: new[] { ".jar" },
            kind: InstanceFileKind.Mod,
            instancePath: instance.Path);

        vm.ConfigureContentUpdates(instance, "mod", updateService, (msg, kind) => toasts.Add((msg, kind)));
        return vm;
    }

    [Fact]
    public async Task CheckUpdatesAsync_SetsHasUpdateAndAvailableUpdatesCount()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instance = CreateInstance(scope.Dir);
        var modsDir = Path.Combine(instance.Path, "mods");

        var oldSodiumBytes = Encoding.UTF8.GetBytes("sodium-0.5.3-payload");
        var lithiumBytes = Encoding.UTF8.GetBytes("lithium-0.11.2-payload");
        var newSodiumBytes = Encoding.UTF8.GetBytes("sodium-0.5.8-payload");

        await File.WriteAllBytesAsync(Path.Combine(modsDir, "sodium-0.5.3.jar"), oldSodiumBytes, ct);
        await File.WriteAllBytesAsync(Path.Combine(modsDir, "lithium-0.11.2.jar"), lithiumBytes, ct);

        var oldSodiumHash = Sha512Hex(oldSodiumBytes);
        var lithiumHash = Sha512Hex(lithiumBytes);
        var newSodiumHash = Sha512Hex(newSodiumBytes);

        var responseJson = $$"""
        {
          "{{oldSodiumHash}}": {
            "id": "ver-sodium-058",
            "project_id": "AANobbMI",
            "version_number": "0.5.8",
            "files": [
              {
                "url": "https://cdn.modrinth.com/data/AANobbMI/versions/ver-sodium-058/sodium-0.5.8.jar",
                "filename": "sodium-0.5.8.jar",
                "primary": true,
                "hashes": { "sha512": "{{newSodiumHash}}" }
              }
            ]
          },
          "{{lithiumHash}}": {
            "id": "ver-lithium-112",
            "project_id": "gvQqBUqZ",
            "version_number": "0.11.2",
            "files": [
              {
                "url": "https://cdn.modrinth.com/data/gvQqBUqZ/versions/ver-lithium-112/lithium-0.11.2.jar",
                "filename": "lithium-0.11.2.jar",
                "primary": true,
                "hashes": { "sha512": "{{lithiumHash}}" }
              }
            ]
          }
        }
        """;

        using var handler = new MockHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            }));

        var service = new ContentUpdateService(handler);
        var toasts = new List<(string Message, string Kind)>();
        using var vm = CreateModsVm(instance, service, toasts);

        Assert.True(vm.SupportsContentUpdates);
        Assert.False(vm.HasAvailableUpdates);

        await vm.CheckUpdatesAsync(ct);

        Assert.Equal(1, vm.AvailableUpdatesCount);
        Assert.True(vm.HasAvailableUpdates);
        Assert.Equal(2, toasts.Count);
        Assert.Equal("info", toasts[0].Kind);
        Assert.Equal("success", toasts[1].Kind);

        var sodiumEntry = vm.Entries.Single(e => e.Name == "sodium-0.5.3.jar");
        var lithiumEntry = vm.Entries.Single(e => e.Name == "lithium-0.11.2.jar");

        Assert.True(sodiumEntry.HasUpdate);
        Assert.Equal("0.5.8", sodiumEntry.LatestVersionText);
        Assert.False(lithiumEntry.HasUpdate);
        Assert.Null(lithiumEntry.LatestVersionText);
    }

    [Fact]
    public async Task UpdateSingleEntryAsync_UpdatesFileCreatesBackupAndDecrementsCount()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instance = CreateInstance(scope.Dir);
        var modsDir = Path.Combine(instance.Path, "mods");

        var oldSodiumBytes = Encoding.UTF8.GetBytes("sodium-0.5.3-payload");
        var newSodiumBytes = Encoding.UTF8.GetBytes("sodium-0.5.8-payload");
        var oldIrisBytes = Encoding.UTF8.GetBytes("iris-1.6.10-payload");
        var newIrisBytes = Encoding.UTF8.GetBytes("iris-1.7.0-payload");

        await File.WriteAllBytesAsync(Path.Combine(modsDir, "sodium-0.5.3.jar"), oldSodiumBytes, ct);
        await File.WriteAllBytesAsync(Path.Combine(modsDir, "iris-1.6.10.jar"), oldIrisBytes, ct);

        var oldSodiumHash = Sha512Hex(oldSodiumBytes);
        var newSodiumHash = Sha512Hex(newSodiumBytes);
        var oldIrisHash = Sha512Hex(oldIrisBytes);
        var newIrisHash = Sha512Hex(newIrisBytes);

        const string sodiumUrl = "https://cdn.modrinth.com/data/AANobbMI/versions/ver-sodium-058/sodium-0.5.8.jar";
        const string irisUrl = "https://cdn.modrinth.com/data/YL57xq9U/versions/ver-iris-170/iris-1.7.0.jar";

        var responseJson = $$"""
        {
          "{{oldSodiumHash}}": {
            "id": "ver-sodium-058",
            "project_id": "AANobbMI",
            "version_number": "0.5.8",
            "files": [
              {
                "url": "{{sodiumUrl}}",
                "filename": "sodium-0.5.8.jar",
                "primary": true,
                "hashes": { "sha512": "{{newSodiumHash}}" }
              }
            ]
          },
          "{{oldIrisHash}}": {
            "id": "ver-iris-170",
            "project_id": "YL57xq9U",
            "version_number": "1.7.0",
            "files": [
              {
                "url": "{{irisUrl}}",
                "filename": "iris-1.7.0.jar",
                "primary": true,
                "hashes": { "sha512": "{{newIrisHash}}" }
              }
            ]
          }
        }
        """;

        using var handler = new MockHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri?.AbsoluteUri == sodiumUrl)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(newSodiumBytes) });
            if (req.RequestUri?.AbsoluteUri == irisUrl)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(newIrisBytes) });

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            });
        });

        var service = new ContentUpdateService(handler);
        var toasts = new List<(string Message, string Kind)>();
        using var vm = CreateModsVm(instance, service, toasts);

        await vm.CheckUpdatesAsync(ct);
        Assert.Equal(2, vm.AvailableUpdatesCount);

        var sodiumEntry = vm.Entries.Single(e => e.Name == "sodium-0.5.3.jar");
        await vm.UpdateSingleEntryAsync(sodiumEntry, ct);

        Assert.Equal(1, vm.AvailableUpdatesCount);
        Assert.True(vm.HasAvailableUpdates);
        Assert.False(File.Exists(Path.Combine(modsDir, "sodium-0.5.3.jar")));
        Assert.True(File.Exists(Path.Combine(modsDir, "sodium-0.5.8.jar")));

        var updatedSodium = vm.Entries.Single(e => e.Name == "sodium-0.5.8.jar");
        var remainingIris = vm.Entries.Single(e => e.Name == "iris-1.6.10.jar");
        Assert.False(updatedSodium.HasUpdate);
        Assert.True(remainingIris.HasUpdate);
        Assert.Equal("1.7.0", remainingIris.LatestVersionText);

        var backupsDir = Path.Combine(instance.Path, ".zenith_backups", "mods");
        Assert.True(Directory.Exists(backupsDir));
        var backups = Directory.GetFiles(backupsDir, "sodium-0.5.3.jar*");
        Assert.Single(backups);
    }

    [Fact]
    public async Task UpdateAllAsync_UpdatesAllOutdatedEntriesAndZerosCount()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instance = CreateInstance(scope.Dir);
        var modsDir = Path.Combine(instance.Path, "mods");

        var oldSodiumBytes = Encoding.UTF8.GetBytes("sodium-0.5.3-payload");
        var newSodiumBytes = Encoding.UTF8.GetBytes("sodium-0.5.8-payload");
        var oldIrisBytes = Encoding.UTF8.GetBytes("iris-1.6.10-payload");
        var newIrisBytes = Encoding.UTF8.GetBytes("iris-1.7.0-payload");

        await File.WriteAllBytesAsync(Path.Combine(modsDir, "sodium-0.5.3.jar"), oldSodiumBytes, ct);
        await File.WriteAllBytesAsync(Path.Combine(modsDir, "iris-1.6.10.jar"), oldIrisBytes, ct);

        var oldSodiumHash = Sha512Hex(oldSodiumBytes);
        var newSodiumHash = Sha512Hex(newSodiumBytes);
        var oldIrisHash = Sha512Hex(oldIrisBytes);
        var newIrisHash = Sha512Hex(newIrisBytes);

        const string sodiumUrl = "https://cdn.modrinth.com/data/AANobbMI/versions/ver-sodium-058/sodium-0.5.8.jar";
        const string irisUrl = "https://cdn.modrinth.com/data/YL57xq9U/versions/ver-iris-170/iris-1.7.0.jar";

        var responseJson = $$"""
        {
          "{{oldSodiumHash}}": {
            "id": "ver-sodium-058",
            "project_id": "AANobbMI",
            "version_number": "0.5.8",
            "files": [
              {
                "url": "{{sodiumUrl}}",
                "filename": "sodium-0.5.8.jar",
                "primary": true,
                "hashes": { "sha512": "{{newSodiumHash}}" }
              }
            ]
          },
          "{{oldIrisHash}}": {
            "id": "ver-iris-170",
            "project_id": "YL57xq9U",
            "version_number": "1.7.0",
            "files": [
              {
                "url": "{{irisUrl}}",
                "filename": "iris-1.7.0.jar",
                "primary": true,
                "hashes": { "sha512": "{{newIrisHash}}" }
              }
            ]
          }
        }
        """;

        using var handler = new MockHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri?.AbsoluteUri == sodiumUrl)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(newSodiumBytes) });
            if (req.RequestUri?.AbsoluteUri == irisUrl)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(newIrisBytes) });

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            });
        });

        var service = new ContentUpdateService(handler);
        var toasts = new List<(string Message, string Kind)>();
        using var vm = CreateModsVm(instance, service, toasts);

        await vm.CheckUpdatesAsync(ct);
        Assert.Equal(2, vm.AvailableUpdatesCount);

        await vm.UpdateAllAsync(ct);

        Assert.Equal(0, vm.AvailableUpdatesCount);
        Assert.False(vm.HasAvailableUpdates);
        Assert.False(vm.IsUpdatingAll);
        Assert.True(File.Exists(Path.Combine(modsDir, "sodium-0.5.8.jar")));
        Assert.True(File.Exists(Path.Combine(modsDir, "iris-1.7.0.jar")));
        Assert.All(vm.Entries, e => Assert.False(e.HasUpdate));

        var backupsDir = Path.Combine(instance.Path, ".zenith_backups", "mods");
        Assert.True(Directory.Exists(backupsDir));
        Assert.Equal(2, Directory.GetFiles(backupsDir).Length);
    }

    [AvaloniaFact]
    public async Task MoreActionsFlyout_CheckUpdatesButtonClick_ExecutesCommandAndSendsValidModrinthPayload()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instance = CreateInstance(scope.Dir, "FlyoutClickTest");
        var modsDir = Path.Combine(instance.Path, "mods");

        var oldSodiumBytes = Encoding.UTF8.GetBytes("sodium-0.5.3-flyout-payload");
        var newSodiumBytes = Encoding.UTF8.GetBytes("sodium-0.5.8-flyout-payload");
        await File.WriteAllBytesAsync(Path.Combine(modsDir, "sodium-0.5.3.jar"), oldSodiumBytes, ct);

        var oldHash = Sha512Hex(oldSodiumBytes);
        var newHash = Sha512Hex(newSodiumBytes);
        string? capturedRequestJson = null;
        var requestSent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var responseJson = $$"""
        {
          "{{oldHash}}": {
            "id": "ver-sodium-058",
            "project_id": "AANobbMI",
            "version_number": "0.5.8",
            "files": [
              {
                "url": "https://cdn.modrinth.com/data/AANobbMI/versions/ver-sodium-058/sodium-0.5.8.jar",
                "filename": "sodium-0.5.8.jar",
                "primary": true,
                "hashes": { "sha512": "{{newHash}}" }
              }
            ]
          }
        }
        """;

        using var handler = new MockHttpMessageHandler(async (req, token) =>
        {
            if (req.Content != null)
                capturedRequestJson = await req.Content.ReadAsStringAsync(token);
            requestSent.TrySetResult(true);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        });

        var service = new ContentUpdateService(handler);
        var toasts = new List<(string Message, string Kind)>();
        using var vm = CreateModsVm(instance, service, toasts);
        await vm.RefreshAsync();

        var view = new FileListView { DataContext = vm };
        var window = new Window { Content = view, Width = 900, Height = 600 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            var moreBtn = view.FindControl<Button>("MoreActionsBtn");
            Assert.NotNull(moreBtn);
            var flyout = Assert.IsType<Flyout>(moreBtn!.Flyout);

            flyout.ShowAt(moreBtn);
            Dispatcher.UIThread.RunJobs();

            var checkBtn = (flyout.Content as ILogical)?
                .GetLogicalDescendants()
                .OfType<Button>()
                .FirstOrDefault(b => ReferenceEquals(b.Command, vm.CheckUpdatesCommand));
            Assert.NotNull(checkBtn);

            var peer = new ButtonAutomationPeer(checkBtn!);
            peer.Invoke();

            var completed = await Task.WhenAny(requestSent.Task, Task.Delay(5000, ct));
            Assert.Same(requestSent.Task, completed);

            // Pump UI dispatcher until async command finishes updating VM state and closes flyout
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while ((vm.IsCheckingUpdates || vm.AvailableUpdatesCount == 0) && DateTime.UtcNow < deadline)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(25, ct);
            }

            Dispatcher.UIThread.RunJobs();

            Assert.Equal(1, vm.AvailableUpdatesCount);
            Assert.True(vm.HasAvailableUpdates);
            Assert.False(flyout.IsOpen);

            Assert.False(string.IsNullOrWhiteSpace(capturedRequestJson));
            using var doc = JsonDocument.Parse(capturedRequestJson!);
            var root = doc.RootElement;
            Assert.Equal("sha512", root.GetProperty("algorithm").GetString());
            Assert.Contains(oldHash, root.GetProperty("hashes").EnumerateArray().Select(e => e.GetString()));
            Assert.Equal(new[] { "fabric" }, root.GetProperty("loaders").EnumerateArray().Select(e => e.GetString()).ToArray());
            Assert.Equal(new[] { "1.20.1" }, root.GetProperty("game_versions").EnumerateArray().Select(e => e.GetString()).ToArray());
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public async Task CheckUpdatesAsync_OnHttpError_ShowsErrorToastInsteadOfUpToDate()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instance = CreateInstance(scope.Dir, "HttpErrorTest");
        var modsDir = Path.Combine(instance.Path, "mods");

        await File.WriteAllBytesAsync(Path.Combine(modsDir, "sodium-0.5.3.jar"), Encoding.UTF8.GetBytes("payload"), ct);

        using var handler = new MockHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        var service = new ContentUpdateService(handler);
        var toasts = new List<(string Message, string Kind)>();
        using var vm = CreateModsVm(instance, service, toasts);

        await vm.CheckUpdatesAsync(ct);

        Assert.Equal(0, vm.AvailableUpdatesCount);
        Assert.Equal(2, toasts.Count);
        Assert.Equal("info", toasts[0].Kind);
        Assert.Equal("error", toasts[1].Kind);
        Assert.Contains("500", toasts[1].Message);
    }
}

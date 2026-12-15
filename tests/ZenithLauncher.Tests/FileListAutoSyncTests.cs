using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Tests;

public class FileListAutoSyncTests
{
    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 4000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
                return true;
            await Task.Delay(50);
        }
        Dispatcher.UIThread.RunJobs();
        return condition();
    }

    [AvaloniaFact]
    public async Task ActiveWatcher_DetectsExternalAddAndDeleteInModsFolder_AndUpdatesEntries()
    {
        using var scope = new TempAppDataScope();
        var instDir = Path.Combine(scope.Dir, "instances", "ModsWatcherTest");
        var modsDir = Path.Combine(instDir, "mods");
        Directory.CreateDirectory(modsDir);

        using var vm = new FileListViewModel(
            "Mods",
            modsDir,
            supportsDisable: true,
            emptyHint: "",
            reportError: _ => { },
            allowedExtensions: new[] { ".jar" },
            kind: InstanceFileKind.Mod,
            instancePath: instDir);

        await vm.RefreshAsync();
        Assert.Empty(vm.Entries);

        vm.SetWatcherActive(true);

        var modPath = Path.Combine(modsDir, "external-mod.jar");
        await File.WriteAllBytesAsync(modPath, new byte[] { 1, 2, 3, 4 });

        Assert.True(
            await WaitUntilAsync(() => vm.Entries.Any(e => string.Equals(e.Name, "external-mod.jar", StringComparison.OrdinalIgnoreCase))),
            "Expected active FileListViewModel watcher to detect externally added mod file.");

        File.Delete(modPath);

        Assert.True(
            await WaitUntilAsync(() => !vm.Entries.Any(e => string.Equals(e.Name, "external-mod.jar", StringComparison.OrdinalIgnoreCase))),
            "Expected active FileListViewModel watcher to detect externally deleted mod file.");
    }

    [AvaloniaFact]
    public async Task RefreshAsync_DetectsOverwrittenFileWithSameNameAndNewModifiedAt()
    {
        using var scope = new TempAppDataScope();
        var instDir = Path.Combine(scope.Dir, "instances", "OverwriteTest");
        var modsDir = Path.Combine(instDir, "mods");
        Directory.CreateDirectory(modsDir);

        var modPath = Path.Combine(modsDir, "same-name.jar");
        await File.WriteAllBytesAsync(modPath, new byte[] { 10, 20, 30, 40 });
        var t1Utc = new DateTime(2025, 1, 10, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(modPath, t1Utc);

        using var vm = new FileListViewModel(
            "Mods",
            modsDir,
            supportsDisable: true,
            emptyHint: "",
            reportError: _ => { },
            allowedExtensions: new[] { ".jar" },
            kind: InstanceFileKind.Mod,
            instancePath: instDir);

        await vm.RefreshAsync();
        var firstEntry = Assert.Single(vm.Entries);
        var firstModified = firstEntry.ModifiedAt;

        // Overwrite with identical byte length and name, but newer LastWriteTimeUtc
        await File.WriteAllBytesAsync(modPath, new byte[] { 99, 88, 77, 66 });
        var t2Utc = t1Utc.AddMinutes(5);
        File.SetLastWriteTimeUtc(modPath, t2Utc);

        await vm.RefreshAsync();
        var secondEntry = Assert.Single(vm.Entries);

        Assert.NotSame(firstEntry, secondEntry);
        Assert.True(secondEntry.ModifiedAt > firstModified);
    }

    [Fact]
    public void SetWatcherActiveFalse_AndDispose_ReleaseHandles_ForCleanTempAppDataScopeCleanup()
    {
        string tempDir;
        using (var scope = new TempAppDataScope())
        {
            tempDir = scope.Dir;
            var instDir = Path.Combine(tempDir, "instances", "DisposeWatcherTest");
            var missingModsDir = Path.Combine(instDir, "mods");

            using (var vm = new FileListViewModel(
                "Mods",
                missingModsDir,
                supportsDisable: true,
                emptyHint: "",
                reportError: _ => { },
                allowedExtensions: new[] { ".jar" },
                kind: InstanceFileKind.Mod,
                instancePath: instDir))
            {
                // Non-existent folder must not throw
                vm.SetWatcherActive(true);

                // Create folder, attach watcher, then deactivate
                Directory.CreateDirectory(missingModsDir);
                vm.SetWatcherActive(true);
                vm.SetWatcherActive(false);
            }

            Directory.Delete(tempDir, recursive: true);
            Assert.False(Directory.Exists(tempDir));
        }

        Assert.False(Directory.Exists(tempDir));
    }
}

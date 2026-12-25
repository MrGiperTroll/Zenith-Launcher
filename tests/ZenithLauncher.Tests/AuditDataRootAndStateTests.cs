using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Settings;
using ZenithLauncher.ViewModels.Pages;

namespace ZenithLauncher.Tests;

public sealed class AuditDataRootAndStateTests
{
    private sealed class StubMicrosoftSignIn : IMicrosoftSignIn
    {
        public MicrosoftAuthService.MsAuthResult NextResult { get; set; } =
            new("Alex", "uuid-1", "access-1", "refresh-1", DateTimeOffset.UtcNow.AddHours(1));

        public Task<MicrosoftAuthService.MsAuthResult> AuthenticateAsync(CancellationToken ct) =>
            Task.FromResult(NextResult);

        public Task<MicrosoftAuthService.MsAuthResult> RefreshAsync(string refreshToken, CancellationToken ct) =>
            Task.FromResult(NextResult);
    }

    private static void CreateJunction(string linkPath, string targetPath)
    {
        using var proc = Process.Start(new ProcessStartInfo("cmd.exe")
        {
            ArgumentList = { "/c", "mklink", "/J", linkPath, targetPath },
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        });
        Assert.NotNull(proc);
        proc.WaitForExit();
        Assert.True(proc.ExitCode == 0, $"mklink /J failed: {proc.StandardError.ReadToEnd()}");
    }

    [Fact]
    public void ZenithPaths_AppDataDir_IsPinnedAtStartupUntilCacheReset()
    {
        using var scope = new TempAppDataScope();
        var prevAppDataOverride = ZenithPaths.AppDataDirOverride;
        var prevPointerOverride = ZenithPaths.DataRootPointerPathOverride;
        var prevEnv = Environment.GetEnvironmentVariable("ZENITH_APPDATA_DIR");
        var rootA = Directory.CreateDirectory(Path.Combine(scope.Dir, "root-a")).FullName;
        var rootB = Directory.CreateDirectory(Path.Combine(scope.Dir, "root-b")).FullName;
        var pointer = Path.Combine(scope.Dir, "data_root.txt");

        try
        {
            ZenithPaths.AppDataDirOverride = null;
            Environment.SetEnvironmentVariable("ZENITH_APPDATA_DIR", null);
            ZenithPaths.DataRootPointerPathOverride = pointer;
            ZenithPaths.ResetConfiguredDataRootCacheForTests();

            ZenithPaths.SaveConfiguredDataRoot(rootA);
            Assert.Equal(rootA, ZenithPaths.AppDataDir);
            Assert.Equal(rootA, ZenithPaths.ReadConfiguredDataRoot());

            // Updating or clearing the pointer must not cause live split-brain before restart.
            ZenithPaths.SaveConfiguredDataRoot(rootB);
            Assert.Equal(rootA, ZenithPaths.AppDataDir);
            Assert.Equal(rootB, ZenithPaths.ReadConfiguredDataRoot());

            ZenithPaths.SaveConfiguredDataRoot(null);
            Assert.Equal(rootA, ZenithPaths.AppDataDir);
            Assert.Null(ZenithPaths.ReadConfiguredDataRoot());

            // After simulated restart (cache reset), AppDataDir picks up the new pointer value.
            ZenithPaths.SaveConfiguredDataRoot(rootB);
            ZenithPaths.ResetConfiguredDataRootCacheForTests();
            Assert.Equal(rootB, ZenithPaths.AppDataDir);
        }
        finally
        {
            ZenithPaths.ResetConfiguredDataRootCacheForTests();
            ZenithPaths.DataRootPointerPathOverride = prevPointerOverride;
            ZenithPaths.AppDataDirOverride = prevAppDataOverride;
            Environment.SetEnvironmentVariable("ZENITH_APPDATA_DIR", prevEnv);
        }
    }

    [Fact]
    public void ZenithPaths_ReadConfiguredDataRoot_RejectsInvalidAndNormalizesExtendedPrefix()
    {
        using var scope = new TempAppDataScope();
        var prevPointerOverride = ZenithPaths.DataRootPointerPathOverride;
        var pointer = Path.Combine(scope.Dir, "data_root.txt");
        var validDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "valid-root")).FullName;
        var regularFile = Path.Combine(scope.Dir, "not-a-dir.txt");
        File.WriteAllText(regularFile, "file");

        try
        {
            ZenithPaths.DataRootPointerPathOverride = pointer;

            var invalidValues = new[]
            {
                @"\zenith",
                @"C:zenith",
                @"\\.\PhysicalDrive0",
                @"\\?\GLOBALROOT\Device\HarddiskVolume1\zenith",
                Path.GetPathRoot(validDir)!,
                regularFile,
                Path.Combine(scope.Dir, "NUL"),
                Path.Combine(scope.Dir, "COM1.txt"),
                Path.Combine(scope.Dir, "trailingdot."),
                Path.Combine(scope.Dir, "trailingspace ")
            };

            foreach (var bad in invalidValues)
            {
                File.WriteAllText(pointer, bad);
                Assert.Null(ZenithPaths.ReadConfiguredDataRoot());
            }

            if (OperatingSystem.IsWindows())
            {
                File.WriteAllText(pointer, @"\\?\" + validDir);
                Assert.Equal(validDir, ZenithPaths.ReadConfiguredDataRoot());
            }
            else
            {
                File.WriteAllText(pointer, validDir);
                Assert.Equal(validDir, ZenithPaths.ReadConfiguredDataRoot());
            }
        }
        finally
        {
            ZenithPaths.DataRootPointerPathOverride = prevPointerOverride;
        }
    }

    [Fact]
    public void ZenithPaths_ValidateDataRootCandidate_RejectsParentRegularFileAndJunctionIntoSource()
    {
        using var scope = new TempAppDataScope();
        var parent = Directory.CreateDirectory(Path.Combine(scope.Dir, "parent")).FullName;
        var src = Directory.CreateDirectory(Path.Combine(parent, "zenith")).FullName;
        var srcSub = Directory.CreateDirectory(Path.Combine(src, "nested")).FullName;
        var regularFile = Path.Combine(scope.Dir, "file.bin");
        File.WriteAllText(regularFile, "x");

        Assert.False(ZenithPaths.ValidateDataRootCandidate(src, parent).Valid);
        Assert.False(ZenithPaths.ValidateDataRootCandidate(src, src).Valid);
        Assert.False(ZenithPaths.ValidateDataRootCandidate(src, srcSub).Valid);
        Assert.False(ZenithPaths.ValidateDataRootCandidate(src, regularFile).Valid);
        Assert.False(ZenithPaths.ValidateDataRootCandidate(src, @"\relative-rooted").Valid);
        Assert.False(ZenithPaths.ValidateDataRootCandidate(src, @"C:drive-relative").Valid);
        Assert.False(ZenithPaths.ValidateDataRootCandidate(src, @"\\.\pipe\zenith").Valid);

        if (OperatingSystem.IsWindows())
        {
            var junction = Path.Combine(scope.Dir, "junction-to-src-sub");
            try
            {
                CreateJunction(junction, srcSub);
                Assert.False(ZenithPaths.ValidateDataRootCandidate(src, junction).Valid);
                Assert.False(ZenithPaths.ValidateDataRootCandidate(src, Path.Combine(junction, "deeper")).Valid);
            }
            finally
            {
                if (Directory.Exists(junction))
                    Directory.Delete(junction, recursive: false);
            }
        }
    }

    [Fact]
    public void ZenithPaths_CopyDataRootSafely_SkipsTempLogsAndReparsePoints()
    {
        using var scope = new TempAppDataScope();
        var src = Directory.CreateDirectory(Path.Combine(scope.Dir, "src")).FullName;
        var dst = Path.Combine(scope.Dir, "dst");
        var outside = Directory.CreateDirectory(Path.Combine(scope.Dir, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "escape.txt"), "do-not-copy");

        File.WriteAllText(Path.Combine(src, "keep.txt"), "payload");
        File.WriteAllText(Path.Combine(src, "launcher.log"), "skip");
        File.WriteAllText(Path.Combine(src, "launcher.log.old"), "skip");
        File.WriteAllText(Path.Combine(src, "crash.log"), "skip");
        File.WriteAllText(Path.Combine(src, "data_root.txt"), "skip");
        File.WriteAllText(Path.Combine(src, "partial.jar.tmp"), "skip");
        File.WriteAllText(Path.Combine(src, "instance.lock"), "skip");
        Directory.CreateDirectory(Path.Combine(src, ".zenith_staging"));
        File.WriteAllText(Path.Combine(src, ".zenith_staging", "staged.bin"), "skip");

        var junction = Path.Combine(src, "linked-outside");
        try
        {
            if (OperatingSystem.IsWindows())
                CreateJunction(junction, outside);

            var (ok, err, copied) = ZenithPaths.CopyDataRootSafely(src, dst, TestContext.Current.CancellationToken);
            Assert.True(ok, err);
            Assert.Equal(1, copied);
            Assert.Equal("payload", File.ReadAllText(Path.Combine(dst, "keep.txt")));
            Assert.False(File.Exists(Path.Combine(dst, "launcher.log")));
            Assert.False(File.Exists(Path.Combine(dst, "launcher.log.old")));
            Assert.False(File.Exists(Path.Combine(dst, "crash.log")));
            Assert.False(File.Exists(Path.Combine(dst, "data_root.txt")));
            Assert.False(File.Exists(Path.Combine(dst, "partial.jar.tmp")));
            Assert.False(File.Exists(Path.Combine(dst, "instance.lock")));
            Assert.False(File.Exists(Path.Combine(dst, ".zenith_staging", "staged.bin")));
            Assert.False(File.Exists(Path.Combine(dst, "linked-outside", "escape.txt")));
        }
        finally
        {
            if (OperatingSystem.IsWindows() && Directory.Exists(junction))
                Directory.Delete(junction, recursive: false);
        }
    }

    [Fact]
    public async Task SettingsMaintenance_ClearCacheAsync_PreservesInstalledRegistryLogsActiveInstancesAndJunctions()
    {
        using var scope = new TempAppDataScope();
        var installedDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "cache", "installed")).FullName;
        var cacheDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "cache")).FullName;
        var logsDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "logs")).FullName;
        var outsideDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "outside-cache")).FullName;

        var keepRegistry = Path.Combine(installedDir, "abc123.json");
        var keepLauncherLog = Path.Combine(logsDir, "launcher.log");
        var keepLauncherOld = Path.Combine(logsDir, "launcher.log.old");
        var keepCrashLog = Path.Combine(logsDir, "crash.log");
        var keepActiveInstanceLog = Path.Combine(logsDir, "instance_active-1.log");
        var removeInactiveInstanceLog = Path.Combine(logsDir, "instance_idle-2.log");
        var removeCacheFile = Path.Combine(cacheDir, "stale.bin");
        var outsideFile = Path.Combine(outsideDir, "important.dat");

        File.WriteAllBytes(keepRegistry, new byte[10]);
        File.WriteAllBytes(keepLauncherLog, new byte[10]);
        File.WriteAllBytes(keepLauncherOld, new byte[10]);
        File.WriteAllBytes(keepCrashLog, new byte[10]);
        File.WriteAllBytes(keepActiveInstanceLog, new byte[10]);
        File.WriteAllBytes(removeInactiveInstanceLog, new byte[20]);
        File.WriteAllBytes(removeCacheFile, new byte[30]);
        File.WriteAllBytes(outsideFile, new byte[40]);

        var junction = Path.Combine(cacheDir, "linked-outside");
        try
        {
            if (OperatingSystem.IsWindows())
                CreateJunction(junction, outsideDir);

            var freed = await SettingsMaintenance.ClearCacheAsync(["active-1"]);
            Assert.Equal(50L, freed);
            Assert.True(File.Exists(keepRegistry));
            Assert.True(File.Exists(keepLauncherLog));
            Assert.True(File.Exists(keepLauncherOld));
            Assert.True(File.Exists(keepCrashLog));
            Assert.True(File.Exists(keepActiveInstanceLog));
            Assert.False(File.Exists(removeInactiveInstanceLog));
            Assert.False(File.Exists(removeCacheFile));
            Assert.True(File.Exists(outsideFile));
        }
        finally
        {
            if (OperatingSystem.IsWindows() && Directory.Exists(junction))
                Directory.Delete(junction, recursive: false);
        }
    }

    [Fact]
    public void AccountService_LockedFileRefusesOverwrite_AndCorruptJsonCreatesBackup()
    {
        using var scope = new TempAppDataScope();
        var path = ZenithPaths.AccountsFilePath;
        const string validRaw = """{"Accounts":[],"ActiveAccountId":null}""";
        File.WriteAllText(path, validRaw);

        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var lockedService = new AccountService(new StubMicrosoftSignIn());
            Assert.Throws<InvalidOperationException>(() => lockedService.AddOfflineAccount("Blocked"));
        }
        Assert.Equal(validRaw, File.ReadAllText(path));

        const string corruptRaw = "{corrupt-json";
        File.WriteAllText(path, corruptRaw);
        var corruptService = new AccountService(new StubMicrosoftSignIn());
        var backups = Directory.GetFiles(scope.Dir, "accounts.json.*.bak");
        var backup = Assert.Single(backups);
        Assert.Equal(corruptRaw, File.ReadAllText(backup));

        // Adding a fresh account must keep the .bak intact.
        corruptService.AddOfflineAccount("Recovered");
        Assert.Equal(corruptRaw, File.ReadAllText(backup));
    }

    [Fact]
    public async Task AccountService_RefusesPlaintextFallback_PreservesUndecryptableCiphertext_AndDeduplicatesByUuid()
    {
        using var scope = new TempAppDataScope();
        var path = ZenithPaths.AccountsFilePath;

        // 1. Encryption failure must throw and must not write plaintext tokens to disk.
        var auth = new StubMicrosoftSignIn();
        var failingCrypto = new AccountService(auth, encryptToken: _ => throw new InvalidOperationException("DPAPI unavailable"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => failingCrypto.AuthenticateMicrosoftAsync(TestContext.Current.CancellationToken));
        Assert.Empty(failingCrypto.GetAccounts());
        Assert.False(File.Exists(path));

        // 2. Undecryptable ciphertext must remain verbatim when saving an unrelated offline account.
        var rawStore = new AccountsStore
        {
            ActiveAccountId = "ms-bad",
            Accounts =
            [
                new AccountModel
                {
                    Id = "ms-bad",
                    Username = "OldPlayer",
                    Uuid = "uuid-bad",
                    Type = AccountType.Microsoft,
                    AccessToken = "NOT_VALID_DPAPI_BLOB",
                    RefreshToken = "ALSO_NOT_VALID_DPAPI_BLOB"
                }
            ]
        };
        File.WriteAllText(path, JsonSerializer.Serialize(rawStore, LauncherJsonContext.Default.AccountsStore));

        var service = new AccountService(auth);
        service.AddOfflineAccount("OfflineFriend");
        var persisted = JsonSerializer.Deserialize(File.ReadAllText(path), LauncherJsonContext.Default.AccountsStore);
        Assert.NotNull(persisted);
        var msPersisted = persisted.Accounts.Single(a => a.Id == "ms-bad");
        Assert.Equal("NOT_VALID_DPAPI_BLOB", msPersisted.AccessToken);
        Assert.Equal("ALSO_NOT_VALID_DPAPI_BLOB", msPersisted.RefreshToken);

        // 3. Non-offline accounts deduplicate by UUID across username changes, and keep distinct UUIDs.
        auth.NextResult = new("NameOne", "same-uuid", "tok-1", "ref-1", DateTimeOffset.UtcNow.AddHours(1));
        await service.AuthenticateMicrosoftAsync(TestContext.Current.CancellationToken);
        auth.NextResult = new("RenamedName", "same-uuid", "tok-2", "ref-2", DateTimeOffset.UtcNow.AddHours(1));
        await service.AuthenticateMicrosoftAsync(TestContext.Current.CancellationToken);
        auth.NextResult = new("RenamedName", "other-uuid", "tok-3", "ref-3", DateTimeOffset.UtcNow.AddHours(1));
        await service.AuthenticateMicrosoftAsync(TestContext.Current.CancellationToken);

        var msAccounts = service.GetAccounts().Where(a => a.Type == AccountType.Microsoft && a.Id != "ms-bad").ToList();
        Assert.Equal(2, msAccounts.Count);
        Assert.Contains(msAccounts, a => a.Uuid == "same-uuid" && a.Username == "RenamedName");
        Assert.Contains(msAccounts, a => a.Uuid == "other-uuid" && a.Username == "RenamedName");
    }

    [Fact]
    public async Task JavaSettings_RestoreSlots_PreservesMissingSavedPathWithoutAutoReplacing()
    {
        using var scope = new TempAppDataScope();
        var missingExternal = Path.Combine(scope.Dir, "unplugged-drive", "jdk-21", "bin", "javaw.exe");
        var cfg = new LauncherConfigData { Java21Path = missingExternal };

        var applied = new Dictionary<int, string>();
        var filled = new Dictionary<int, string>();

        JavaSettings.RestoreSlots(
            cfg,
            apply: (major, path) => applied[major] = path,
            post: action => action(),
            fillEmpty: (major, path) => filled[major] = path);

        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.Equal(missingExternal, applied[21]);
        Assert.False(filled.ContainsKey(21));
    }

    [Fact]
    public void LauncherConfigData_ReturnsClonesAndComparesPathsCaseInsensitivelyOnWindows()
    {
        using var scope = new TempAppDataScope();
        var path = ZenithPaths.ConfigFilePath;
        File.WriteAllText(path, """{"LauncherName":"Original"}""");
        LauncherConfigData.ResetCacheForTests();

        var first = LauncherConfigData.Load();
        first.LauncherName = "Mutated";

        var second = LauncherConfigData.Load();
        Assert.Equal("Original", second.LauncherName);

        var mutable = new LauncherConfigData { LauncherName = "Cached" };
        LauncherConfigData.UpdateCache(mutable, path);
        mutable.LauncherName = "MutatedAfterUpdate";
        Assert.Equal("Cached", LauncherConfigData.Load().LauncherName);

        if (OperatingSystem.IsWindows())
        {
            var upperPath = path.ToUpperInvariant();
            var cachedCopy = LauncherConfigData.CachedCopy(upperPath);
            Assert.NotNull(cachedCopy);
            Assert.Equal("Cached", cachedCopy.LauncherName);
        }
    }

    [Fact]
    public async Task ThemePreferences_FlushPending_InvokesOnceSynchronously()
    {
        var prefs = new ThemePreferences();
        int calls = 0;

        prefs.ScheduleSave(() => Interlocked.Increment(ref calls));
        prefs.FlushPending();
        Assert.Equal(1, calls);

        await Task.Delay(250, TestContext.Current.CancellationToken);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void LauncherLog_Flush_DrainsMultiBatchBurst()
    {
        using var scope = new TempAppDataScope();
        var startMarker = "START_" + Guid.NewGuid().ToString("N");
        var endMarker = "END_" + Guid.NewGuid().ToString("N");
        var filler = new string('X', 12000);

        LauncherLog.Info($"{startMarker}:{filler}");
        for (int i = 0; i < 10; i++)
            LauncherLog.Info($"MID_{i}:{filler}");
        LauncherLog.Info($"{endMarker}:{filler}");

        LauncherLog.Flush();

        var logPath = Path.Combine(scope.Dir, "launcher.log");
        Assert.True(File.Exists(logPath));
        var content = File.ReadAllText(logPath);
        Assert.Contains(startMarker, content);
        Assert.Contains(endMarker, content);
    }

    [AvaloniaFact]
    public async Task LauncherSettingsViewModel_GuardsDataDirChangesWhenOverriddenOrGameActive()
    {
        using var scope = new TempAppDataScope();
        var prevPointerOverride = ZenithPaths.DataRootPointerPathOverride;
        var pointer = Path.Combine(scope.Dir, "data_root.txt");
        var customTarget = Directory.CreateDirectory(Path.Combine(scope.Dir, "custom-target")).FullName;

        try
        {
            ZenithPaths.DataRootPointerPathOverride = pointer;
            File.WriteAllText(pointer, customTarget);

            var vm = new LauncherSettingsViewModel(new ThemeSettingsViewModel())
            {
                HasActiveGame = () => true
            };
            vm.LoadFromConfig(new LauncherConfigData());

            Assert.True(vm.IsDataDirOverridden);
            Assert.False(vm.HasCustomDataDir);
            Assert.Equal(scope.Dir, vm.EffectiveDataDirDisplay);

            vm.ResetDataDirCommand.Execute(null);
            Assert.True(File.Exists(pointer));
            Assert.Contains("ZENITH_APPDATA_DIR", vm.DataDirStatusText);

            await vm.BrowseDataDirCommand.ExecuteAsync(null);
            Assert.Contains("ZENITH_APPDATA_DIR", vm.DataDirStatusText);
        }
        finally
        {
            ZenithPaths.DataRootPointerPathOverride = prevPointerOverride;
        }
    }
}

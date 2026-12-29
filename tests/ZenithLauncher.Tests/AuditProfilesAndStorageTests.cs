using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Instances;
using ZenithLauncher.Services.Logs;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Components;

namespace ZenithLauncher.Tests;

public class AuditProfilesAndStorageTests
{
    private static byte[] CreateMinimalSkinPngHeader()
    {
        var bytes = new byte[32];
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        Array.Copy(sig, bytes, sig.Length);
        bytes[11] = 13; // IHDR chunk length = 13
        bytes[12] = (byte)'I';
        bytes[13] = (byte)'H';
        bytes[14] = (byte)'D';
        bytes[15] = (byte)'R';
        bytes[19] = 64; // width = 64
        bytes[23] = 64; // height = 64
        return bytes;
    }

    private static bool TryCreateJunction(string linkPath, string targetPath)
    {
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/d /c mklink /J \"{linkPath}\" \"{targetPath}\"",
            CreateNoWindow = true,
            UseShellExecute = false
        });
        proc?.WaitForExit(5000);
        return proc?.ExitCode == 0 && Directory.Exists(linkPath);
    }

    [Theory]
    [InlineData("CON", true)]
    [InlineData("nul", true)]
    [InlineData("PRN.txt", true)]
    [InlineData("AUX ", true)]
    [InlineData("COM0", true)]
    [InlineData("COM9", true)]
    [InlineData("LPT1", true)]
    [InlineData("LPT9.log", true)]
    [InlineData("CONIN$", true)]
    [InlineData("CONOUT$", true)]
    [InlineData("config", false)]
    [InlineData("null", false)]
    [InlineData("my_con", false)]
    [InlineData("COM10", false)]
    public void WindowsPathSafety_IsWindowsReservedName_MatchesExpected(string name, bool expected)
    {
        Assert.Equal(expected, WindowsPathSafety.IsWindowsReservedName(name));
    }

    [Theory]
    [InlineData(@"C:\dir\file.txt", false)]
    [InlineData(@"\\?\C:\dir\file.txt", false)]
    [InlineData(@"C:\dir\file.txt:stream", true)]
    [InlineData(@"C:\dir\file.txt::$DATA", true)]
    [InlineData("file:ads", true)]
    [InlineData("a:b", true)]
    public void WindowsPathSafety_HasAlternateDataStream_MatchesExpected(string path, bool expected)
    {
        Assert.Equal(expected, WindowsPathSafety.HasAlternateDataStream(path));
    }

    [Fact]
    public void WindowsPathSafety_ValidatesSingleSegments_Ids_Sanitization_AndContainment()
    {
        Assert.True(WindowsPathSafety.IsSinglePathSegment("mod.jar"));
        Assert.False(WindowsPathSafety.IsSinglePathSegment("."));
        Assert.False(WindowsPathSafety.IsSinglePathSegment(".."));
        Assert.False(WindowsPathSafety.IsSinglePathSegment("a/b"));
        Assert.False(WindowsPathSafety.IsSinglePathSegment(@"a\b"));
        Assert.False(WindowsPathSafety.IsSinglePathSegment("a:b"));
        Assert.False(WindowsPathSafety.IsSinglePathSegment("CON"));
        Assert.False(WindowsPathSafety.IsSinglePathSegment("trailing."));
        Assert.False(WindowsPathSafety.IsSinglePathSegment("trailing "));

        Assert.True(WindowsPathSafety.IsValidInstanceId(Guid.NewGuid().ToString("N")));
        Assert.True(WindowsPathSafety.IsValidInstanceId("rollback-inst"));
        Assert.True(WindowsPathSafety.IsValidInstanceId("p1.a_b"));
        Assert.False(WindowsPathSafety.IsValidInstanceId("../../evil"));
        Assert.False(WindowsPathSafety.IsValidInstanceId("a..b"));
        Assert.False(WindowsPathSafety.IsValidInstanceId(".hidden"));
        Assert.False(WindowsPathSafety.IsValidInstanceId("trailing."));
        Assert.False(WindowsPathSafety.IsValidInstanceId("CON"));
        Assert.False(WindowsPathSafety.IsValidInstanceId(new string('a', 65)));
        Assert.False(WindowsPathSafety.IsValidInstanceId("a/b"));
        Assert.False(WindowsPathSafety.IsValidInstanceId("a:b"));

        Assert.Equal("_CON", WindowsPathSafety.SanitizeSegment("CON", "fallback"));
        Assert.Equal("_nul.txt", WindowsPathSafety.SanitizeSegment("nul.txt", "fallback"));
        Assert.Equal("a_b_c", WindowsPathSafety.SanitizeSegment("a/b:c", "fallback"));
        Assert.Equal("fallback", WindowsPathSafety.SanitizeSegment("..", "fallback"));
        Assert.Equal("foo", WindowsPathSafety.SanitizeSegment("foo. ", "fallback"));

        var root = Path.Combine(Path.GetTempPath(), "zenith_wps_root");
        Assert.True(WindowsPathSafety.IsDirectChildOf(Path.Combine(root, "child"), root));
        Assert.False(WindowsPathSafety.IsDirectChildOf(Path.Combine(root, "child", "grand"), root));
        Assert.False(WindowsPathSafety.IsDirectChildOf(root + "2", root));
        Assert.False(WindowsPathSafety.IsDirectChildOf(Path.Combine(root, "..", "other"), root));
        Assert.False(WindowsPathSafety.IsDirectChildOf(Path.Combine(root, "child:ads"), root));
        Assert.True(WindowsPathSafety.IsUnderDirectory(Path.Combine(root, "child", "grand"), root));
        Assert.False(WindowsPathSafety.IsUnderDirectory(root + "2", root));
    }

    [Fact]
    public async Task InstanceService_SetInstanceOrder_DeduplicatesAndPreservesMissingProfiles()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var a = (await service.CreateInstanceAsync("Alpha", "1.21.4"))!;
        var b = (await service.CreateInstanceAsync("Beta", "1.21.4"))!;
        var c = (await service.CreateInstanceAsync("Gamma", "1.21.4"))!;

        service.SetInstanceOrder([c.Id, c.Id, "missing-id", a.Id]);

        var ids = service.GetInstances().Select(i => i.Id).ToArray();
        Assert.Equal([c.Id, a.Id, b.Id], ids);
    }

    [Fact]
    public void InstanceService_LoadInstances_RegeneratesHostileIds_InIndexAndDiscoveredMirror()
    {
        using var scope = new TempAppDataScope();
        var indexedDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "instances", "Indexed")).FullName;
        var discoveredDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "instances", "Discovered")).FullName;

        var storeJson = JsonSerializer.Serialize(new InstancesStore
        {
            Instances = [new InstanceModel { Id = "../../evil", Name = "Indexed", Version = "1.21.4", Path = indexedDir }],
            SelectedInstanceId = "../../evil"
        }, LauncherJsonContext.Default.InstancesStore);
        File.WriteAllText(Path.Combine(scope.Dir, "instances.json"), storeJson);

        var mirrorJson = JsonSerializer.Serialize(
            new InstanceModel { Id = "CON", Name = "Discovered", Version = "1.21.4", Path = discoveredDir },
            LauncherJsonContext.Default.InstanceModel);
        File.WriteAllText(Path.Combine(discoveredDir, "instance.json"), mirrorJson);

        using var service = new InstanceService();
        var loaded = service.GetInstances();
        Assert.Equal(2, loaded.Count);
        Assert.All(loaded, inst => Assert.True(WindowsPathSafety.IsValidInstanceId(inst.Id)));
    }

    [Fact]
    public async Task InstanceService_CreateAndRename_SanitizesReservedNames_AndKeepsFamilyContained()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();

        var created = await service.CreateInstanceAsync("CON", "1.21.4");
        Assert.NotNull(created);
        Assert.Equal("_CON", Path.GetFileName(created!.Path));
        Assert.True(WindowsPathSafety.IsDirectChildOf(created.Path, ZenithPaths.InstancesDir));

        var (ok, error) = await service.RenameInstanceAsync(created, "NUL");
        Assert.True(ok, error);
        Assert.Equal("_NUL", Path.GetFileName(created.Path));
        Assert.True(WindowsPathSafety.IsDirectChildOf(created.Path, ZenithPaths.InstancesDir));

        File.WriteAllText(ZenithPaths.ConfigFilePath, """{"SelectedDirectoryMode":"Family"}""");
        var family = await service.CreateInstanceAsync("FamPack", "../../escape");
        Assert.NotNull(family);
        var familiesRoot = Path.Combine(ZenithPaths.SharedRootDir, "families");
        Assert.True(WindowsPathSafety.IsDirectChildOf(family!.Path, familiesRoot));
    }

    [Fact]
    public async Task InstanceService_OwnsDirectory_FailsSafeWhenOtherProfileTargetsAncestorJunction()
    {
        using var scope = new TempAppDataScope();
        var instancesDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "instances")).FullName;
        var targetDir = Directory.CreateDirectory(Path.Combine(instancesDir, "SharedTarget")).FullName;
        var sentinel = Path.Combine(targetDir, "world.dat");
        await File.WriteAllTextAsync(sentinel, "precious", TestContext.Current.CancellationToken);

        var junctionDir = Path.Combine(scope.Dir, "junction_to_instances");
        if (!TryCreateJunction(junctionDir, instancesDir))
            return;

        try
        {
            var storeJson = JsonSerializer.Serialize(new InstancesStore
            {
                Instances =
                [
                    new InstanceModel { Id = "owner1", Name = "Owner", Version = "1.21.4", Path = targetDir },
                    new InstanceModel { Id = "other2", Name = "Other", Version = "1.21.4", Path = Path.Combine(junctionDir, "SharedTarget") }
                ],
                SelectedInstanceId = "owner1"
            }, LauncherJsonContext.Default.InstancesStore);
            await File.WriteAllTextAsync(Path.Combine(scope.Dir, "instances.json"), storeJson, TestContext.Current.CancellationToken);

            using var service = new InstanceService();
            service.DeleteInstance("owner1");

            Assert.True(Directory.Exists(targetDir));
            Assert.Equal("precious", await File.ReadAllTextAsync(sentinel, TestContext.Current.CancellationToken));
        }
        finally
        {
            if (Directory.Exists(junctionDir))
                Directory.Delete(junctionDir, recursive: false);
        }
    }

    [Fact]
    public void InstanceService_SyncFromDiskIfChanged_DoesNotOverwriteCorruptIndex()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var dir = Directory.CreateDirectory(Path.Combine(scope.Dir, "instances", "Alpha")).FullName;
        var indexPath = Path.Combine(scope.Dir, "instances.json");
        File.WriteAllText(indexPath, "{");

        Directory.Delete(dir, recursive: true);
        service.SyncFromDiskIfChanged();

        Assert.Equal("{", File.ReadAllText(indexPath));
    }

    [Fact]
    public void ServersDatService_ReadNbtFile_RejectsDeepNesting_Eof_InvalidList_AndOversizedArrays()
    {
        using var scope = new TempAppDataScope();

        // 1. Deep nesting > 64 compounds
        var deepPath = Path.Combine(scope.Dir, "deep.dat");
        var deep = new List<byte>();
        for (int i = 0; i < 80; i++)
        {
            deep.Add(10); // TAG_Compound
            deep.Add(0); deep.Add(0); // empty name
        }
        for (int i = 0; i < 80; i++) deep.Add(0); // TAG_End
        File.WriteAllBytes(deepPath, deep.ToArray());
        Assert.Null(ServersDatService.ReadNbtFile(deepPath));

        // 2. Truncated compound (EOF before TAG_End)
        var eofPath = Path.Combine(scope.Dir, "eof.dat");
        File.WriteAllBytes(eofPath, [10, 0, 0, 1, 0, 1, (byte)'a']);
        Assert.Null(ServersDatService.ReadNbtFile(eofPath));

        // 3. TagByteArray claiming 10MB inside tiny payload
        var hugeArrPath = Path.Combine(scope.Dir, "huge_arr.dat");
        File.WriteAllBytes(hugeArrPath, [10, 0, 0, 7, 0, 1, (byte)'b', 0x00, 0x98, 0x96, 0x80, 0]);
        Assert.Null(ServersDatService.ReadNbtFile(hugeArrPath));

        // 4. TagList with elemType = TAG_End and count > 0
        var badListPath = Path.Combine(scope.Dir, "bad_list.dat");
        File.WriteAllBytes(badListPath, [10, 0, 0, 9, 0, 1, (byte)'l', 0, 0, 0, 0, 5, 0]);
        Assert.Null(ServersDatService.ReadNbtFile(badListPath));

        // 5. TagIntArray claiming 5,000,000 ints
        var hugeIntArrPath = Path.Combine(scope.Dir, "huge_ints.dat");
        File.WriteAllBytes(hugeIntArrPath, [10, 0, 0, 11, 0, 1, (byte)'i', 0x00, 0x4C, 0x4B, 0x40, 0]);
        Assert.Null(ServersDatService.ReadNbtFile(hugeIntArrPath));
    }

    [Fact]
    public void HostileInstanceId_CannotEscape_FolderOpener_ShortcutIcon_Or_LogSession()
    {
        using var scope = new TempAppDataScope();
        var iconSrc = Path.Combine(scope.Dir, "src.png");
        File.WriteAllBytes(iconSrc, CreateMinimalSkinPngHeader());

        var hostile = new InstanceModel { Id = "../../secret", Path = "", IconPath = iconSrc };
        Assert.Null(FolderOpener.ResolveInstanceFolderPath(hostile));
        Assert.Null(ShortcutIconService.GetOrCreateInstanceIco(hostile));

        var session = new InstanceLogSession(hostile, new List<LogLineItem>(), _ => { });
        var logsDir = Path.Combine(ZenithPaths.AppDataDir, "logs");
        Assert.True(WindowsPathSafety.IsDirectChildOf(session.LogFilePath, logsDir));
    }

    [Fact]
    public void MinecraftSkinLibrary_BlocksTraversal_AndPreservesCorruptIndexWithBackup()
    {
        using var scope = new TempAppDataScope();
        var skinsDir = Directory.CreateDirectory(MinecraftSkinLibrary.SkinsDir).FullName;
        var outsideFile = Path.Combine(scope.Dir, "accounts.json");
        File.WriteAllText(outsideFile, "secret");

        var traversalEntry = new SavedSkinEntry { Id = "t1", Name = "Bad", FileName = @"..\accounts.json" };
        Assert.Throws<InvalidDataException>(() => MinecraftSkinLibrary.GetSkinFilePath(traversalEntry));
        Assert.Null(MinecraftSkinLibrary.ReadBytes(traversalEntry));
        Assert.Throws<InvalidDataException>(() =>
            MinecraftSkinLibrary.GetSkinFilePath(new SavedSkinEntry { Id = "t2", Name = "Ads", FileName = "skin.png:stream" }));

        var indexPath = Path.Combine(skinsDir, "index.json");
        File.WriteAllText(indexPath, "{broken");

        Assert.Throws<IOException>(() => MinecraftSkinLibrary.AddFromBytes(CreateMinimalSkinPngHeader(), "Steve", "classic"));
        Assert.Equal("{broken", File.ReadAllText(indexPath));
        Assert.NotEmpty(Directory.GetFiles(skinsDir, "index.json.*.bak"));

        MinecraftSkinLibrary.Delete("anything");
        Assert.Equal("{broken", File.ReadAllText(indexPath));
        Assert.True(File.Exists(outsideFile));
    }

    [Fact]
    public async Task InstanceEditorFiles_And_WorldContent_EnforceContainment_AndSurfaceDeleteFailure()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var inst = (await service.CreateInstanceAsync("EditorTest", "1.21.4"))!;
        var outsideFile = Path.Combine(scope.Dir, "outside.jar");
        await File.WriteAllTextAsync(outsideFile, "keep", TestContext.Current.CancellationToken);

        var files = new InstanceEditorFiles(inst, service);
        Assert.Throws<InvalidOperationException>(() => files.DeleteMod(outsideFile));
        Assert.True(File.Exists(outsideFile));

        var badIcon = Path.Combine(scope.Dir, "payload.exe");
        await File.WriteAllTextAsync(badIcon, "mz", TestContext.Current.CancellationToken);
        Assert.Throws<InvalidDataException>(() => InstanceEditorFiles.CopyIconFile(inst.Path, badIcon));

        var validIcon = Path.Combine(scope.Dir, "icon.png");
        await File.WriteAllBytesAsync(validIcon, CreateMinimalSkinPngHeader(), TestContext.Current.CancellationToken);
        var copied = InstanceEditorFiles.CopyIconFile(inst.Path, validIcon);
        Assert.Equal(copied, InstanceEditorFiles.CopyIconFile(inst.Path, copied));

        Assert.Throws<ArgumentException>(() => InstanceWorldContent.PackFolder(inst.Path, "../evil"));
        Assert.Throws<ArgumentException>(() => InstanceWorldContent.PackFolder(inst.Path, "CON"));

        var outsidePack = Path.Combine(scope.Dir, "outside.zip");
        await File.WriteAllTextAsync(outsidePack, "keep", TestContext.Current.CancellationToken);
        Assert.Throws<InvalidOperationException>(() =>
            InstanceWorldContent.DeletePack(new InstanceFileEntry { Name = "outside.zip", FullPath = outsidePack }));
        Assert.True(File.Exists(outsidePack));

        var outsideWorld = Directory.CreateDirectory(Path.Combine(scope.Dir, "not_saves")).FullName;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InstanceWorldContent.DeleteWorldAsync(new InstanceFileEntry { Name = "not_saves", FullPath = outsideWorld }));
        Assert.True(Directory.Exists(outsideWorld));

        var realWorld = Directory.CreateDirectory(Path.Combine(inst.Path, "saves", "LockedWorld")).FullName;
        var lockFile = Path.Combine(realWorld, "session.lock");
        using (var held = File.Open(lockFile, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAnyAsync<IOException>(() =>
                InstanceWorldContent.DeleteWorldAsync(new InstanceFileEntry { Name = "LockedWorld", FullPath = realWorld }));
        }
        Assert.True(Directory.Exists(realWorld));
    }

    [Fact]
    public void InterruptedWorldCopyCanBeRetried()
    {
        using var scope = new TempAppDataScope();
        var source = Directory.CreateDirectory(Path.Combine(scope.Dir, "source")).FullName;
        var target = Path.Combine(scope.Dir, "saves", "test");
        var region = Directory.CreateDirectory(Path.Combine(source, "region")).FullName;
        File.WriteAllText(Path.Combine(source, "level.dat"), "world");
        var file = Path.Combine(region, "r.mca");
        using (File.Open(file, FileMode.Create, FileAccess.Write, FileShare.None))
            Assert.ThrowsAny<IOException>(() => FileListViewModel.PublishWorld(source, target));
        Assert.False(Directory.Exists(target));
        FileListViewModel.PublishWorld(source, target);
        Assert.True(File.Exists(Path.Combine(target, "region", "r.mca")));
    }

    [AvaloniaFact]
    public async Task FileListViewModel_BlocksExternalDelete_AndPreservesExistingBackups()
    {
        using var scope = new TempAppDataScope();
        var savesDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "saves")).FullName;
        var worldDir = Directory.CreateDirectory(Path.Combine(savesDir, "MyWorld")).FullName;
        await File.WriteAllTextAsync(Path.Combine(worldDir, "level.dat"), "world-data", TestContext.Current.CancellationToken);

        var outside = Path.Combine(scope.Dir, "keep_me.txt");
        await File.WriteAllTextAsync(outside, "safe", TestContext.Current.CancellationToken);

        var errors = new List<string>();
        using var vm = new FileListViewModel("Worlds", savesDir, false, "", errors.Add, [".zip"], worldTarget: true, kind: InstanceFileKind.World, instancePath: scope.Dir);

        vm.RequestDeleteFile(new InstanceFileEntry { Name = "keep_me.txt", FullPath = outside });
        await vm.ConfirmDeleteFileAsync();
        Assert.True(File.Exists(outside));

        var worldEntry = new InstanceFileEntry { Name = "MyWorld", FullPath = worldDir, IsDirectory = true, Kind = InstanceFileKind.World };
        await vm.BackupFileCommand.ExecuteAsync(worldEntry);
        await vm.BackupFileCommand.ExecuteAsync(worldEntry);

        var backupsDir = Path.Combine(scope.Dir, "backups");
        var zips = Directory.GetFiles(backupsDir, "*.zip");
        Assert.Equal(2, zips.Length);
        using var zip = ZipFile.OpenRead(zips[0]);
        Assert.NotNull(zip.GetEntry("level.dat"));
    }

    [Fact]
    public async Task InstancesViewModel_FinishRenameInstanceAsync_RevertsInvalidNames_AndCommitsValidRename()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var alpha = (await service.CreateInstanceAsync("Alpha", "1.21.4"))!;
        await service.CreateInstanceAsync("Beta", "1.21.4");

        var launchVm = new LaunchViewModel(new FakeLaunchService(), new FakeAccountService(), service, new ConsoleViewModel());
        var vm = new InstancesViewModel(service, new ModLoaderService(), () => launchVm, () => null!, () => null!);

        vm.StartRenameInstance(alpha);
        alpha.Name = "Beta";
        await vm.FinishRenameInstanceAsync(alpha);
        Assert.Equal("Alpha", alpha.Name);

        vm.StartRenameInstance(alpha);
        alpha.Name = "   ";
        await vm.FinishRenameInstanceAsync(alpha);
        Assert.Equal("Alpha", alpha.Name);

        vm.StartRenameInstance(alpha);
        alpha.Name = "CON";
        await vm.FinishRenameInstanceAsync(alpha);
        Assert.Equal("Alpha", alpha.Name);

        vm.StartRenameInstance(alpha);
        alpha.Name = "Gamma";
        await vm.FinishRenameInstanceAsync(alpha);
        Assert.Equal("Gamma", alpha.Name);
        Assert.Equal("Gamma", Path.GetFileName(alpha.Path));
    }
}

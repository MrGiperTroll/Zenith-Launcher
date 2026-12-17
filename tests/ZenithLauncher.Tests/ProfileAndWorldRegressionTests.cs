using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Instances;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Components;

namespace ZenithLauncher.Tests;

public class ProfileAndWorldRegressionTests
{
    private sealed class DelayedRenameInstanceService(InstanceService inner, TaskCompletionSource<(bool ok, string? error)> renameTcs) : IInstanceService
    {
        public TaskCompletionSource RenameStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public event Action? InstancesChanged { add => inner.InstancesChanged += value; remove => inner.InstancesChanged -= value; }
        public event Action<InstanceModel>? InstanceCreated { add => inner.InstanceCreated += value; remove => inner.InstanceCreated -= value; }
        public event Action<string>? InstanceDeleted { add => inner.InstanceDeleted += value; remove => inner.InstanceDeleted -= value; }
        public string? SelectedInstanceId => inner.SelectedInstanceId;
        public IReadOnlyList<InstanceModel> GetInstances() => inner.GetInstances();
        public InstanceModel? GetSelectedInstance() => inner.GetSelectedInstance();
        public void SetSelectedInstance(string id) => inner.SetSelectedInstance(id);
        public Task SaveInstanceAsync(InstanceModel instance) => inner.SaveInstanceAsync(instance);
        public void SaveInstance(InstanceModel instance) => inner.SaveInstance(instance);
        public Task<InstanceModel?> CreateInstanceAsync(string name, string version, string loaderType = "Vanilla", string loaderBuild = "") =>
            inner.CreateInstanceAsync(name, version, loaderType, loaderBuild);
        public void DeleteInstance(string instanceId) => inner.DeleteInstance(instanceId);
        public Task DeleteInstanceAsync(string instanceId) => inner.DeleteInstanceAsync(instanceId);
        public Task<(bool ok, string? error)> RenameInstanceAsync(InstanceModel instance, string newName)
        {
            RenameStarted.TrySetResult();
            return renameTcs.Task;
        }
        public void ReorderInstances(string movedId, string targetId, bool dropAfter, bool save = true) =>
            inner.ReorderInstances(movedId, targetId, dropAfter, save);
        public void SetInstanceOrder(IReadOnlyList<string> orderedIds) => inner.SetInstanceOrder(orderedIds);
        public IDisposable BeginExternalMutationScope() => inner.BeginExternalMutationScope();
        public bool SyncFromDiskIfChanged() => inner.SyncFromDiskIfChanged();
        public void NotifyInstancesChanged() => inner.NotifyInstancesChanged();
    }

    private static byte[] BuildTestLevelDatGzip(string levelName, int gameType, string customTagValue)
    {
        var nbt = new List<byte>();
        static void WriteStr(List<byte> o, string s)
        {
            var b = Encoding.UTF8.GetBytes(s);
            o.Add((byte)(b.Length >> 8));
            o.Add((byte)(b.Length & 0xFF));
            o.AddRange(b);
        }

        nbt.Add(10); WriteStr(nbt, ""); // Root compound
        nbt.Add(10); WriteStr(nbt, "Data"); // Data compound
        nbt.Add(3); WriteStr(nbt, "GameType"); // TAG_Int
        nbt.Add((byte)(gameType >> 24)); nbt.Add((byte)(gameType >> 16)); nbt.Add((byte)(gameType >> 8)); nbt.Add((byte)gameType);
        nbt.Add(8); WriteStr(nbt, "LevelName"); WriteStr(nbt, levelName); // TAG_String
        nbt.Add(8); WriteStr(nbt, "CustomModTag"); WriteStr(nbt, customTagValue); // Unknown tag to preserve
        nbt.Add(0); // End Data
        nbt.Add(0); // End Root

        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            gz.Write(nbt.ToArray());
        return ms.ToArray();
    }

    [Fact]
    public async Task OnInstanceNameLostFocus_SwitchingSelectionDuringAwaitDoesNotCorruptNewSelection()
    {
        using var scope = new TempAppDataScope();
        var realService = new InstanceService();
        var instA = await realService.CreateInstanceAsync("Alpha", "1.21.4", "Vanilla");
        var instB = await realService.CreateInstanceAsync("Beta", "1.21.4", "Vanilla");
        Assert.NotNull(instA);
        Assert.NotNull(instB);

        var renameTcs = new TaskCompletionSource<(bool ok, string? error)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new DelayedRenameInstanceService(realService, renameTcs);
        var launchVm = new LaunchViewModel(new FakeLaunchService(), new FakeAccountService(), realService, new ConsoleViewModel());
        var vm = new InstancesViewModel(delayed, new ModLoaderService(), () => launchVm, () => null!, () => null!);
        vm.Instances.Add(instA!);
        vm.Instances.Add(instB!);

        var loadedA = instA!;
        var loadedB = instB!;
        vm.SelectedInstance = loadedA;
        loadedA.Name = "Alpha Renamed";

        var lostFocusTask = vm.OnInstanceNameLostFocusAsync();
        await delayed.RenameStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // User clicks Beta before RenameInstanceAsync finishes
        vm.SelectedInstance = loadedB;
        renameTcs.SetResult((false, "conflict"));
        await lostFocusTask;

        Assert.Equal("Alpha", loadedA.Name);
        Assert.Equal("Beta", loadedB.Name);
    }

    [Fact]
    public void RenameWorld_PersistsLevelNameInLevelDatAndPreservesOtherTags()
    {
        using var scope = new TempAppDataScope();
        var worldDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "saves", "my_world")).FullName;
        var levelDat = Path.Combine(worldDir, "level.dat");
        File.WriteAllBytes(levelDat, BuildTestLevelDatGzip("Old World", gameType: 1, customTagValue: "keep-me"));

        InstanceWorldContent.RenameWorld(worldDir, "New Survival World");

        var root = ServersDatService.ReadNbtFile(levelDat);
        Assert.NotNull(root);
        var data = Assert.IsType<Dictionary<string, object?>>(root!["Data"]);
        Assert.Equal("New Survival World", data["LevelName"]);
        Assert.Equal(1, data["GameType"]);
        Assert.Equal("keep-me", data["CustomModTag"]);

        var entry = new InstanceFileEntry { Name = "my_world", FullPath = worldDir, IsDirectory = true, Kind = InstanceFileKind.World };
        ContentMetadataReader.Enrich(entry);
        Assert.Equal("New Survival World", entry.Title);
    }

    [Fact]
    public async Task WorldShortcut_IncludesQuickPlaySingleplayerAndRoundTripsIpcCommand()
    {
        var inst = new InstanceModel { Name = "SMP Pack", Version = "1.21.4" };
        var world = new InstanceFileEntry { Name = "SurvivalWorld", Title = "My Survival", Kind = InstanceFileKind.World };

        var quickPlay = InstanceWorldContent.QuickPlayArgument(inst.Version, world);
        Assert.Equal("--quickPlaySingleplayer \"SurvivalWorld\"", quickPlay);

        var shortcutArgs = InstanceShortcutService.BuildShortcutArguments(inst, quickPlay);
        Assert.Equal("--launch \"SMP Pack\" --quickPlaySingleplayer \"SurvivalWorld\"", shortcutArgs);

        var payload = "LAUNCH " +
            Convert.ToBase64String(Encoding.UTF8.GetBytes("SMP Pack")) + " " +
            Convert.ToBase64String(Encoding.UTF8.GetBytes("SurvivalWorld")) + "\n";
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(payload));
        var parsed = await Program.ReadCommandAsync(ms, TestContext.Current.CancellationToken);
        Assert.NotNull(parsed);
        Assert.Equal(["--launch", "SMP Pack", "--quickPlaySingleplayer", "SurvivalWorld"], parsed!);
    }

    [Fact]
    public void ImportWorldZip_HandlesRootLevelDat_SelectsSubdirWithLevelDat_AndIgnoresMacOsx()
    {
        using var scope = new TempAppDataScope();
        var savesDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "saves")).FullName;
        var worldList = new FileListViewModel("Worlds", savesDir, false, "", _ => { }, new[] { ".zip" }, worldTarget: true, kind: InstanceFileKind.World, instancePath: scope.Dir);

        // 1. Archive with level.dat directly at root + __MACOSX
        var rootZip = Path.Combine(scope.Dir, "RootWorld.zip");
        using (var zip = ZipFile.Open(rootZip, ZipArchiveMode.Create))
        {
            using (var s = new StreamWriter(zip.CreateEntry("level.dat").Open())) s.Write("dat");
            using (var s = new StreamWriter(zip.CreateEntry("region/r.0.0.mca").Open())) s.Write("mca");
            using (var s = new StreamWriter(zip.CreateEntry("__MACOSX/._level.dat").Open())) s.Write("junk");
        }

        Assert.True(worldList.ImportWorldZip(rootZip));
        Assert.True(File.Exists(Path.Combine(savesDir, "RootWorld", "level.dat")));
        Assert.True(File.Exists(Path.Combine(savesDir, "RootWorld", "region", "r.0.0.mca")));
        Assert.False(Directory.Exists(Path.Combine(savesDir, "RootWorld", "__MACOSX")));

        // 2. Archive with __MACOSX + decoy folder + real world folder containing level.dat
        var nestedZip = Path.Combine(scope.Dir, "NestedBundle.zip");
        using (var zip = ZipFile.Open(nestedZip, ZipArchiveMode.Create))
        {
            using (var s = new StreamWriter(zip.CreateEntry("__MACOSX/._RealWorld").Open())) s.Write("junk");
            using (var s = new StreamWriter(zip.CreateEntry("A_Notes/readme.txt").Open())) s.Write("notes");
            using (var s = new StreamWriter(zip.CreateEntry("Z_RealWorld/level.dat").Open())) s.Write("dat");
        }

        Assert.True(worldList.ImportWorldZip(nestedZip));
        Assert.True(File.Exists(Path.Combine(savesDir, "Z_RealWorld", "level.dat")));
        Assert.False(Directory.Exists(Path.Combine(savesDir, "__MACOSX")));
        Assert.False(Directory.Exists(Path.Combine(savesDir, "A_Notes")));
    }

    [AvaloniaFact]
    public async Task EditInstanceOverviewRename_RecalculatesIconPathAndRollsBackOnConflict()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        var instA = await service.CreateInstanceAsync("Alpha", "1.21.4", "Vanilla");
        var instB = await service.CreateInstanceAsync("Beta", "1.21.4", "Vanilla");
        Assert.NotNull(instA);
        Assert.NotNull(instB);

        var iconInProfile = Path.Combine(instA!.Path, "icon.png");
        await File.WriteAllTextAsync(iconInProfile, "png-bytes", TestContext.Current.CancellationToken);
        instA.IconPath = iconInProfile;
        await service.SaveInstanceAsync(instA);

        using var mainVm = new MainWindowViewModel(new FakeLaunchService(), service, new FakeAccountService(), initializeDiscordRpc: false);
        using var editVm = new EditInstanceViewModel(instA, mainVm, service);

        // 1. Conflicting name fails and rolls EditableInstanceName back
        editVm.EditableInstanceName = "Beta";
        await editVm.SaveInstanceNameAsync();
        Assert.Equal("Alpha", instA.Name);
        Assert.Equal("Alpha", editVm.EditableInstanceName);
        Assert.True(File.Exists(instA.IconPath));

        // 2. Valid rename moves folder and updates IconPath inside new directory
        var oldPath = instA.Path;
        editVm.EditableInstanceName = "Gamma";
        await editVm.SaveInstanceNameAsync();
        Assert.Equal("Gamma", instA.Name);
        Assert.Equal("Gamma", editVm.EditableInstanceName);
        Assert.NotEqual(oldPath, instA.Path);
        Assert.False(Directory.Exists(oldPath));
        Assert.Equal(Path.Combine(instA.Path, "icon.png"), instA.IconPath);
        Assert.True(File.Exists(instA.IconPath));
    }

    [Fact]
    public async Task InstanceImportService_CopiesFullOverrides_IgnoresMacOsxWrapper_AndUsesPrimaryCurseForgeLoader()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();

        // 1. Modrinth archive wrapped in single root folder + __MACOSX, with custom files in overrides and client-overrides
        var mrZip = Path.Combine(scope.Dir, "WrappedPack.mrpack");
        using (var zip = ZipFile.Open(mrZip, ZipArchiveMode.Create))
        {
            using (var s = new StreamWriter(zip.CreateEntry("__MACOSX/._WrappedPack").Open())) s.Write("junk");
            using (var s = new StreamWriter(zip.CreateEntry("WrappedPack/modrinth.index.json").Open()))
                s.Write("""{"formatVersion":1,"game":"minecraft","versionId":"1.0","name":"Wrapped Pack","dependencies":{"minecraft":"1.21.1","fabric-loader":"0.16.9"},"files":[]}""");
            using (var s = new StreamWriter(zip.CreateEntry("WrappedPack/overrides/emotecraft/wave.emotecraft").Open()))
                s.Write("emote");
            using (var s = new StreamWriter(zip.CreateEntry("WrappedPack/overrides/optionsshaders.txt").Open()))
                s.Write("shaderPack=test");
            using (var s = new StreamWriter(zip.CreateEntry("WrappedPack/client-overrides/custom_client.txt").Open()))
                s.Write("client-only");
        }

        var mrResult = await InstanceImportService.ImportAsync(service, mrZip, TestContext.Current.CancellationToken);
        Assert.Equal(1, mrResult.Imported);
        var mrInst = Assert.Single(service.GetInstances());
        Assert.Equal("Wrapped Pack", mrInst.Name);
        Assert.True(File.Exists(Path.Combine(mrInst.Path, "emotecraft", "wave.emotecraft")));
        Assert.True(File.Exists(Path.Combine(mrInst.Path, "optionsshaders.txt")));
        Assert.True(File.Exists(Path.Combine(mrInst.Path, "custom_client.txt")));

        // 2. CurseForge pack folder with non-primary loader first and primary loader second
        var cfDir = Directory.CreateDirectory(Path.Combine(scope.Dir, "cf_pack")).FullName;
        Directory.CreateDirectory(Path.Combine(cfDir, "overrides", "fancymenu_data"));
        await File.WriteAllTextAsync(Path.Combine(cfDir, "overrides", "fancymenu_data", "layout.txt"), "menu", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Combine(cfDir, "manifest.json"),
            """
            {
              "minecraft": {
                "version": "1.20.1",
                "modLoaders": [
                  { "id": "fabric-0.15.0", "primary": false },
                  { "id": "forge-47.2.0", "primary": true }
                ]
              },
              "manifestType": "minecraftModpack",
              "manifestVersion": 1,
              "name": "Primary Loader Pack",
              "overrides": "overrides",
              "files": []
            }
            """,
            TestContext.Current.CancellationToken);

        var cfResult = await InstanceImportService.ImportAsync(service, cfDir, TestContext.Current.CancellationToken);
        Assert.Equal(1, cfResult.Imported);
        var cfInst = service.GetInstances()[1];
        Assert.Equal("Forge", cfInst.LoaderType);
        Assert.Equal("47.2.0", cfInst.LoaderVersion);
        Assert.True(File.Exists(Path.Combine(cfInst.Path, "fancymenu_data", "layout.txt")));
    }
}

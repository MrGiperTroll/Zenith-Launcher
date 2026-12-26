using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Instances;
using ZenithLauncher.Services.Settings;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Dialogs;

namespace ZenithLauncher.Tests;

public sealed class ReleaseAuditRegressionTests
{
    [Fact]
    public void Bug1_InstanceServerListRemove_RequiresExactIpAndNameMatch()
    {
        using var scope = new TempAppDataScope();
        var root = Directory.CreateDirectory(Path.Combine(scope.Dir, "profile-servers")).FullName;
        var file = InstanceServerList.FilePath(root);
        ServersDatService.Write(file, new List<ServerEntry>
        {
            new() { Name = "Minecraft Server", Ip = "play.alpha.test" },
            new() { Name = "Minecraft Server", Ip = "play.beta.test" }
        });

        var entry = new InstanceFileEntry
        {
            Name = "Minecraft Server",
            Title = "Live MOTD Overwrite",
            Subtitle = "play.beta.test",
            Kind = InstanceFileKind.Server
        };

        InstanceServerList.Remove(root, entry);

        var remaining = ServersDatService.Read(file);
        var kept = Assert.Single(remaining);
        Assert.Equal("Minecraft Server", kept.Name);
        Assert.Equal("play.alpha.test", kept.Ip);
    }

    [Fact]
    public async Task Bug2_DeleteInstance_PartialCleanupFailureDoesNotResurrectProfile()
    {
        using var scope = new TempAppDataScope();
        InstanceModel created;
        using (var svc = new InstanceService())
        {
            created = (await svc.CreateInstanceAsync("LockedProfile", "1.21.4"))!;
        }

        var normalFile = Path.Combine(created.Path, "a-deletable.bin");
        var lockedDir = Directory.CreateDirectory(Path.Combine(created.Path, "z-locked-dir")).FullName;
        var lockedFile = Path.Combine(lockedDir, "z-locked.bin");
        File.WriteAllText(normalFile, "will-be-deleted");
        File.WriteAllText(lockedFile, "blocks-recursive-delete");
        string? stagedLeftover = null;
        var currentUser = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var denyDeleteRule = new System.Security.AccessControl.FileSystemAccessRule(
            currentUser,
            System.Security.AccessControl.FileSystemRights.Delete | System.Security.AccessControl.FileSystemRights.DeleteSubdirectoriesAndFiles,
            System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
            System.Security.AccessControl.PropagationFlags.None,
            System.Security.AccessControl.AccessControlType.Deny);
        var lockedDirInfo = new DirectoryInfo(lockedDir);
        var acl = lockedDirInfo.GetAccessControl();
        acl.AddAccessRule(denyDeleteRule);
        lockedDirInfo.SetAccessControl(acl);

        try
        {
            using var svc = new InstanceService();
            var deletedEvents = new List<string>();
            svc.InstanceDeleted += deletedEvents.Add;

            Assert.Throws<UnauthorizedAccessException>(() => svc.DeleteInstance(created.Id));

            Assert.DoesNotContain(svc.GetInstances(), i => i.Id == created.Id);
            Assert.False(Directory.Exists(created.Path));
            Assert.Contains(created.Id, deletedEvents);

            stagedLeftover = Directory.GetDirectories(scope.Dir, ".deleting-*").FirstOrDefault();
            Assert.NotNull(stagedLeftover);
            // Confirm recursive delete actually started and partially removed files before failing.
            Assert.False(File.Exists(Path.Combine(stagedLeftover!, "a-deletable.bin")));
        }
        finally
        {
            if (stagedLeftover != null && Directory.Exists(stagedLeftover))
            {
                var leftoverLockedDir = Path.Combine(stagedLeftover, "z-locked-dir");
                if (Directory.Exists(leftoverLockedDir))
                {
                    try
                    {
                        var di = new DirectoryInfo(leftoverLockedDir);
                        var diAcl = di.GetAccessControl();
                        diAcl.RemoveAccessRule(denyDeleteRule);
                        di.SetAccessControl(diAcl);
                    }
                    catch { }
                }
                foreach (var f in Directory.GetFiles(stagedLeftover, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                }
                try { Directory.Delete(stagedLeftover, recursive: true); } catch { }
            }
        }

        using var reopened = new InstanceService();
        Assert.DoesNotContain(reopened.GetInstances(), i => i.Id == created.Id);
    }

    [Fact]
    public async Task Bug3_AddToInstanceModInstall_UsesRequiredDependencyGraphAndUnifiedRegistry()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var profile = (await instances.CreateInstanceAsync("Modded", "1.21.4", "Fabric"))!;
        var session = new CatalogProfileSession(instances);
        var project = new CatalogHit
        {
            ProjectId = "mod-root",
            Title = "Root Mod",
            ProjectType = "mod",
            Source = ContentSource.Modrinth
        };
        var picked = new AddVersionOption(
            "root-v1",
            "1.0.0",
            "1.21.4 • fabric",
            "root-mod.jar",
            "https://example.test/root-mod.jar",
            ["1.21.4"],
            ["fabric"],
            IsAuto: false,
            Dependencies: new[]
            {
                new ModrinthDependency { ProjectId = "dep-lib", DependencyType = "required" }
            });

        var downloaded = new List<string>();
        await session.InstallAsync(
            project,
            profile,
            "mod",
            world: null,
            picked,
            apiKey: null,
            status: _ => { },
            ct: TestContext.Current.CancellationToken,
            resolveModOverride: (dep, _) => Task.FromResult<ModrinthVersionDownload?>(
                dep.ProjectId == "dep-lib"
                    ? new ModrinthVersionDownload
                    {
                        Id = "dep-v1",
                        VersionNumber = "2.0.0",
                        FileName = "dep-lib.jar",
                        FileUrl = "https://example.test/dep-lib.jar",
                        GameVersions = ["1.21.4"],
                        Loaders = ["fabric"]
                    }
                    : null),
            downloadModOverride: (file, dest, _) =>
            {
                downloaded.Add(file.FileName);
                File.WriteAllBytes(dest, [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00]);
                return Task.FromResult(true);
            });

        Assert.Equal(new[] { "dep-lib.jar", "root-mod.jar" }, downloaded);
        Assert.True(File.Exists(Path.Combine(profile.Path, "mods", "root-mod.jar")));
        Assert.True(File.Exists(Path.Combine(profile.Path, "mods", "dep-lib.jar")));
        var registry = ContentInstalledRegistry.LoadMap(profile.Path);
        Assert.True(registry.ContainsKey("mod-root"));
        Assert.True(registry.ContainsKey("dep-lib"));
    }

    [Fact]
    public async Task Bug3_AddToInstanceModInstall_FailsCleanlyWhenRequiredDependencyMissing()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var profile = (await instances.CreateInstanceAsync("ModdedFail", "1.21.4", "Fabric"))!;
        var session = new CatalogProfileSession(instances);
        var project = new CatalogHit
        {
            ProjectId = "mod-root",
            Title = "Root Mod",
            ProjectType = "mod",
            Source = ContentSource.Modrinth
        };
        var picked = new AddVersionOption(
            "root-v1",
            "1.0.0",
            "1.21.4 • fabric",
            "root-mod.jar",
            "https://example.test/root-mod.jar",
            ["1.21.4"],
            ["fabric"],
            IsAuto: false,
            Dependencies: new[]
            {
                new ModrinthDependency { ProjectId = "missing-dep", DependencyType = "required" }
            });

        await Assert.ThrowsAsync<InvalidOperationException>(() => session.InstallAsync(
            project,
            profile,
            "mod",
            world: null,
            picked,
            apiKey: null,
            status: _ => { },
            ct: TestContext.Current.CancellationToken,
            resolveModOverride: (_, _) => Task.FromResult<ModrinthVersionDownload?>(null),
            downloadModOverride: (_, _, _) => Task.FromResult(true)));

        Assert.False(File.Exists(Path.Combine(profile.Path, "mods", "root-mod.jar")));
        Assert.Empty(ContentInstalledRegistry.LoadMap(profile.Path));
    }

    [Fact]
    public void Bug4_SelectCompatibleModrinthVersion_NeverFallsBackToWrongGameOrLoader()
    {
        var versions = new List<ModrinthProjectVersion>
        {
            new()
            {
                Id = "v-forge-1201",
                GameVersions = ["1.20.1"],
                Loaders = ["forge"],
                Files = [new ModrinthVersionFile { Filename = "mod-forge.jar", Url = "https://example.test/f.jar", IsPrimary = true }]
            },
            new()
            {
                Id = "v-neoforge-1214",
                GameVersions = ["1.21.4"],
                Loaders = ["neoforge"],
                Files = [new ModrinthVersionFile { Filename = "mod-nf.jar", Url = "https://example.test/nf.jar", IsPrimary = true }]
            }
        };

        Assert.Null(InstanceContentService.SelectCompatibleModrinthVersion(versions, "1.21.4", "Fabric", includeLoaderFilter: true));
        Assert.Null(InstanceContentService.SelectCompatibleModrinthVersion(versions, "1.21.4", "Vanilla", includeLoaderFilter: true));
        Assert.Null(InstanceContentService.SelectCompatibleModrinthVersion(versions, "1.21.1", "NeoForge", includeLoaderFilter: true));

        var exact = InstanceContentService.SelectCompatibleModrinthVersion(versions, "1.21.4", "NeoForge", includeLoaderFilter: true);
        Assert.NotNull(exact);
        Assert.Equal("v-neoforge-1214", exact!.Id);
    }

    [Fact]
    public void Bug5_ServersDatService_EnforcesNbtStringAndIconLengthLimit()
    {
        using var scope = new TempAppDataScope();
        var path = Path.Combine(scope.Dir, "servers.dat");

        var maxIcon = new byte[ServersDatService.MaxIconRawBytes];
        Array.Fill(maxIcon, (byte)0x5A);
        Assert.True(ServersDatService.IsIconWithinNbtLimit(maxIcon));

        ServersDatService.Write(path, new List<ServerEntry>
        {
            new() { Name = "MaxIcon", Ip = "max.test", IconBytes = maxIcon }
        });
        var roundTrip = Assert.Single(ServersDatService.Read(path));
        Assert.Equal(maxIcon.Length, roundTrip.IconBytes.Length);

        var oversizedIcon = new byte[ServersDatService.MaxIconRawBytes + 1];
        Assert.False(ServersDatService.IsIconWithinNbtLimit(oversizedIcon));
        Assert.Throws<InvalidDataException>(() => ServersDatService.Write(path, new List<ServerEntry>
        {
            new() { Name = "TooBig", Ip = "big.test", IconBytes = oversizedIcon }
        }));

        // Oversized non-icon string must also fail without corrupting existing servers.dat
        Assert.Throws<InvalidDataException>(() => ServersDatService.Write(path, new List<ServerEntry>
        {
            new() { Name = "LongMotd", Ip = "motd.test", Motd = new string('x', 70000) }
        }));

        var intact = Assert.Single(ServersDatService.Read(path));
        Assert.Equal("MaxIcon", intact.Name);
    }

    [Fact]
    public void Bug6And7_ServerManagerViewModel_IsolatesDraftIconForNewAndCanceledEdits()
    {
        using var scope = new TempAppDataScope();
        var path = Path.Combine(scope.Dir, "servers.dat");
        var originalIcon = new byte[] { 1, 2, 3, 4 };
        ServersDatService.Write(path, new List<ServerEntry>
        {
            new() { Name = "Existing", Ip = "old.test", IconBytes = originalIcon }
        });

        using var vm = new ServerManagerViewModel(path);
        Assert.Single(vm.Servers);

        // #6: Creating a new server with an icon must add it to Servers and persist its icon
        var newIcon = new byte[] { 10, 20, 30, 40 };
        vm.AddServerCommand.Execute(null);
        vm.EditorName = "Fresh";
        vm.EditorIp = "fresh.test";
        Assert.True(vm.TrySetEditorIconBytes(newIcon));
        vm.SaveEditorCommand.Execute(null);

        Assert.Equal(2, vm.Servers.Count);
        var added = vm.Servers.Single(s => s.Ip == "fresh.test");
        Assert.Equal(newIcon, added.IconBytes);

        // #5 in ViewModel: oversized icon must be rejected
        Assert.False(vm.TrySetEditorIconBytes(new byte[ServersDatService.MaxIconRawBytes + 1]));

        // #7: Canceling edit of an existing server must NOT leave the picked icon mutated on the live entry
        var existing = vm.Servers.Single(s => s.Ip == "old.test");
        vm.EditServerCommand.Execute(existing);
        Assert.True(vm.TrySetEditorIconBytes(new byte[] { 99, 98, 97 }));
        vm.CancelEditCommand.Execute(null);

        Assert.Equal(originalIcon, existing.IconBytes);
    }

    [Fact]
    public async Task Bug8_ClearCacheAsync_CountsOnlySuccessfullyDeletedFiles()
    {
        using var scope = new TempAppDataScope();
        var cacheDir = Directory.CreateDirectory(Path.Combine(ZenithPaths.AppDataDir, "cache")).FullName;
        var removable = Path.Combine(cacheDir, "removable.bin");
        var locked = Path.Combine(cacheDir, "locked.bin");
        File.WriteAllBytes(removable, new byte[128]);
        File.WriteAllBytes(locked, new byte[256]);

        using var lockStream = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var freed = await SettingsMaintenance.ClearCacheAsync();

        Assert.Equal(128, freed);
        Assert.False(File.Exists(removable));
        Assert.True(File.Exists(locked));
    }
}

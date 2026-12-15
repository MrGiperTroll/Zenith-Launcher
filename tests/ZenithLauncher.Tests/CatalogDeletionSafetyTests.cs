using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Items;

namespace ZenithLauncher.Tests;

public class CatalogDeletionSafetyTests
{
    private static ModrinthProjectItemViewModel Sodium() => new()
    {
        ProjectId = "AANobbMI", Slug = "sodium", Title = "Sodium", ProjectType = "mod"
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PackRemoval_NeverDeletesByNameOrBulkDeletesDuplicates(bool duplicate)
    {
        using var scope = new TempAppDataScope();
        using var svc = new InstanceService();
        var installed = (await svc.CreateInstanceAsync("Renamed", "1.21"))!;
        var copy = (await svc.CreateInstanceAsync("Test Pack", "1.21"))!;
        var unrelated = (await svc.CreateInstanceAsync("test-pack", "1.21"))!;
        installed.ModpackId = "PackId";
        copy.ModpackId = duplicate ? "PackId" : "different";
        unrelated.ModpackId = "test-pack";
        using var vm = new ModpacksBrowserViewModel(svc, new ModLoaderService());
        using var project = new ModrinthProjectItemViewModel
        {
            ProjectId = "PackId", Slug = "test-pack", Title = "Test Pack", ProjectType = "modpack", IsInstalled = true
        };
        vm.DeleteOrInstallCommand.Execute(project);
        await vm.ConfirmDeleteCommand.ExecuteAsync(null);
        Assert.True(Directory.Exists(copy.Path));
        Assert.True(Directory.Exists(unrelated.Path));
        Assert.Equal(duplicate, Directory.Exists(installed.Path));
        Assert.Equal(duplicate, project.IsInstalled);
    }

    [Fact]
    public void ExactNamesOnly_ProtectRelatedModsAndSupportDisabledFiles()
    {
        using var scope = new TempAppDataScope();
        using var project = Sodium();
        var mods = Directory.CreateDirectory(Path.Combine(scope.Dir, "mods")).FullName;
        var extra = Path.Combine(mods, "sodium-extra.jar");
        var api = Path.Combine(mods, "sodium-options-api.jar.disabled");
        var target = Path.Combine(mods, "sodium.jar.disabled");
        foreach (var f in new[] { extra, api, target }) File.WriteAllText(f, "jar");
        Assert.Equal(target, Assert.Single(InstanceContentService.FindMatchingProjectFiles(mods, project, null)));
        Assert.True(ContentInstalledRegistry.DeleteInstalledProject(scope.Dir, ContentType.Mod, "", project));
        Assert.False(File.Exists(target));
        Assert.False(ContentInstalledRegistry.DeleteInstalledProject(scope.Dir, ContentType.Mod, "", project));
        ContentInstalledRegistry.UpdateInstalledFlags(scope.Dir, ContentType.Mod, "", new[] { project });
        Assert.False(project.IsInstalled);
        Assert.True(File.Exists(extra));
        Assert.True(File.Exists(api));
        Assert.Equal(extra, Assert.Single(InstanceContentService.FindMatchingProjectFiles(mods, project, new[] { "sodium-extra.jar" })));
    }

    [Fact]
    public void LockedFile_RemainsRegisteredUntilDeletionSucceeds()
    {
        using var scope = new TempAppDataScope();
        using var project = Sodium();
        var mods = Directory.CreateDirectory(Path.Combine(scope.Dir, "mods")).FullName;
        var file = Path.Combine(mods, "sodium-1.jar");
        File.WriteAllText(file, "jar");
        ContentInstalledRegistry.MarkInstalled(scope.Dir, project.ProjectId, Path.GetFileName(file));
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => ContentInstalledRegistry.DeleteInstalledProject(scope.Dir, ContentType.Mod, "", project));
            Assert.Equal("sodium-1.jar", ContentInstalledRegistry.LoadMap(scope.Dir)[project.ProjectId]);
        }
        Assert.True(ContentInstalledRegistry.DeleteInstalledProject(scope.Dir, ContentType.Mod, "", project));
        Assert.False(File.Exists(file));
        Assert.Empty(ContentInstalledRegistry.LoadMap(scope.Dir));
    }

    [Fact]
    public async Task SameNumericId_OnlyDeletesConfirmedCatalogSource()
    {
        using var scope = new TempAppDataScope();
        using var svc = new InstanceService();
        var a = (await svc.CreateInstanceAsync("CF", "1.21"))!;
        var b = (await svc.CreateInstanceAsync("MR", "1.21"))!;
        a.ModpackId = b.ModpackId = "12345678";
        a.ModpackSource = ContentSource.CurseForge;
        b.ModpackSource = ContentSource.Modrinth;
        await svc.SaveInstanceAsync(a);
        await svc.SaveInstanceAsync(b);
        using var vm = new ModpacksBrowserViewModel(svc, new ModLoaderService());
        using var project = new ModrinthProjectItemViewModel
        {
            ProjectId = a.ModpackId, Source = ContentSource.CurseForge, ProjectType = "modpack", IsInstalled = true
        };
        vm.DeleteOrInstallCommand.Execute(project);
        await vm.ConfirmDeleteCommand.ExecuteAsync(null);
        Assert.False(Directory.Exists(a.Path));
        Assert.True(Directory.Exists(b.Path));
        using var reopened = new InstanceService();
        Assert.Equal(ContentSource.Modrinth, Assert.Single(reopened.GetInstances()).ModpackSource);
    }

    [Fact]
    public async Task ConfirmDelete_RejectsInstallationChangedDuringPrompt()
    {
        using var scope = new TempAppDataScope();
        using var svc = new InstanceService();
        var old = (await svc.CreateInstanceAsync("Old", "1.21"))!;
        old.ModpackId = "PackId";
        using var vm = new ModpacksBrowserViewModel(svc, new ModLoaderService());
        using var project = new ModrinthProjectItemViewModel
        {
            ProjectId = "PackId", ProjectType = "modpack", IsInstalled = true
        };
        vm.DeleteOrInstallCommand.Execute(project);
        await svc.DeleteInstanceAsync(old.Id);
        var replacement = (await svc.CreateInstanceAsync("New", "1.21"))!;
        replacement.ModpackId = project.ProjectId;
        await vm.ConfirmDeleteCommand.ExecuteAsync(null);
        Assert.True(Directory.Exists(replacement.Path));
    }

    [Fact]
    public async Task TargetCommand_LockedFileDoesNotReportSuccess()
    {
        using var scope = new TempAppDataScope();
        using var svc = new InstanceService();
        var inst = (await svc.CreateInstanceAsync("Fabric", "1.21", "Fabric"))!;
        using var vm = new ModpacksBrowserViewModel(svc, new ModLoaderService());
        vm.EnterInstanceContext(inst, contentType: "mod", reload: false);
        using var project = Sodium();
        project.IsInstalled = true;
        var folder = Directory.CreateDirectory(Path.Combine(inst.Path, "mods")).FullName;
        var path = Path.Combine(folder, "sodium-1.jar");
        ContentInstalledRegistry.MarkInstalled(inst.Path, project.ProjectId, Path.GetFileName(path));
        using var held = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        vm.DeleteOrInstallCommand.Execute(project);
        await vm.ConfirmDeleteCommand.ExecuteAsync(null);
        Assert.True(project.IsInstalled);
        Assert.NotEqual(string.Format(L10n.T("cb_deleted"), project.Title), vm.StatusText);
        Assert.Equal(Path.GetFileName(path), ContentInstalledRegistry.LoadMap(inst.Path)[project.ProjectId]);
    }
}

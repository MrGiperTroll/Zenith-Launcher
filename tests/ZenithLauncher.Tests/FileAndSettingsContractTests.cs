using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Pages;

namespace ZenithLauncher.Tests;

public sealed class FileAndSettingsContractTests
{
    [AvaloniaFact]
    public async Task ToggleCollisionPreservesTheIdentityAndContentsOfBothFiles()
    {
        using var scope = new TempAppDataScope();
        var folder = Directory.CreateDirectory(Path.Combine(scope.Dir, "mods")).FullName;
        var enabled = Path.Combine(folder, "demo.jar");
        var disabled = enabled + ".disabled";
        File.WriteAllText(enabled, "enabled bytes");
        File.WriteAllText(disabled, "disabled bytes");
        var messages = new List<string>();
        using var vm = new FileListViewModel("Mods", folder, true, "", messages.Add,
            new[] { ".jar" });
        await vm.RefreshAsync();

        var first = vm.Entries.Single(e => e.IsEnabled);
        var second = vm.Entries.Single(e => !e.IsEnabled);
        vm.ToggleFileCommand.Execute(first);
        vm.ToggleFileCommand.Execute(second);

        Assert.Equal(enabled, first.FullPath);
        Assert.True(first.IsEnabled);
        Assert.Equal(disabled, second.FullPath);
        Assert.False(second.IsEnabled);
        Assert.Equal("enabled bytes", File.ReadAllText(enabled));
        Assert.Equal("disabled bytes", File.ReadAllText(disabled));
        Assert.Equal(2, messages.Count);

        File.Delete(disabled);
        vm.ToggleFileCommand.Execute(first);
        Assert.Equal(disabled, first.FullPath);
        Assert.False(first.IsEnabled);
        Assert.Equal("enabled bytes", File.ReadAllText(disabled));
    }

    [Fact]
    public void WorldImportRequiresExactlyOneWorldRatherThanAnArbitraryFolder()
    {
        using var scope = new TempAppDataScope();
        var saves = Directory.CreateDirectory(Path.Combine(scope.Dir, "saves")).FullName;
        using var vm = new FileListViewModel("Worlds", saves, false, "", _ => { },
            new[] { ".zip" }, worldTarget: true, kind: InstanceFileKind.World);
        var invalid = MakeArchive(scope.Dir, "invalid.zip", "notes/readme.txt");
        var ambiguous = MakeArchive(scope.Dir, "ambiguous.zip", "A/level.dat", "B/level.dat");
        Assert.False(vm.ImportWorldZip(invalid));
        Assert.False(vm.ImportWorldZip(ambiguous));
        Assert.Empty(Directory.GetFileSystemEntries(saves));

        var valid = MakeArchive(scope.Dir, "valid.zip", "wrapper/export/MyWorld/level.dat", "notes/readme.txt");
        Assert.True(vm.ImportWorldZip(valid));
        Assert.True(File.Exists(Path.Combine(saves, "MyWorld", "level.dat")));
        Assert.Single(Directory.GetDirectories(saves));
    }

    [AvaloniaFact]
    public async Task FileListSearchAndSortRespectDisplayedModTitlesAndFileNames()
    {
        using var scope = new TempAppDataScope();
        var mods = Directory.CreateDirectory(Path.Combine(scope.Dir, "mods")).FullName;
        WriteMod(mods, "a.jar", "Zulu Mod");
        WriteMod(mods, "z.jar", "Alpha Mod");
        using var vm = new FileListViewModel("Mods", mods, true, "", _ => { },
            new[] { ".jar" }, kind: InstanceFileKind.Mod, instancePath: scope.Dir);
        await vm.RefreshAsync();
        Assert.Equal(new[] { "Alpha Mod", "Zulu Mod" }, vm.Entries.Select(e => e.Title));

        vm.SearchQuery = "alpha";
        vm.SelectedSortOption = "Last modified"; // Reapply immediately, without a wall-clock delay.
        Assert.Equal("z.jar", Assert.Single(vm.Entries).Name);
        vm.SearchQuery = "a.jar";
        vm.SelectedSortOption = "Name";
        Assert.Equal("Zulu Mod", Assert.Single(vm.Entries).Title);
    }

    [AvaloniaFact]
    public void LocalizedFullscreenSearchKeepsItsParentVisible()
    {
        using var scope = new TempAppDataScope();
        var previous = L10n.CurrentDisplay;
        try
        {
            var vm = new LauncherSettingsViewModel(new ThemeSettingsViewModel());
            L10n.ApplyDisplay("English");
            vm.SettingsSearchQuery = "fullscreen";
            Assert.True(vm.IsSearchFullscreenVisible);
            Assert.True(vm.IsSearchResolutionVisible);
            Assert.False(vm.IsSearchMemoryVisible);

            L10n.ApplyDisplay("Deutsch");
            vm.SettingsSearchQuery = L10n.T("set_fullscreen");
            Assert.True(vm.IsSearchFullscreenVisible);
            Assert.True(vm.IsSearchResolutionVisible);

            vm.SettingsSearchQuery = L10n.T("set_language");
            Assert.True(vm.IsSearchLanguageVisible);
            Assert.True(vm.IsSearchAppearanceVisible);
        }
        finally { L10n.ApplyDisplay(previous); }
    }

    private static string MakeArchive(string folder, string name, params string[] entries)
    {
        var path = Path.Combine(folder, name);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var nameInArchive in entries)
        {
            using var writer = new StreamWriter(archive.CreateEntry(nameInArchive).Open());
            writer.Write("fixture");
        }
        return path;
    }

    private static void WriteMod(string folder, string file, string title)
    {
        using var zip = ZipFile.Open(Path.Combine(folder, file), ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open());
        writer.Write(System.Text.Json.JsonSerializer.Serialize(new { id = "fixture", name = title, version = "1.0" }));
    }
}

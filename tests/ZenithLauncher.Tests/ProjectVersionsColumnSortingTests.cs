using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Tests;

public class ProjectVersionsColumnSortingTests
{
    private static ModpacksBrowserViewModel CreateBrowser(IEnumerable<ModrinthProjectVersion> versions)
    {
        var browser = new ModpacksBrowserViewModel(new InstanceService(), new ModLoaderService());
        typeof(ModpacksBrowserViewModel)
            .GetField("_allVersions", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(browser, versions.ToList());
        return browser;
    }

    private static ModrinthProjectVersion[] Versions() => new[]
    {
        new ModrinthProjectVersion { Id = "a", Name = "keep", VersionNumber = "1.9", GameVersions = new[] { "1.9" }, Loaders = new[] { "forge" }, DatePublished = new DateTime(2026, 1, 3), Downloads = 20 },
        new ModrinthProjectVersion { Id = "b", Name = "keep", VersionNumber = "1.10", GameVersions = new[] { "1.10" }, Loaders = new[] { "fabric" }, DatePublished = new DateTime(2026, 1, 1), Downloads = 100 },
        new ModrinthProjectVersion { Id = "c", Name = "other", VersionNumber = "2.0", GameVersions = new[] { "1.21" }, Loaders = new[] { "neoforge" }, DatePublished = new DateTime(2026, 1, 2), Downloads = 3 }
    };

    [Theory]
    [InlineData("version", "a,b,c", "c,b,a", 180)]
    [InlineData("gameVersion", "a,b,c", "c,b,a", 180)]
    [InlineData("platform", "b,a,c", "c,a,b", 180)]
    [InlineData("published", "b,c,a", "a,c,b", 180)]
    [InlineData("downloads", "b,a,c", "c,a,b", 0)]
    public void EveryColumn_TogglesBothDirectionsAndIndicator(string column, string first, string second, double angle)
    {
        using var scope = new TempAppDataScope();
        using var browser = CreateBrowser(Versions());
        browser.SortVersionsCommand.Execute(column);
        Assert.Equal(first, string.Join(",", browser.VersionList.Select(v => v.Id)));
        Assert.Equal(angle, browser.VersionSortAngle);
        Assert.Equal(1, new[] { browser.IsVersionNumberSort, browser.IsGameVersionSort, browser.IsVersionPlatformSort,
            browser.IsVersionPublishedSort, browser.IsVersionDownloadsSort }.Count(active => active));
        browser.SortVersionsCommand.Execute(column);
        Assert.Equal(second, string.Join(",", browser.VersionList.Select(v => v.Id)));
        Assert.Equal(angle == 0 ? 180d : 0d, browser.VersionSortAngle);
    }

    [Fact]
    public void DefaultOrder_IsNewestPublishedFirst()
    {
        using var scope = new TempAppDataScope();
        using var browser = CreateBrowser(Versions());
        Assert.True(browser.IsVersionPublishedSort);
        Assert.Equal(0d, browser.VersionSortAngle);
        Assert.Equal(new[] { "a", "c", "b" }, browser.VersionList.Select(v => v.Id));
    }

    [Fact]
    public void Sorting_HappensBeforePagingAndResetsPage()
    {
        using var scope = new TempAppDataScope();
        using var browser = CreateBrowser(Enumerable.Range(0, 20).Select(i => new ModrinthProjectVersion
        {
            Id = i.ToString(), Downloads = i
        }));
        browser.CurrentVersionPage = 2;
        var changed = new List<string?>();
        browser.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        browser.SortVersionsCommand.Execute("downloads");
        Assert.Equal(1, browser.CurrentVersionPage);
        Assert.Equal(Enumerable.Range(5, 15).Reverse().Select(i => i.ToString()), browser.VersionList.Select(v => v.Id));
        Assert.Contains(nameof(browser.VersionList), changed);
        Assert.Contains(nameof(browser.VersionSortAngle), changed);
        browser.GoToVersionPage(2);
        Assert.Equal(new[] { "4", "3", "2", "1", "0" }, browser.VersionList.Select(v => v.Id));
    }

    [Fact]
    public void Sorting_PreservesFilteringAndIgnoresUnknownColumns()
    {
        using var scope = new TempAppDataScope();
        using var browser = CreateBrowser(Versions());
        browser.VersionFilter = "keep";
        browser.SortVersionsCommand.Execute("downloads");
        Assert.Equal(new[] { "b", "a" }, browser.VersionList.Select(v => v.Id));
        browser.SortVersionsCommand.Execute("unknown");
        Assert.True(browser.IsVersionDownloadsSort);
        Assert.Equal(new[] { "b", "a" }, browser.VersionList.Select(v => v.Id));
    }

    [Fact]
    public void EqualSortValues_HaveDeterministicIdTieBreakers()
    {
        using var scope = new TempAppDataScope();
        using var browser = CreateBrowser(new[]
        {
            new ModrinthProjectVersion { Id = "z", Downloads = 10 },
            new ModrinthProjectVersion { Id = "a", Downloads = 10 }
        });
        browser.SortVersionsCommand.Execute("downloads");
        Assert.Equal(new[] { "a", "z" }, browser.VersionList.Select(v => v.Id));
        browser.SortVersionsCommand.Execute("downloads");
        Assert.Equal(new[] { "a", "z" }, browser.VersionList.Select(v => v.Id));
    }
}

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Items;
using ZenithLauncher.Views.Catalog;
using ZenithLauncher.Views.Pages;

namespace ZenithLauncher.Tests;

public class CatalogAuthorHeaderRegressionTests
{
    [AvaloniaFact]
    public void AuthorLink_RendersAuthorString_AndLeavesInstalledDeleteHoverIntact()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        using var main = new MainWindowViewModel(new FakeLaunchService(), service,
            new FakeAccountService(), initializeDiscordRpc: false);
        var project = new ModrinthProjectItemViewModel
        {
            ProjectId = "author-regression", Title = "Example", Author = "ExampleAuthor",
            IsInstalled = true
        };
        main.ModpacksBrowser.Results.Add(project);
        var view = new ModpacksView { DataContext = main };
        var window = new Window { DataContext = main, Content = view, Width = 1000, Height = 700 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var author = view.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Classes.Contains("authorLinkBtn") && ReferenceEquals(b.DataContext, project));
            Assert.Equal(project.Author, Assert.IsType<string>(author.Content));
            Assert.Equal(project.Author, author.CommandParameter);
            Assert.Same(main.ModpacksBrowser.OpenAuthorProfileCommand, author.Command);
            var rendered = author.GetVisualDescendants().OfType<TextBlock>().ToList();
            Assert.Contains(rendered, text => text.Text == project.Author);
            Assert.DoesNotContain(rendered, text => text.Text == "Avalonia.Controls.TextBlock");

            var install = view.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Classes.Contains("installedBtn") && ReferenceEquals(b.DataContext, project));
            Assert.Equal(L10n.T("mi_installed"), install.Content);
            project.IsHovered = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(L10n.T("mi_delete"), install.Content);
            project.IsHovered = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(L10n.T("mi_installed"), install.Content);
            Assert.Same(main.ModpacksBrowser.DeleteOrInstallCommand, install.Command);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DetachedDetails_RefreshFromRegistry_AndHeaderKeepsExistingAction()
    {
        using var scope = new TempAppDataScope();
        using var service = new InstanceService();
        using var browser = new ModpacksBrowserViewModel(service, new ModLoaderService());
        var root = Path.Combine(scope.Dir, "header-instance");
        Directory.CreateDirectory(Path.Combine(root, "mods"));
        var artifact = Path.Combine(root, "mods", "example.jar");
        File.WriteAllText(artifact, "fixture");
        var instance = new InstanceModel
        {
            Id = "header-instance", Name = "Header", Path = root,
            Version = "1.20.1", LoaderType = "Forge"
        };
        browser.EnterInstanceContext(instance, "mod", reload: false);
        var project = new ModrinthProjectItemViewModel
        {
            ProjectId = "header-example", Title = "Example", Author = "ExampleAuthor",
            InstalledVersion = "1.0", InstalledGameVersion = "1.20.1"
        };
        ContentInstalledRegistry.MarkInstalled(root, project.ProjectId, "example.jar", ContentSource.Modrinth);
        // Select a deep-link item without issuing a remote details request.
        var loading = typeof(ModpacksBrowserViewModel).GetField("_isLoadingByProjectId",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        loading.SetValue(browser, true);
        try { browser.SelectedProject = project; }
        finally { loading.SetValue(browser, false); }
        Assert.Empty(browser.Results);
        await browser.UpdateInstalledFlagsAsync();
        Assert.True(project.IsInstalled);
        Assert.Equal("1.0", project.InstalledVersion);

        var header = new ProjectHeaderControl { DataContext = browser };
        var window = new Window { Content = header, Width = 1000, Height = 240 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var action = header.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Classes.Contains("actionBtn"));
            Assert.Contains("installed", action.Classes);
            Assert.Equal(L10n.T("mi_installed"), action.Content);
            browser.IsDetailsInstallButtonHovered = true;
            Assert.Equal(L10n.T("mi_reinstall"), action.Content);
            Assert.Same(browser.MainActionCommand, action.Command);

            browser.SelectedVersionForDetails = new ModrinthProjectVersion { VersionNumber = "2.0" };
            browser.IsDetailsInstallButtonHovered = false;
            Assert.Equal(L10n.T("mi_installed"), action.Content);
            browser.IsDetailsInstallButtonHovered = true;
            Assert.Equal(L10n.T("mi_install"), action.Content);
            project.InstalledVersion = "2.0";
            Assert.Equal(L10n.T("mi_reinstall"), action.Content);
            project.IsInstalling = true;
            browser.IsDetailsInstallButtonHovered = true;
            Assert.Contains("installing", action.Classes);
            Assert.Equal(L10n.T("btn_cancel"), action.Content);
            project.IsInstalling = false;
            browser.IsDetailsInstallButtonHovered = false;

            File.Delete(artifact);
            await browser.UpdateInstalledFlagsAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.False(project.IsInstalled);
            Assert.Empty(project.InstalledVersion);
            Assert.Empty(project.InstalledGameVersion);
            Assert.DoesNotContain("installed", action.Classes);
            Assert.Equal(L10n.T("mi_install"), action.Content);
        }
        finally { window.Close(); }
    }
}

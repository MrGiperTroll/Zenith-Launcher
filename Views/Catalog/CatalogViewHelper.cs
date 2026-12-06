using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using ZenithLauncher.Models;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Views.Catalog;

internal static class CatalogViewHelper
{
    public static bool GetIsVersionDetailActive(object? dataContext) => dataContext switch
    {
        ContentBrowserViewModel cb => cb.IsVersionDetailActive,
        ModpacksBrowserViewModel mp => mp.IsVersionDetailActive,
        _ => false
    };

    public static string GetSelectedDetailTab(object? dataContext) => dataContext switch
    {
        ContentBrowserViewModel cb => cb.SelectedDetailTab,
        ModpacksBrowserViewModel mp => mp.SelectedDetailTab,
        _ => string.Empty
    };

    public static ModrinthProjectVersion? GetActiveDetailVersion(object? dataContext) => dataContext switch
    {
        ContentBrowserViewModel cb => cb.SelectedDetailVersion,
        ModpacksBrowserViewModel mp => mp.SelectedDetailVersion,
        _ => null
    };

    public static void SetInstallButtonHovered(object? dataContext, bool isHovered)
    {
        if (dataContext is ContentBrowserViewModel cbVm)
            cbVm.IsDetailsInstallButtonHovered = isHovered;
        else if (dataContext is ModpacksBrowserViewModel mpVm)
            mpVm.IsDetailsInstallButtonHovered = isHovered;
    }

    public static void OpenVersionDetail(object? dataContext, object? sender)
    {
        if (sender is not Control { DataContext: ModrinthProjectVersion version }) return;
        if (dataContext is ContentBrowserViewModel cbVm)
            cbVm.OpenVersionDetailCommand.Execute(version);
        else if (dataContext is ModpacksBrowserViewModel mpVm)
            mpVm.OpenVersionDetailCommand.Execute(version);
    }

    public static void DownloadVersion(object? dataContext, object? sender)
    {
        if (sender is not Control { DataContext: ModrinthProjectVersion version }) return;
        if (dataContext is ContentBrowserViewModel cbVm)
            cbVm.DownloadVersionCommand.Execute(version);
        else if (dataContext is ModpacksBrowserViewModel mpVm)
            mpVm.DownloadVersionCommand.Execute(version);
    }

    public static void GoToVersionPage(object? dataContext, object? sender)
    {
        if (sender is not Control { DataContext: PaginationPageItem item } || item.IsEllipsis || item.PageNumber <= 0) return;
        if (dataContext is ContentBrowserViewModel cbVm)
            cbVm.GoToVersionPageCommand.Execute(item.PageNumber);
        else if (dataContext is ModpacksBrowserViewModel mpVm)
            mpVm.GoToVersionPageCommand.Execute(item.PageNumber);
    }

    public static void PrevVersionPage(object? dataContext)
    {
        if (dataContext is ContentBrowserViewModel cbVm)
            cbVm.PrevVersionPageCommand.Execute(null);
        else if (dataContext is ModpacksBrowserViewModel mpVm)
            mpVm.PrevVersionPageCommand.Execute(null);
    }

    public static void NextVersionPage(object? dataContext)
    {
        if (dataContext is ContentBrowserViewModel cbVm)
            cbVm.NextVersionPageCommand.Execute(null);
        else if (dataContext is ModpacksBrowserViewModel mpVm)
            mpVm.NextVersionPageCommand.Execute(null);
    }

    public static void OpenGalleryModal(object? dataContext, object? sender)
    {
        if (sender is not Control { DataContext: ModrinthGalleryItem item }) return;
        if (dataContext is ContentBrowserViewModel cbVm)
            cbVm.OpenGalleryModalCommand.Execute(item);
        else if (dataContext is ModpacksBrowserViewModel mpVm)
            mpVm.OpenGalleryModalCommand.Execute(item);
    }

    public static void ZoomGalleryModal(object? dataContext, PointerWheelEventArgs e)
    {
        if (dataContext is ContentBrowserViewModel cbVm)
        {
            if (e.Delta.Y > 0) cbVm.GalleryZoomInCommand.Execute(null);
            else if (e.Delta.Y < 0) cbVm.GalleryZoomOutCommand.Execute(null);
            e.Handled = true;
        }
        else if (dataContext is ModpacksBrowserViewModel mpVm)
        {
            if (e.Delta.Y > 0) mpVm.GalleryZoomInCommand.Execute(null);
            else if (e.Delta.Y < 0) mpVm.GalleryZoomOutCommand.Execute(null);
            e.Handled = true;
        }
    }

    public static void OpenAuthorProfile(object? dataContext, object? sender)
    {
        string? author = null;
        if (sender is Control { Tag: string tagStr } && !string.IsNullOrWhiteSpace(tagStr))
            author = tagStr;
        else if (sender is Control { DataContext: ModrinthTeamMember member })
            author = member.Username;
        else if (sender is Control { DataContext: ModrinthProjectVersion version })
            author = version.AuthorName;
        else if (dataContext is ContentBrowserViewModel cbVm)
            author = cbVm.DetailsProject?.Author;
        else if (dataContext is ModpacksBrowserViewModel mpVm)
            author = mpVm.DetailsProject?.Author;

        if (string.IsNullOrWhiteSpace(author)) return;

        if (dataContext is ContentBrowserViewModel cb)
            cb.OpenAuthorProfileCommand.Execute(author);
        else if (dataContext is ModpacksBrowserViewModel mp)
            mp.OpenAuthorProfileCommand.Execute(author);
    }

    public static async Task CopyTextToClipboardAsync(Control source, string text)
    {
        try
        {
            var topLevel = TopLevel.GetTopLevel(source);
            if (topLevel?.Clipboard != null)
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.CreateText(text));
                await topLevel.Clipboard.SetDataAsync(transfer);
            }
        }
        catch { }
    }
}

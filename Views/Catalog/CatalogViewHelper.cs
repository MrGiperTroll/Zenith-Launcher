using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Views.Catalog;

internal static class CatalogViewHelper
{
    public static bool GetIsVersionDetailActive(object? dataContext) =>
        dataContext is ModpacksBrowserViewModel mp && mp.IsVersionDetailActive;

    public static string GetSelectedDetailTab(object? dataContext) =>
        dataContext is ModpacksBrowserViewModel mp ? mp.SelectedDetailTab : string.Empty;

    public static ModrinthProjectVersion? GetActiveDetailVersion(object? dataContext) =>
        dataContext is ModpacksBrowserViewModel mp ? mp.SelectedDetailVersion : null;

    public static void SetInstallButtonHovered(object? dataContext, bool isHovered)
    {
        if (dataContext is ModpacksBrowserViewModel mpVm)
            mpVm.IsDetailsInstallButtonHovered = isHovered;
    }

    public static void OpenVersionDetail(object? dataContext, object? sender)
    {
        if (sender is not Control { DataContext: ModrinthProjectVersion version }) return;
        if (dataContext is ModpacksBrowserViewModel mpVm)
            mpVm.OpenVersionDetailCommand.Execute(version);
    }

    public static void DownloadVersion(object? dataContext, object? sender)
    {
        if (sender is not Control { DataContext: ModrinthProjectVersion version }) return;
        if (dataContext is ModpacksBrowserViewModel mpVm)
            mpVm.DownloadVersionCommand.Execute(version);
    }

    public static void GoToVersionPage(object? dataContext, object? sender)
    {
        if (sender is not Control { DataContext: PaginationPageItem item } || item.IsEllipsis || item.PageNumber <= 0) return;
        if (dataContext is ModpacksBrowserViewModel mpVm)
            mpVm.GoToVersionPageCommand.Execute(item.PageNumber);
    }

    public static void PrevVersionPage(object? dataContext)
    {
        if (dataContext is ModpacksBrowserViewModel mpVm)
            mpVm.PrevVersionPageCommand.Execute(null);
    }

    public static void NextVersionPage(object? dataContext)
    {
        if (dataContext is ModpacksBrowserViewModel mpVm)
            mpVm.NextVersionPageCommand.Execute(null);
    }

    public static void OpenGalleryModal(object? dataContext, object? sender)
    {
        if (sender is not Control { DataContext: ModrinthGalleryItem item }) return;
        if (dataContext is ModpacksBrowserViewModel mpVm)
            mpVm.OpenGalleryModalCommand.Execute(item);
    }

    public static void ZoomGalleryModal(object? dataContext, PointerWheelEventArgs e)
    {
        if (dataContext is ModpacksBrowserViewModel mpVm)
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
        else if (dataContext is ModpacksBrowserViewModel mpVm)
            author = mpVm.DetailsProject?.Author;

        if (string.IsNullOrWhiteSpace(author)) return;

        if (dataContext is ModpacksBrowserViewModel mp)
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
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to copy text to clipboard: {ex.Message}");
        }
    }
}

using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;

namespace ZenithLauncher.UI;

// The window may change during application startup or shutdown; resolve it per request.
internal static class DesktopClipboard
{
    internal static async Task<bool> TryWriteTextAsync(string text)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime
            { MainWindow: { } window } || TopLevel.GetTopLevel(window)?.Clipboard is not { } clipboard)
            return false;

        var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.CreateText(text));
        await clipboard.SetDataAsync(transfer);
        return true;
    }
}

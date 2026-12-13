using Avalonia;
using Avalonia.Threading;
using ZenithLauncher.Services.Instances;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// Active-tab FileSystemWatcher coordination for instance content folders
/// (mods, resourcepacks, shaderpacks, and per-world datapacks) plus
/// window-activation refresh handling.
/// </summary>
public partial class EditInstanceViewModel
{
    private readonly DataPackWatcher _packWatcher;

    private void OnPacksChanged()
    {
        if (Application.Current != null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed && IsDataPacksTab) RefreshDataPacks();
            });
        }
        else if (IsDataPacksTab) RefreshDataPacks();
    }

    private void UpdateActiveContentWatchers()
    {
        ModList.SetWatcherActive(!_disposed && IsModsTab);
        ResourcePackList.SetWatcherActive(!_disposed && IsResourcePacksTab);
        ShaderList.SetWatcherActive(!_disposed && IsShaderPacksTab);
        _packWatcher.Watch(Instance.Path, !_disposed && IsDataPacksTab ? SelectedWorld : null);
    }

    /// <summary>
    /// Quietly refreshes the currently active content tab on window activation
    /// and attaches its folder watcher if the user created the folder manually in Explorer.
    /// </summary>
    public void RefreshActiveContentTabIfNeeded()
    {
        if (_disposed)
            return;

        UpdateActiveContentWatchers();

        RefreshTabContent(SelectedTab, activation: true);
    }
}

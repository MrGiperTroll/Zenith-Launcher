using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ZenithLauncher.Services.Plugins.Ui;

/// <summary>
/// Live host container for declarative plugin UI blocks supporting in-place reconciliation,
/// TextBox focus/caret preservation, and scroll offset preservation across updates.
/// </summary>
internal sealed class PluginDeclarativeSurface
{
    private readonly Border _root = new()
    {
        Background = Brushes.Transparent,
        BorderThickness = new Thickness(0)
    };
    private readonly ContentControl _presenter = new();

    public PluginDeclarativeSurface(IReadOnlyList<PluginUiBlock>? initialBlocks = null)
    {
        _root.Child = _presenter;
        if (initialBlocks != null && initialBlocks.Count > 0)
            _presenter.Content = PluginDeclarativeBlockRenderers.RenderBlocks(initialBlocks);
    }

    public Control HostControl => _root;

    internal void Clear() => _presenter.Content = null;

    public void Update(IReadOnlyList<PluginUiBlock> blocks)
    {
        PluginUiDispatch.Run(() =>
        {
            var focused = PluginDeclarativeReconciler.CaptureFocusedInputState(_presenter.Content as Control);
            int inputOrdinal = 0;

            bool wantsGrid = blocks.Any(b => b.Fill);
            if (wantsGrid && _presenter.Content is Grid existingGrid)
            {
                existingGrid.RowDefinitions = PluginDeclarativeBlockRenderers.BuildFillRowDefinitions(blocks);
                PluginDeclarativeReconciler.ReconcilePanelChildren(
                    existingGrid,
                    blocks,
                    ref inputOrdinal,
                    isWrapRow: false,
                    wrapSpacing: 0,
                    assignGridRows: true);
            }
            else if (!wantsGrid && _presenter.Content is StackPanel existingRoot)
            {
                PluginDeclarativeReconciler.ReconcilePanelChildren(
                    existingRoot,
                    blocks,
                    ref inputOrdinal,
                    isWrapRow: false,
                    wrapSpacing: 0);
            }
            else
            {
                _presenter.Content = PluginDeclarativeBlockRenderers.RenderBlocks(blocks, ref inputOrdinal);
            }

            if (focused.HasValue && _presenter.Content is Control updatedRoot)
                PluginDeclarativeReconciler.RestoreFocusedInputStateIfNeeded(updatedRoot, focused.Value);
        });
    }
}

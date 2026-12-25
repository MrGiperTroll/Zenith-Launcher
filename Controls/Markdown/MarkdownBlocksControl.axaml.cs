using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ZenithLauncher.Common.Utils;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Controls.Markdown;

public partial class MarkdownBlocksControl : UserControl
{
    public static readonly StyledProperty<IEnumerable<MarkdownBlock>?> BlocksProperty =
        AvaloniaProperty.Register<MarkdownBlocksControl, IEnumerable<MarkdownBlock>?>(nameof(Blocks));

    public IEnumerable<MarkdownBlock>? Blocks
    {
        get => GetValue(BlocksProperty);
        set => SetValue(BlocksProperty, value);
    }

    public MarkdownBlocksControl()
    {
        InitializeComponent();
    }

    private void OnExternalLinkTagClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string url } && CatalogDownloadHelper.TryGetSafeExternalHttpUrl(url, out var safeUrl))
        {
            CatalogDownloadHelper.OpenUrlExternal(safeUrl, $"Failed to open external markdown link: {safeUrl}");
        }
    }
}

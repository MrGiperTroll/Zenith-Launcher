using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace ZenithLauncher.Services.Plugins.Ui;

/// <summary>
/// Reconciles live declarative UI controls in-place across updates, preserving scroll state,
/// TextBox caret/selection, and ProgressBar/Button instances without rebuilding trees.
/// </summary>
internal static class PluginDeclarativeReconciler
{
    internal readonly record struct FocusedInputSnapshot(string InputKey, int CaretIndex, int SelectionStart, int SelectionEnd);

    internal static FocusedInputSnapshot? CaptureFocusedInputState(Control? root) =>
        root == null ? null : FindFocusedInputRecursive(root);

    internal static void RestoreFocusedInputStateIfNeeded(Control root, FocusedInputSnapshot snapshot)
    {
        var target = FindInputByKeyRecursive(root, snapshot.InputKey);
        if (target == null)
            return;

        if (!target.IsFocused)
            target.Focus();

        int len = (target.Text ?? string.Empty).Length;
        target.CaretIndex = Math.Clamp(snapshot.CaretIndex, 0, len);
        target.SelectionStart = Math.Clamp(snapshot.SelectionStart, 0, len);
        target.SelectionEnd = Math.Clamp(snapshot.SelectionEnd, 0, len);
    }

    internal static void ReconcilePanelChildren(
        Panel panel,
        IReadOnlyList<PluginUiBlock> blocks,
        ref int inputOrdinal,
        bool isWrapRow,
        double wrapSpacing,
        int childOffset = 0,
        bool assignGridColumns = false,
        bool assignGridRows = false)
    {
        for (int i = 0; i < blocks.Count; i++)
        {
            int slotIdx = i + childOffset;
            var block = blocks[i];

            if (slotIdx < panel.Children.Count &&
                TryUpdateControlInPlace(panel.Children[slotIdx], block, ref inputOrdinal))
            {
                if (isWrapRow)
                    panel.Children[slotIdx].Margin = new Thickness(0, 0, wrapSpacing, 4);
                if (assignGridColumns)
                    Grid.SetColumn(panel.Children[slotIdx], i);
                if (assignGridRows)
                    Grid.SetRow(panel.Children[slotIdx], i);
                continue;
            }

            var rendered = PluginDeclarativeBlockRenderers.RenderBlock(block, ref inputOrdinal);
            if (rendered == null)
                continue;

            if (isWrapRow)
                rendered.Margin = new Thickness(0, 0, wrapSpacing, 4);
            if (assignGridColumns)
                Grid.SetColumn(rendered, i);
            if (assignGridRows)
                Grid.SetRow(rendered, i);

            if (slotIdx < panel.Children.Count)
                panel.Children[slotIdx] = rendered;
            else
                panel.Children.Add(rendered);
        }

        while (panel.Children.Count > childOffset + blocks.Count)
            panel.Children.RemoveAt(panel.Children.Count - 1);
    }

    internal static bool TryUpdateControlInPlace(Control existing, PluginUiBlock block, ref int inputOrdinal)
    {
        if (existing.Tag is not RenderedBlockTag tag)
            return false;

        var normalizedType = PluginDeclarativeBlockRenderers.NormalizeBlockType(block.Type);
        if (!string.Equals(tag.BlockType, normalizedType, StringComparison.Ordinal))
            return false;

        return normalizedType switch
        {
            "heading" => UpdateHeading(tag, block),
            "text" => UpdateText(tag, block),
            "badge" => UpdateBadge(tag, block),
            "callout" => UpdateCallout(tag, block),
            "code" => UpdateCode(tag, block),
            "kv" => UpdateKv(tag, block),
            "divider" => true,
            "button" => UpdateButton(tag, block),
            "progress" => UpdateProgress(tag, block),
            "toggle" => UpdateToggle(tag, block),
            "select" => UpdateSelect(tag, block),
            "input" => UpdateInput(tag, block, ref inputOrdinal),
            "list" => UpdateList(tag, block),
            "card" => UpdateCard(tag, block, ref inputOrdinal),
            "row" => UpdateRow(tag, block, ref inputOrdinal),
            "columns" => UpdateColumns(tag, block, ref inputOrdinal),
            "stack" => UpdateStack(tag, block, ref inputOrdinal),
            "scroll" => UpdateScroll(tag, block, ref inputOrdinal),
            _ => false
        };
    }

    private static bool UpdateHeading(RenderedBlockTag tag, PluginUiBlock block)
    {
        if (tag.PrimaryText == null || tag.SecondaryText == null)
            return false;

        tag.PrimaryText.Text = block.Text;
        tag.SecondaryText.Text = block.Subtitle;
        tag.SecondaryText.IsVisible = !string.IsNullOrWhiteSpace(block.Subtitle);
        return true;
    }

    private static bool UpdateText(RenderedBlockTag tag, PluginUiBlock block)
    {
        if (tag.PrimaryText == null)
            return false;

        var isAccent = string.Equals(block.Tone, "accent", StringComparison.OrdinalIgnoreCase)
            || string.Equals(block.Tone, "info", StringComparison.OrdinalIgnoreCase);
        tag.PrimaryText.Text = block.Text;
        tag.PrimaryText.FontWeight = isAccent ? Avalonia.Media.FontWeight.SemiBold : Avalonia.Media.FontWeight.Normal;
        tag.PrimaryText[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(
            isAccent ? "AccentBrush" : (block.Muted ? "TextMutedBrush" : "TextSecondaryBrush"));
        return true;
    }

    private static bool UpdateBadge(RenderedBlockTag tag, PluginUiBlock block)
    {
        if (tag.ContainerBorder == null || tag.PrimaryText == null)
            return false;

        var (bgKey, borderKey, fgKey) = PluginDeclarativeBlockRenderers.ResolveToneKeys(block.Tone, isBadge: true);
        tag.PrimaryText.Text = block.Text;
        tag.PrimaryText[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(fgKey);
        tag.ContainerBorder[!Border.BackgroundProperty] = new DynamicResourceExtension(bgKey);
        tag.ContainerBorder[!Border.BorderBrushProperty] = new DynamicResourceExtension(borderKey);
        return true;
    }

    private static bool UpdateCallout(RenderedBlockTag tag, PluginUiBlock block)
    {
        if (tag.ContainerBorder == null || tag.PrimaryText == null || tag.SecondaryText == null)
            return false;

        var (bgKey, borderKey, fgKey) = PluginDeclarativeBlockRenderers.ResolveToneKeys(block.Tone);
        tag.ContainerBorder[!Border.BackgroundProperty] = new DynamicResourceExtension(bgKey);
        tag.ContainerBorder[!Border.BorderBrushProperty] = new DynamicResourceExtension(borderKey);

        tag.PrimaryText.Text = block.Title;
        tag.PrimaryText.IsVisible = !string.IsNullOrWhiteSpace(block.Title);
        tag.PrimaryText[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(fgKey);

        tag.SecondaryText.Text = block.Text;
        tag.SecondaryText.IsVisible = !string.IsNullOrWhiteSpace(block.Text);
        return true;
    }

    private static bool UpdateCode(RenderedBlockTag tag, PluginUiBlock block)
    {
        if (tag.Compact != block.ConsoleStyle || tag.CodeScroll == null)
            return false;

        if (block.ConsoleStyle)
        {
            if (tag.InnerStack == null)
                return false;
            PluginDeclarativeBlockRenderers.PopulateConsoleLines(tag.InnerStack, block.Text);
            tag.InnerStack.Margin = new Thickness(0, 0, block.OnClick != null ? 32 : 0, 0);
            tag.CodeScroll.MaxHeight = block.MaxHeight > 0 ? block.MaxHeight : 165;
            tag.OnClick = block.OnClick;
            if (tag.ActionButton != null)
            {
                tag.ActionButton.IsVisible = block.OnClick != null;
                if (!string.IsNullOrWhiteSpace(block.ActionText))
                    ToolTip.SetTip(tag.ActionButton, block.ActionText);
            }
            return true;
        }

        if (tag.PrimaryText == null || tag.CodeBlock == null)
            return false;

        tag.PrimaryText.Text = block.Title;
        tag.PrimaryText.IsVisible = !string.IsNullOrWhiteSpace(block.Title);
        if (!string.Equals(tag.CodeBlock.Text ?? string.Empty, block.Text ?? string.Empty, StringComparison.Ordinal))
            tag.CodeBlock.Text = block.Text;

        tag.CodeScroll.MaxHeight = block.MaxHeight > 0 ? block.MaxHeight : 260;
        return true;
    }

    private static bool UpdateKv(RenderedBlockTag tag, PluginUiBlock block)
    {
        if (tag.InnerStack == null || tag.Compact != block.Compact)
            return false;

        if (tag.PrimaryText != null)
        {
            tag.PrimaryText.Text = block.Title;
            tag.PrimaryText.IsVisible = !string.IsNullOrWhiteSpace(block.Title);
        }
        PluginDeclarativeBlockRenderers.PopulateKvRows(tag.InnerStack, block.Entries, block.Compact);
        return true;
    }

    private static bool UpdateButton(RenderedBlockTag tag, PluginUiBlock block)
    {
        if (tag.ActionButton == null || tag.Compact != block.Compact)
            return false;

        var btn = tag.ActionButton;
        if (tag.PrimaryText != null)
            tag.PrimaryText.Text = block.Text;
        else
            btn.Content = block.Text;
        btn.IsEnabled = block.IsEnabled;
        tag.OnClick = block.OnClick;

        var desiredClass = PluginDeclarativeBlockRenderers.ResolveButtonClass(block.Style);
        if (!btn.Classes.Contains(desiredClass))
        {
            btn.Classes.Remove("primaryBtn");
            btn.Classes.Remove("dangerBtn");
            btn.Classes.Remove("subBtn");
            btn.Classes.Remove("ghostBtn");
            btn.Classes.Add(desiredClass);
        }

        return true;
    }

    private static bool UpdateProgress(RenderedBlockTag tag, PluginUiBlock block)
    {
        if (tag.ProgressControl == null || tag.ProgressHeaderGrid == null ||
            tag.PrimaryText == null || tag.ProgressPercentText == null)
        {
            return false;
        }

        var max = block.MaxValue > 0 ? block.MaxValue : 100.0;
        var val = Math.Clamp(block.NumberValue, 0.0, max);
        var pct = Math.Clamp(val / max * 100.0, 0.0, 100.0);

        tag.PrimaryText.Text = block.Label;
        tag.PrimaryText.IsVisible = !string.IsNullOrWhiteSpace(block.Label);
        tag.ProgressPercentText.Text = $"{pct:0}%";
        tag.ProgressPercentText.IsVisible = !block.IsIndeterminate;
        tag.ProgressHeaderGrid.IsVisible = !string.IsNullOrWhiteSpace(block.Label) || !block.IsIndeterminate;

        tag.ProgressControl.Maximum = max;
        tag.ProgressControl.Value = val;
        tag.ProgressControl.IsIndeterminate = block.IsIndeterminate;
        return true;
    }

    private static bool UpdateToggle(RenderedBlockTag tag, PluginUiBlock block)
    {
        if (tag.PrimaryText == null || tag.SecondaryText == null || tag.ToggleControl == null)
            return false;

        tag.PrimaryText.Text = string.IsNullOrWhiteSpace(block.Label) ? block.Text : block.Label;
        tag.SecondaryText.Text = block.Subtitle;
        tag.SecondaryText.IsVisible = !string.IsNullOrWhiteSpace(block.Subtitle);
        tag.OnChange = block.OnChange;
        tag.ToggleControl.IsEnabled = block.IsEnabled;

        if (tag.ToggleControl.IsChecked != block.BoolValue)
        {
            tag.SuppressChange = true;
            try
            {
                tag.ToggleControl.IsChecked = block.BoolValue;
            }
            finally
            {
                tag.SuppressChange = false;
            }
        }

        return true;
    }

    private static bool UpdateSelect(RenderedBlockTag tag, PluginUiBlock block)
    {
        if (tag.PrimaryText == null || tag.SelectControl == null || tag.Compact != block.Compact)
            return false;

        tag.PrimaryText.Text = block.Label;
        tag.PrimaryText.IsVisible = !string.IsNullOrWhiteSpace(block.Label);
        tag.OnChange = block.OnChange;

        var combo = tag.SelectControl;
        combo.IsEnabled = block.IsEnabled;
        var desiredSelection = !string.IsNullOrEmpty(block.Text) && block.Options.Contains(block.Text)
            ? block.Text
            : (block.Options.Count > 0 ? block.Options[0] : null);

        tag.SuppressChange = true;
        try
        {
            var existingOptions = combo.ItemsSource as IReadOnlyList<string>;
            if (existingOptions == null || !existingOptions.SequenceEqual(block.Options, StringComparer.Ordinal))
                combo.ItemsSource = block.Options;

            if (!Equals(combo.SelectedItem, desiredSelection))
                combo.SelectedItem = desiredSelection;
        }
        finally
        {
            tag.SuppressChange = false;
        }

        return true;
    }

    private static bool UpdateInput(RenderedBlockTag tag, PluginUiBlock block, ref int inputOrdinal)
    {
        var nextKey = PluginDeclarativeBlockRenderers.ResolveInputKey(block, ref inputOrdinal);
        if (!string.Equals(tag.InputKey, nextKey, StringComparison.Ordinal) || tag.InputBox == null)
            return false;

        if (tag.PrimaryText != null)
        {
            tag.PrimaryText.Text = block.Label;
            tag.PrimaryText.IsVisible = !string.IsNullOrWhiteSpace(block.Label);
        }

        tag.OnChange = block.OnChange;
        var box = tag.InputBox;
        box.PlaceholderText = block.Placeholder;
        box.IsEnabled = block.IsEnabled;

        var desiredText = block.Text ?? string.Empty;
        if (!string.Equals(box.Text ?? string.Empty, desiredText, StringComparison.Ordinal))
        {
            tag.SuppressChange = true;
            try
            {
                int prevCaret = box.CaretIndex;
                box.Text = desiredText;
                box.CaretIndex = Math.Clamp(prevCaret, 0, desiredText.Length);
            }
            finally
            {
                tag.SuppressChange = false;
            }
        }

        return true;
    }

    private static bool UpdateList(RenderedBlockTag tag, PluginUiBlock block)
    {
        if (tag.InnerStack == null || tag.Compact != block.Compact)
            return false;

        PluginDeclarativeBlockRenderers.PopulateListRows(tag.InnerStack, block.Items, block.Compact);
        return true;
    }

    private static bool UpdateCard(RenderedBlockTag tag, PluginUiBlock block, ref int inputOrdinal)
    {
        if (tag.InnerStack == null || tag.PrimaryText == null || tag.Compact != block.Compact)
            return false;

        tag.PrimaryText.Text = block.Title;
        tag.PrimaryText.IsVisible = !string.IsNullOrWhiteSpace(block.Title);
        if (tag.SecondaryText != null)
        {
            tag.SecondaryText.Text = block.Subtitle;
            tag.SecondaryText.IsVisible = !string.IsNullOrWhiteSpace(block.Subtitle);
        }
        if (tag.HeaderContainer != null)
        {
            tag.HeaderContainer.IsVisible =
                !string.IsNullOrWhiteSpace(block.Title) || !string.IsNullOrWhiteSpace(block.Subtitle);
        }
        ReconcilePanelChildren(tag.InnerStack, block.Children, ref inputOrdinal, isWrapRow: false, wrapSpacing: 0, childOffset: 1);
        return true;
    }

    private static bool UpdateRow(RenderedBlockTag tag, PluginUiBlock block, ref int inputOrdinal)
    {
        if (tag.RowPanel == null || tag.Wrap != block.Wrap ||
            !string.Equals(tag.Justify, block.Justify ?? string.Empty, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (tag.RowPanel is Grid betweenGrid)
        {
            if (betweenGrid.ColumnDefinitions.Count != block.Children.Count)
                return false;
            betweenGrid.ColumnSpacing = block.Spacing;
            ReconcilePanelChildren(betweenGrid, block.Children, ref inputOrdinal, isWrapRow: false, wrapSpacing: 0, assignGridColumns: true);
            foreach (var child in betweenGrid.Children)
                child.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            return true;
        }

        if (tag.RowPanel is StackPanel sp)
            sp.Spacing = block.Spacing;

        ReconcilePanelChildren(tag.RowPanel, block.Children, ref inputOrdinal, isWrapRow: block.Wrap, wrapSpacing: block.Spacing);
        return true;
    }

    private static bool UpdateColumns(RenderedBlockTag tag, PluginUiBlock block, ref int inputOrdinal)
    {
        if (tag.RowPanel is not Grid grid)
            return false;

        int colCount = Math.Max(1, block.Children.Count);
        var desiredSpec = PluginDeclarativeBlockRenderers.ResolveColumnWidthsSpec(block.ColumnWidths, colCount);
        if (!string.Equals(tag.ColumnWidths, desiredSpec, StringComparison.Ordinal) ||
            grid.ColumnDefinitions.Count < colCount)
        {
            return false;
        }

        grid.ColumnSpacing = block.Spacing > 0 ? block.Spacing : 12.0;
        ReconcilePanelChildren(grid, block.Children, ref inputOrdinal, isWrapRow: false, wrapSpacing: 0, assignGridColumns: true);
        return true;
    }

    private static bool UpdateStack(RenderedBlockTag tag, PluginUiBlock block, ref int inputOrdinal)
    {
        if (tag.InnerStack == null || tag.Compact != block.Compact)
            return false;

        tag.InnerStack.Spacing = block.Spacing > 0 ? block.Spacing : (block.Compact ? 6.0 : 8.0);
        ReconcilePanelChildren(tag.InnerStack, block.Children, ref inputOrdinal, isWrapRow: false, wrapSpacing: 0);
        return true;
    }

    private static bool UpdateScroll(RenderedBlockTag tag, PluginUiBlock block, ref int inputOrdinal)
    {
        if (tag.InnerStack == null || tag.CodeScroll == null || tag.Compact != block.Compact)
            return false;

        tag.CodeScroll.MaxHeight = block.MaxHeight > 0 ? block.MaxHeight : double.PositiveInfinity;
        tag.InnerStack.Spacing = block.Spacing > 0 ? block.Spacing : (block.Compact ? 6.0 : 8.0);
        ReconcilePanelChildren(tag.InnerStack, block.Children, ref inputOrdinal, isWrapRow: false, wrapSpacing: 0);
        return true;
    }

    private static FocusedInputSnapshot? FindFocusedInputRecursive(Control ctrl)
    {
        if (ctrl.Tag is RenderedBlockTag { InputBox: { } box } tag && box.IsFocused)
            return new FocusedInputSnapshot(tag.InputKey, box.CaretIndex, box.SelectionStart, box.SelectionEnd);

        if (ctrl is Panel panel)
        {
            foreach (var child in panel.Children)
            {
                var found = FindFocusedInputRecursive(child);
                if (found.HasValue)
                    return found;
            }
        }
        else if (ctrl is Decorator dec && dec.Child is Control decChild)
        {
            return FindFocusedInputRecursive(decChild);
        }
        else if (ctrl is ContentControl cc && cc.Content is Control ccChild)
        {
            return FindFocusedInputRecursive(ccChild);
        }

        return null;
    }

    private static TextBox? FindInputByKeyRecursive(Control ctrl, string key)
    {
        if (ctrl.Tag is RenderedBlockTag { InputBox: { } box } tag &&
            string.Equals(tag.InputKey, key, StringComparison.Ordinal))
        {
            return box;
        }

        if (ctrl is Panel panel)
        {
            foreach (var child in panel.Children)
            {
                var found = FindInputByKeyRecursive(child, key);
                if (found != null)
                    return found;
            }
        }
        else if (ctrl is Decorator dec && dec.Child is Control decChild)
        {
            return FindInputByKeyRecursive(decChild, key);
        }
        else if (ctrl is ContentControl cc && cc.Content is Control ccChild)
        {
            return FindInputByKeyRecursive(ccChild, key);
        }

        return null;
    }
}

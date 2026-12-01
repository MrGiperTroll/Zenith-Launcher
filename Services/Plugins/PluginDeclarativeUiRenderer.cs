using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace ZenithLauncher.Services.Plugins;

internal sealed class PluginUiBlock
{
    public string Id { get; init; } = string.Empty;
    public string Type { get; init; } = "text";
    public string Text { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Placeholder { get; init; } = string.Empty;
    public string Style { get; init; } = "sub";
    public string Tone { get; init; } = "neutral";
    public bool Muted { get; init; }
    public bool BoolValue { get; init; }
    public double NumberValue { get; init; }
    public double MaxValue { get; init; } = 100.0;
    public double Spacing { get; init; } = 8.0;
    public bool Wrap { get; init; } = true;
    public IReadOnlyList<string> Options { get; init; } = Array.Empty<string>();
    public IReadOnlyList<PluginUiListItem> Items { get; init; } = Array.Empty<PluginUiListItem>();
    public IReadOnlyList<PluginUiBlock> Children { get; init; } = Array.Empty<PluginUiBlock>();
    public Action? OnClick { get; init; }
    public Action<object?>? OnChange { get; init; }
}

internal sealed class PluginUiListItem
{
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string RightText { get; init; } = string.Empty;
    public Action? OnClick { get; init; }
}

internal sealed class RenderedBlockTag
{
    public string BlockType { get; init; } = string.Empty;
    public string InputKey { get; init; } = string.Empty;
    public bool HasLabel { get; init; }
    public bool Wrap { get; init; }
    public TextBox? InputBox { get; init; }
    public TextBlock? InputLabel { get; init; }
    public TextBlock? CardHeader { get; init; }
    public StackPanel? CardInner { get; init; }
    public Panel? RowPanel { get; init; }
    public Action<object?>? OnChange { get; set; }
    public bool SuppressChange { get; set; }
}

/// <summary>
/// Live host container for JS declarative UI surfaces supporting in-place update(blocks)
/// with TextBox focus and caret preservation.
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
            _presenter.Content = PluginDeclarativeUiRenderer.RenderBlocks(initialBlocks);
    }

    public Control HostControl => _root;

    public void Update(IReadOnlyList<PluginUiBlock> blocks)
    {
        PluginUiDispatch.Run(() =>
        {
            var focused = PluginDeclarativeUiRenderer.CaptureFocusedInputState(_presenter.Content as Control);
            int inputOrdinal = 0;

            if (_presenter.Content is StackPanel existingRoot)
            {
                PluginDeclarativeUiRenderer.ReconcilePanelChildren(existingRoot, blocks, ref inputOrdinal, isWrapRow: false, wrapSpacing: 0);
            }
            else
            {
                _presenter.Content = PluginDeclarativeUiRenderer.RenderBlocks(blocks, ref inputOrdinal);
            }

            if (focused.HasValue && _presenter.Content is Control updatedRoot)
            {
                PluginDeclarativeUiRenderer.RestoreFocusedInputStateIfNeeded(updatedRoot, focused.Value);
            }
        });
    }
}

/// <summary>
/// Renders declarative block trees into native Avalonia controls themed strictly via DynamicResource tokens.
/// </summary>
internal static class PluginDeclarativeUiRenderer
{
    internal readonly record struct FocusedInputSnapshot(string InputKey, int CaretIndex, int SelectionStart, int SelectionEnd);

    public static Control RenderBlocks(IReadOnlyList<PluginUiBlock> blocks, double spacing = 10.0)
    {
        int inputOrdinal = 0;
        return RenderBlocks(blocks, ref inputOrdinal, spacing);
    }

    internal static Control RenderBlocks(IReadOnlyList<PluginUiBlock> blocks, ref int inputOrdinal, double spacing = 10.0)
    {
        var root = new StackPanel { Spacing = spacing };
        foreach (var block in blocks)
        {
            var ctrl = RenderBlock(block, ref inputOrdinal);
            if (ctrl != null)
                root.Children.Add(ctrl);
        }

        return root;
    }

    internal static FocusedInputSnapshot? CaptureFocusedInputState(Control? root)
    {
        if (root == null)
            return null;

        return FindFocusedInputRecursive(root);
    }

    private static FocusedInputSnapshot? FindFocusedInputRecursive(Control ctrl)
    {
        if (ctrl.Tag is RenderedBlockTag { InputBox: { } box } tag && box.IsFocused)
        {
            return new FocusedInputSnapshot(tag.InputKey, box.CaretIndex, box.SelectionStart, box.SelectionEnd);
        }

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

    internal static void ReconcilePanelChildren(
        Panel panel,
        IReadOnlyList<PluginUiBlock> blocks,
        ref int inputOrdinal,
        bool isWrapRow,
        double wrapSpacing)
    {
        int i = 0;
        for (; i < blocks.Count; i++)
        {
            var block = blocks[i];
            if (i < panel.Children.Count && TryUpdateControlInPlace(panel.Children[i], block, ref inputOrdinal))
            {
                if (isWrapRow)
                    panel.Children[i].Margin = new Thickness(0, 0, wrapSpacing, 4);
                continue;
            }

            var rendered = RenderBlock(block, ref inputOrdinal);
            if (rendered == null)
                continue;

            if (isWrapRow)
                rendered.Margin = new Thickness(0, 0, wrapSpacing, 4);

            if (i < panel.Children.Count)
                panel.Children[i] = rendered;
            else
                panel.Children.Add(rendered);
        }

        while (panel.Children.Count > blocks.Count)
            panel.Children.RemoveAt(panel.Children.Count - 1);
    }

    private static bool TryUpdateControlInPlace(Control existing, PluginUiBlock block, ref int inputOrdinal)
    {
        if (existing.Tag is not RenderedBlockTag tag)
            return false;

        var normalizedType = NormalizeBlockType(block.Type);
        if (!string.Equals(tag.BlockType, normalizedType, StringComparison.Ordinal))
            return false;

        if (normalizedType == "input")
        {
            var nextKey = ResolveInputKey(block, ref inputOrdinal);
            if (!string.Equals(tag.InputKey, nextKey, StringComparison.Ordinal))
                return false;

            bool wantsLabel = !string.IsNullOrWhiteSpace(block.Label);
            if (wantsLabel != tag.HasLabel || tag.InputBox == null)
                return false;

            if (tag.InputLabel != null)
                tag.InputLabel.Text = block.Label;

            tag.OnChange = block.OnChange;
            var box = tag.InputBox;
            box.PlaceholderText = block.Placeholder;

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

        if (normalizedType == "card" && tag.CardInner != null)
        {
            bool wantsHeader = !string.IsNullOrWhiteSpace(block.Title);
            if (wantsHeader != (tag.CardHeader != null))
                return false;

            if (tag.CardHeader != null)
                tag.CardHeader.Text = block.Title;

            // Children start at index 1 if CardHeader exists, else 0; for cards with stable header shape use offset reconciliation.
            int headerOffset = tag.CardHeader != null ? 1 : 0;
            if (tag.CardInner.Children.Count - headerOffset == block.Children.Count)
            {
                for (int c = 0; c < block.Children.Count; c++)
                {
                    var childBlock = block.Children[c];
                    var existingChild = tag.CardInner.Children[c + headerOffset];
                    if (!TryUpdateControlInPlace(existingChild, childBlock, ref inputOrdinal))
                    {
                        var replacement = RenderBlock(childBlock, ref inputOrdinal);
                        if (replacement != null)
                            tag.CardInner.Children[c + headerOffset] = replacement;
                    }
                }
                return true;
            }

            // Card children count changed: preserve header & reconcile tail cleanly
            while (tag.CardInner.Children.Count > headerOffset + block.Children.Count)
                tag.CardInner.Children.RemoveAt(tag.CardInner.Children.Count - 1);

            for (int c = 0; c < block.Children.Count; c++)
            {
                int slotIdx = c + headerOffset;
                var childBlock = block.Children[c];
                if (slotIdx < tag.CardInner.Children.Count)
                {
                    if (!TryUpdateControlInPlace(tag.CardInner.Children[slotIdx], childBlock, ref inputOrdinal))
                    {
                        var replacement = RenderBlock(childBlock, ref inputOrdinal);
                        if (replacement != null)
                            tag.CardInner.Children[slotIdx] = replacement;
                    }
                }
                else
                {
                    var added = RenderBlock(childBlock, ref inputOrdinal);
                    if (added != null)
                        tag.CardInner.Children.Add(added);
                }
            }
            return true;
        }

        if (normalizedType == "row" && tag.RowPanel != null && tag.Wrap == block.Wrap)
        {
            if (tag.RowPanel is StackPanel sp)
                sp.Spacing = block.Spacing;

            ReconcilePanelChildren(tag.RowPanel, block.Children, ref inputOrdinal, isWrapRow: block.Wrap, wrapSpacing: block.Spacing);
            return true;
        }

        return false;
    }

    private static string NormalizeBlockType(string? rawType) =>
        (rawType ?? "text").Trim().ToLowerInvariant();

    private static string ResolveInputKey(PluginUiBlock block, ref int inputOrdinal)
    {
        int idx = inputOrdinal++;
        return !string.IsNullOrWhiteSpace(block.Id)
            ? $"id:{block.Id.Trim()}"
            : $"ord:{idx}:{block.Label}";
    }

    private static Control? RenderBlock(PluginUiBlock block, ref int inputOrdinal)
    {
        return NormalizeBlockType(block.Type) switch
        {
            "heading" => RenderHeading(block),
            "text" => RenderText(block),
            "badge" => RenderBadge(block),
            "card" => RenderCard(block, ref inputOrdinal),
            "row" => RenderRow(block, ref inputOrdinal),
            "list" => RenderList(block),
            "input" => RenderInput(block, ref inputOrdinal),
            "toggle" => RenderToggle(block),
            "select" => RenderSelect(block),
            "button" => RenderButton(block),
            "progress" => RenderProgress(block),
            _ => RenderText(block)
        };
    }

    private static Control RenderHeading(PluginUiBlock block)
    {
        var panel = new StackPanel { Spacing = 3 };
        var title = new TextBlock
        {
            Text = block.Text,
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        ApplyDynamicFont(title);
        title[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextPrimaryBrush");
        panel.Children.Add(title);

        if (!string.IsNullOrWhiteSpace(block.Subtitle))
        {
            var sub = new TextBlock
            {
                Text = block.Subtitle,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            };
            ApplyDynamicFont(sub);
            sub[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSecondaryBrush");
            panel.Children.Add(sub);
        }

        return panel;
    }

    private static Control RenderText(PluginUiBlock block)
    {
        var tb = new TextBlock
        {
            Text = block.Text,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18
        };
        ApplyDynamicFont(tb);
        tb[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(block.Muted ? "TextMutedBrush" : "TextSecondaryBrush");
        return tb;
    }

    private static Control RenderBadge(PluginUiBlock block)
    {
        var (bgKey, borderKey, fgKey) = block.Tone.Trim().ToLowerInvariant() switch
        {
            "accent" => ("AccentDimBrush", "AccentBorderBrush", "AccentBrush"),
            "danger" => ("DangerBgDeepBrush", "DangerBrush", "DangerLightBrush"),
            _ => ("ChipBrush", "BorderDarkBrush", "TextSecondaryBrush")
        };

        var label = new TextBlock
        {
            Text = block.Text,
            FontSize = 11,
            FontWeight = FontWeight.SemiBold
        };
        ApplyDynamicFont(label);
        label[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(fgKey);

        var border = new Border
        {
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = label
        };
        border[!Border.BackgroundProperty] = new DynamicResourceExtension(bgKey);
        border[!Border.BorderBrushProperty] = new DynamicResourceExtension(borderKey);
        return border;
    }

    private static Control RenderCard(PluginUiBlock block, ref int inputOrdinal)
    {
        var inner = new StackPanel { Spacing = 10 };
        TextBlock? header = null;
        if (!string.IsNullOrWhiteSpace(block.Title))
        {
            header = new TextBlock
            {
                Text = block.Title,
                FontSize = 13.5,
                FontWeight = FontWeight.SemiBold
            };
            ApplyDynamicFont(header);
            header[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextPrimaryBrush");
            inner.Children.Add(header);
        }

        foreach (var child in block.Children)
        {
            var ctrl = RenderBlock(child, ref inputOrdinal);
            if (ctrl != null)
                inner.Children.Add(ctrl);
        }

        var card = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12),
            Child = inner,
            Tag = new RenderedBlockTag
            {
                BlockType = "card",
                CardHeader = header,
                CardInner = inner
            }
        };
        card[!Border.BackgroundProperty] = new DynamicResourceExtension("CardBrush");
        card[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderDarkBrush");
        return card;
    }

    private static Control RenderRow(PluginUiBlock block, ref int inputOrdinal)
    {
        if (block.Wrap)
        {
            var wrap = new WrapPanel
            {
                Orientation = Orientation.Horizontal
            };
            wrap.Tag = new RenderedBlockTag
            {
                BlockType = "row",
                Wrap = true,
                RowPanel = wrap
            };
            foreach (var child in block.Children)
            {
                var ctrl = RenderBlock(child, ref inputOrdinal);
                if (ctrl != null)
                {
                    ctrl.Margin = new Thickness(0, 0, block.Spacing, 4);
                    wrap.Children.Add(ctrl);
                }
            }
            return wrap;
        }

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = block.Spacing,
            VerticalAlignment = VerticalAlignment.Center
        };
        row.Tag = new RenderedBlockTag
        {
            BlockType = "row",
            Wrap = false,
            RowPanel = row
        };
        foreach (var child in block.Children)
        {
            var ctrl = RenderBlock(child, ref inputOrdinal);
            if (ctrl != null)
                row.Children.Add(ctrl);
        }
        return row;
    }

    private static Control RenderList(PluginUiBlock block)
    {
        var list = new StackPanel { Spacing = 6 };
        foreach (var item in block.Items)
        {
            var left = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock
            {
                Text = item.Title,
                FontSize = 12.5,
                FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            ApplyDynamicFont(title);
            title[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextPrimaryBrush");
            left.Children.Add(title);

            if (!string.IsNullOrWhiteSpace(item.Subtitle))
            {
                var sub = new TextBlock
                {
                    Text = item.Subtitle,
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap
                };
                ApplyDynamicFont(sub);
                sub[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextMutedBrush");
                left.Children.Add(sub);
            }

            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 12
            };
            grid.Children.Add(left);
            Grid.SetColumn(left, 0);

            if (!string.IsNullOrWhiteSpace(item.RightText))
            {
                var right = new TextBlock
                {
                    Text = item.RightText,
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center
                };
                ApplyDynamicFont(right);
                right[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSecondaryBrush");
                grid.Children.Add(right);
                Grid.SetColumn(right, 1);
            }

            var rowBorder = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(11, 8),
                Child = grid
            };
            rowBorder[!Border.BackgroundProperty] = new DynamicResourceExtension("CardAltBrush");
            rowBorder[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderCardSoftBrush");

            if (item.OnClick != null)
            {
                rowBorder.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
                rowBorder.PointerPressed += (_, e) =>
                {
                    if (!e.GetCurrentPoint(rowBorder).Properties.IsLeftButtonPressed)
                        return;
                    item.OnClick();
                    e.Handled = true;
                };
            }

            list.Children.Add(rowBorder);
        }

        return list;
    }

    private static Control RenderInput(PluginUiBlock block, ref int inputOrdinal)
    {
        var inputKey = ResolveInputKey(block, ref inputOrdinal);
        var panel = new StackPanel { Spacing = 4 };
        TextBlock? lbl = null;
        if (!string.IsNullOrWhiteSpace(block.Label))
        {
            lbl = new TextBlock
            {
                Text = block.Label,
                FontSize = 12,
                FontWeight = FontWeight.SemiBold
            };
            ApplyDynamicFont(lbl);
            lbl[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSecondaryBrush");
            panel.Children.Add(lbl);
        }

        var box = new TextBox
        {
            Text = block.Text,
            PlaceholderText = block.Placeholder,
            Height = 34,
            FontSize = 12.5,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        box.Classes.Add("darkInput");
        ApplyDynamicFont(box);

        var tag = new RenderedBlockTag
        {
            BlockType = "input",
            InputKey = inputKey,
            HasLabel = lbl != null,
            InputBox = box,
            InputLabel = lbl,
            OnChange = block.OnChange
        };

        box.TextChanged += (_, _) =>
        {
            if (!tag.SuppressChange)
                tag.OnChange?.Invoke(box.Text ?? string.Empty);
        };

        panel.Tag = tag;
        panel.Children.Add(box);
        return panel;
    }

    private static Control RenderToggle(PluginUiBlock block)
    {
        var textCol = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var lbl = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(block.Label) ? block.Text : block.Label,
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold
        };
        ApplyDynamicFont(lbl);
        lbl[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextPrimaryBrush");
        textCol.Children.Add(lbl);

        if (!string.IsNullOrWhiteSpace(block.Subtitle))
        {
            var desc = new TextBlock
            {
                Text = block.Subtitle,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap
            };
            ApplyDynamicFont(desc);
            desc[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextMutedBrush");
            textCol.Children.Add(desc);
        }

        var sw = new ToggleSwitch
        {
            IsChecked = block.BoolValue,
            OnContent = null,
            OffContent = null,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (block.OnChange != null)
        {
            sw.IsCheckedChanged += (_, _) => block.OnChange(sw.IsChecked == true);
        }

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 14
        };
        grid.Children.Add(textCol);
        Grid.SetColumn(textCol, 0);
        grid.Children.Add(sw);
        Grid.SetColumn(sw, 1);
        return grid;
    }

    private static Control RenderSelect(PluginUiBlock block)
    {
        var panel = new StackPanel { Spacing = 4 };
        if (!string.IsNullOrWhiteSpace(block.Label))
        {
            var lbl = new TextBlock
            {
                Text = block.Label,
                FontSize = 12,
                FontWeight = FontWeight.SemiBold
            };
            ApplyDynamicFont(lbl);
            lbl[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSecondaryBrush");
            panel.Children.Add(lbl);
        }

        var combo = new ComboBox
        {
            ItemsSource = block.Options,
            SelectedItem = !string.IsNullOrEmpty(block.Text) && block.Options.Contains(block.Text)
                ? block.Text
                : (block.Options.Count > 0 ? block.Options[0] : null),
            Height = 34,
            MinWidth = 180,
            FontSize = 12.5
        };
        combo.Classes.Add("darkCombo");
        ApplyDynamicFont(combo);
        if (block.OnChange != null)
        {
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem != null)
                    block.OnChange(combo.SelectedItem.ToString() ?? string.Empty);
            };
        }

        panel.Children.Add(combo);
        return panel;
    }

    private static Control RenderButton(PluginUiBlock block)
    {
        var btn = new Button
        {
            Content = block.Text,
            Height = 32,
            Padding = new Thickness(12, 0),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var cls = block.Style.Trim().ToLowerInvariant() switch
        {
            "primary" => "primaryBtn",
            "danger" => "dangerBtn",
            _ => "subBtn"
        };
        btn.Classes.Add(cls);
        ApplyDynamicFont(btn);
        if (block.OnClick != null)
            btn.Click += (_, _) => block.OnClick();
        return btn;
    }

    private static Control RenderProgress(PluginUiBlock block)
    {
        var max = block.MaxValue > 0 ? block.MaxValue : 100.0;
        var val = Math.Clamp(block.NumberValue, 0.0, max);

        var panel = new StackPanel { Spacing = 4 };
        if (!string.IsNullOrWhiteSpace(block.Label))
        {
            var lbl = new TextBlock
            {
                Text = block.Label,
                FontSize = 11.5
            };
            ApplyDynamicFont(lbl);
            lbl[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSecondaryBrush");
            panel.Children.Add(lbl);
        }

        var bar = new ProgressBar
        {
            Minimum = 0,
            Maximum = max,
            Value = val,
            Height = 6
        };
        bar[!ProgressBar.ForegroundProperty] = new DynamicResourceExtension("AccentBrush");
        bar[!ProgressBar.BackgroundProperty] = new DynamicResourceExtension("FieldBrush");
        panel.Children.Add(bar);
        return panel;
    }

    private static void ApplyDynamicFont(TemplatedControl ctrl)
        => ctrl[!TemplatedControl.FontFamilyProperty] = new DynamicResourceExtension("AppFontFamily");

    private static void ApplyDynamicFont(TextBlock tb)
        => tb[!TextBlock.FontFamilyProperty] = new DynamicResourceExtension("AppFontFamily");
}

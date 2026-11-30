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

/// <summary>
/// Live host container for JS declarative UI surfaces supporting in-place update(blocks).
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
            _presenter.Content = PluginDeclarativeUiRenderer.RenderBlocks(blocks);
        });
    }
}

/// <summary>
/// Renders declarative block trees into native Avalonia controls themed strictly via DynamicResource tokens.
/// </summary>
internal static class PluginDeclarativeUiRenderer
{
    public static Control RenderBlocks(IReadOnlyList<PluginUiBlock> blocks, double spacing = 10.0)
    {
        var root = new StackPanel { Spacing = spacing };
        foreach (var block in blocks)
        {
            var ctrl = RenderBlock(block);
            if (ctrl != null)
                root.Children.Add(ctrl);
        }

        return root;
    }

    private static Control? RenderBlock(PluginUiBlock block)
    {
        return (block.Type ?? "text").Trim().ToLowerInvariant() switch
        {
            "heading" => RenderHeading(block),
            "text" => RenderText(block),
            "badge" => RenderBadge(block),
            "card" => RenderCard(block),
            "row" => RenderRow(block),
            "list" => RenderList(block),
            "input" => RenderInput(block),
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

    private static Control RenderCard(PluginUiBlock block)
    {
        var inner = new StackPanel { Spacing = 10 };
        if (!string.IsNullOrWhiteSpace(block.Title))
        {
            var header = new TextBlock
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
            var ctrl = RenderBlock(child);
            if (ctrl != null)
                inner.Children.Add(ctrl);
        }

        var card = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12),
            Child = inner
        };
        card[!Border.BackgroundProperty] = new DynamicResourceExtension("CardBrush");
        card[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderDarkBrush");
        return card;
    }

    private static Control RenderRow(PluginUiBlock block)
    {
        if (block.Wrap)
        {
            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var child in block.Children)
            {
                var ctrl = RenderBlock(child);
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
        foreach (var child in block.Children)
        {
            var ctrl = RenderBlock(child);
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

    private static Control RenderInput(PluginUiBlock block)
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
        if (block.OnChange != null)
        {
            box.TextChanged += (_, _) => block.OnChange(box.Text ?? string.Empty);
        }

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

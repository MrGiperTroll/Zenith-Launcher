using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace ZenithLauncher.Services.Plugins.Ui;

internal static partial class PluginDeclarativeBlockRenderers
{
    private static Control RenderCard(PluginUiBlock block, ref int inputOrdinal)
    {
        var inner = new StackPanel { Spacing = 10 };
        var header = new TextBlock
        {
            Text = block.Title,
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            IsVisible = !string.IsNullOrWhiteSpace(block.Title)
        };
        ApplyDynamicFont(header);
        header[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextPrimaryBrush");
        inner.Children.Add(header);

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
            Padding = new Thickness(16, 14),
            Child = inner,
            Tag = new RenderedBlockTag
            {
                BlockType = "card",
                PrimaryText = header,
                InnerStack = inner
            }
        };
        card[!Border.BackgroundProperty] = new DynamicResourceExtension("FieldBrush");
        card[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderDarkBrush");
        return card;
    }

    private static Control RenderRow(PluginUiBlock block, ref int inputOrdinal)
    {
        if (block.Wrap)
        {
            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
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
        PopulateListRows(list, block.Items);
        list.Tag = new RenderedBlockTag
        {
            BlockType = "list",
            InnerStack = list
        };
        return list;
    }

    internal static void PopulateListRows(StackPanel list, IReadOnlyList<PluginUiListItem> items)
    {
        list.Children.Clear();
        foreach (var item in items)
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
                ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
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

            if (!string.IsNullOrWhiteSpace(item.ActionText))
            {
                var actionBtn = new Button
                {
                    Content = item.ActionText,
                    Height = 28,
                    Padding = new Thickness(10, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                actionBtn.Classes.Add(ResolveButtonClass(item.ActionStyle));
                ApplyDynamicFont(actionBtn);
                var clickCallback = item.OnActionClick ?? item.OnClick;
                if (clickCallback != null)
                    actionBtn.Click += (_, _) => clickCallback();
                grid.Children.Add(actionBtn);
                Grid.SetColumn(actionBtn, 2);
            }

            var rowBorder = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9),
                Child = grid
            };
            rowBorder[!Border.BackgroundProperty] = new DynamicResourceExtension("SurfaceBrush");
            rowBorder[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderDarkBrush");

            if (item.OnClick != null)
            {
                rowBorder.Cursor = new Cursor(StandardCursorType.Hand);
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
    }

    private static Control RenderInput(PluginUiBlock block, ref int inputOrdinal)
    {
        var inputKey = ResolveInputKey(block, ref inputOrdinal);
        var lbl = new TextBlock
        {
            Text = block.Label,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            IsVisible = !string.IsNullOrWhiteSpace(block.Label)
        };
        ApplyDynamicFont(lbl);
        lbl[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSecondaryBrush");

        var box = new TextBox
        {
            Text = block.Text,
            PlaceholderText = block.Placeholder,
            Height = 34,
            FontSize = 12.5,
            IsEnabled = block.IsEnabled,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        box.Classes.Add("darkInput");
        ApplyDynamicFont(box);

        var tag = new RenderedBlockTag
        {
            BlockType = "input",
            InputKey = inputKey,
            InputBox = box,
            PrimaryText = lbl,
            OnChange = block.OnChange
        };

        box.TextChanged += (_, _) =>
        {
            if (!tag.SuppressChange)
                tag.OnChange?.Invoke(box.Text ?? string.Empty);
        };

        return new StackPanel
        {
            Spacing = 4,
            Children = { lbl, box },
            Tag = tag
        };
    }

    private static Control RenderToggle(PluginUiBlock block)
    {
        var lbl = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(block.Label) ? block.Text : block.Label,
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold
        };
        ApplyDynamicFont(lbl);
        lbl[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextPrimaryBrush");

        var desc = new TextBlock
        {
            Text = block.Subtitle,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = !string.IsNullOrWhiteSpace(block.Subtitle)
        };
        ApplyDynamicFont(desc);
        desc[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextMutedBrush");

        var textCol = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { lbl, desc }
        };

        var sw = new ToggleSwitch
        {
            IsChecked = block.BoolValue,
            IsEnabled = block.IsEnabled,
            OnContent = null,
            OffContent = null,
            VerticalAlignment = VerticalAlignment.Center
        };

        var tag = new RenderedBlockTag
        {
            BlockType = "toggle",
            PrimaryText = lbl,
            SecondaryText = desc,
            ToggleControl = sw,
            OnChange = block.OnChange
        };

        sw.IsCheckedChanged += (_, _) =>
        {
            if (!tag.SuppressChange)
                tag.OnChange?.Invoke(sw.IsChecked == true);
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 14,
            Children = { textCol, sw },
            Tag = tag
        };
        Grid.SetColumn(textCol, 0);
        Grid.SetColumn(sw, 1);
        return grid;
    }

    private static Control RenderSelect(PluginUiBlock block)
    {
        var lbl = new TextBlock
        {
            Text = block.Label,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            IsVisible = !string.IsNullOrWhiteSpace(block.Label)
        };
        ApplyDynamicFont(lbl);
        lbl[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSecondaryBrush");

        var combo = new ComboBox
        {
            ItemsSource = block.Options,
            SelectedItem = !string.IsNullOrEmpty(block.Text) && block.Options.Contains(block.Text)
                ? block.Text
                : (block.Options.Count > 0 ? block.Options[0] : null),
            Height = 34,
            MinWidth = 180,
            FontSize = 12.5,
            IsEnabled = block.IsEnabled
        };
        combo.Classes.Add("darkCombo");
        ApplyDynamicFont(combo);

        var tag = new RenderedBlockTag
        {
            BlockType = "select",
            PrimaryText = lbl,
            SelectControl = combo,
            OnChange = block.OnChange
        };

        combo.SelectionChanged += (_, _) =>
        {
            if (!tag.SuppressChange && combo.SelectedItem != null)
                tag.OnChange?.Invoke(combo.SelectedItem.ToString() ?? string.Empty);
        };

        return new StackPanel
        {
            Spacing = 4,
            Children = { lbl, combo },
            Tag = tag
        };
    }

    private static Control RenderButton(PluginUiBlock block)
    {
        var label = new TextBlock
        {
            Text = block.Text,
            VerticalAlignment = VerticalAlignment.Center
        };
        ApplyDynamicFont(label);

        var btn = new Button
        {
            Content = label,
            Height = 32,
            Padding = new Thickness(12, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            IsEnabled = block.IsEnabled
        };
        btn.Classes.Add(ResolveButtonClass(block.Style));
        ApplyDynamicFont(btn);

        var tag = new RenderedBlockTag
        {
            BlockType = "button",
            PrimaryText = label,
            ActionButton = btn,
            OnClick = block.OnClick
        };
        btn.Click += (_, _) => tag.OnClick?.Invoke();
        btn.Tag = tag;
        return btn;
    }

    private static Control RenderProgress(PluginUiBlock block)
    {
        var max = block.MaxValue > 0 ? block.MaxValue : 100.0;
        var val = Math.Clamp(block.NumberValue, 0.0, max);
        var pct = Math.Clamp(val / max * 100.0, 0.0, 100.0);

        var lbl = new TextBlock
        {
            Text = block.Label,
            FontSize = 11.5,
            IsVisible = !string.IsNullOrWhiteSpace(block.Label)
        };
        ApplyDynamicFont(lbl);
        lbl[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSecondaryBrush");

        var pctText = new TextBlock
        {
            Text = $"{pct:0}%",
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            FontFeatures = new FontFeatureCollection { FontFeature.Parse("+tnum") },
            IsVisible = !block.IsIndeterminate
        };
        ApplyDynamicFont(pctText);
        pctText[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextMutedBrush");

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 10,
            IsVisible = !string.IsNullOrWhiteSpace(block.Label) || !block.IsIndeterminate,
            Children = { lbl, pctText }
        };
        Grid.SetColumn(lbl, 0);
        Grid.SetColumn(pctText, 1);

        var bar = new ProgressBar
        {
            Minimum = 0,
            Maximum = max,
            Value = val,
            IsIndeterminate = block.IsIndeterminate,
            Height = 6
        };
        bar[!ProgressBar.ForegroundProperty] = new DynamicResourceExtension("AccentBrush");
        bar[!ProgressBar.BackgroundProperty] = new DynamicResourceExtension("FieldBrush");

        return new StackPanel
        {
            Spacing = 4,
            Children = { headerGrid, bar },
            Tag = new RenderedBlockTag
            {
                BlockType = "progress",
                PrimaryText = lbl,
                ProgressHeaderGrid = headerGrid,
                ProgressPercentText = pctText,
                ProgressControl = bar
            }
        };
    }
}

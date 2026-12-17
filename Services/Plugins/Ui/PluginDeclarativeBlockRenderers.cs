using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace ZenithLauncher.Services.Plugins.Ui;

/// <summary>
/// Renders declarative plugin UI block descriptors into native Avalonia controls
/// styled exclusively via DynamicResource palette tokens.
/// </summary>
internal static partial class PluginDeclarativeBlockRenderers
{
    private static readonly FontFamily MonospaceFont =
        FontFamily.Parse("Consolas, Cascadia Code, Cascadia Mono, Courier New, monospace");

    public static Control RenderBlocks(IReadOnlyList<PluginUiBlock> blocks, double spacing = 10.0)
    {
        int inputOrdinal = 0;
        return RenderBlocks(blocks, ref inputOrdinal, spacing);
    }

    internal static Control RenderBlocks(IReadOnlyList<PluginUiBlock> blocks, ref int inputOrdinal, double spacing = 10.0)
    {
        if (blocks.Any(b => b.Fill))
        {
            var grid = new Grid
            {
                RowDefinitions = BuildFillRowDefinitions(blocks),
                RowSpacing = spacing
            };
            for (int i = 0; i < blocks.Count; i++)
            {
                var ctrl = RenderBlock(blocks[i], ref inputOrdinal);
                if (ctrl != null)
                {
                    Grid.SetRow(ctrl, i);
                    grid.Children.Add(ctrl);
                }
            }
            return grid;
        }

        var root = new StackPanel { Spacing = spacing };
        foreach (var block in blocks)
        {
            var ctrl = RenderBlock(block, ref inputOrdinal);
            if (ctrl != null)
                root.Children.Add(ctrl);
        }

        return root;
    }

    internal static RowDefinitions BuildFillRowDefinitions(IReadOnlyList<PluginUiBlock> blocks)
    {
        var defs = new RowDefinitions();
        foreach (var block in blocks)
            defs.Add(new RowDefinition(1, block.Fill ? GridUnitType.Star : GridUnitType.Auto));
        return defs;
    }

    internal static Control? RenderBlock(PluginUiBlock block, ref int inputOrdinal)
    {
        return NormalizeBlockType(block.Type) switch
        {
            "heading" => RenderHeading(block),
            "text" => RenderText(block),
            "badge" => RenderBadge(block),
            "callout" => RenderCallout(block),
            "code" => RenderCode(block),
            "kv" => RenderKv(block),
            "divider" => RenderDivider(),
            "card" => RenderCard(block, ref inputOrdinal),
            "row" => RenderRow(block, ref inputOrdinal),
            "columns" => RenderColumns(block, ref inputOrdinal),
            "stack" => RenderStack(block, ref inputOrdinal),
            "scroll" => RenderScroll(block, ref inputOrdinal),
            "list" => RenderList(block),
            "input" => RenderInput(block, ref inputOrdinal),
            "toggle" => RenderToggle(block),
            "select" => RenderSelect(block),
            "button" => RenderButton(block),
            "progress" => RenderProgress(block),
            _ => RenderText(block)
        };
    }

    internal static string NormalizeBlockType(string? rawType) =>
        (rawType ?? "text").Trim().ToLowerInvariant();

    internal static string ResolveInputKey(PluginUiBlock block, ref int inputOrdinal)
    {
        int idx = inputOrdinal++;
        return !string.IsNullOrWhiteSpace(block.Id)
            ? $"id:{block.Id.Trim()}"
            : $"ord:{idx}:{block.Label}";
    }

    internal static (string BgKey, string BorderKey, string FgKey) ResolveToneKeys(string? tone, bool isBadge = false)
    {
        return (tone ?? "neutral").Trim().ToLowerInvariant() switch
        {
            "accent" or "info" or "success" => isBadge
                ? ("ChipBrush", "AccentBorderBrush", "AccentBrush")
                : ("PanelBrush", "BorderDarkBrush", "AccentBrush"),
            _ => isBadge
                ? ("ChipBrush", "BorderDarkBrush", "TextSecondaryBrush")
                : ("SurfaceBrush", "BorderDarkBrush", "TextPrimaryBrush")
        };
    }

    internal static string ResolveButtonClass(string? style) =>
        (style ?? "sub").Trim().ToLowerInvariant() switch
        {
            "primary" => "primaryBtn",
            "danger" => "dangerBtn",
            "ghost" => "ghostBtn",
            _ => "subBtn"
        };

    internal static void ApplyDynamicFont(TemplatedControl ctrl) =>
        ctrl[!TemplatedControl.FontFamilyProperty] = new DynamicResourceExtension("AppFontFamily");

    internal static void ApplyDynamicFont(TextBlock tb) =>
        tb[!TextBlock.FontFamilyProperty] = new DynamicResourceExtension("AppFontFamily");

    private static Control RenderHeading(PluginUiBlock block)
    {
        var title = new TextBlock
        {
            Text = block.Text,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        ApplyDynamicFont(title);
        title[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextPrimaryBrush");

        var sub = new TextBlock
        {
            Text = block.Subtitle,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = !string.IsNullOrWhiteSpace(block.Subtitle)
        };
        ApplyDynamicFont(sub);
        sub[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSecondaryBrush");

        return new StackPanel
        {
            Spacing = 3,
            Children = { title, sub },
            Tag = new RenderedBlockTag
            {
                BlockType = "heading",
                PrimaryText = title,
                SecondaryText = sub
            }
        };
    }

    private static Control RenderText(PluginUiBlock block)
    {
        var isAccent = string.Equals(block.Tone, "accent", StringComparison.OrdinalIgnoreCase)
            || string.Equals(block.Tone, "info", StringComparison.OrdinalIgnoreCase);
        var tb = new TextBlock
        {
            Text = block.Text,
            FontSize = 12.5,
            FontWeight = isAccent ? FontWeight.SemiBold : FontWeight.Normal,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18
        };
        ApplyDynamicFont(tb);
        tb[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(
            isAccent ? "AccentBrush" : (block.Muted ? "TextMutedBrush" : "TextSecondaryBrush"));
        tb.Tag = new RenderedBlockTag
        {
            BlockType = "text",
            PrimaryText = tb
        };
        return tb;
    }

    private static Control RenderBadge(PluginUiBlock block)
    {
        var (bgKey, borderKey, fgKey) = ResolveToneKeys(block.Tone, isBadge: true);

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
        border.Tag = new RenderedBlockTag
        {
            BlockType = "badge",
            ContainerBorder = border,
            PrimaryText = label
        };
        return border;
    }

    private static Control RenderCallout(PluginUiBlock block)
    {
        var (bgKey, borderKey, fgKey) = ResolveToneKeys(block.Tone);

        var title = new TextBlock
        {
            Text = block.Title,
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = !string.IsNullOrWhiteSpace(block.Title)
        };
        ApplyDynamicFont(title);
        title[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(fgKey);

        var body = new TextBlock
        {
            Text = block.Text,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 17,
            IsVisible = !string.IsNullOrWhiteSpace(block.Text)
        };
        ApplyDynamicFont(body);
        body[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSecondaryBrush");

        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12),
            Child = new StackPanel
            {
                Spacing = 4,
                Children = { title, body }
            }
        };
        border[!Border.BackgroundProperty] = new DynamicResourceExtension(bgKey);
        border[!Border.BorderBrushProperty] = new DynamicResourceExtension(borderKey);
        border.Tag = new RenderedBlockTag
        {
            BlockType = "callout",
            ContainerBorder = border,
            PrimaryText = title,
            SecondaryText = body
        };
        return border;
    }

    private static Control RenderCode(PluginUiBlock block)
    {
        if (block.ConsoleStyle)
            return RenderConsoleCode(block);

        var title = new TextBlock
        {
            Text = block.Title,
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            IsVisible = !string.IsNullOrWhiteSpace(block.Title)
        };
        ApplyDynamicFont(title);
        title[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSecondaryBrush");

        var codeText = new SelectableTextBlock
        {
            Text = block.Text,
            FontFamily = MonospaceFont,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        codeText[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSoftBrush");

        var scroll = new ScrollViewer
        {
            MaxHeight = block.MaxHeight > 0 ? block.MaxHeight : 260,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = codeText
        };

        var border = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(block.Compact ? 8 : 10),
            Padding = block.Compact ? new Thickness(12, 9) : new Thickness(14, 12),
            Child = new StackPanel
            {
                Spacing = block.Compact ? 5 : 8,
                Children = { title, scroll }
            }
        };
        border[!Border.BackgroundProperty] = new DynamicResourceExtension("SurfaceBrush");
        border[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderDarkBrush");
        border.Tag = new RenderedBlockTag
        {
            BlockType = "code",
            Compact = false,
            ContainerBorder = border,
            PrimaryText = title,
            CodeBlock = codeText,
            CodeScroll = scroll
        };
        return border;
    }

    private static Control RenderConsoleCode(PluginUiBlock block)
    {
        var linesStack = new StackPanel
        {
            Spacing = 1,
            Margin = new Thickness(0, 0, block.OnClick != null ? 32 : 0, 0)
        };
        PopulateConsoleLines(linesStack, block.Text);

        var scroll = new ScrollViewer
        {
            MinHeight = block.MinHeight > 0 ? block.MinHeight : 0,
            MaxHeight = block.MaxHeight > 0 ? block.MaxHeight : 165,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = linesStack
        };

        var panel = new Panel();
        panel.Children.Add(scroll);

        Button? copyBtn = null;
        RenderedBlockTag tag;
        if (block.OnClick != null)
        {
            copyBtn = new Button
            {
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                ZIndex = 2,
                Content = new PathIcon
                {
                    Data = Geometry.Parse("M16 1H4c-1.1 0-2 .9-2 2v14h2V3h12V1zm3 4H8c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h11c1.1 0 2-.9 2-2V7c0-1.1-.9-2-2-2zm0 16H8V7h11v14z"),
                    Width = 12,
                    Height = 12
                }
            };
            copyBtn.Classes.Add("consoleCopyBtn");
            if (!string.IsNullOrWhiteSpace(block.ActionText))
                ToolTip.SetTip(copyBtn, block.ActionText);
            panel.Children.Add(copyBtn);
        }

        var border = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8),
            ClipToBounds = true,
            Child = panel
        };
        border[!Border.BackgroundProperty] = new DynamicResourceExtension("SidebarBgBrush");
        border[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderDarkBrush");

        tag = new RenderedBlockTag
        {
            BlockType = "code",
            Compact = true,
            ContainerBorder = border,
            InnerStack = linesStack,
            CodeScroll = scroll,
            ActionButton = copyBtn,
            OnClick = block.OnClick
        };
        if (copyBtn != null)
            copyBtn.Click += (_, _) => tag.OnClick?.Invoke();

        border.Tag = tag;
        return border;
    }

    internal static void PopulateConsoleLines(StackPanel stack, string? text)
    {
        stack.Children.Clear();
        if (string.IsNullOrEmpty(text))
            return;

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        foreach (var line in lines)
        {
            var fgKey = ResolveConsoleLineBrushKey(line);
            var tb = new SelectableTextBlock
            {
                Text = line,
                FontFamily = MonospaceFont,
                FontSize = 11,
                LineHeight = 16,
                TextWrapping = TextWrapping.Wrap
            };
            tb[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(fgKey);
            stack.Children.Add(tb);
        }
    }

    private static string ResolveConsoleLineBrushKey(string line)
    {
        if (line.Contains("ERROR", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("FATAL", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Exception", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Caused by:", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("FAILURE", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("[MISSING]", StringComparison.OrdinalIgnoreCase))
        {
            return "DangerLightBrush";
        }

        if (line.Contains("WARN", StringComparison.OrdinalIgnoreCase))
            return "WarningBrush";

        return "TextSoftBrush";
    }

    private static Control RenderKv(PluginUiBlock block)
    {
        var title = new TextBlock
        {
            Text = block.Title,
            FontSize = block.Compact ? 12.5 : 13.5,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = !string.IsNullOrWhiteSpace(block.Title)
        };
        ApplyDynamicFont(title);
        title[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextPrimaryBrush");

        var rowsStack = new StackPanel { Spacing = block.Borderless ? 10 : (block.Compact ? 4 : 6) };
        PopulateKvRows(rowsStack, block.Entries, block.Compact);

        var outer = new StackPanel
        {
            Spacing = block.Compact ? 6 : 8,
            Children = { title, rowsStack }
        };

        var border = new Border
        {
            BorderThickness = new Thickness(block.Borderless ? 0 : 1),
            CornerRadius = new CornerRadius(block.Borderless ? 0 : (block.Compact ? 8 : 10)),
            Padding = block.Borderless
                ? new Thickness(4, 10)
                : (block.Compact ? new Thickness(12, 10) : new Thickness(14, 12)),
            Child = outer
        };
        border.Tag = new RenderedBlockTag
        {
            BlockType = "kv",
            Compact = block.Compact,
            Wrap = block.Borderless,
            ContainerBorder = border,
            PrimaryText = title,
            InnerStack = rowsStack
        };
        if (block.Borderless)
        {
            border.Background = Brushes.Transparent;
            border.BorderBrush = Brushes.Transparent;
        }
        else
        {
            border[!Border.BackgroundProperty] = new DynamicResourceExtension("FieldBrush");
            border[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderDarkBrush");
        }
        return border;
    }

    internal static void PopulateKvRows(StackPanel stack, IReadOnlyList<PluginUiKvEntry> entries, bool compact = false)
    {
        stack.Children.Clear();
        foreach (var entry in entries)
        {
            var keyBlock = new TextBlock
            {
                Text = entry.Key,
                FontSize = 11.5,
                MinWidth = compact ? 76 : 110,
                VerticalAlignment = VerticalAlignment.Top
            };
            ApplyDynamicFont(keyBlock);
            keyBlock[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextMutedBrush");

            var (_, _, fgKey) = ResolveToneKeys(entry.Tone);
            var valBlock = new TextBlock
            {
                Text = entry.Value,
                FontSize = 12,
                FontWeight = FontWeight.Medium,
                TextWrapping = TextWrapping.Wrap
            };
            ApplyDynamicFont(valBlock);
            valBlock[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(fgKey);

            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = compact ? 10 : 12,
                Children = { keyBlock, valBlock }
            };
            Grid.SetColumn(keyBlock, 0);
            Grid.SetColumn(valBlock, 1);
            stack.Children.Add(row);
        }
    }

    private static Control RenderDivider()
    {
        var line = new Border
        {
            Height = 1,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 2),
            Tag = new RenderedBlockTag { BlockType = "divider" }
        };
        line[!Border.BackgroundProperty] = new DynamicResourceExtension("BorderSoftBrush");
        return line;
    }
}

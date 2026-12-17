using System;
using System.Collections.Generic;
using Avalonia.Controls;

namespace ZenithLauncher.Services.Plugins.Ui;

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
    public double MinHeight { get; init; }
    public double MaxHeight { get; init; }
    public bool Wrap { get; init; } = true;
    public bool Compact { get; init; }
    public bool Fill { get; init; }
    public bool ConsoleStyle { get; init; }
    public bool Borderless { get; init; }
    public string ActionText { get; init; } = string.Empty;
    public string Justify { get; init; } = string.Empty;
    public string ColumnWidths { get; init; } = string.Empty;
    public bool IsEnabled { get; init; } = true;
    public bool IsIndeterminate { get; init; }
    public IReadOnlyList<string> Options { get; init; } = Array.Empty<string>();
    public IReadOnlyList<PluginUiListItem> Items { get; init; } = Array.Empty<PluginUiListItem>();
    public IReadOnlyList<PluginUiKvEntry> Entries { get; init; } = Array.Empty<PluginUiKvEntry>();
    public IReadOnlyList<PluginUiBlock> Children { get; init; } = Array.Empty<PluginUiBlock>();
    public Action? OnClick { get; init; }
    public Action<object?>? OnChange { get; init; }
}

internal sealed class PluginUiListItem
{
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string RightText { get; init; } = string.Empty;
    public string ActionText { get; init; } = string.Empty;
    public string ActionStyle { get; init; } = "sub";
    public Action? OnClick { get; init; }
    public Action? OnActionClick { get; init; }
}

internal sealed class PluginUiKvEntry
{
    public string Key { get; init; } = string.Empty;
    public string Value { get; init; } = string.Empty;
    public string Tone { get; init; } = "neutral";
}

internal sealed class RenderedBlockTag
{
    public string BlockType { get; init; } = string.Empty;
    public string InputKey { get; init; } = string.Empty;
    public bool Wrap { get; init; }
    public bool Compact { get; init; }
    public string Justify { get; init; } = string.Empty;
    public string ColumnWidths { get; init; } = string.Empty;
    public Control? HeaderContainer { get; init; }
    public TextBox? InputBox { get; init; }
    public TextBlock? PrimaryText { get; init; }
    public TextBlock? SecondaryText { get; init; }
    public SelectableTextBlock? CodeBlock { get; init; }
    public ScrollViewer? CodeScroll { get; init; }
    public Button? ActionButton { get; init; }
    public ProgressBar? ProgressControl { get; init; }
    public Grid? ProgressHeaderGrid { get; init; }
    public TextBlock? ProgressPercentText { get; init; }
    public ToggleSwitch? ToggleControl { get; init; }
    public ComboBox? SelectControl { get; init; }
    public StackPanel? InnerStack { get; init; }
    public Panel? RowPanel { get; init; }
    public Border? ContainerBorder { get; init; }
    public Action? OnClick { get; set; }
    public Action<object?>? OnChange { get; set; }
    public bool SuppressChange { get; set; }
}

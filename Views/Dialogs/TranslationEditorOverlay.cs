using System;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using ZenithLauncher.Extensions;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Localization;

namespace ZenithLauncher.Views.Dialogs;

/// <summary>
/// Attaches a global double-click hook to <see cref="MainWindow"/> in translation-editor builds
/// so a translator can double-click any localized UI element, edit its value live, and save to
/// <c>translations_&lt;lang&gt;.txt</c>.
/// </summary>
public static class TranslationEditorOverlay
{
    private static bool _dialogOpen;

    public static void Attach(Window owner)
    {
        owner.AddHandler(
            InputElement.PointerPressedEvent,
            (sender, args) => OnPointerPressed(owner, args),
            RoutingStrategies.Tunnel,
            handledEventsToo: true);
    }

    private static void OnPointerPressed(Window owner, PointerPressedEventArgs e)
    {
        if (_dialogOpen)
            return;

        if (e.ClickCount != 2)
            return;

        if (!e.GetCurrentPoint(owner).Properties.IsLeftButtonPressed)
            return;

        if (e.Source is not Visual start)
            return;

        // Keep normal double-click word selection inside text inputs.
        if (start is TextBox || start.FindAncestorOfType<TextBox>() != null)
            return;

        var key = ResolveTranslationKey(start);
        if (string.IsNullOrEmpty(key))
            return;

        e.Handled = true;
        ShowEditorDialog(owner, key);
    }

    private static string? ResolveTranslationKey(Visual start)
    {
        // Pass 1: exact TrExtension registration on any ancestor visual.
        for (Visual? cur = start; cur != null; cur = cur.GetVisualParent())
        {
            if (cur is AvaloniaObject ao && TrExtension.TryGetPrimaryKey(ao) is { } key)
                return key;
        }

        // Pass 2: reverse-lookup visible text for labels set in code via L10n.T(...).
        for (Visual? cur = start; cur != null; cur = cur.GetVisualParent())
        {
            var candidate = cur switch
            {
                TextBlock tb => tb.Text,
                ContentControl { Content: string s } => s,
                HeaderedContentControl { Header: string s } => s,
                _ => null,
            };

            if (!string.IsNullOrWhiteSpace(candidate) && L10n.TryFindKeyByText(candidate) is { } foundKey)
                return foundKey;
        }

        return null;
    }

    private static void ShowEditorDialog(Window owner, string key)
    {
        _dialogOpen = true;
        var langCode = L10n.CurrentLanguage;
        var englishRef = L10n.GetEnglishValue(key);
        var currentVal = L10n.T(key);
        var hasOverride = TranslationEditorService.HasOverride(langCode, key);
        var filePath = TranslationEditorService.GetOverrideFilePath(langCode);

        var editorBox = new TextBox
        {
            Text = currentVal,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 76,
            MaxHeight = 200,
            FontSize = 13,
            Padding = new Thickness(10, 8),
        };
        editorBox.Classes.Add("darkInput");
        BindResource(editorBox, TextBox.FontFamilyProperty, "AppFontFamily");

        var warnText = new TextBlock
        {
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
        };
        BindResource(warnText, TextBlock.ForegroundProperty, "WarningBrush");

        void UpdatePlaceholderWarning()
        {
            var expected = ExtractPlaceholders(englishRef);
            if (expected.Length == 0)
            {
                warnText.IsVisible = false;
                return;
            }
            var actual = ExtractPlaceholders(editorBox.Text ?? string.Empty);
            var missing = expected.Except(actual).ToArray();
            if (missing.Length > 0)
            {
                warnText.Text = $"Missing placeholders: {string.Join(", ", missing)}";
                warnText.IsVisible = true;
            }
            else
            {
                warnText.IsVisible = false;
            }
        }

        editorBox.TextChanged += (_, _) => UpdatePlaceholderWarning();
        UpdatePlaceholderWarning();

        var win = new Window
        {
            Title = $"Edit translation [{langCode}] — {key}",
            Width = 520,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            UseLayoutRounding = true,
        };
        BindResource(win, Window.BackgroundProperty, "CardBrush");
        BindResource(win, Window.ForegroundProperty, "TextPrimaryBrush");
        BindResource(win, Window.FontFamilyProperty, "AppFontFamily");

        var keyLabel = new TextBlock
        {
            Text = $"{key} ({langCode})",
            FontSize = 13,
            FontWeight = FontWeight.Bold,
            TextWrapping = TextWrapping.Wrap,
        };
        BindResource(keyLabel, TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var refText = new TextBlock
        {
            Text = englishRef,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        BindResource(refText, TextBlock.ForegroundProperty, "TextSecondaryBrush");

        var refBox = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7),
            Child = refText,
        };
        BindResource(refBox, Border.BackgroundProperty, "FieldBrush");
        BindResource(refBox, Border.BorderBrushProperty, "BorderDarkBrush");

        var pathLabel = new TextBlock
        {
            Text = filePath,
            FontSize = 10.5,
            TextWrapping = TextWrapping.Wrap,
        };
        BindResource(pathLabel, TextBlock.ForegroundProperty, "TextMutedBrush");

        var saveBtn = new Button
        {
            Content = "Save",
            Height = 32,
            MinWidth = 86,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        saveBtn.Classes.Add("primaryBtn");

        var resetBtn = new Button
        {
            Content = "Reset",
            Height = 32,
            MinWidth = 76,
            IsVisible = hasOverride,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        resetBtn.Classes.Add("subBtn");

        var cancelBtn = new Button
        {
            Content = "Cancel",
            Height = 32,
            MinWidth = 76,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        cancelBtn.Classes.Add("subBtn");

        void CommitSave()
        {
            TranslationEditorService.SetOverride(langCode, key, editorBox.Text ?? string.Empty);
            win.Close();
        }

        saveBtn.Click += (_, _) => CommitSave();
        resetBtn.Click += (_, _) =>
        {
            TranslationEditorService.RemoveOverride(langCode, key);
            win.Close();
        };
        cancelBtn.Click += (_, _) => win.Close();

        editorBox.KeyDown += (_, ke) =>
        {
            if (ke.Key == Key.Escape)
            {
                win.Close();
                ke.Handled = true;
            }
            else if (ke.Key == Key.Enter && !ke.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                CommitSave();
                ke.Handled = true;
            }
        };

        var buttonsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        buttonsRow.Children.Add(resetBtn);
        buttonsRow.Children.Add(cancelBtn);
        buttonsRow.Children.Add(saveBtn);

        var root = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(18),
        };
        root.Children.Add(keyLabel);
        root.Children.Add(refBox);
        root.Children.Add(editorBox);
        root.Children.Add(warnText);
        root.Children.Add(pathLabel);
        root.Children.Add(buttonsRow);

        win.Content = root;
        win.Opened += (_, _) =>
        {
            editorBox.Focus();
            editorBox.SelectAll();
        };
        win.Closed += (_, _) => _dialogOpen = false;
        win.KeyDown += (_, ke) =>
        {
            if (ke.Key == Key.Escape)
            {
                win.Close();
                ke.Handled = true;
            }
        };
        win.Show(owner);
    }

    private static void BindResource(Control control, AvaloniaProperty property, string resourceKey) =>
        control.Bind(property, new DynamicResourceExtension(resourceKey));

    private static string[] ExtractPlaceholders(string value) =>
        Regex.Matches(value, @"(?<!\{)\{\d+(?:,[^{}:]+)?(?::[^{}]*)?\}")
            .Select(m => m.Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();
}

using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Common.Utils;

public class MarkdownParagraphControl : TextBlock
{
    private sealed record LinkRange(int Start, int Length, string Url);
    private readonly List<LinkRange> _linkRanges = new();
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    public static readonly StyledProperty<List<MarkdownSpan>?> SpansProperty =
        AvaloniaProperty.Register<MarkdownParagraphControl, List<MarkdownSpan>?>(nameof(Spans));

    public List<MarkdownSpan>? Spans
    {
        get => GetValue(SpansProperty);
        set => SetValue(SpansProperty, value);
    }

    static MarkdownParagraphControl()
    {
        SpansProperty.Changed.AddClassHandler<MarkdownParagraphControl>((x, _) => x.UpdateInlines());
        TextProperty.Changed.AddClassHandler<MarkdownParagraphControl>((x, _) => { if (x.Spans is { Count: > 0 }) x.UpdateInlines(); });
    }

    private void UpdateInlines()
    {
        Inlines?.Clear();
        _linkRanges.Clear();

        if (Spans == null || Spans.Count == 0)
        {
            if (!string.IsNullOrEmpty(Text))
            {
                Inlines?.Add(new Run(Text));
            }
            return;
        }

        int pos = 0;
        foreach (var s in Spans)
        {
            var run = new Run(s.Text)
            {
                FontWeight = s.IsBold ? FontWeight.SemiBold : FontWeight.Normal,
                FontStyle = s.IsItalic ? FontStyle.Italic : FontStyle.Normal
            };

            if (s.IsCode)
            {
                run.FontFamily = new FontFamily("Consolas, Cascadia Code, monospace");
            }

            if (CatalogDownloadHelper.TryGetSafeExternalHttpUrl(s.LinkUrl, out var safeUrl))
            {
                run[!Run.ForegroundProperty] = new DynamicResourceExtension("AccentBrush");
                run.TextDecorations = Avalonia.Media.TextDecorations.Underline;
                _linkRanges.Add(new LinkRange(pos, s.Text.Length, safeUrl));
            }
            else
            {
                run[!Run.ForegroundProperty] = new DynamicResourceExtension(s.IsBold ? "TextPrimaryBrush" : "TextSecondaryBrush");
            }

            Inlines?.Add(run);
            pos += s.Text.Length;
        }
    }

    private string? HitTestLink(Point point)
    {
        if (_linkRanges.Count == 0 || TextLayout == null) return null;
        var hit = TextLayout.HitTestPoint(point);
        if (!hit.IsInside) return null;
        int idx = hit.TextPosition;
        foreach (var range in _linkRanges)
        {
            if (idx >= range.Start && idx < range.Start + range.Length)
                return range.Url;
        }
        return null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_linkRanges.Count == 0) return;
        Cursor = HitTestLink(e.GetPosition(this)) != null ? HandCursor : Cursor.Default;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_linkRanges.Count > 0)
            Cursor = Cursor.Default;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_linkRanges.Count == 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var url = HitTestLink(e.GetPosition(this));
        if (CatalogDownloadHelper.TryGetSafeExternalHttpUrl(url, out var safeUrl))
        {
            CatalogDownloadHelper.OpenUrlExternal(safeUrl, $"Failed to open markdown link: {safeUrl}");
            e.Handled = true;
        }
    }
}

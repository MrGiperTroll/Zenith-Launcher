using System;
using System.Collections.Generic;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using ZenithLauncher.Controls.Markdown;

namespace ZenithLauncher.Common.Utils;

public partial class MarkdownBlock : ObservableObject, IDisposable
{
    public MarkdownBlockType Type { get; init; }
    public string Text { get; init; } = "";
    public string ImageUrl { get; init; } = "";
    public string LinkUrl { get; init; } = "";
    public MarkdownTableData? Table { get; init; }
    public List<MarkdownSpan> Spans { get; init; } = new();
    public List<MarkdownSocialButton> SocialButtons { get; init; } = new();

    private volatile bool _disposed;

    [ObservableProperty]
    private Bitmap? _imageBitmap;

    public bool HasImageBitmap => ImageBitmap != null;

    public bool IsBannerImage => Type == MarkdownBlockType.BannerImage;
    public bool IsSocialButtons => Type == MarkdownBlockType.SocialButtons && SocialButtons.Count > 0;
    public bool IsDividerImage => Type == MarkdownBlockType.DividerImage;
    public bool IsDividerLine => Type == MarkdownBlockType.DividerLine;
    public bool IsHeadlineImage => Type == MarkdownBlockType.HeadlineImage;
    public bool IsContentImage => Type == MarkdownBlockType.ContentImage;
    public bool HasLinkUrl => !string.IsNullOrWhiteSpace(LinkUrl);
    public bool IsHeader1 => Type == MarkdownBlockType.Header1;
    public bool IsHeader2 => Type == MarkdownBlockType.Header2;
    public bool IsHeader3 => Type == MarkdownBlockType.Header3;
    public bool IsParagraph => Type == MarkdownBlockType.Paragraph;
    public bool IsBullet => Type == MarkdownBlockType.Bullet;
    public bool IsTable => Type == MarkdownBlockType.Table && Table != null;
    public bool IsBlockquote => Type == MarkdownBlockType.Blockquote;

    public void LoadImages()
    {
        if (_disposed) return;
        if (IsSocialButtons)
        {
            foreach (var btn in SocialButtons)
            {
                btn.LoadIcon();
            }
            return;
        }

        if (string.IsNullOrWhiteSpace(ImageUrl) || ImageBitmap != null) return;
        MarkdownImageHelper.LoadBitmapAsync(
            ImageUrl,
            () => _disposed,
            MarkdownImageHelper.DecodeMaxWidth720,
            bmp =>
            {
                var old = ImageBitmap;
                ImageBitmap = bmp;
                try { old?.Dispose(); } catch { }
                OnPropertyChanged(nameof(HasImageBitmap));
            });
    }

    public void Dispose()
    {
        _disposed = true;
        try { ImageBitmap?.Dispose(); } catch { }
        ImageBitmap = null;
        if (SocialButtons != null)
        {
            foreach (var b in SocialButtons)
                b.Dispose();
        }
    }
}

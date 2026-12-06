using System;
using System.Collections.Generic;
using System.Linq;

namespace ZenithLauncher.Common.Utils;

public enum MarkdownBlockType
{
    BannerImage,
    SocialButtons,
    DividerImage,
    DividerLine,
    HeadlineImage,
    ContentImage,
    Header1,
    Header2,
    Header3,
    Paragraph,
    Bullet,
    Table,
    Blockquote
}

public class MarkdownSpan
{
    public string Text { get; init; } = "";
    public bool IsBold { get; init; }
    public bool IsItalic { get; init; }
    public bool IsCode { get; init; }
    public string? LinkUrl { get; init; }
}

public class MarkdownTableRow
{
    public List<string> Cells { get; init; } = new();
}

public class MarkdownTableData
{
    public List<string> Headers { get; init; } = new();
    public List<MarkdownTableRow> Rows { get; init; } = new();
    public int ColumnCount => Math.Max(Headers.Count > 0 ? Headers.Count : 1, Rows.Count > 0 ? Rows.Max(r => r.Cells.Count) : 1);
}

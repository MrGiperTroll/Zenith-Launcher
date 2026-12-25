using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Common.Utils;

public static partial class MarkdownBlockParser
{
    private static readonly Regex BannerRegex = new(@"\[!\[(.*?)\]\((https?://[^\s\)]+)\)\]\((https?://[^\s\)]+)\)|!\[(.*?)\]\((https?://[^\s\)]+)\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HeadlineImgRegex = new(@"(?:<img\s+[^>]*src=[""']([^""']*(?:headline|header|title|features|about|download)[^""']*)[""'][^>]*alt=[""']([^""']*)[""']|!\[([^\]]*)\]\((https?://[^)]*(?:headline|header|title|features|about|download)[^)]*)\))", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DividerImgRegex = new(@"(?:!\[Divider\]\((https?://[^\)]+)\)|<img\s+[^>]*(?:divider|line|bar)[^>]*src=[""']([^""']+)[""'])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SocialRowRegex = new(@"<a\s+[^>]*href=[""']([^""']+)[""'][^>]*>\s*<img\s+[^>]*src=[""']([^""']+)[""'](?:[^>]*alt=[""']([^""']*)[""'])?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MarkdownBadgeRegex = new(@"\[!\[(.*?)\]\((https?://[^\)]+)\)\]\((https?://[^\)]+)\)", RegexOptions.Compiled);
    private static readonly Regex BulletRegex = new(@"^[\-\*\+]\s+(.+)$", RegexOptions.Compiled);

    private static string SafeHttpUrl(string? raw) =>
        CatalogDownloadHelper.TryGetSafeExternalHttpUrl(raw, out var safe) ? safe : "";

    private static bool IsBadgeOrShield(string? imgUrl, string? alt, string? linkUrl)
    {
        var img = imgUrl ?? "";
        var a = (alt ?? "").Trim();
        var link = linkUrl ?? "";

        if (img.Contains("shields.io", StringComparison.OrdinalIgnoreCase) ||
            img.Contains("cf.way2muchnoise.eu", StringComparison.OrdinalIgnoreCase) ||
            img.Contains("badgen.net", StringComparison.OrdinalIgnoreCase) ||
            img.Contains("img.shields", StringComparison.OrdinalIgnoreCase) ||
            img.Contains("badge", StringComparison.OrdinalIgnoreCase) ||
            img.Contains("button", StringComparison.OrdinalIgnoreCase) ||
            img.Contains("modrinth.com/assets", StringComparison.OrdinalIgnoreCase))
            return true;

        if (img.Contains("ytimg.com", StringComparison.OrdinalIgnoreCase) ||
            img.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) ||
            link.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) ||
            link.Contains("youtu.be", StringComparison.OrdinalIgnoreCase) ||
            img.Contains("imgur.com", StringComparison.OrdinalIgnoreCase) ||
            img.Contains("screenshot", StringComparison.OrdinalIgnoreCase) ||
            img.Contains("banner", StringComparison.OrdinalIgnoreCase) ||
            img.Contains("preview", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.IsNullOrWhiteSpace(link) && img.Length > 0 && a.Length > 0 && a.Length <= 28)
            return true;

        return false;
    }

    public static List<MarkdownBlock> Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new();

        string processed = raw;
        if (processed.Contains('<') && processed.Contains('>'))
        {
            processed = Regex.Replace(processed, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
            processed = Regex.Replace(processed, @"</?(?:p|h[1-6]|ul|ol|li|hr|table|tr|blockquote|div|center)[^>]*>", "\n$0\n", RegexOptions.IgnoreCase);
        }

        processed = ResolveReferenceLinks(processed);

        var lines = processed.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var blocks = new List<MarkdownBlock>();
        int i = 0;
        bool firstBannerFound = false;

        while (i < lines.Length)
        {
            var line = lines[i].Trim();
            if (string.IsNullOrWhiteSpace(line))
            {
                i++;
                continue;
            }

            // 0. Blockquote: lines starting with >
            if (line.StartsWith('>'))
            {
                var quoteText = line.TrimStart('>', ' ').Trim();
                if (!string.IsNullOrWhiteSpace(quoteText))
                {
                    blocks.Add(new MarkdownBlock
                    {
                        Type = MarkdownBlockType.Blockquote,
                        Text = CleanText(quoteText),
                        Spans = ParseSpans(quoteText)
                    });
                }
                i++;
                continue;
            }

            // 0b. Markdown badge links: group consecutive badge lines (allowing single blank separators between badges)
            var badgeProbeMatches = MarkdownBadgeRegex.Matches(line);
            if (badgeProbeMatches.Count > 1 ||
                (badgeProbeMatches.Count == 1 && IsBadgeOrShield(badgeProbeMatches[0].Groups[2].Value, badgeProbeMatches[0].Groups[1].Value, badgeProbeMatches[0].Groups[3].Value)))
            {
                var buttons = new List<MarkdownSocialButton>();
                while (i < lines.Length)
                {
                    var curLine = lines[i].Trim();
                    if (string.IsNullOrWhiteSpace(curLine))
                    {
                        if (i + 1 < lines.Length)
                        {
                            var nextLine = lines[i + 1].Trim();
                            var nextMs = MarkdownBadgeRegex.Matches(nextLine);
                            if (nextMs.Count > 1 || (nextMs.Count == 1 && IsBadgeOrShield(nextMs[0].Groups[2].Value, nextMs[0].Groups[1].Value, nextMs[0].Groups[3].Value)))
                            {
                                i++;
                                continue;
                            }
                        }
                        break;
                    }
                    var ms = MarkdownBadgeRegex.Matches(curLine);
                    if (ms.Count == 0) break;
                    if (ms.Count == 1 && !IsBadgeOrShield(ms[0].Groups[2].Value, ms[0].Groups[1].Value, ms[0].Groups[3].Value)) break;
                    foreach (Match m in ms)
                    {
                        var imgUrl = SafeHttpUrl(m.Groups[2].Value);
                        if (string.IsNullOrEmpty(imgUrl)) continue;
                        buttons.Add(new MarkdownSocialButton
                        {
                            Alt = m.Groups[1].Value,
                            ImageUrl = imgUrl,
                            LinkUrl = SafeHttpUrl(m.Groups[3].Value)
                        });
                    }
                    i++;
                }
                if (buttons.Count > 0)
                {
                    var block = new MarkdownBlock
                    {
                        Type = MarkdownBlockType.SocialButtons,
                        SocialButtons = buttons
                    };
                    block.LoadImages();
                    blocks.Add(block);
                    continue;
                }
            }

            // 1. Social / badge buttons row: <p align="center">...<a href="..."><img ...></a>...</p>
            if (line.Contains("<p", StringComparison.OrdinalIgnoreCase) &&
                (line.Contains("discord", StringComparison.OrdinalIgnoreCase) ||
                 line.Contains("github", StringComparison.OrdinalIgnoreCase) ||
                 line.Contains("curseforge", StringComparison.OrdinalIgnoreCase) ||
                 line.Contains("modrinth", StringComparison.OrdinalIgnoreCase) ||
                 line.Contains("shields.io", StringComparison.OrdinalIgnoreCase) ||
                 line.Contains("cf.way2muchnoise.eu", StringComparison.OrdinalIgnoreCase) ||
                 line.Contains("patreon", StringComparison.OrdinalIgnoreCase) ||
                 line.Contains("kofi", StringComparison.OrdinalIgnoreCase)))
            {
                var pChunk = line;
                while (i < lines.Length && !lines[i].Contains("</p>", StringComparison.OrdinalIgnoreCase))
                {
                    i++;
                    if (i < lines.Length) pChunk += " " + lines[i].Trim();
                }
                var buttons = new List<MarkdownSocialButton>();
                foreach (Match m in SocialRowRegex.Matches(pChunk))
                {
                    var imgUrl = SafeHttpUrl(m.Groups[2].Value);
                    if (string.IsNullOrEmpty(imgUrl)) continue;
                    buttons.Add(new MarkdownSocialButton
                    {
                        LinkUrl = SafeHttpUrl(m.Groups[1].Value),
                        ImageUrl = imgUrl,
                        Alt = m.Groups[3].Value
                    });
                }
                if (buttons.Count > 0)
                {
                    var block = new MarkdownBlock
                    {
                        Type = MarkdownBlockType.SocialButtons,
                        SocialButtons = buttons
                    };
                    block.LoadImages();
                    blocks.Add(block);
                }
                i++;
                continue;
            }

            // 1b. Markdown badge links row: [![...](...)](...)
            var mdBadgeMatches = MarkdownBadgeRegex.Matches(line);
            if (mdBadgeMatches.Count > 1 || (mdBadgeMatches.Count == 1 && (line.Contains("shields.io", StringComparison.OrdinalIgnoreCase) || line.Contains("cf.way2muchnoise.eu", StringComparison.OrdinalIgnoreCase))))
            {
                var buttons = new List<MarkdownSocialButton>();
                foreach (Match m in mdBadgeMatches)
                {
                    var imgUrl = SafeHttpUrl(m.Groups[2].Value);
                    if (string.IsNullOrEmpty(imgUrl)) continue;
                    buttons.Add(new MarkdownSocialButton
                    {
                        Alt = m.Groups[1].Value,
                        ImageUrl = imgUrl,
                        LinkUrl = SafeHttpUrl(m.Groups[3].Value)
                    });
                }
                if (buttons.Count > 0)
                {
                    var block = new MarkdownBlock
                    {
                        Type = MarkdownBlockType.SocialButtons,
                        SocialButtons = buttons
                    };
                    block.LoadImages();
                    blocks.Add(block);
                    i++;
                    continue;
                }
            }

            // 2. Divider image: ![Divider](...divider...)
            var divMatch = DividerImgRegex.Match(line);
            if (divMatch.Success)
            {
                var url = SafeHttpUrl(!string.IsNullOrWhiteSpace(divMatch.Groups[1].Value) ? divMatch.Groups[1].Value : divMatch.Groups[2].Value);
                if (!string.IsNullOrEmpty(url))
                {
                    var block = new MarkdownBlock
                    {
                        Type = MarkdownBlockType.DividerImage,
                        ImageUrl = url
                    };
                    block.LoadImages();
                    blocks.Add(block);
                }
                i++;
                continue;
            }

            // Plain divider: ---, ***, ___, <hr>, <hr/>
            if (line.StartsWith("---") || line.StartsWith("***") || line.StartsWith("___") ||
                line.Equals("<hr>", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("<hr/>", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("<hr />", StringComparison.OrdinalIgnoreCase))
            {
                blocks.Add(new MarkdownBlock { Type = MarkdownBlockType.DividerLine });
                i++;
                continue;
            }

            // 3. Headline image: About.png, Features.png, etc.
            var headImgMatch = HeadlineImgRegex.Match(line);
            if (headImgMatch.Success)
            {
                var url = SafeHttpUrl(!string.IsNullOrWhiteSpace(headImgMatch.Groups[1].Value) ? headImgMatch.Groups[1].Value : headImgMatch.Groups[4].Value);
                var alt = !string.IsNullOrWhiteSpace(headImgMatch.Groups[2].Value) ? headImgMatch.Groups[2].Value : headImgMatch.Groups[3].Value;
                if (!string.IsNullOrEmpty(url))
                {
                    var block = new MarkdownBlock
                    {
                        Type = MarkdownBlockType.HeadlineImage,
                        ImageUrl = url,
                        Text = alt
                    };
                    block.LoadImages();
                    blocks.Add(block);
                }
                i++;
                continue;
            }

            // 4. Markdown image (optionally linked: [![alt](img)](url)) or HTML img
            var bannerMatch = BannerRegex.Match(line);
            if (bannerMatch.Success)
            {
                var isLinkedImg = bannerMatch.Groups[2].Success;
                var alt = isLinkedImg ? bannerMatch.Groups[1].Value : bannerMatch.Groups[4].Value;
                var url = SafeHttpUrl(isLinkedImg ? bannerMatch.Groups[2].Value : bannerMatch.Groups[5].Value);
                var linkUrl = isLinkedImg ? SafeHttpUrl(bannerMatch.Groups[3].Value) : "";

                if (string.IsNullOrEmpty(url))
                {
                    i++;
                    continue;
                }

                if (IsBadgeOrShield(url, alt, linkUrl))
                {
                    var block = new MarkdownBlock
                    {
                        Type = MarkdownBlockType.SocialButtons,
                        SocialButtons = new List<MarkdownSocialButton>
                        {
                            new() { Alt = alt, ImageUrl = url, LinkUrl = linkUrl }
                        }
                    };
                    block.LoadImages();
                    blocks.Add(block);
                }
                else if (!firstBannerFound && i < 4)
                {
                    firstBannerFound = true;
                    var bannerBlock = new MarkdownBlock
                    {
                        Type = MarkdownBlockType.BannerImage,
                        ImageUrl = url,
                        LinkUrl = linkUrl,
                        Text = alt
                    };
                    bannerBlock.LoadImages();
                    blocks.Add(bannerBlock);
                }
                else
                {
                    var contentBlock = new MarkdownBlock
                    {
                        Type = MarkdownBlockType.ContentImage,
                        ImageUrl = url,
                        LinkUrl = linkUrl,
                        Text = alt
                    };
                    contentBlock.LoadImages();
                    blocks.Add(contentBlock);
                }
                i++;
                continue;
            }

            var htmlLinkedMatch = SocialRowRegex.Match(line);
            if (htmlLinkedMatch.Success)
            {
                var href = SafeHttpUrl(htmlLinkedMatch.Groups[1].Value);
                var src = SafeHttpUrl(htmlLinkedMatch.Groups[2].Value);
                var alt = htmlLinkedMatch.Groups[3].Success ? htmlLinkedMatch.Groups[3].Value : "";
                if (IsBadgeOrShield(src, alt, href) || SocialRowRegex.Matches(line).Count > 1)
                {
                    var buttons = new List<MarkdownSocialButton>();
                    foreach (Match m in SocialRowRegex.Matches(line))
                    {
                        var safeSrc = SafeHttpUrl(m.Groups[2].Value);
                        if (string.IsNullOrEmpty(safeSrc)) continue;
                        buttons.Add(new MarkdownSocialButton
                        {
                            LinkUrl = SafeHttpUrl(m.Groups[1].Value),
                            ImageUrl = safeSrc,
                            Alt = m.Groups[3].Success ? m.Groups[3].Value : ""
                        });
                    }
                    if (buttons.Count > 0)
                    {
                        var block = new MarkdownBlock { Type = MarkdownBlockType.SocialButtons, SocialButtons = buttons };
                        block.LoadImages();
                        blocks.Add(block);
                    }
                }
                else if (!string.IsNullOrEmpty(src))
                {
                    var contentBlock = new MarkdownBlock
                    {
                        Type = (!firstBannerFound && i < 4) ? MarkdownBlockType.BannerImage : MarkdownBlockType.ContentImage,
                        ImageUrl = src,
                        LinkUrl = href,
                        Text = alt
                    };
                    if (contentBlock.Type == MarkdownBlockType.BannerImage) firstBannerFound = true;
                    contentBlock.LoadImages();
                    blocks.Add(contentBlock);
                }
                i++;
                continue;
            }

            var htmlImgMatch = Regex.Match(line, @"<img\s+[^>]*src=[""'](https?://[^""']+)[""'][^>]*>", RegexOptions.IgnoreCase);
            if (htmlImgMatch.Success)
            {
                var url = SafeHttpUrl(htmlImgMatch.Groups[1].Value);
                if (string.IsNullOrEmpty(url))
                {
                    i++;
                    continue;
                }
                if (IsBadgeOrShield(url, "", ""))
                {
                    var block = new MarkdownBlock
                    {
                        Type = MarkdownBlockType.SocialButtons,
                        SocialButtons = new List<MarkdownSocialButton>
                        {
                            new() { Alt = "", ImageUrl = url, LinkUrl = "" }
                        }
                    };
                    block.LoadImages();
                    blocks.Add(block);
                }
                else if (!firstBannerFound && i < 4)
                {
                    firstBannerFound = true;
                    var bannerBlock = new MarkdownBlock
                    {
                        Type = MarkdownBlockType.BannerImage,
                        ImageUrl = url
                    };
                    bannerBlock.LoadImages();
                    blocks.Add(bannerBlock);
                }
                else
                {
                    var contentBlock = new MarkdownBlock
                    {
                        Type = MarkdownBlockType.ContentImage,
                        ImageUrl = url
                    };
                    contentBlock.LoadImages();
                    blocks.Add(contentBlock);
                }
                i++;
                continue;
            }

            // 5. HTML Table: <table ...> ... </table>
            if (line.StartsWith("<table", StringComparison.OrdinalIgnoreCase))
            {
                var tableChunk = line;
                while (i < lines.Length && !lines[i].Contains("</table>", StringComparison.OrdinalIgnoreCase))
                {
                    i++;
                    if (i < lines.Length) tableChunk += " " + lines[i].Trim();
                }

                var headers = new List<string>();
                var rows = new List<MarkdownTableRow>();

                foreach (Match thMatch in Regex.Matches(tableChunk, @"<th[^>]*>(.*?)</th>", RegexOptions.IgnoreCase | RegexOptions.Singleline))
                {
                    var cleanH = CleanText(thMatch.Groups[1].Value);
                    if (!string.IsNullOrEmpty(cleanH)) headers.Add(cleanH);
                }

                foreach (Match trMatch in Regex.Matches(tableChunk, @"<tr[^>]*>(.*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.Singleline))
                {
                    var trContent = trMatch.Groups[1].Value;
                    var cells = new List<string>();
                    foreach (Match tdMatch in Regex.Matches(trContent, @"<td[^>]*>(.*?)</td>", RegexOptions.IgnoreCase | RegexOptions.Singleline))
                    {
                        cells.Add(CleanText(tdMatch.Groups[1].Value));
                    }
                    if (cells.Count > 0)
                    {
                        rows.Add(new MarkdownTableRow { Cells = cells });
                    }
                }

                if (headers.Count > 0 || rows.Count > 0)
                {
                    blocks.Add(new MarkdownBlock
                    {
                        Type = MarkdownBlockType.Table,
                        Table = new MarkdownTableData { Headers = headers, Rows = rows }
                    });
                }
                i++;
                continue;
            }

            // 6. Section headers: Markdown (###, ##, #) and HTML (<h1>, <h2>, <h3>...)
            var htmlHeaderMatch = Regex.Match(line, @"^<h([1-6])[^>]*>(.*?)(?:</h\1>)?$", RegexOptions.IgnoreCase);
            if (htmlHeaderMatch.Success)
            {
                int hLevel = int.Parse(htmlHeaderMatch.Groups[1].Value);
                string hText = CleanText(htmlHeaderMatch.Groups[2].Value);
                if (!string.IsNullOrWhiteSpace(hText))
                {
                    var hType = hLevel switch
                    {
                        1 => MarkdownBlockType.Header1,
                        2 => MarkdownBlockType.Header2,
                        _ => MarkdownBlockType.Header3
                    };
                    blocks.Add(new MarkdownBlock { Type = hType, Text = hText });
                }
                i++;
                continue;
            }

            if (line.StartsWith("### "))
            {
                blocks.Add(new MarkdownBlock { Type = MarkdownBlockType.Header3, Text = CleanText(line[4..]) });
                i++;
                continue;
            }
            if (line.StartsWith("## "))
            {
                blocks.Add(new MarkdownBlock { Type = MarkdownBlockType.Header2, Text = CleanText(line[3..]) });
                i++;
                continue;
            }
            if (line.StartsWith("# "))
            {
                blocks.Add(new MarkdownBlock { Type = MarkdownBlockType.Header1, Text = CleanText(line[2..]) });
                i++;
                continue;
            }

            // 7. Markdown Table (| Col 1 | Col 2 |)
            if (line.StartsWith('|') && line.Count(c => c == '|') >= 2)
            {
                var headers = line.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(s => CleanText(s.Trim())).Where(s => !string.IsNullOrEmpty(s)).ToList();
                i++;
                if (i < lines.Length && lines[i].Trim().StartsWith('|') && lines[i].Contains('-'))
                {
                    i++;
                }
                var rows = new List<MarkdownTableRow>();
                while (i < lines.Length && lines[i].Trim().StartsWith('|'))
                {
                    var cells = lines[i].Trim().Split('|', StringSplitOptions.RemoveEmptyEntries).Select(s => CleanText(s.Trim())).ToList();
                    if (cells.Count > 0)
                    {
                        rows.Add(new MarkdownTableRow { Cells = cells });
                    }
                    i++;
                }

                if (headers.Count > 0 || rows.Count > 0)
                {
                    blocks.Add(new MarkdownBlock
                    {
                        Type = MarkdownBlockType.Table,
                        Table = new MarkdownTableData { Headers = headers, Rows = rows }
                    });
                }
                continue;
            }

            // 8. Bullets: Markdown (- / * / +) and HTML (<li>...</li>)
            var htmlLiMatch = Regex.Match(line, @"^<li[^>]*>(.*?)(?:</li>)?$", RegexOptions.IgnoreCase);
            if (htmlLiMatch.Success)
            {
                var rawLi = htmlLiMatch.Groups[1].Value;
                var cleanedLi = CleanText(rawLi);
                if (!string.IsNullOrWhiteSpace(cleanedLi))
                {
                    blocks.Add(new MarkdownBlock
                    {
                        Type = MarkdownBlockType.Bullet,
                        Text = cleanedLi,
                        Spans = ParseSpans(rawLi)
                    });
                }
                i++;
                continue;
            }

            var bulletMatch = BulletRegex.Match(line);
            if (bulletMatch.Success)
            {
                var rawBullet = bulletMatch.Groups[1].Value;
                blocks.Add(new MarkdownBlock
                {
                    Type = MarkdownBlockType.Bullet,
                    Text = CleanText(rawBullet),
                    Spans = ParseSpans(rawBullet)
                });
                i++;
                continue;
            }

            // 9. Paragraph
            var cleaned = CleanText(line);
            if (!string.IsNullOrWhiteSpace(cleaned))
            {
                if (!cleaned.Equals("!") && !cleaned.StartsWith("<") && !cleaned.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    blocks.Add(new MarkdownBlock
                    {
                        Type = MarkdownBlockType.Paragraph,
                        Text = cleaned,
                        Spans = ParseSpans(line)
                    });
                }
            }
            i++;
        }

        return blocks;
    }
}

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace ZenithLauncher.Common.Utils;

public static partial class MarkdownBlockParser
{
    private static readonly Regex InlineTokenRegex = new(
        @"(?:<a\s+[^>]*href=[""']([^""']+)[""'][^>]*>(.*?)<\/a>|\[([^\]]+)\]\((https?:\/\/[^\)\s]+)\)|\*\*(.+?)\*\*|__(.+?)__|<b>(.*?)<\/b>|<strong>(.*?)<\/strong>|\*([^\*\r\n]+)\*|_([^_\r\n]+)_|<i>(.*?)<\/i>|<em>(.*?)<\/em>|`([^`\r\n]+)`|<code>(.*?)<\/code>)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static string ResolveReferenceLinks(string processed)
    {
        // 1. Resolve reference-style link definitions: [id]: url
        var linkDefinitions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var refDefRegex = new Regex(@"^\s*\[([^\]]+)\]:\s*(\S+)", RegexOptions.Multiline);
        foreach (Match m in refDefRegex.Matches(processed))
        {
            var key = m.Groups[1].Value.Trim();
            var url = SafeHttpUrl(m.Groups[2].Value.Trim());
            if (!string.IsNullOrEmpty(url))
                linkDefinitions[key] = url;
        }
        processed = refDefRegex.Replace(processed, "");

        // 2. Resolve image reference links: [![alt](img)][ref] -> [![alt](img)](url)
        processed = Regex.Replace(processed, @"\[!\[(.*?)\]\((https?:\/\/[^\)]+)\)\]\[([^\]]+)\]", m =>
        {
            var refKey = m.Groups[3].Value.Trim();
            if (linkDefinitions.TryGetValue(refKey, out var url))
                return $"[![" + m.Groups[1].Value + "](" + m.Groups[2].Value + ")](" + url + ")";
            return m.Value;
        });

        // 3. Resolve inline text reference links: [text][ref] -> [text](url)
        processed = Regex.Replace(processed, @"\[([^\]]+)\]\[([^\]]+)\]", m =>
        {
            var text = m.Groups[1].Value;
            var refKey = m.Groups[2].Value.Trim();
            if (linkDefinitions.TryGetValue(refKey, out var url))
                return "[" + text + "](" + url + ")";
            return "[" + text + "]";
        });

        return processed;
    }

    private static List<MarkdownSpan> ParseSpans(string line)
    {
        var spans = new List<MarkdownSpan>();
        if (string.IsNullOrWhiteSpace(line)) return spans;

        int lastIdx = 0;
        foreach (Match m in InlineTokenRegex.Matches(line))
        {
            if (m.Index > lastIdx)
            {
                var normal = CleanTextPreservePadding(line[lastIdx..m.Index]);
                if (!string.IsNullOrEmpty(normal)) spans.Add(new MarkdownSpan { Text = normal });
            }

            if (m.Groups[1].Success) // HTML link: <a href="url">text</a>
            {
                var linkUrl = SafeHttpUrl(m.Groups[1].Value.Trim());
                var linkText = CleanText(m.Groups[2].Value);
                if (!string.IsNullOrEmpty(linkText))
                    spans.Add(new MarkdownSpan { Text = linkText, LinkUrl = string.IsNullOrEmpty(linkUrl) ? null : linkUrl });
            }
            else if (m.Groups[3].Success) // Markdown link: [Text](Url)
            {
                var linkText = CleanText(m.Groups[3].Value);
                var linkUrl = SafeHttpUrl(m.Groups[4].Value.Trim());
                if (!string.IsNullOrEmpty(linkText))
                    spans.Add(new MarkdownSpan { Text = linkText, LinkUrl = string.IsNullOrEmpty(linkUrl) ? null : linkUrl });
            }
            else if (m.Groups[5].Success || m.Groups[6].Success || m.Groups[7].Success || m.Groups[8].Success)
            {
                var bold = CleanText(m.Groups[5].Success ? m.Groups[5].Value :
                                     m.Groups[6].Success ? m.Groups[6].Value :
                                     m.Groups[7].Success ? m.Groups[7].Value :
                                     m.Groups[8].Value);
                if (!string.IsNullOrEmpty(bold))
                    spans.Add(new MarkdownSpan { Text = bold, IsBold = true });
            }
            else if (m.Groups[9].Success || m.Groups[10].Success || m.Groups[11].Success || m.Groups[12].Success)
            {
                var innerRaw = m.Groups[9].Success ? m.Groups[9].Value :
                               m.Groups[10].Success ? m.Groups[10].Value :
                               m.Groups[11].Success ? m.Groups[11].Value :
                               m.Groups[12].Value;
                if (innerRaw.Contains("](") || innerRaw.Contains("<a ", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var nested in ParseSpans(innerRaw))
                    {
                        spans.Add(new MarkdownSpan
                        {
                            Text = nested.Text,
                            IsBold = nested.IsBold,
                            IsItalic = true,
                            IsCode = nested.IsCode,
                            LinkUrl = nested.LinkUrl
                        });
                    }
                }
                else
                {
                    var italicText = CleanText(innerRaw);
                    if (!string.IsNullOrEmpty(italicText))
                        spans.Add(new MarkdownSpan { Text = italicText, IsItalic = true });
                }
            }
            else
            {
                var codeText = CleanText(m.Groups[13].Success ? m.Groups[13].Value : m.Groups[14].Value);
                if (!string.IsNullOrEmpty(codeText))
                    spans.Add(new MarkdownSpan { Text = codeText, IsBold = true, IsCode = true });
            }
            lastIdx = m.Index + m.Length;
        }

        if (lastIdx < line.Length)
        {
            var remaining = CleanTextPreservePadding(line[lastIdx..]);
            if (!string.IsNullOrEmpty(remaining)) spans.Add(new MarkdownSpan { Text = remaining });
        }

        return spans;
    }

    private static string CleanTextPreservePadding(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var lead = s.Length > 0 && char.IsWhiteSpace(s[0]) ? " " : "";
        var trail = s.Length > 1 && char.IsWhiteSpace(s[^1]) ? " " : "";
        var core = CleanText(s);
        if (string.IsNullOrEmpty(core))
            return string.IsNullOrWhiteSpace(s) ? " " : "";
        return lead + core + trail;
    }

    private static string CleanText(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = Regex.Replace(s, @"<[^>]+>", " ");
        s = Regex.Replace(s, @"\[([^\]]+)\]\([^)]*\)", "$1");
        s = Regex.Replace(s, @"\[([^\]]+)\]\[[^\]]*\]", "$1");
        s = s.Replace("&nbsp;", " ")
             .Replace("&amp;", "&")
             .Replace("&lt;", "<")
             .Replace("&gt;", ">")
             .Replace("&quot;", "\"")
             .Replace("&#39;", "'")
             .Replace("&apos;", "'")
             .Replace("&#x27;", "'")
             .Replace("&bull;", "•")
             .Replace("&ndash;", "–")
             .Replace("&mdash;", "—")
             .Replace("&hellip;", "…")
             .Replace("&copy;", "©")
             .Replace("&reg;", "®")
             .Replace("&trade;", "™")
             .Replace(":white_check_mark:", "✓")
             .Replace(":x:", "✗");
        return s.Trim();
    }
}

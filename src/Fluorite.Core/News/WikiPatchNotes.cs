using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Fluorite.Core.News;

public sealed class WikiParseResponse
{
    public WikiParsePage? Parse { get; set; }
    public WikiParseError? Error { get; set; }
}

public sealed class WikiParsePage
{
    public string? Title { get; set; }
    public string? Text { get; set; }
}

public sealed class WikiParseError
{
    public string? Code { get; set; }
    public string? Info { get; set; }
}

/// <summary>
/// Cleans MediaWiki <c>action=parse</c> HTML from Minecraft Wiki version pages into compact, self-contained
/// patch-notes HTML suitable for rendering in Fluorite's themed WebView2.
/// </summary>
public static partial class WikiPatchNotes
{
    private static readonly string[] s_stripClasses =
    [
        "infobox", "msgbox", "hatnote", "navbox", "ambox", "mbox",
        "toc", "noprint", "shortdescription", "mw-editsection", "mw-empty-elt", "nomobile",
    ];

    private static readonly HashSet<string> s_stopSections = new(StringComparer.OrdinalIgnoreCase)
    {
        "videos", "video", "trivia", "gallery", "issues", "references", "navigation",
        "notes", "external links", "see also", "footnotes", "further reading",
        "视频", "你知道吗", "画廊", "漏洞", "参考", "导航", "注释", "外部链接", "参见", "备注", "另见",
    };

    public static bool IsTrustedWikiUri(Uri? uri) =>
        uri is not null
        && uri.IsAbsoluteUri
        && uri.Scheme == Uri.UriSchemeHttps
        && (uri.Host.Equals("minecraft.wiki", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("zh.minecraft.wiki", StringComparison.OrdinalIgnoreCase));

    public static Uri? TryParseTrustedWikiUri(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsTrustedWikiUri(uri) ? uri : null;

    /// <summary>
    /// Removes wiki chrome (infoboxes, message boxes, citations, trailing trivia/navigation sections) and rewrites
    /// relative links/images against <paramref name="pageUri"/>. Returns empty string if no usable body remains.
    /// </summary>
    public static string CleanHtml(string rawHtml, Uri pageUri, bool chinese = false)
    {
        if (string.IsNullOrWhiteSpace(rawHtml) || !IsTrustedWikiUri(pageUri))
            return "";

        var html = HtmlComment().Replace(rawHtml, "");
        html = StyleScriptTag().Replace(html, "");
        html = LinkMetaBaseTag().Replace(html, "");
        html = ReferenceSup().Replace(html, "");
        html = StripElementsByClass(html, "div");
        html = StripElementsByClass(html, "table");
        html = TruncateTrailingSections(html);
        html = RewriteUrls(html, pageUri.GetLeftPart(UriPartial.Authority));
        html = SrcsetAttr().Replace(html, "");
        html = EmptyParagraph().Replace(html, "");
        html = html.Trim();

        if (html.Length == 0 || PlainText(html).Length == 0)
            return "";

        var wikiLabel = chinese ? "Minecraft Wiki（CC BY-SA 3.0）" : "Minecraft Wiki (CC BY-SA 3.0)";
        var sourcePrefix = chinese ? "来源：" : "Source: ";
        var safeUrl = WebUtility.HtmlEncode(pageUri.AbsoluteUri);
        return html + $"\n<p class=\"wiki-source\">{sourcePrefix}<a href=\"{safeUrl}\">{wikiLabel}</a></p>";
    }

    private static string StripElementsByClass(string html, string tagName)
    {
        var openToken = "<" + tagName;
        var closeToken = "</" + tagName;
        var sb = new StringBuilder(html.Length);
        var pos = 0;

        while (pos < html.Length)
        {
            var start = html.IndexOf(openToken, pos, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
            {
                sb.Append(html, pos, html.Length - pos);
                break;
            }

            // Ensure "<div" isn't matching "<divider" etc.
            var afterName = start + openToken.Length;
            if (afterName >= html.Length || !(char.IsWhiteSpace(html[afterName]) || html[afterName] is '>' or '/'))
            {
                sb.Append(html, pos, afterName - pos);
                pos = afterName;
                continue;
            }

            var tagEnd = FindTagEnd(html, afterName);
            if (tagEnd < 0)
            {
                sb.Append(html, pos, html.Length - pos);
                break;
            }

            var openTag = html.AsSpan(start, tagEnd - start + 1);
            if (!HasStrippedClass(openTag))
            {
                sb.Append(html, pos, tagEnd + 1 - pos);
                pos = tagEnd + 1;
                continue;
            }

            // Append everything before this stripped element, then skip until its balanced closing tag.
            sb.Append(html, pos, start - pos);
            if (openTag.Length >= 2 && openTag[^2] == '/')
            {
                pos = tagEnd + 1;
                continue;
            }

            var depth = 1;
            var scan = tagEnd + 1;
            while (depth > 0 && scan < html.Length)
            {
                var nextOpen = html.IndexOf(openToken, scan, StringComparison.OrdinalIgnoreCase);
                var nextClose = html.IndexOf(closeToken, scan, StringComparison.OrdinalIgnoreCase);
                if (nextClose < 0)
                {
                    scan = html.Length;
                    break;
                }
                if (nextOpen >= 0 && nextOpen < nextClose)
                {
                    var nextAfter = nextOpen + openToken.Length;
                    if (nextAfter < html.Length && (char.IsWhiteSpace(html[nextAfter]) || html[nextAfter] is '>' or '/'))
                    {
                        var nextEnd = FindTagEnd(html, nextAfter);
                        if (nextEnd < 0)
                        {
                            scan = html.Length;
                            break;
                        }
                        if (html[nextEnd - 1] != '/')
                            depth++;
                        scan = nextEnd + 1;
                    }
                    else
                    {
                        scan = nextAfter;
                    }
                }
                else
                {
                    var closeAfter = nextClose + closeToken.Length;
                    if (closeAfter < html.Length && (char.IsWhiteSpace(html[closeAfter]) || html[closeAfter] == '>'))
                    {
                        var closeEnd = html.IndexOf('>', closeAfter);
                        if (closeEnd < 0)
                        {
                            scan = html.Length;
                            break;
                        }
                        depth--;
                        scan = closeEnd + 1;
                    }
                    else
                    {
                        scan = closeAfter;
                    }
                }
            }
            pos = scan;
        }

        return sb.ToString();
    }

    /// <summary>Finds the closing <c>&gt;</c> of an HTML start tag while ignoring <c>&gt;</c> inside quoted attribute values.</summary>
    private static int FindTagEnd(string html, int startIndex)
    {
        char quote = '\0';
        for (var i = startIndex; i < html.Length; i++)
        {
            var c = html[i];
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return i;
            }
        }
        return -1;
    }

    private static bool HasStrippedClass(ReadOnlySpan<char> openTag)
    {
        var tagStr = openTag.ToString();
        var match = ClassAttr().Match(tagStr);
        if (!match.Success)
            return false;
        var classes = match.Groups["val"].Value;
        foreach (var token in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var bad in s_stripClasses)
            {
                if (string.Equals(token, bad, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    private static string TruncateTrailingSections(string html)
    {
        foreach (Match m in H2Heading().Matches(html))
        {
            var attrs = m.Groups["attrs"].Value;
            var idMatch = IdAttr().Match(attrs);
            var id = idMatch.Success ? WebUtility.HtmlDecode(idMatch.Groups["id"].Value).Replace('_', ' ').Trim() : "";
            var text = PlainText(m.Groups["text"].Value).Trim();
            if ((id.Length > 0 && s_stopSections.Contains(id)) || (text.Length > 0 && s_stopSections.Contains(text)))
                return html[..m.Index];
        }
        return html;
    }

    private static string RewriteUrls(string html, string origin)
    {
        html = ProtocolRelativeAttr().Replace(html, "${attr}=\"https://${rest}\"");
        html = RootRelativeAttr().Replace(html, m => $"{m.Groups["attr"].Value}=\"{origin}{m.Groups["rest"].Value}\"");
        return html;
    }

    private static string PlainText(string html) =>
        WebUtility.HtmlDecode(AnyTag().Replace(html, "")).Trim();

    [GeneratedRegex(@"<!--[\s\S]*?-->")]
    private static partial Regex HtmlComment();

    [GeneratedRegex(@"<(style|script)\b[^>]*>[\s\S]*?</\1\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex StyleScriptTag();

    [GeneratedRegex(@"<(?:link|meta|base)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex LinkMetaBaseTag();

    [GeneratedRegex(@"<sup\b[^>]*(?:class=""[^""]*\breference\b[^""]*""|id=""cite_ref[^""]*"")[^>]*>[\s\S]*?</sup>", RegexOptions.IgnoreCase)]
    private static partial Regex ReferenceSup();

    [GeneratedRegex(@"\bclass\s*=\s*(?:""(?<val>[^""]*)""|'(?<val>[^']*)')", RegexOptions.IgnoreCase)]
    private static partial Regex ClassAttr();

    [GeneratedRegex(@"\bid\s*=\s*(?:""(?<id>[^""]*)""|'(?<id>[^']*)')", RegexOptions.IgnoreCase)]
    private static partial Regex IdAttr();

    [GeneratedRegex(@"(?:<div\b[^>]*class=""[^""]*\bmw-heading2\b[^""]*""[^>]*>\s*)?<h2\b(?<attrs>[^>]*)>(?<text>[\s\S]*?)</h2>(?:\s*</div>)?", RegexOptions.IgnoreCase)]
    private static partial Regex H2Heading();

    [GeneratedRegex(@"(?<attr>\b(?:href|src))=""//(?<rest>[^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex ProtocolRelativeAttr();

    [GeneratedRegex(@"(?<attr>\b(?:href|src))=""(?<rest>/[^/""][^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex RootRelativeAttr();

    [GeneratedRegex(@"\s+srcset=""[^""]*""", RegexOptions.IgnoreCase)]
    private static partial Regex SrcsetAttr();

    [GeneratedRegex(@"<p>\s*(?:<br\s*/?>\s*)*</p>", RegexOptions.IgnoreCase)]
    private static partial Regex EmptyParagraph();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex AnyTag();
}

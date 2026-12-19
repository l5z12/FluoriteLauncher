using System.Net;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Fluorite.Core.News;

public sealed class FeedbackArticleSearch
{
    public List<FeedbackArticle>? Results { get; set; }
}

public sealed class FeedbackArticle
{
    public long Id { get; set; }
    public string? Title { get; set; }
    public string? Body { get; set; }

    [JsonPropertyName("html_url")]
    public string? HtmlUrl { get; set; }

    [JsonPropertyName("section_id")]
    public long SectionId { get; set; }
}

/// <summary>
/// Matches and cleans official Mojang Java Edition changelogs from <c>feedback.minecraft.net</c>'s Help Center API
/// (the same verbatim articles published on <c>minecraft.net</c>, covering 2018–2020 snapshots and 1.14.x releases
/// that are absent from <c>launchercontent.mojang.com</c>).
/// </summary>
public static partial class FeedbackPatchNotes
{
    /// <summary>Release Changelogs, Snapshot Information and Changelogs, and Beta and Snapshots Archive.</summary>
    public const string JavaChangelogSections = "360001186971,360002267532,360002480951";

    public static bool IsTrustedFeedbackUri(Uri? uri) =>
        uri is not null
        && uri.IsAbsoluteUri
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals("feedback.minecraft.net", StringComparison.OrdinalIgnoreCase);

    public static Uri? TryParseTrustedFeedbackUri(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsTrustedFeedbackUri(uri) ? uri : null;

    public static string BuildSearchQuery(string version)
    {
        var v = version.Trim();
        if (PreOrRcId().Match(v) is { Success: true } m)
        {
            var kind = m.Groups["kind"].Value.Equals("rc", StringComparison.OrdinalIgnoreCase)
                ? "Release Candidate"
                : "Pre-Release";
            return $"\"Java Edition\" \"{m.Groups["release"].Value}\" \"{kind} {m.Groups["n"].Value}\"";
        }
        return $"\"Java Edition\" \"{v}\"";
    }

    /// <summary>
    /// True when a <c>feedback.minecraft.net</c> article title is specifically the Java Edition changelog for
    /// <paramref name="version"/> (never a Bedrock release or a pre-release when a final release was requested).
    /// </summary>
    public static bool TitleMatchesVersion(string? title, string version)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(version))
            return false;
        if (!title.Contains("java", StringComparison.OrdinalIgnoreCase))
            return false;

        var titleKey = NormalizeVersionKey(StripTitleBoilerplate(title));
        var versionKey = NormalizeVersionKey(version);
        return titleKey.Length > 0 && string.Equals(titleKey, versionKey, StringComparison.OrdinalIgnoreCase);
    }

    public static string CleanHtml(string rawHtml, string? htmlUrl, bool chinese = false)
    {
        if (string.IsNullOrWhiteSpace(rawHtml))
            return "";

        var html = StyleScriptTag().Replace(rawHtml, "");
        html = MetaBaseTag().Replace(html, "");
        html = ProtocolRelativeAttr().Replace(html, "${attr}=\"https://${rest}\"");
        html = RootRelativeAttr().Replace(html, m => $"{m.Groups["attr"].Value}=\"{MojangNewsClient.FeedbackBaseUrl}{m.Groups["rest"].Value}\"");
        html = html.Trim();
        if (html.Length == 0)
            return "";

        if (TryParseTrustedFeedbackUri(htmlUrl) is { } uri)
        {
            var sourcePrefix = chinese ? "来源：" : "Source: ";
            var safeUrl = WebUtility.HtmlEncode(uri.AbsoluteUri);
            html += $"\n<p class=\"wiki-source\">{sourcePrefix}<a href=\"{safeUrl}\">feedback.minecraft.net</a></p>";
        }
        return html;
    }

    private static string StripTitleBoilerplate(string title)
    {
        var s = TitlePrefix().Replace(title.Trim(), "");
        s = TrailingJavaTag().Replace(s, "");
        return s.Trim(' ', '-', '–', '—', ':');
    }

    private static string NormalizeVersionKey(string text)
    {
        var s = text.Trim().ToLowerInvariant();
        s = s.Replace('_', ' ');
        s = PreReleasePhrase().Replace(s, " pre${n}");
        s = ReleaseCandidatePhrase().Replace(s, " rc${n}");
        s = SnapshotNumberPhrase().Replace(s, " snapshot${n}");
        s = LeadingSnapshotWord().Replace(s, "");
        s = NonVersionPunct().Replace(s, " ").Trim();
        return MultiSpace().Replace(s, " ");
    }

    [GeneratedRegex(@"^(?<release>\d+(?:\.\d+)+)-(?<kind>pre|rc)-?(?<n>\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex PreOrRcId();

    [GeneratedRegex(@"^minecraft(?:\s*:\s*|\s+)java\s+edition(?:\s*[-–—:]\s*|\s+)", RegexOptions.IgnoreCase)]
    private static partial Regex TitlePrefix();

    [GeneratedRegex(@"\s*\(java(?:\s+edition)?\)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingJavaTag();

    [GeneratedRegex(@"[\s-]+(?:pre[\s-]*release|prerelease|pre)[\s-]*(?<n>\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PreReleasePhrase();

    [GeneratedRegex(@"[\s-]+(?:release[\s-]*candidate|rc)[\s-]*(?<n>\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ReleaseCandidatePhrase();

    [GeneratedRegex(@"[\s-]+snapshot[\s-]*(?<n>\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SnapshotNumberPhrase();

    [GeneratedRegex(@"^snapshot[\s-]+", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingSnapshotWord();

    [GeneratedRegex(@"[^\p{L}\p{N}.]+")]
    private static partial Regex NonVersionPunct();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpace();

    [GeneratedRegex(@"<(style|script)\b[^>]*>[\s\S]*?</\1\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex StyleScriptTag();

    [GeneratedRegex(@"<(?:meta|base)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex MetaBaseTag();

    [GeneratedRegex(@"(?<attr>\b(?:href|src))=""//(?<rest>[^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex ProtocolRelativeAttr();

    [GeneratedRegex(@"(?<attr>\b(?:href|src))=""(?<rest>/[^/""][^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex RootRelativeAttr();
}

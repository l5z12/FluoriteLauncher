using System.Net;
using System.Text;
using Fluorite.Core.Instances;
using Fluorite.Core.News;
using Fluorite.Core.Settings;
using Fluorite.Core.Versions;

namespace Fluorite.Core.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fluorite-test-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
    }
}

internal sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(respond(request));

    public static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}

public class MojangNewsClientTests
{
    private const string PatchNotes = """
    { "version": 1, "entries": [
      { "title": "Minecraft 26.4 Snapshot 7", "version": "26.4-snapshot-7", "type": "snapshot",
        "image": { "title": "x.jpg", "url": "/v2/images/x.jpg" }, "contentPath": "javaPatchNotes/26-4-snapshot-7.json",
        "id": "26-4-snapshot-7", "date": "2026-11-03T13:08:56Z", "shortText": "Calcite!" } ] }
    """;

    private const string News = """
    { "version": 1, "entries": [
      { "title": "Java thing", "tag": "News", "date": "2026-10-30", "text": "t", "newsType": ["Java", "News page"], "id": "a", "readMoreLink": "https://www.minecraft.net/a" },
      { "title": "Bedrock thing", "date": "2026-10-29", "newsType": ["Bedrock"], "id": "b" } ] }
    """;

    [Fact]
    public async Task ParsesFeeds_FiltersJavaNews_AndFallsBackToCacheOffline()
    {
        using var dir = new TempDir();
        var online = true;
        using var http = new HttpClient(new StubHandler(req =>
        {
            if (!online)
                throw new HttpRequestException("offline");
            return req.RequestUri!.AbsolutePath switch
            {
                "/v2/javaPatchNotes.json" => StubHandler.Json(PatchNotes),
                "/v2/news.json" => StubHandler.Json(News),
                "/v2/javaPatchNotes/26-4-snapshot-7.json" => StubHandler.Json("""{ "id": "26-4-snapshot-7", "title": "S7", "body": "<p>Hi</p>" }"""),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        }));
        var client = new MojangNewsClient(http, dir.Path);
        var ct = TestContext.Current.CancellationToken;

        var notes = await client.GetPatchNotesAsync(ct);
        var note = Assert.Single(notes);
        Assert.Equal("26.4-snapshot-7", note.Version);
        Assert.Equal(new DateTimeOffset(2026, 11, 3, 13, 8, 56, TimeSpan.Zero), note.Date);
        Assert.Equal("https://launchercontent.mojang.com/v2/images/x.jpg", MojangNewsClient.ImageUri(note.Image)?.ToString());
        Assert.Null(MojangNewsClient.ImageUri(null));
        Assert.Null(MojangNewsClient.ImageUri(new NewsImage { Url = "" }));

        Assert.Equal("Java thing", Assert.Single(await client.GetJavaNewsAsync(ct)).Title);
        Assert.Equal("<p>Hi</p>", (await client.GetPatchNoteAsync(note, ct))!.Body);

        online = false;
        Assert.Single(await client.GetPatchNotesAsync(ct));
        Assert.Equal("<p>Hi</p>", (await client.GetPatchNoteAsync(note, ct))!.Body);
    }

    [Fact]
    public async Task Offline_WithoutCache_ReturnsEmpty()
    {
        using var dir = new TempDir();
        using var http = new HttpClient(new StubHandler(_ => throw new HttpRequestException("offline")));
        Assert.Empty(await new MojangNewsClient(http, dir.Path).GetPatchNotesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task NullEntries_AreNothingToShow_NotAFailure()
    {
        using var dir = new TempDir();
        var answer = """{ "entries": null }""";
        using var http = new HttpClient(new StubHandler(_ => StubHandler.Json(answer)));
        var client = new MojangNewsClient(http, dir.Path);
        var ct = TestContext.Current.CancellationToken;

        Assert.Empty(await client.GetPatchNotesAsync(ct));
        Assert.Empty(await client.GetJavaNewsAsync(ct));

        answer = """{ "entries": [ null, { "id": "a", "title": "Java thing", "newsType": ["Java"] } ] }""";
        Assert.Equal("a", Assert.Single(await client.GetPatchNotesAsync(ct)).Id);
        Assert.Equal("a", Assert.Single(await client.GetJavaNewsAsync(ct)).Id);
    }

    [Fact]
    public async Task AnAnswerWithNothingToShow_IsNotSavedOverTheOfflineCopy()
    {
        using var dir = new TempDir();
        var answer = PatchNotes;
        using var http = new HttpClient(new StubHandler(_ => StubHandler.Json(answer)));
        var client = new MojangNewsClient(http, dir.Path);
        var ct = TestContext.Current.CancellationToken;

        Assert.Single(await client.GetPatchNotesAsync(ct));
        var saved = await File.ReadAllTextAsync(Path.Combine(dir.Path, "patch-notes.json"), ct);

        foreach (var bad in new[] { "{}", """{ "entries": [] }""", """{ "entries": null }""" })
        {
            answer = bad;
            Assert.Equal("26-4-snapshot-7", Assert.Single(await client.GetPatchNotesAsync(ct)).Id); // The offline copy.
            Assert.Equal(saved, await File.ReadAllTextAsync(Path.Combine(dir.Path, "patch-notes.json"), ct));
        }
    }

    [Theory]
    [InlineData("http://")]
    [InlineData("http://[x")]
    public void AnAddressThatIsntOne_IsNoPicture(string url) =>
        Assert.Null(MojangNewsClient.ImageUri(new NewsImage { Url = url }));

    // Each checked against minecraft.net (2026-11-27).
    [Theory]
    [InlineData("26.3", "minecraft-java-edition-26-3")]
    [InlineData("26.4-snapshot-9", "minecraft-26-4-snapshot-9")]
    [InlineData("26.4-pre-1", "minecraft-26-4-pre-release-1")]
    [InlineData("26.3-rc-3", "minecraft-26-3-release-candidate-3")]
    [InlineData("1.21.4-pre3", "minecraft-1-21-4-pre-release-3")]
    [InlineData("1.21.8-rc1", "minecraft-1-21-8-release-candidate-1")]
    [InlineData("24w33a", "minecraft-snapshot-24w33a")]
    public void PatchNote_Article_IsWorkedOutFromTheVersion(string version, string slug) =>
        Assert.Equal("https://www.minecraft.net/article/" + slug, MojangNewsClient.ArticleUri(new PatchNoteEntry { Version = version })?.AbsoluteUri);

    // As minecraft.net listed them on 2026-11-27: 26.4 Snapshot 10, a hotfix, took over Snapshot 9's article.
    private const string ArticleListing = """
    { "result": { "results": [
      { "title": "Minecraft 26.4 Snapshot 10", "url": "https://www.minecraft.net/en-us/article/minecraft-26-4-snapshot-9" },
      { "title": "Minecraft: Java Edition 26.3", "url": "https://feedback.minecraft.net/hc/en-us/articles/1-Minecraft-Java-Edition-26-3" },
      null ], "numFound": 3, "page": 1 } }
    """;

    private static string Discovery(string net) => $$"""
    { "result": { "serviceEnvironments": {
      "store": { "prod": { "serviceUri": "https://store.mktpl.minecraft-services.net" } },
      "net": { "prod": { "serviceUri": "{{net}}" } } } } }
    """;

    [Fact]
    public async Task PatchNote_Article_IsTheOneTheSiteListsUnderItsTitle()
    {
        // Discovery out of reach (and never answered): the service it pointed to in 2026-11.
        using var dir = new TempDir();
        using var http = new HttpClient(new StubHandler(req => req.RequestUri!.Host == "net-secondary.web.minecraft-services.net"
            ? StubHandler.Json(ArticleListing) : new HttpResponseMessage(HttpStatusCode.NotFound)));
        var articles = await new MojangNewsClient(http, dir.Path).GetJavaArticlesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, articles.Count);

        Assert.Equal("https://www.minecraft.net/article/minecraft-26-4-snapshot-9",
            MojangNewsClient.ArticleUri(new PatchNoteEntry { Title = "Minecraft 26.4  snapshot 10", Version = "26.4-snapshot-10" }, articles)?.AbsoluteUri);
        // Not listed, or listed on another site: worked out from the version.
        Assert.Equal("https://www.minecraft.net/article/minecraft-26-4-snapshot-8",
            MojangNewsClient.ArticleUri(new PatchNoteEntry { Title = "Minecraft 26.4 Snapshot 8", Version = "26.4-snapshot-8" }, articles)?.AbsoluteUri);
        Assert.Equal("https://www.minecraft.net/article/minecraft-java-edition-26-3",
            MojangNewsClient.ArticleUri(new PatchNoteEntry { Title = "Minecraft: Java Edition 26.3", Version = "26.3" }, articles)?.AbsoluteUri);
    }

    [Fact]
    public async Task JavaArticles_AreSearchedWhereDiscoveryPoints_AskedOnceAWeek()
    {
        var discoveries = 0;
        List<string> searched = [];
        using var dir = new TempDir();
        using var http = new HttpClient(new StubHandler(req =>
        {
            if (req.RequestUri!.Host == "client.discovery.minecraft-services.net")
            {
                discoveries++;
                return StubHandler.Json(Discovery("https://net-tertiary.web.minecraft-services.net"));
            }
            searched.Add(req.RequestUri.Host);
            return StubHandler.Json(ArticleListing);
        }));
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(2, (await new MojangNewsClient(http, dir.Path).GetJavaArticlesAsync(ct)).Count);
        var nextSession = new MojangNewsClient(http, dir.Path);
        await nextSession.GetJavaArticlesAsync(ct); // From the disk.
        await nextSession.GetJavaArticlesAsync(ct); // From memory.
        Assert.Equal(1, discoveries);
        Assert.Equal(Enumerable.Repeat("net-tertiary.web.minecraft-services.net", 3), searched);

        File.SetLastWriteTimeUtc(Path.Combine(dir.Path, "discovery.json"), DateTime.UtcNow.AddDays(-8));
        await new MojangNewsClient(http, dir.Path).GetJavaArticlesAsync(ct);
        Assert.Equal(2, discoveries);
    }

    [Fact]
    public async Task JavaArticles_AServiceThatMoved_IsFoundAgain()
    {
        var net = "net-old.web.minecraft-services.net";
        using var dir = new TempDir();
        using var http = new HttpClient(new StubHandler(req => req.RequestUri!.Host switch
        {
            "client.discovery.minecraft-services.net" => StubHandler.Json(Discovery("https://" + net)),
            var host when host == net => StubHandler.Json(ArticleListing),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound), // The old one, once it has moved.
        }));
        var ct = TestContext.Current.CancellationToken;
        var client = new MojangNewsClient(http, dir.Path);
        await client.GetJavaArticlesAsync(ct);

        net = "net-new.web.minecraft-services.net";
        Assert.Equal(2, (await client.GetJavaArticlesAsync(ct)).Count);
        Assert.Equal(2, (await new MojangNewsClient(http, dir.Path).GetJavaArticlesAsync(ct)).Count); // The new one, kept.
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "result": { "serviceEnvironments": { "net": { "prod": { "serviceUri": "http://net.web.minecraft-services.net" } } } } }""")]
    [InlineData("""{ "result": { "serviceEnvironments": { "net": { "prod": { "serviceUri": "https://example.com" } } } } }""")]
    public async Task JavaArticles_ADiscoveryAnswerWithoutAUsableAddress_IsNotUsed(string answer)
    {
        using var dir = new TempDir();
        using var http = new HttpClient(new StubHandler(req => req.RequestUri!.Host switch
        {
            "client.discovery.minecraft-services.net" => StubHandler.Json(answer),
            "net-secondary.web.minecraft-services.net" => StubHandler.Json(ArticleListing),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        }));
        Assert.Equal(2, (await new MojangNewsClient(http, dir.Path).GetJavaArticlesAsync(TestContext.Current.CancellationToken)).Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1.14 Pre-Release 5")]
    [InlineData("combat-test-8c")]
    public void PatchNote_AnUnknownVersion_HasNoArticle(string? version) =>
        Assert.Null(MojangNewsClient.ArticleUri(new PatchNoteEntry { Version = version }));

    [Fact]
    public void PatchNote_WikiPage_IsTheVersionsOwn()
    {
        Assert.Equal("https://minecraft.wiki/w/Java_Edition_26.4-snapshot-10", MojangNewsClient.WikiUri(new PatchNoteEntry { Version = "26.4-snapshot-10" })?.AbsoluteUri);
        Assert.Equal("https://minecraft.wiki/w/Java_Edition_1.14_Pre-Release_5", MojangNewsClient.WikiUri(new PatchNoteEntry { Version = "1.14 Pre-Release 5" })?.AbsoluteUri);
        Assert.Equal("https://zh.minecraft.wiki/w/Java%E7%89%8826.4-pre-1", MojangNewsClient.WikiUri(new PatchNoteEntry { Version = "26.4-pre-1" }, chinese: true)?.AbsoluteUri);
        Assert.Null(MojangNewsClient.WikiUri(new PatchNoteEntry()));
    }

    [Theory]
    [InlineData("b1.7.3", false, "https://minecraft.wiki/w/Java_Edition_Beta_1.7.3")]
    [InlineData("b1.7.3", true, "https://zh.minecraft.wiki/w/Java%E7%89%88Beta_1.7.3")]
    [InlineData("a1.2.6", false, "https://minecraft.wiki/w/Java_Edition_Alpha_v1.2.6")]
    [InlineData("inf-20100618", false, "https://minecraft.wiki/w/Java_Edition_Infdev_20100618")]
    [InlineData("c0.30_01c", false, "https://minecraft.wiki/w/Java_Edition_Classic_0.30_01c")]
    [InlineData("rd-132211", false, "https://minecraft.wiki/w/Java_Edition_pre-Classic_rd-132211")]
    [InlineData("1.12.2", false, "https://minecraft.wiki/w/Java_Edition_1.12.2")]
    public void HistoricalVersions_MapToMinecraftWikiPages(string version, bool chinese, string expected) =>
        Assert.Equal(expected, MojangNewsClient.WikiUri(version, chinese)?.AbsoluteUri);

    [Theory]
    [InlineData("1.21.4", true)]
    [InlineData("26.3", true)]
    [InlineData("26.4-snapshot-10", true)]
    [InlineData("1.21.4-pre3", true)]
    [InlineData("24w33a", true)]
    [InlineData("b1.7.3", true)]
    [InlineData("a1.2.6", true)]
    [InlineData("inf-20100618", true)]
    [InlineData("c0.30_01c", true)]
    [InlineData("rd-132211", true)]
    [InlineData("sodium", false)]
    [InlineData("fabric", false)]
    [InlineData("a1.0 mod shader", false)]
    [InlineData("b1.7 pack", false)]
    [InlineData("c0.30 test", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void LooksLikeVersionId_RecognizesMinecraftVersions(string? text, bool expected) =>
        Assert.Equal(expected, MojangNewsClient.LooksLikeVersionId(text));

    [Fact]
    public async Task CorruptDiskCache_DoesNotThrowJsonException()
    {
        using var dir = new TempDir();
        await File.WriteAllTextAsync(Path.Combine(dir.Path, "patch-notes.json"), "{ not valid json", TestContext.Current.CancellationToken);
        using var http = new HttpClient(new StubHandler(_ => throw new HttpRequestException("offline")));
        var client = new MojangNewsClient(http, dir.Path);

        Assert.Empty(await client.GetPatchNotesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void SafeCacheName_AvoidsCollisionsAndCapsLength()
    {
        var a = MojangNewsClient.SafeCacheName("feedback", "1.14 Pre-Release 5");
        var b = MojangNewsClient.SafeCacheName("feedback", "1.14Pre-Release5");
        Assert.NotEqual(a, b);

        var longName = MojangNewsClient.SafeCacheName("wiki-en", new string('a', 300));
        Assert.True(longName.Length < 64);

        var punctOnly = MojangNewsClient.SafeCacheName("wiki-en", "///");
        Assert.StartsWith("wiki-en-", punctOnly);
        Assert.EndsWith(".json", punctOnly);
    }
}

public class PatchNoteCatalogTests
{
    private static readonly VersionManifestEntry[] ManifestVersions =
    [
        new() { Id = "26.4-snapshot-10", Type = VersionTypes.Snapshot, ReleaseTime = "2026-11-20T12:00:00Z" },
        new() { Id = "1.21.4", Type = VersionTypes.Release, ReleaseTime = "2024-12-03T12:00:00Z" },
        new() { Id = "1.21", Type = VersionTypes.Release, ReleaseTime = "2024-06-13T12:00:00Z" },
        new() { Id = "1.12.2", Type = VersionTypes.Release, ReleaseTime = "2017-09-18T12:00:00Z" },
        new() { Id = "b1.7.3", Type = VersionTypes.OldBeta, ReleaseTime = "2011-07-08T12:00:00Z" },
        new() { Id = "a1.2.6", Type = VersionTypes.OldAlpha, ReleaseTime = "2010-12-03T12:00:00Z" },
    ];

    private static readonly PatchNoteEntry[] OfficialNotes =
    [
        new()
        {
            Id = "1-21-4",
            Version = "1.21.4",
            Type = "release",
            Title = "Minecraft: Java Edition 1.21.4",
            ContentPath = "javaPatchNotes/1-21-4.json",
            Date = new DateTimeOffset(2024, 12, 3, 14, 0, 0, TimeSpan.Zero),
            ShortText = "The Garden Awakens",
        },
        new()
        {
            Id = "1-21",
            Version = "1.21",
            Type = "release",
            Title = "Minecraft: Java Edition 1.21",
            ContentPath = "javaPatchNotes/1-21.json",
            Date = new DateTimeOffset(2024, 6, 13, 14, 0, 0, TimeSpan.Zero),
            ShortText = "Tricky Trials",
        },
        new()
        {
            Id = "extra-note",
            Version = "26.4-snapshot-9",
            Type = "snapshot",
            Title = "Minecraft 26.4 Snapshot 9",
            ContentPath = "javaPatchNotes/26-4-snapshot-9.json",
            Date = new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero),
            ShortText = "Offline extra",
        },
    ];

    [Fact]
    public void Build_MergesManifestAndOfficialNotesNewestFirst()
    {
        var catalog = PatchNoteCatalog.Build(ManifestVersions, OfficialNotes);

        Assert.Equal(7, catalog.Count);
        Assert.Equal(
            ["26.4-snapshot-10", "26.4-snapshot-9", "1.21.4", "1.21", "1.12.2", "b1.7.3", "a1.2.6"],
            catalog.Select(v => v.VersionId).ToArray());

        var garden = PatchNoteCatalog.Find(catalog, "1.21.4")!;
        Assert.True(garden.HasOfficialNotes);
        Assert.Equal("Minecraft: Java Edition 1.21.4", garden.Title);
        Assert.Equal("The Garden Awakens", garden.ShortText);

        var oldRelease = PatchNoteCatalog.Find(catalog, "1.12.2")!;
        Assert.False(oldRelease.HasOfficialNotes);
        Assert.Equal("Minecraft 1.12.2", oldRelease.Title);

        // Lookup also works by Mojang entry id and case-insensitively.
        Assert.Equal("26.4-snapshot-9", PatchNoteCatalog.Find(catalog, "extra-note")?.VersionId);
        Assert.Equal("b1.7.3", PatchNoteCatalog.Find(catalog, "B1.7.3")?.VersionId);
    }

    [Fact]
    public void Filter_AppliesChannelOfficialOnlyAndPromotesExactVersionMatch()
    {
        var catalog = PatchNoteCatalog.Build(ManifestVersions, OfficialNotes);

        Assert.Equal(["1.21.4", "1.21", "1.12.2"],
            PatchNoteCatalog.Filter(catalog, PatchNoteChannel.Release, officialOnly: false, query: null).Select(v => v.VersionId).ToArray());
        Assert.Equal(["1.21.4", "1.21"],
            PatchNoteCatalog.Filter(catalog, PatchNoteChannel.Release, officialOnly: true, query: null).Select(v => v.VersionId).ToArray());
        Assert.Equal(["26.4-snapshot-10", "26.4-snapshot-9"],
            PatchNoteCatalog.Filter(catalog, PatchNoteChannel.Snapshot, officialOnly: false, query: null).Select(v => v.VersionId).ToArray());
        Assert.Equal(["b1.7.3", "a1.2.6"],
            PatchNoteCatalog.Filter(catalog, PatchNoteChannel.Old, officialOnly: false, query: null).Select(v => v.VersionId).ToArray());

        // Exact version match floats above newer versions sharing the same prefix.
        Assert.Equal(["1.21", "1.21.4"],
            PatchNoteCatalog.Filter(catalog, PatchNoteChannel.All, officialOnly: false, query: "1.21").Select(v => v.VersionId).ToArray());

        // Multi-token search matches across title and short text.
        Assert.Equal(["1.21"],
            PatchNoteCatalog.Filter(catalog, PatchNoteChannel.All, officialOnly: false, query: "tricky trials").Select(v => v.VersionId).ToArray());
    }

    [Fact]
    public void ForUnknownVersion_InfersChannelFromVersionId()
    {
        Assert.Equal(VersionTypes.Release, PatchNoteCatalog.ForUnknownVersion("1.12.2").Type);
        Assert.Equal(VersionTypes.Snapshot, PatchNoteCatalog.ForUnknownVersion("24w33a").Type);
        Assert.Equal(VersionTypes.OldBeta, PatchNoteCatalog.ForUnknownVersion("b1.7.3").Type);
        Assert.Equal(VersionTypes.OldBeta, PatchNoteCatalog.ForUnknownVersion("B1.7.3").Type);
        Assert.Equal(VersionTypes.OldAlpha, PatchNoteCatalog.ForUnknownVersion("a1.2.6").Type);
        Assert.Equal(VersionTypes.OldAlpha, PatchNoteCatalog.ForUnknownVersion("A1.2.6").Type);
        Assert.Equal(VersionTypes.OldAlpha, PatchNoteCatalog.ForUnknownVersion("rd-132211").Type);
    }

    [Theory]
    [InlineData("patch notes 1.21.11", "1.21.11")]
    [InlineData("Patch Note 1.21.4", "1.21.4")]
    [InlineData("patchnotes 24w33a", "24w33a")]
    [InlineData("patch notes: 26.4-snapshot-10", "26.4-snapshot-10")]
    [InlineData("patch notes for minecraft 1.12.2", "1.12.2")]
    [InlineData("changelog 1.20.1", "1.20.1")]
    [InlineData("release notes b1.7.3", "b1.7.3")]
    [InlineData("1.21.11 patch notes", "1.21.11")]
    [InlineData("1.21.11 changelog", "1.21.11")]
    [InlineData("更新日志 1.21.11", "1.21.11")]
    [InlineData("更新日志1.21.11", "1.21.11")]
    [InlineData("1.21.11 更新日志", "1.21.11")]
    [InlineData("patch notes tricky trials", "tricky trials")]
    public void TryParseQuery_ExtractsTargetFromExplicitPatchNotesQueries(string query, string expected)
    {
        Assert.True(PatchNoteCatalog.TryParseQuery(query, out var target));
        Assert.Equal(expected, target);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("patch notes")]
    [InlineData("更新日志")]
    [InlineData("1.21.11")]
    [InlineData("sodium")]
    public void TryParseQuery_ReturnsFalseWithoutBothKeywordAndTarget(string query) =>
        Assert.False(PatchNoteCatalog.TryParseQuery(query, out _));

    [Fact]
    public void WikiPatchNotes_CleanHtml_StripsChromeRewritesUrlsAndStopsAtTrailingSections()
    {
        var raw = """
        <div class="mw-parser-output">
          <style>.infobox{color:red}</style>
          <div class="infobox notaninfobox"><div>Nested infobox</div></div>
          <p><b>19w02a</b> adds <a href="/w/Campfire">Campfires</a><sup id="cite_ref-1" class="reference"><a href="#cite_note-1">[1]</a></sup>.</p>
          <div class="mw-heading mw-heading2"><h2 id="Additions">Additions</h2></div>
          <ul><li><img src="/images/campfire.png" srcset="/images/campfire2x.png 2x" /> Campfire</li></ul>
          <div class="mw-heading mw-heading2"><h2 id="Videos">Videos</h2></div>
          <p>Should be trimmed</p>
          <div class="navbox">Nav</div>
        </div>
        """;

        var cleaned = WikiPatchNotes.CleanHtml(raw, new Uri("https://minecraft.wiki/w/Java_Edition_19w02a"));

        Assert.DoesNotContain("Nested infobox", cleaned);
        Assert.DoesNotContain(".infobox", cleaned);
        Assert.DoesNotContain("cite_note-1", cleaned);
        Assert.DoesNotContain("Should be trimmed", cleaned);
        Assert.DoesNotContain("srcset=", cleaned);
        Assert.Contains("href=\"https://minecraft.wiki/w/Campfire\"", cleaned);
        Assert.Contains("src=\"https://minecraft.wiki/images/campfire.png\"", cleaned);
        Assert.Contains("Additions", cleaned);
        Assert.Contains("https://minecraft.wiki/w/Java_Edition_19w02a", cleaned);
    }

    [Fact]
    public async Task GetWikiPatchNoteAsync_FetchesCachesAndFallsBackFromChineseToEnglish()
    {
        using var dir = new TempDir();
        var online = true;
        var requests = new List<string>();
        using var http = new HttpClient(new StubHandler(req =>
        {
            if (!online)
                throw new HttpRequestException("offline");
            requests.Add(req.RequestUri!.AbsoluteUri);
            if (req.RequestUri.Host == "zh.minecraft.wiki")
                return StubHandler.Json("""{ "error": { "code": "missingtitle" } }""");
            if (req.RequestUri.Host == "minecraft.wiki" && req.RequestUri.Query.Contains("Java_Edition_19w02a", StringComparison.Ordinal))
            {
                return StubHandler.Json("""
                { "parse": { "title": "Java Edition 19w02a", "text": "<p>Added Campfire.</p><div class=\"mw-heading mw-heading2\"><h2 id=\"Additions\">Additions</h2></div><ul><li>Campfire</li></ul>" } }
                """);
            }
            return StubHandler.Json("""{ "error": { "code": "missingtitle" } }""");
        }));

        var client = new MojangNewsClient(http, dir.Path);
        var ct = TestContext.Current.CancellationToken;

        // Chinese missing -> falls back to English and caches on disk.
        var note = await client.GetWikiPatchNoteAsync("19w02a", chinese: true, ct: ct);
        Assert.NotNull(note);
        Assert.Contains("Added Campfire.", note.Body);
        Assert.Equal("https://minecraft.wiki/w/Java_Edition_19w02a", note.SourceUrl);
        Assert.Equal(2, requests.Count);

        // Second call offline hits disk cache without network.
        online = false;
        var cached = await client.GetWikiPatchNoteAsync("19w02a", chinese: true, ct: ct);
        Assert.NotNull(cached);
        Assert.Equal(note.Body, cached.Body);
        Assert.Equal(2, requests.Count);

        // Missing page returns null cleanly.
        online = true;
        Assert.Null(await client.GetWikiPatchNoteAsync("nonexistent-999", chinese: false, ct: ct));
    }

    [Theory]
    [InlineData("Minecraft: Java Edition - Snapshot 19W02A", "19w02a", true)]
    [InlineData("Minecraft: Java Edition - Snapshot 19W04B", "19w02a", false)]
    [InlineData("Minecraft: Java Edition - 1.14.4", "1.14.4", true)]
    [InlineData("Minecraft: Java Edition - 1.14.4 PRE-RELEASE 1", "1.14.4", false)]
    [InlineData("Minecraft: Java Edition - 1.14.4 PRE-RELEASE 1", "1.14.4-pre1", true)]
    [InlineData("Minecraft: Java Edition - 1.14 PRE-RELEASE 5", "1.14 Pre-Release 5", true)]
    [InlineData("Minecraft: Java Edition - 1.14 PRE2", "1.14 Pre-Release 2", true)]
    [InlineData("Minecraft - 1.13.2 (iOS Only)", "1.13.2", false)]
    [InlineData("Minecraft Beta - 1.12.0.2 (Xbox One/Windows 10/Android)", "1.12.2", false)]
    public void FeedbackPatchNotes_TitleMatchesVersion_MatchesExactJavaVersionsOnly(string title, string version, bool expected) =>
        Assert.Equal(expected, FeedbackPatchNotes.TitleMatchesVersion(title, version));

    [Fact]
    public async Task GetFeedbackPatchNoteAsync_MatchesJavaChangelogAndCachesOffline()
    {
        using var dir = new TempDir();
        var online = true;
        using var http = new HttpClient(new StubHandler(req =>
        {
            if (!online)
                throw new HttpRequestException("offline");
            Assert.Equal("feedback.minecraft.net", req.RequestUri!.Host);
            return StubHandler.Json("""
            { "results": [
              { "id": 1, "title": "Minecraft - 1.14.4 (Bedrock)", "body": "<p>Wrong</p>", "html_url": "https://feedback.minecraft.net/hc/en-us/articles/1" },
              { "id": 360021795911, "title": "Minecraft: Java Edition - Snapshot 19W02A", "body": "<h1>CHANGES IN 19W02A</h1><ul><li>Added Campfire</li></ul>", "html_url": "https://feedback.minecraft.net/hc/en-us/articles/360021795911" }
            ] }
            """);
        }));

        var client = new MojangNewsClient(http, dir.Path);
        var ct = TestContext.Current.CancellationToken;

        var note = await client.GetFeedbackPatchNoteAsync("19w02a", ct: ct);
        Assert.NotNull(note);
        Assert.Contains("Added Campfire", note.Body);
        Assert.Contains("feedback.minecraft.net", note.Body);
        Assert.Equal("https://feedback.minecraft.net/hc/en-us/articles/360021795911", note.SourceUrl);

        // Second call offline hits disk cache.
        online = false;
        var cached = await client.GetFeedbackPatchNoteAsync("19w02a", ct: ct);
        Assert.NotNull(cached);
        Assert.Equal(note.Body, cached.Body);
    }

    [Fact]
    public void ResolveSourceOrder_HonorsExplicitAndAutoPreferences()
    {
        Assert.Equal(
            [PatchNotesSource.MojangLauncher, PatchNotesSource.MojangFeedback, PatchNotesSource.MinecraftWiki],
            PatchNoteCatalog.ResolveSourceOrder(PatchNotesSource.Auto, hasOfficialLauncherNotes: true, skipFeedbackInAuto: false));

        Assert.Equal(
            [PatchNotesSource.MojangFeedback, PatchNotesSource.MinecraftWiki],
            PatchNoteCatalog.ResolveSourceOrder(PatchNotesSource.Auto, hasOfficialLauncherNotes: false, skipFeedbackInAuto: false));

        Assert.Equal(
            [PatchNotesSource.MinecraftWiki],
            PatchNoteCatalog.ResolveSourceOrder(PatchNotesSource.Auto, hasOfficialLauncherNotes: false, skipFeedbackInAuto: true));

        Assert.Equal(
            [PatchNotesSource.MojangLauncher],
            PatchNoteCatalog.ResolveSourceOrder(PatchNotesSource.MojangLauncher, hasOfficialLauncherNotes: true, skipFeedbackInAuto: false));

        Assert.Empty(
            PatchNoteCatalog.ResolveSourceOrder(PatchNotesSource.MojangLauncher, hasOfficialLauncherNotes: false, skipFeedbackInAuto: false));

        // Explicit MojangFeedback always tries feedback even when Auto would skip it.
        Assert.Equal(
            [PatchNotesSource.MojangFeedback],
            PatchNoteCatalog.ResolveSourceOrder(PatchNotesSource.MojangFeedback, hasOfficialLauncherNotes: false, skipFeedbackInAuto: true));

        Assert.Equal(
            [PatchNotesSource.MinecraftWiki],
            PatchNoteCatalog.ResolveSourceOrder(PatchNotesSource.MinecraftWiki, hasOfficialLauncherNotes: true, skipFeedbackInAuto: false));
    }

    [Fact]
    public void WikiPatchNotes_CleanHtml_HandlesNonFirstIdAttributeWhitespaceClosingTagsAndUntrustedUri()
    {
        var raw = """
        <div class="mw-parser-output">
          <!-- comment -->
          <style type="text/css">body{display:none}</style >
          <meta http-equiv="refresh" content="0;url=https://evil.example" />
          <div class="infobox" data-title="a>b"><div>Nested</div ></div>
          <p>Added <a href="//cdn.example/x">thing</a>.</p>
          <div class="mw-heading mw-heading2"><h2 class="section" id="Videos">Showcase</h2></div>
          <p>Trimmed section</p>
        </div>
        """;

        var cleaned = WikiPatchNotes.CleanHtml(raw, new Uri("https://minecraft.wiki/w/Java_Edition_19w02a"));
        Assert.DoesNotContain("display:none", cleaned);
        Assert.DoesNotContain("http-equiv", cleaned);
        Assert.DoesNotContain("Nested", cleaned);
        Assert.DoesNotContain("Trimmed section", cleaned);
        Assert.Contains("href=\"https://cdn.example/x\"", cleaned);

        // Untrusted host or non-https URI rejected.
        Assert.Equal("", WikiPatchNotes.CleanHtml(raw, new Uri("http://minecraft.wiki/w/Java_Edition_19w02a")));
        Assert.Equal("", WikiPatchNotes.CleanHtml(raw, new Uri("https://evil.example/w/Java_Edition_19w02a")));

        // Chinese stop section & attribution.
        var zhRaw = """<p>加入了营火。</p><div class="mw-heading mw-heading2"><h2 id="参考">参考</h2></div><p>Ref</p>""";
        var zhCleaned = WikiPatchNotes.CleanHtml(zhRaw, new Uri("https://zh.minecraft.wiki/w/Java%E7%89%8819w02a"), chinese: true);
        Assert.Contains("加入了营火", zhCleaned);
        Assert.DoesNotContain("Ref", zhCleaned);
        Assert.Contains("来源：", zhCleaned);
    }

    [Fact]
    public void FeedbackPatchNotes_CleanHtml_StripsUnsafeTagsRewritesUrlsAndValidatesHost()
    {
        var raw = """
        <style>body{color:red}</style >
        <meta http-equiv="refresh" content="0;url=https://evil.example">
        <p>See <a href="/hc/en-us/articles/1">article</a> and <img src="//cdn.example/a.png" />.</p>
        """;

        var cleaned = FeedbackPatchNotes.CleanHtml(raw, "https://feedback.minecraft.net/hc/en-us/articles/360021795911", chinese: true);
        Assert.DoesNotContain("color:red", cleaned);
        Assert.DoesNotContain("http-equiv", cleaned);
        Assert.Contains("href=\"https://feedback.minecraft.net/hc/en-us/articles/1\"", cleaned);
        Assert.Contains("src=\"https://cdn.example/a.png\"", cleaned);
        Assert.Contains("来源：", cleaned);
        Assert.Contains("https://feedback.minecraft.net/hc/en-us/articles/360021795911", cleaned);

        // Untrusted scheme or spoofed host is omitted from the attribution link.
        var untrusted = FeedbackPatchNotes.CleanHtml("<p>Hello</p>", "javascript:alert(1)");
        Assert.DoesNotContain("javascript:", untrusted);
        var spoofed = FeedbackPatchNotes.CleanHtml("<p>Hello</p>", "https://evil.example/hc/1");
        Assert.DoesNotContain("evil.example", spoofed);
    }

    [Fact]
    public async Task GetFeedbackAndWikiPatchNotes_ThrowOnNetworkErrorWhenRequestedAndUncached()
    {
        using var dir = new TempDir();
        using var http = new HttpClient(new StubHandler(_ => throw new HttpRequestException("offline")));
        var client = new MojangNewsClient(http, dir.Path);
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetFeedbackPatchNoteAsync("19w02a", throwOnNetworkError: true, ct: ct));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetWikiPatchNoteAsync("19w02a", throwOnNetworkError: true, ct: ct));
        Assert.Null(await client.GetFeedbackPatchNoteAsync("19w02a", throwOnNetworkError: false, ct: ct));
    }

    [Fact]
    public void ConfigTemplate_RejectsUndefinedPatchNotesSourceEnum()
    {
        var ex = Assert.Throws<ConfigTemplateException>(() =>
            ConfigTemplateEngine.Parse("""{"formatVersion": 1, "launcher": {"patchNotesSource": 999}}"""));
        Assert.Contains("patchNotesSource", ex.Message, StringComparison.OrdinalIgnoreCase);

        var (goodDoc, _) = ConfigTemplateEngine.Parse("""{"formatVersion": 1, "launcher": {"patchNotesSource": "MinecraftWiki"}}""");
        var plan = ConfigTemplateEngine.PlanLauncher(goodDoc.Launcher!, new LauncherSettings(), []);
        Assert.Equal(PatchNotesSource.MinecraftWiki, plan.MergedLauncherSettings!.PatchNotesSource);
    }
}

public class FluoriteLayoutTests
{
    [Theory]
    [InlineData("My World", "My-World")]
    [InlineData("  spaced   name  ", "spaced-name")]
    [InlineData("中文名字", "instance")]
    [InlineData("Fabric 1.21 / test", "Fabric-1.21-test")]
    public void FolderNames_AreAsciiSafe(string name, string expected)
    {
        using var dir = new TempDir();
        Assert.Equal(expected, FluoriteLayout.UniqueFolderName(dir.Path, name));
    }

    [Fact]
    public async Task Create_Duplicate_RoundTrip()
    {
        using var dir = new TempDir();
        var layout = new FluoriteLayout(dir.Path);
        var ct = TestContext.Current.CancellationToken;

        var original = await layout.CreateAsync(new InstanceManifest
        {
            Name = "Survival",
            Components = [new ComponentRef { Uid = ComponentUids.Minecraft, Version = "1.21.4" }],
            Stats = new InstanceStats { TotalPlaySeconds = 3600, LaunchCount = 3 },
        }, ct);
        await File.WriteAllTextAsync(Path.Combine(original.GameDirectory, "options.txt"), "fov:90", ct);
        Directory.CreateDirectory(original.NativesDirectory);
        await File.WriteAllTextAsync(Path.Combine(original.NativesDirectory, "lwjgl.dll"), "x", ct);
        await File.WriteAllTextAsync(Path.Combine(original.MetadataDirectory, "export.json"), "{}", ct);

        var copy = await layout.DuplicateAsync(original, "Survival (copy)", ct);

        Assert.NotEqual(original.Directory, copy.Directory);
        Assert.Equal("Survival (copy)", copy.Name);
        Assert.Equal(0, copy.Manifest.Stats.LaunchCount);
        Assert.Equal("1.21.4", copy.LaunchVersionId);
        Assert.Equal("fov:90", await File.ReadAllTextAsync(Path.Combine(copy.GameDirectory, "options.txt"), ct));
        Assert.False(Directory.Exists(copy.NativesDirectory)); // natives are re-extracted, never copied
        Assert.False(File.Exists(Path.Combine(copy.MetadataDirectory, "export.json"))); // the copy hasn't been exported

        var all = await layout.GetInstancesAsync(ct);
        Assert.Equal(2, all.Count);
        Assert.Equal(3, all.Single(i => i.Id == original.Id).Manifest.Stats.LaunchCount);
    }

    [Fact]
    public async Task CorruptManifest_DoesNotHideOtherInstances()
    {
        using var dir = new TempDir();
        var layout = new FluoriteLayout(dir.Path);
        var ct = TestContext.Current.CancellationToken;
        await layout.CreateAsync(new InstanceManifest { Name = "Good", Components = [new ComponentRef { Uid = ComponentUids.Minecraft, Version = "1.20.1" }] }, ct);
        var bad = Path.Combine(layout.InstancesDir, "Bad");
        Directory.CreateDirectory(bad);
        await File.WriteAllTextAsync(Path.Combine(bad, FluoriteLayout.ManifestFileName), "{ not json", ct);

        Assert.Equal("Good", Assert.Single(await layout.GetInstancesAsync(ct)).Name);
    }
}

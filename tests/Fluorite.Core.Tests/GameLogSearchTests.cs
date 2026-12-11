using Fluorite.Core.Logging;

namespace Fluorite.Core.Tests;

public class GameLogSearchTests
{
    private static readonly DateTimeOffset s_time = new(2026, 12, 10, 14, 5, 9, TimeSpan.Zero);

    private static GameLogEntry Entry(string message, GameLogLevel level = GameLogLevel.Info, string? throwable = null, int secondsOffset = 0) =>
        new(s_time.AddSeconds(secondsOffset), level, "main", "net.minecraft.Main", message, throwable, level is GameLogLevel.Error or GameLogLevel.Fatal);

    [Fact]
    public void EmptyQueryOrEmptyLog_ProducesNoMatches()
    {
        var search = new GameLogSearch();
        var entries = new[] { Entry("Hello world") };

        search.Search(entries, "", matchCase: false);
        Assert.False(search.HasQuery);
        Assert.Equal(0, search.Count);
        Assert.Equal(-1, search.ActiveIndex);
        Assert.Null(search.ActiveMatch);
        Assert.Null(search.Next());
        Assert.Null(search.Previous());

        search.Search([], "Hello", matchCase: false);
        Assert.True(search.HasQuery);
        Assert.Equal(0, search.Count);
        Assert.Equal(-1, search.ActiveIndex);
        Assert.Equal((-1, 0), search.MatchesForEntry(0));
    }

    [Fact]
    public void MatchesCaseInsensitiveAndMatchCase()
    {
        var entries = new[]
        {
            Entry("Loading Sodium mod"),
            Entry("sodium initialized"),
            Entry("SODIUM ready"),
        };

        var search = new GameLogSearch();
        search.Search(entries, "Sodium", matchCase: false);
        Assert.Equal(3, search.Count);
        Assert.Equal(0, search.ActiveIndex);

        search.Search(entries, "Sodium", matchCase: true);
        var match = Assert.Single(search.Matches);
        Assert.Equal(0, match.EntryIndex);
        Assert.Equal(GameLogMatchField.Line, match.Field);
        var rendered = GameLogFormatter.FormatDisplayLine(entries[0]);
        Assert.Equal("Sodium", rendered.Substring(match.StartIndex, match.Length));
    }

    [Fact]
    public void MatchesAcrossTimeLevelMessageAndThrowable()
    {
        var localTime = new DateTimeOffset(2026, 12, 10, 14, 5, 9, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 10, 14, 5, 9)));
        var entries = new[]
        {
            new GameLogEntry(localTime, GameLogLevel.Error, "Render thread", null, "Error loading texture: error.png", "java.io.IOException: error reading\n\tat Foo.error(Foo.java:42)", true),
            new GameLogEntry(localTime, GameLogLevel.Unknown, null, null, "Plain error line", null, false),
        };

        var search = new GameLogSearch();
        search.Search(entries, "error", matchCase: false);

        // Entry 0 line: "14:05:09 ERROR Error loading texture: error.png" -> 3 matches ("ERROR", "Error", "error")
        // Entry 0 throwable: "java.io.IOException: error reading\n\tat Foo.error(Foo.java:42)" -> 2 matches
        // Entry 1 line: "14:05:09 Plain error line" -> 1 match
        Assert.Equal(6, search.Count);

        var line0 = GameLogFormatter.FormatDisplayLine(entries[0]);
        Assert.Equal("14:05:09 ERROR Error loading texture: error.png", line0);
        Assert.Equal("ERROR", line0.Substring(search.Matches[0].StartIndex, search.Matches[0].Length));
        Assert.Equal("Error", line0.Substring(search.Matches[1].StartIndex, search.Matches[1].Length));
        Assert.Equal("error", line0.Substring(search.Matches[2].StartIndex, search.Matches[2].Length));

        Assert.Equal(GameLogMatchField.Throwable, search.Matches[3].Field);
        Assert.Equal("error", entries[0].Throwable!.Substring(search.Matches[3].StartIndex, search.Matches[3].Length));
        Assert.Equal(GameLogMatchField.Throwable, search.Matches[4].Field);
        Assert.Equal("error", entries[0].Throwable!.Substring(search.Matches[4].StartIndex, search.Matches[4].Length));

        var line1 = GameLogFormatter.FormatDisplayLine(entries[1]);
        Assert.Equal("14:05:09 Plain error line", line1);
        Assert.Equal("error", line1.Substring(search.Matches[5].StartIndex, search.Matches[5].Length));

        // MatchesForEntry slices cleanly.
        Assert.Equal((0, 5), search.MatchesForEntry(0));
        Assert.Equal((5, 1), search.MatchesForEntry(1));
        Assert.Equal((-1, 0), search.MatchesForEntry(2));
    }

    [Fact]
    public void MatchesNonOverlappingOccurrences()
    {
        var entries = new[] { Entry("aaaaa") };
        var search = new GameLogSearch();
        search.Search(entries, "aa", matchCase: false);

        Assert.Equal(2, search.Count);
        var line = GameLogFormatter.FormatDisplayLine(entries[0]);
        Assert.Equal(line.IndexOf("aa", StringComparison.Ordinal), search.Matches[0].StartIndex);
        Assert.Equal(search.Matches[0].StartIndex + 2, search.Matches[1].StartIndex);
    }

    [Theory]
    [InlineData("INFO Start", 600)]
    [InlineData("O S", 600)]
    [InlineData("needle", 800)]
    [InlineData("14:05:09 INFO", 600)]
    public void LongLines_MatchBruteForceFormatDisplayLineExactly(string query, int padding)
    {
        var localTime = new DateTimeOffset(2026, 12, 10, 14, 5, 9, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 10, 14, 5, 9)));
        var message = "Start " + new string('x', padding) + " needle middle " + new string('y', 100) + " needle";
        var entry = new GameLogEntry(localTime, GameLogLevel.Info, "main", null, message, null, false);

        var actual = new List<GameLogMatch>();
        GameLogSearch.FindInEntry(entry, 0, query.AsSpan(), StringComparison.OrdinalIgnoreCase, actual);

        var expected = BruteForceLineMatches(entry, 0, query, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void VeryLongQueryOverStackThreshold_MatchesPrefixBoundaryAndBody()
    {
        var localTime = new DateTimeOffset(2026, 12, 10, 14, 5, 9, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 10, 14, 5, 9)));
        var repeated = new string('a', 600);
        var entry = new GameLogEntry(localTime, GameLogLevel.Warn, "main", null, repeated + "TAIL" + repeated, null, false);
        var query = "WARN " + repeated;

        var actual = new List<GameLogMatch>();
        GameLogSearch.FindInEntry(entry, 0, query.AsSpan(), StringComparison.Ordinal, actual);

        var expected = BruteForceLineMatches(entry, 0, query, StringComparison.Ordinal);
        Assert.Equal(expected, actual);
        Assert.Single(actual);
    }

    [Fact]
    public void AnchorSelectionAndNavigationWrapAround()
    {
        var entries = new[]
        {
            Entry("alpha"),
            Entry("nothing"),
            Entry("alpha beta"),
            Entry("alpha gamma"),
        };

        var search = new GameLogSearch();
        // Anchor at entry 2 picks entry 2's match (index 1 in matches).
        search.Search(entries, "alpha", matchCase: false, anchorEntryIndex: 2);
        Assert.Equal(3, search.Count);
        Assert.Equal(1, search.ActiveIndex);
        Assert.Equal(2, search.ActiveMatch!.Value.EntryIndex);

        // Next -> index 2 (entry 3), then wraps to index 0 (entry 0).
        Assert.Equal(3, search.Next()!.Value.EntryIndex);
        Assert.Equal(0, search.Next()!.Value.EntryIndex);
        Assert.Equal(0, search.ActiveIndex);

        // Previous wraps back to last match (index 2, entry 3).
        Assert.Equal(3, search.Previous()!.Value.EntryIndex);
        Assert.Equal(2, search.ActiveIndex);

        // Anchor past all matches wraps to first match.
        search.Search(entries, "alpha", matchCase: false, anchorEntryIndex: 10);
        Assert.Equal(0, search.ActiveIndex);
    }

    [Fact]
    public void AppendEntries_UpdatesMatchesWithoutDisturbingCurrentMatch()
    {
        var entries = new List<GameLogEntry>
        {
            Entry("match one"),
            Entry("match two"),
        };

        var search = new GameLogSearch();
        search.Search(entries, "match", matchCase: false);
        Assert.Equal(2, search.Count);
        search.Next();
        Assert.Equal(1, search.ActiveIndex);

        // Non-matching append changes nothing.
        entries.Add(Entry("unrelated"));
        Assert.False(search.AppendEntries(entries));
        Assert.Equal(2, search.Count);
        Assert.Equal(1, search.ActiveIndex);

        // Matching append adds to total while keeping active index on match two.
        entries.Add(Entry("match three"));
        Assert.True(search.AppendEntries(entries));
        Assert.Equal(3, search.Count);
        Assert.Equal(1, search.ActiveIndex);
        Assert.Equal(1, search.ActiveMatch!.Value.EntryIndex);
    }

    [Fact]
    public void AppendEntries_WhenPreviouslyZeroMatches_ActivatesFirstNewMatch()
    {
        var entries = new List<GameLogEntry> { Entry("starting up") };
        var search = new GameLogSearch();
        search.Search(entries, "crash", matchCase: false);
        Assert.Equal(0, search.Count);
        Assert.Equal(-1, search.ActiveIndex);

        entries.Add(Entry("crash detected"));
        Assert.True(search.AppendEntries(entries));
        Assert.Equal(1, search.Count);
        Assert.Equal(0, search.ActiveIndex);
        Assert.Equal(1, search.ActiveMatch!.Value.EntryIndex);
    }

    [Fact]
    public void Resync_AfterFrontTrim_PreservesActiveEntryAndSelectsFirstSurvivingWhenTrimmed()
    {
        var entries = new List<GameLogEntry>
        {
            Entry("hit 0", secondsOffset: 0),
            Entry("hit 1", secondsOffset: 1),
            Entry("hit 2", secondsOffset: 2),
            Entry("hit 3", secondsOffset: 3),
            Entry("hit 4", secondsOffset: 4),
            Entry("hit 5", secondsOffset: 5),
        };

        var search = new GameLogSearch();
        search.Search(entries, "hit", matchCase: false);
        // Move to hit 2 (index 2).
        search.Next();
        search.Next();
        Assert.Equal(2, search.ActiveIndex);
        var activeEntry = entries[search.ActiveMatch!.Value.EntryIndex];

        // Trim first two lines: hit 2 survives and stays active at index 0.
        entries.RemoveRange(0, 2);
        search.Resync(entries, activeEntry);

        Assert.Equal(4, search.Count);
        Assert.Equal(0, search.ActiveIndex);
        Assert.Same(activeEntry, entries[search.ActiveMatch!.Value.EntryIndex]);

        // Move to index 1 (hit 3), then trim hit 2 and hit 3: must select first surviving match (hit 4, index 0), not skip to index 1 (hit 5).
        search.Next();
        Assert.Equal(1, search.ActiveIndex);
        var trimmedActive = entries[search.ActiveMatch!.Value.EntryIndex];
        entries.RemoveRange(0, 2);
        search.Resync(entries, trimmedActive);

        Assert.Equal(2, search.Count);
        Assert.Equal(0, search.ActiveIndex);
        Assert.Equal("hit 4", entries[search.ActiveMatch!.Value.EntryIndex].Message);
    }

    [Fact]
    public void MaxMatches_CapsRetainedMatchesAndSetsIsTruncated()
    {
        var entries = new List<GameLogEntry>
        {
            Entry("a a a"),
            Entry("a a a"),
            Entry("a a a"),
        };

        var search = new GameLogSearch();
        search.Search(entries, "a", matchCase: false, maxMatches: 5);

        Assert.Equal(5, search.Count);
        Assert.True(search.IsTruncated);
        Assert.Equal(0, search.ActiveIndex);

        // Appending more entries while already truncated does not exceed the cap.
        entries.Add(Entry("a a a"));
        Assert.False(search.AppendEntries(entries));
        Assert.Equal(5, search.Count);
        Assert.True(search.IsTruncated);
    }

    [Fact]
    public void Compute_RespectsCancellationToken()
    {
        var entries = Enumerable.Range(0, 1000).Select(i => Entry($"line {i}")).ToArray();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            GameLogSearch.Compute(entries, "line", matchCase: false, cancellationToken: cts.Token));
    }

    [Fact]
    public void Reset_ClearsEverything()
    {
        var entries = new[] { Entry("find me") };
        var search = new GameLogSearch();
        search.Search(entries, "find", matchCase: false);
        Assert.Equal(1, search.Count);

        search.Reset();
        Assert.False(search.HasQuery);
        Assert.Equal(0, search.Count);
        Assert.Equal(-1, search.ActiveIndex);
        Assert.Equal(0, search.ScannedCount);
    }

    private static List<GameLogMatch> BruteForceLineMatches(GameLogEntry entry, int entryIndex, string query, StringComparison comparison)
    {
        var text = GameLogFormatter.FormatDisplayLine(entry);
        var result = new List<GameLogMatch>();
        var pos = 0;
        while (pos <= text.Length - query.Length)
        {
            var idx = text.IndexOf(query, pos, comparison);
            if (idx < 0)
                break;
            result.Add(new GameLogMatch(entryIndex, GameLogMatchField.Line, idx, query.Length));
            pos = idx + query.Length;
        }
        return result;
    }
}

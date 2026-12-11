using System.Buffers;
using System.Globalization;

namespace Fluorite.Core.Logging;

/// <summary>Which part of a rendered log row contains a search match.</summary>
public enum GameLogMatchField
{
    Line,
    Throwable,
}

/// <summary>One occurrence of a search query in a log entry, measured in UTF-16 offsets of the displayed text.</summary>
public readonly record struct GameLogMatch(int EntryIndex, GameLogMatchField Field, int StartIndex, int Length);

/// <summary>Immutable snapshot of a completed search scan, safe to compute off the UI thread and apply on it.</summary>
public sealed record GameLogSearchResult(
    string Query,
    bool MatchCase,
    IReadOnlyList<GameLogMatch> Matches,
    int ActiveIndex,
    int ScannedCount,
    bool IsTruncated);

/// <summary>
/// Incremental substring search over a session's displayed log entries (time, level, message, and stack trace).
/// Tracks non-overlapping matches in chronological order (capped at <see cref="DefaultMaxMatches"/>) and the currently
/// focused match index.
/// </summary>
public sealed class GameLogSearch
{
    /// <summary>Upper bound on retained matches per query so repetitive logs stay responsive and memory-bounded.</summary>
    public const int DefaultMaxMatches = 20_000;

    private readonly List<GameLogMatch> _matches = [];

    public string Query { get; private set; } = "";
    public bool MatchCase { get; private set; }
    public IReadOnlyList<GameLogMatch> Matches => _matches;
    public int Count => _matches.Count;
    public int ActiveIndex { get; private set; } = -1;
    public int ScannedCount { get; private set; }
    public int MaxMatches { get; private set; } = DefaultMaxMatches;
    public bool IsTruncated { get; private set; }
    public bool HasQuery => Query.Length > 0;
    public GameLogMatch? ActiveMatch => ActiveIndex >= 0 && ActiveIndex < _matches.Count ? _matches[ActiveIndex] : null;

    /// <summary>Clears the query, matches, and active selection.</summary>
    public void Reset()
    {
        Query = "";
        _matches.Clear();
        ActiveIndex = -1;
        ScannedCount = 0;
        IsTruncated = false;
    }

    /// <summary>Applies a result computed via <see cref="Compute"/> or <see cref="ComputeResync"/>.</summary>
    public void Apply(GameLogSearchResult result, int maxMatches = DefaultMaxMatches)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxMatches, 1);
        Query = result.Query;
        MatchCase = result.MatchCase;
        MaxMatches = maxMatches;
        _matches.Clear();
        _matches.AddRange(result.Matches);
        ActiveIndex = result.ActiveIndex;
        ScannedCount = result.ScannedCount;
        IsTruncated = result.IsTruncated;
    }

    /// <summary>
    /// Computes all matches in <paramref name="entries"/> for <paramref name="query"/> (up to
    /// <paramref name="maxMatches"/>) and picks the first match at or after <paramref name="anchorEntryIndex"/>
    /// (wrapping to the first match if none follow). Safe to run on a background thread over an immutable snapshot.
    /// </summary>
    public static GameLogSearchResult Compute(
        IReadOnlyList<GameLogEntry> entries,
        string? query,
        bool matchCase,
        int anchorEntryIndex = 0,
        int maxMatches = DefaultMaxMatches,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxMatches, 1);
        var normalized = query ?? "";
        if (normalized.Length == 0)
            return new GameLogSearchResult("", matchCase, [], -1, entries.Count, IsTruncated: false);

        var matches = new List<GameLogMatch>();
        var truncated = ScanEntries(entries, 0, normalized.AsSpan(), Comparison(matchCase), matches, maxMatches, cancellationToken);
        var active = matches.Count == 0 ? -1 : FirstMatchAtOrAfter(matches, anchorEntryIndex);
        return new GameLogSearchResult(normalized, matchCase, matches, active, entries.Count, truncated);
    }

    /// <summary>
    /// Recomputes matches after trims or replacements, preserving the active match on
    /// <paramref name="previousActiveEntry"/> and position when it is still present, or falling back to the first
    /// surviving match when the active entry was removed.
    /// </summary>
    public static GameLogSearchResult ComputeResync(
        IReadOnlyList<GameLogEntry> entries,
        string? query,
        bool matchCase,
        GameLogEntry? previousActiveEntry,
        GameLogMatch? previousActiveMatch,
        int maxMatches = DefaultMaxMatches,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxMatches, 1);
        var normalized = query ?? "";
        if (normalized.Length == 0)
            return new GameLogSearchResult("", matchCase, [], -1, entries.Count, IsTruncated: false);

        var matches = new List<GameLogMatch>();
        var truncated = ScanEntries(entries, 0, normalized.AsSpan(), Comparison(matchCase), matches, maxMatches, cancellationToken);
        if (matches.Count == 0)
            return new GameLogSearchResult(normalized, matchCase, matches, -1, entries.Count, truncated);

        var active = 0;
        if (previousActiveEntry is not null && previousActiveMatch is { } prev)
        {
            for (var i = 0; i < matches.Count; i++)
            {
                var candidate = matches[i];
                if (candidate.Field == prev.Field
                    && candidate.StartIndex == prev.StartIndex
                    && ReferenceEquals(entries[candidate.EntryIndex], previousActiveEntry))
                {
                    active = i;
                    break;
                }
            }
        }

        return new GameLogSearchResult(normalized, matchCase, matches, active, entries.Count, truncated);
    }

    /// <summary>
    /// Searches <paramref name="entries"/> for <paramref name="query"/> and picks the first match at or after
    /// <paramref name="anchorEntryIndex"/> (wrapping to the first match if none follow the anchor).
    /// </summary>
    public void Search(
        IReadOnlyList<GameLogEntry> entries, string? query, bool matchCase,
        int anchorEntryIndex = 0, int maxMatches = DefaultMaxMatches) =>
        Apply(Compute(entries, query, matchCase, anchorEntryIndex, maxMatches), maxMatches);

    /// <summary>
    /// Scans entries appended after <see cref="ScannedCount"/> without disturbing the user's current match.
    /// Returns true if the match list changed.
    /// </summary>
    public bool AppendEntries(IReadOnlyList<GameLogEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (!HasQuery)
        {
            ScannedCount = entries.Count;
            return false;
        }
        if (entries.Count < ScannedCount)
        {
            Resync(entries);
            return true;
        }
        if (entries.Count == ScannedCount)
            return false;
        if (IsTruncated)
        {
            ScannedCount = entries.Count;
            return false;
        }

        var before = _matches.Count;
        var truncated = ScanEntries(entries, ScannedCount, Query.AsSpan(), Comparison(MatchCase), _matches, MaxMatches, CancellationToken.None);
        ScannedCount = entries.Count;
        if (truncated)
            IsTruncated = true;

        if (_matches.Count == before && !truncated)
            return false;
        if (ActiveIndex < 0 && _matches.Count > 0)
            ActiveIndex = 0;
        return true;
    }

    /// <summary>
    /// Re-scans <paramref name="entries"/> after trims or replacements, keeping the active match on the same
    /// <paramref name="previousActiveEntry"/> and position when it is still present, or selecting the first surviving
    /// match when it was removed.
    /// </summary>
    public void Resync(IReadOnlyList<GameLogEntry> entries, GameLogEntry? previousActiveEntry = null) =>
        Apply(ComputeResync(entries, Query, MatchCase, previousActiveEntry, ActiveMatch, MaxMatches), MaxMatches);

    /// <summary>Moves to the next match, wrapping from the last back to the first.</summary>
    public GameLogMatch? Next()
    {
        if (_matches.Count == 0)
            return null;
        ActiveIndex = (ActiveIndex + 1) % _matches.Count;
        return _matches[ActiveIndex];
    }

    /// <summary>Moves to the previous match, wrapping from the first to the last.</summary>
    public GameLogMatch? Previous()
    {
        if (_matches.Count == 0)
            return null;
        ActiveIndex = ActiveIndex <= 0 ? _matches.Count - 1 : ActiveIndex - 1;
        return _matches[ActiveIndex];
    }

    /// <summary>
    /// Returns the contiguous range in <see cref="Matches"/> belonging to <paramref name="entryIndex"/>, or
    /// <c>(-1, 0)</c> when that entry has no matches.
    /// </summary>
    public (int FirstMatchIndex, int MatchCount) MatchesForEntry(int entryIndex)
    {
        if (_matches.Count == 0)
            return (-1, 0);

        var lo = 0;
        var hi = _matches.Count;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (_matches[mid].EntryIndex < entryIndex)
                lo = mid + 1;
            else
                hi = mid;
        }

        if (lo >= _matches.Count || _matches[lo].EntryIndex != entryIndex)
            return (-1, 0);

        var end = lo + 1;
        while (end < _matches.Count && _matches[end].EntryIndex == entryIndex)
            end++;
        return (lo, end - lo);
    }

    /// <summary>
    /// Finds non-overlapping occurrences of <paramref name="query"/> in <paramref name="entry"/>'s rendered line
    /// and throwable text without allocating per line in the common case. Stops early and returns true if
    /// <paramref name="maxMatches"/> is exceeded.
    /// </summary>
    public static bool FindInEntry(
        GameLogEntry entry, int entryIndex, ReadOnlySpan<char> query, StringComparison comparison,
        List<GameLogMatch> destination, int maxMatches = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(destination);
        if (query.IsEmpty)
            return false;

        // "HH:mm:ss " (9 chars) + optional "FATAL " (up to 6 chars) = at most 15 chars.
        Span<char> prefixBuf = stackalloc char[16];
        entry.Timestamp.ToLocalTime().TryFormat(prefixBuf, out var prefixLen, "HH:mm:ss", CultureInfo.InvariantCulture);
        prefixBuf[prefixLen++] = ' ';
        var levelPrefix = GameLogFormatter.FormatLevelPrefix(entry.Level);
        if (levelPrefix.Length > 0)
        {
            levelPrefix.AsSpan().CopyTo(prefixBuf[prefixLen..]);
            prefixLen += levelPrefix.Length;
        }

        var message = entry.Message.AsSpan();
        var totalLineLen = prefixLen + message.Length;
        if (totalLineLen <= 512)
        {
            Span<char> line = stackalloc char[totalLineLen];
            prefixBuf[..prefixLen].CopyTo(line);
            message.CopyTo(line[prefixLen..]);
            if (ScanSpan(line, entryIndex, GameLogMatchField.Line, 0, query, comparison, destination, maxMatches))
                return true;
        }
        else
        {
            // Find any match starting within the prefix (which may span up to query.Length - 1 chars into message).
            var overlapLen = Math.Min(message.Length, query.Length - 1);
            var headLen = prefixLen + overlapLen;
            var nextStart = 0;

            char[]? rented = null;
            Span<char> head = headLen <= 512
                ? stackalloc char[headLen]
                : (rented = ArrayPool<char>.Shared.Rent(headLen)).AsSpan(0, headLen);
            try
            {
                prefixBuf[..prefixLen].CopyTo(head);
                if (overlapLen > 0)
                    message[..overlapLen].CopyTo(head[prefixLen..]);

                while (nextStart < prefixLen)
                {
                    var rel = head[nextStart..].IndexOf(query, comparison);
                    if (rel < 0)
                        break;
                    var start = nextStart + rel;
                    if (start >= prefixLen)
                        break;
                    if (destination.Count >= maxMatches)
                        return true;
                    destination.Add(new GameLogMatch(entryIndex, GameLogMatchField.Line, start, query.Length));
                    nextStart = start + query.Length;
                }
            }
            finally
            {
                if (rented is not null)
                    ArrayPool<char>.Shared.Return(rented);
            }

            var messageStart = Math.Max(0, nextStart - prefixLen);
            if (messageStart < message.Length
                && ScanSpan(message[messageStart..], entryIndex, GameLogMatchField.Line, prefixLen + messageStart, query, comparison, destination, maxMatches))
            {
                return true;
            }
        }

        if (!string.IsNullOrEmpty(entry.Throwable)
            && ScanSpan(entry.Throwable.AsSpan(), entryIndex, GameLogMatchField.Throwable, 0, query, comparison, destination, maxMatches))
        {
            return true;
        }

        return false;
    }

    private static bool ScanEntries(
        IReadOnlyList<GameLogEntry> entries, int startIndex, ReadOnlySpan<char> query, StringComparison comparison,
        List<GameLogMatch> destination, int maxMatches, CancellationToken cancellationToken)
    {
        for (var i = startIndex; i < entries.Count; i++)
        {
            if ((i & 0xFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (FindInEntry(entries[i], i, query, comparison, destination, maxMatches))
                return true;
        }
        return false;
    }

    private static int FirstMatchAtOrAfter(List<GameLogMatch> matches, int anchorEntryIndex)
    {
        if (anchorEntryIndex <= 0)
            return 0;
        var lo = 0;
        var hi = matches.Count;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (matches[mid].EntryIndex < anchorEntryIndex)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo < matches.Count ? lo : 0;
    }

    private static bool ScanSpan(
        ReadOnlySpan<char> text, int entryIndex, GameLogMatchField field, int baseOffset,
        ReadOnlySpan<char> query, StringComparison comparison, List<GameLogMatch> destination, int maxMatches)
    {
        var pos = 0;
        while (pos <= text.Length - query.Length)
        {
            var rel = text[pos..].IndexOf(query, comparison);
            if (rel < 0)
                break;
            if (destination.Count >= maxMatches)
                return true;
            destination.Add(new GameLogMatch(entryIndex, field, baseOffset + pos + rel, query.Length));
            pos += rel + query.Length;
        }
        return false;
    }

    private static StringComparison Comparison(bool matchCase) =>
        matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
}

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

/// <summary>
/// Incremental substring search over a session's displayed log entries (time, level, message, and stack trace).
/// Tracks all non-overlapping matches in chronological order and the currently focused match index.
/// </summary>
public sealed class GameLogSearch
{
    private readonly List<GameLogMatch> _matches = [];

    public string Query { get; private set; } = "";
    public bool MatchCase { get; private set; }
    public IReadOnlyList<GameLogMatch> Matches => _matches;
    public int Count => _matches.Count;
    public int ActiveIndex { get; private set; } = -1;
    public int ScannedCount { get; private set; }
    public bool HasQuery => Query.Length > 0;
    public GameLogMatch? ActiveMatch => ActiveIndex >= 0 && ActiveIndex < _matches.Count ? _matches[ActiveIndex] : null;

    /// <summary>Clears the query, matches, and active selection.</summary>
    public void Reset()
    {
        Query = "";
        _matches.Clear();
        ActiveIndex = -1;
        ScannedCount = 0;
    }

    /// <summary>
    /// Searches <paramref name="entries"/> for <paramref name="query"/> and picks the first match at or after
    /// <paramref name="anchorEntryIndex"/> (wrapping to the first match if none follow the anchor).
    /// </summary>
    public void Search(IReadOnlyList<GameLogEntry> entries, string? query, bool matchCase, int anchorEntryIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Query = query ?? "";
        MatchCase = matchCase;
        _matches.Clear();
        ScannedCount = entries.Count;

        if (Query.Length == 0)
        {
            ActiveIndex = -1;
            return;
        }

        var comparison = Comparison(matchCase);
        var q = Query.AsSpan();
        for (var i = 0; i < entries.Count; i++)
            FindInEntry(entries[i], i, q, comparison, _matches);

        ActiveIndex = _matches.Count == 0 ? -1 : FirstMatchAtOrAfter(anchorEntryIndex);
    }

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

        var before = _matches.Count;
        var comparison = Comparison(MatchCase);
        var q = Query.AsSpan();
        for (var i = ScannedCount; i < entries.Count; i++)
            FindInEntry(entries[i], i, q, comparison, _matches);
        ScannedCount = entries.Count;

        if (_matches.Count == before)
            return false;
        if (ActiveIndex < 0)
            ActiveIndex = 0;
        return true;
    }

    /// <summary>
    /// Re-scans <paramref name="entries"/> after trims or replacements, keeping the active match on the same
    /// <paramref name="previousActiveEntry"/> and position when it is still present.
    /// </summary>
    public void Resync(IReadOnlyList<GameLogEntry> entries, GameLogEntry? previousActiveEntry = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var previousMatch = ActiveMatch;
        var previousIndex = ActiveIndex;

        _matches.Clear();
        ScannedCount = entries.Count;
        if (!HasQuery)
        {
            ActiveIndex = -1;
            return;
        }

        var comparison = Comparison(MatchCase);
        var q = Query.AsSpan();
        for (var i = 0; i < entries.Count; i++)
            FindInEntry(entries[i], i, q, comparison, _matches);

        if (_matches.Count == 0)
        {
            ActiveIndex = -1;
            return;
        }

        if (previousActiveEntry is not null && previousMatch is { } prev)
        {
            for (var i = 0; i < _matches.Count; i++)
            {
                var candidate = _matches[i];
                if (candidate.Field == prev.Field
                    && candidate.StartIndex == prev.StartIndex
                    && ReferenceEquals(entries[candidate.EntryIndex], previousActiveEntry))
                {
                    ActiveIndex = i;
                    return;
                }
            }
        }

        ActiveIndex = previousIndex < 0 ? 0 : Math.Clamp(previousIndex, 0, _matches.Count - 1);
    }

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
    /// Finds all non-overlapping occurrences of <paramref name="query"/> in <paramref name="entry"/>'s rendered line
    /// and throwable text without allocating per line in the common case.
    /// </summary>
    public static void FindInEntry(
        GameLogEntry entry, int entryIndex, ReadOnlySpan<char> query, StringComparison comparison, List<GameLogMatch> destination)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(destination);
        if (query.IsEmpty)
            return;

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
            ScanSpan(line, entryIndex, GameLogMatchField.Line, 0, query, comparison, destination);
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
            if (messageStart < message.Length)
                ScanSpan(message[messageStart..], entryIndex, GameLogMatchField.Line, prefixLen + messageStart, query, comparison, destination);
        }

        if (!string.IsNullOrEmpty(entry.Throwable))
            ScanSpan(entry.Throwable.AsSpan(), entryIndex, GameLogMatchField.Throwable, 0, query, comparison, destination);
    }

    private int FirstMatchAtOrAfter(int anchorEntryIndex)
    {
        if (anchorEntryIndex <= 0)
            return 0;
        var lo = 0;
        var hi = _matches.Count;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (_matches[mid].EntryIndex < anchorEntryIndex)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo < _matches.Count ? lo : 0;
    }

    private static void ScanSpan(
        ReadOnlySpan<char> text, int entryIndex, GameLogMatchField field, int baseOffset,
        ReadOnlySpan<char> query, StringComparison comparison, List<GameLogMatch> destination)
    {
        var pos = 0;
        while (pos <= text.Length - query.Length)
        {
            var rel = text[pos..].IndexOf(query, comparison);
            if (rel < 0)
                break;
            destination.Add(new GameLogMatch(entryIndex, field, baseOffset + pos + rel, query.Length));
            pos += rel + query.Length;
        }
    }

    private static StringComparison Comparison(bool matchCase) =>
        matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
}

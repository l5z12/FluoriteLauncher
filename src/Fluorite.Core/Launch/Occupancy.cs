namespace Fluorite.Core.Launch;

/// <summary>
/// The games running in each place (an instance, a game folder), for what games running side by side share: play
/// time counted once, worlds backed up after the last one closes, crash files that may be another one's. Not
/// thread-safe: one thread (the UI's) keeps it.
/// </summary>
public sealed class Occupancy<TGame> where TGame : class
{
    private readonly Dictionary<string, Place> _places = new(StringComparer.OrdinalIgnoreCase);

    private sealed class Place
    {
        public readonly List<TGame> Games = [];

        /// <summary>When the first of them started, and up to when the time there has been counted.</summary>
        public DateTimeOffset FirstStart, CountedTo;
    }

    /// <summary>The game has started in <paramref name="place"/>.</summary>
    /// <returns>The games already running there.</returns>
    public IReadOnlyList<TGame> Enter(string place, TGame game, DateTimeOffset now)
    {
        if (!_places.TryGetValue(place, out var p))
            _places[place] = p = new Place();
        if (p.Games.Count == 0 || now < p.FirstStart)
            p.FirstStart = p.CountedTo = now;
        var others = p.Games.ToArray();
        p.Games.Add(game);
        return others;
    }

    /// <summary>
    /// Advances the already-counted watermark for <paramref name="place"/> (and preserves an earlier start for backups)
    /// when a sibling session finished and had its play time recorded while the launcher was closed.
    /// </summary>
    public void AdvanceCountedTo(string place, DateTimeOffset countedTo, DateTimeOffset? earliestStart = null)
    {
        if (!_places.TryGetValue(place, out var p))
            return;
        if (countedTo > p.CountedTo)
            p.CountedTo = countedTo;
        if (earliestStart is { } start && start < p.FirstStart)
            p.FirstStart = start;
    }

    /// <summary>The game has ended (a game that never entered changes nothing).</summary>
    /// <returns>
    /// The time something ran there that no game leaving before it counted, so that two games side by side for an
    /// hour make an hour, not two; and for the last one out, when the first of them started.
    /// </returns>
    public (TimeSpan Used, DateTimeOffset? FirstStart) Leave(string place, TGame game, DateTimeOffset now)
    {
        if (!_places.TryGetValue(place, out var p) || !p.Games.Remove(game))
            return (TimeSpan.Zero, null);
        var used = now - p.CountedTo;
        p.CountedTo = now;
        if (p.Games.Count > 0)
            return (used, null);
        _places.Remove(place);
        return (used, p.FirstStart);
    }
}

public static class Occupancy
{
    /// <summary>
    /// Total duration covered by the union of <paramref name="intervals"/>, so overlapping sessions that ended while
    /// the launcher was closed are counted once rather than summed per session.
    /// </summary>
    public static TimeSpan UnionDuration(IEnumerable<(DateTimeOffset Start, DateTimeOffset End)> intervals)
    {
        var ordered = intervals.Where(i => i.End > i.Start).OrderBy(i => i.Start).ToList();
        if (ordered.Count == 0)
            return TimeSpan.Zero;
        var total = TimeSpan.Zero;
        var (curStart, curEnd) = ordered[0];
        for (var i = 1; i < ordered.Count; i++)
        {
            var (start, end) = ordered[i];
            if (start <= curEnd)
            {
                if (end > curEnd)
                    curEnd = end;
            }
            else
            {
                total += curEnd - curStart;
                (curStart, curEnd) = (start, end);
            }
        }
        return total + (curEnd - curStart);
    }
}

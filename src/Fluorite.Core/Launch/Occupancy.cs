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
        if (p.Games.Count == 0)
            p.FirstStart = p.CountedTo = now;
        var others = p.Games.ToArray();
        p.Games.Add(game);
        return others;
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

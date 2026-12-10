using System.Globalization;
using System.Text;

namespace Fluorite.Core.Logging;

/// <summary>Formats structured game log entries as plain text for display, copy, crash analysis, and uploads.</summary>
public static class GameLogFormatter
{
    /// <summary>Log lines as text: <c>[time] [thread/LEVEL] message</c>, then any stack trace.</summary>
    public static string Format(IEnumerable<GameLogEntry> entries)
    {
        var sb = new StringBuilder();
        foreach (var e in entries)
        {
            sb.Append('[').Append(e.Timestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture)).Append("] ");
            if (e.Thread is not null)
                sb.Append('[').Append(e.Thread).Append('/').Append(e.Level.ToString().ToUpperInvariant()).Append("] ");
            sb.AppendLine(e.Message);
            if (e.Throwable is not null)
                sb.AppendLine(e.Throwable);
        }
        return sb.ToString();
    }
}

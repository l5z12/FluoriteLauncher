using System.Globalization;
using System.Text;

namespace Fluorite.Core.Logging;

/// <summary>Formats structured game log entries as plain text for display, copy, crash analysis, and uploads.</summary>
public static class GameLogFormatter
{
    /// <summary>Local wall-clock time as shown at the start of a log row (<c>HH:mm:ss</c>).</summary>
    public static string FormatTime(DateTimeOffset timestamp) =>
        timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>Upper-case log level label, or empty for unclassified lines.</summary>
    public static string FormatLevel(GameLogLevel level) =>
        level == GameLogLevel.Unknown ? "" : level.ToString().ToUpperInvariant();

    /// <summary>Level label with its trailing separator space as rendered before the message, or empty when unclassified.</summary>
    public static string FormatLevelPrefix(GameLogLevel level) =>
        level == GameLogLevel.Unknown ? "" : level.ToString().ToUpperInvariant() + " ";

    /// <summary>Primary displayed line text: <c>HH:mm:ss [LEVEL ]message</c>, matching what the log viewer renders.</summary>
    public static string FormatDisplayLine(GameLogEntry entry) =>
        $"{FormatTime(entry.Timestamp)} {FormatLevelPrefix(entry.Level)}{entry.Message}";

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

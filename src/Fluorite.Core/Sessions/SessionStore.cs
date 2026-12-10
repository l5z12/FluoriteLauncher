using System.Text;
using System.Text.Json;
using Fluorite.Core.Json;
using Fluorite.Core.Logging;
using Fluorite.Core.Settings;

namespace Fluorite.Core.Sessions;

/// <summary>
/// Persists session metadata, live output file paths, redacted finished logs, and open-window state under
/// <c>&lt;DataRoot&gt;/sessions/</c>.
/// </summary>
public sealed class SessionStore(string directory)
{
    private const string UiStateFileName = "ui-state.json";
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private readonly Lock _localLogLock = new();

    public string DirectoryPath { get; } = directory;

    public string RecordPath(string id) => Path.Combine(DirectoryPath, $"{id}.json");
    public string StdOutPath(string id) => Path.Combine(DirectoryPath, $"{id}.out.log");
    public string StdErrPath(string id) => Path.Combine(DirectoryPath, $"{id}.err.log");
    public string LocalLogPath(string id) => Path.Combine(DirectoryPath, $"{id}.local.jsonl");
    public string EntriesPath(string id) => Path.Combine(DirectoryPath, $"{id}.entries.jsonl");
    public string UiStatePath => Path.Combine(DirectoryPath, UiStateFileName);

    public void EnsureDirectory() => Directory.CreateDirectory(DirectoryPath);

    public void SaveRecord(SessionRecord record)
    {
        try
        {
            EnsureDirectory();
            var json = JsonSerializer.Serialize(record, FluoriteJsonContext.Default.SessionRecord);
            AtomicFile.WriteAllText(RecordPath(record.Id), json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Loads all valid session manifests, ordered oldest to newest.</summary>
    public List<SessionRecord> LoadAllRecords()
    {
        var results = new List<(DateTimeOffset SortKey, SessionRecord Record)>();
        if (!Directory.Exists(DirectoryPath))
            return [];

        foreach (var file in Directory.EnumerateFiles(DirectoryPath, "*.json"))
        {
            if (string.Equals(Path.GetFileName(file), UiStateFileName, StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                var record = JsonSerializer.Deserialize(File.ReadAllText(file, Utf8), FluoriteJsonContext.Default.SessionRecord);
                if (record is null || string.IsNullOrWhiteSpace(record.Id) || string.IsNullOrWhiteSpace(record.InstanceDirectory))
                    continue;
                var sortKey = record.StartedAt ?? record.EndedAt ?? new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero);
                results.Add((sortKey, record));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
            }
        }

        return results.OrderBy(r => r.SortKey).Select(r => r.Record).ToList();
    }

    public void AppendLocalEntry(string id, GameLogEntry entry)
    {
        try
        {
            EnsureDirectory();
            var line = JsonSerializer.Serialize(entry, SessionLogJsonContext.Default.GameLogEntry) + "\n";
            lock (_localLogLock)
                File.AppendAllText(LocalLogPath(id), line, Utf8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public List<GameLogEntry> ReadLocalEntries(string id) => ReadJsonLines(LocalLogPath(id));

    public void SaveEntries(string id, IReadOnlyList<GameLogEntry> entries)
    {
        try
        {
            EnsureDirectory();
            if (entries.Count == 0)
            {
                TryDelete(EntriesPath(id));
                return;
            }
            AtomicFile.Write(EntriesPath(id), temp =>
            {
                using var writer = new StreamWriter(temp, append: false, Utf8);
                foreach (var entry in entries)
                    writer.WriteLine(JsonSerializer.Serialize(entry, SessionLogJsonContext.Default.GameLogEntry));
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public List<GameLogEntry> ReadEntries(string id) => ReadJsonLines(EntriesPath(id));

    public bool HasEntries(string id)
    {
        try
        {
            var info = new FileInfo(EntriesPath(id));
            return info.Exists && info.Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Returns the latest modification time among raw stdout/stderr/local files, or null if none exist.</summary>
    public DateTimeOffset? LatestRawLogWriteUtc(string id)
    {
        DateTimeOffset? latest = null;
        foreach (var path in new[] { StdOutPath(id), StdErrPath(id), LocalLogPath(id) })
        {
            try
            {
                if (!File.Exists(path))
                    continue;
                var written = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
                if (latest is null || written > latest)
                    latest = written;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        return latest;
    }

    public void DeleteRawLogs(string id)
    {
        TryDelete(StdOutPath(id));
        TryDelete(StdErrPath(id));
        TryDelete(LocalLogPath(id));
    }

    public void DeleteSession(string id)
    {
        TryDelete(RecordPath(id));
        TryDelete(EntriesPath(id));
        DeleteRawLogs(id);
    }

    /// <summary>Deletes all non-running sessions from disk.</summary>
    public void ClearFinished()
    {
        foreach (var record in LoadAllRecords())
        {
            if (!record.IsRunning)
                DeleteSession(record.Id);
        }
    }

    /// <summary>
    /// Enforces retention age and maximum finished session count, never deleting running sessions. Also removes
    /// orphaned log files that no longer have a manifest.
    /// </summary>
    public void Prune(int maxFinished, int retentionDays, DateTimeOffset now)
    {
        if (!Directory.Exists(DirectoryPath))
            return;

        var clampedMax = Math.Clamp(maxFinished, LauncherSettings.MinSessionHistoryLimit, LauncherSettings.MaxSessionHistoryLimit);
        var clampedDays = Math.Clamp(retentionDays, LauncherSettings.MinSessionRetentionDays, LauncherSettings.MaxSessionRetentionDays);
        var cutoff = now - TimeSpan.FromDays(clampedDays);

        var records = LoadAllRecords();
        var keepIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var finished = new List<(DateTimeOffset Timestamp, SessionRecord Record)>();

        foreach (var record in records)
        {
            if (record.IsRunning)
            {
                keepIds.Add(record.Id);
                continue;
            }
            var ts = record.EndedAt ?? record.StartedAt ?? GetFileTimeUtc(RecordPath(record.Id), now);
            if (ts < cutoff)
                DeleteSession(record.Id);
            else
                finished.Add((ts, record));
        }

        // Keep the newest N finished sessions; delete any older overflow.
        var ordered = finished.OrderByDescending(x => x.Timestamp).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            if (i < clampedMax)
                keepIds.Add(ordered[i].Record.Id);
            else
                DeleteSession(ordered[i].Record.Id);
        }

        // Clean up orphaned log files whose session JSON is gone.
        foreach (var file in Directory.EnumerateFiles(DirectoryPath))
        {
            var name = Path.GetFileName(file);
            if (string.Equals(name, UiStateFileName, StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                continue;
            var id = ExtractSessionId(name);
            if (id is not null && !keepIds.Contains(id))
                TryDelete(file);
        }
    }

    public void SaveUiState(SessionUiState state)
    {
        try
        {
            if (state.OpenWindowSessionIds.Count == 0 && string.IsNullOrWhiteSpace(state.ActivePageSessionId))
            {
                ClearUiState();
                return;
            }
            EnsureDirectory();
            var json = JsonSerializer.Serialize(state, FluoriteJsonContext.Default.SessionUiState);
            AtomicFile.WriteAllText(UiStatePath, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public SessionUiState? LoadUiState()
    {
        try
        {
            if (!File.Exists(UiStatePath))
                return null;
            return JsonSerializer.Deserialize(File.ReadAllText(UiStatePath, Utf8), FluoriteJsonContext.Default.SessionUiState);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void ClearUiState() => TryDelete(UiStatePath);

    private static List<GameLogEntry> ReadJsonLines(string path)
    {
        var entries = new List<GameLogEntry>();
        if (!File.Exists(path))
            return entries;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Utf8);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                try
                {
                    if (JsonSerializer.Deserialize(line, SessionLogJsonContext.Default.GameLogEntry) is { } entry)
                        entries.Add(entry);
                }
                catch (JsonException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return entries;
    }

    private static string? ExtractSessionId(string fileName)
    {
        foreach (var suffix in new[] { ".entries.jsonl", ".local.jsonl", ".out.log", ".err.log", ".json" })
        {
            if (fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return fileName[..^suffix.Length];
        }
        return null;
    }

    private static DateTimeOffset GetFileTimeUtc(string path, DateTimeOffset fallback)
    {
        try
        {
            return File.Exists(path) ? new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero) : fallback;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return fallback;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

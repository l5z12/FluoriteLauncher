using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Fluorite.Core.Json;
using Fluorite.Core.Logging;
using Fluorite.Core.Settings;

namespace Fluorite.Core.Sessions;

/// <summary>
/// Persists session metadata, live output file paths, redacted finished logs, and open-window state under
/// <c>&lt;DataRoot&gt;/sessions/</c>.
/// </summary>
public sealed partial class SessionStore(string directory)
{
    private const string UiStateFileName = "ui-state.json";
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private readonly Lock _storeLock = new();

    public string DirectoryPath { get; } = directory;

    /// <summary>Validates a session ID so it cannot traverse or escape <see cref="DirectoryPath"/>.</summary>
    public static bool IsValidSessionId(string? id) => !string.IsNullOrEmpty(id) && ValidSessionId().IsMatch(id);

    private static string RequireValidId(string id) =>
        IsValidSessionId(id) ? id : throw new ArgumentException($"Invalid session ID '{id}'.", nameof(id));

    public string RecordPath(string id) => Path.Combine(DirectoryPath, $"{RequireValidId(id)}.json");
    public string StdOutPath(string id) => Path.Combine(DirectoryPath, $"{RequireValidId(id)}.out.log");
    public string StdErrPath(string id) => Path.Combine(DirectoryPath, $"{RequireValidId(id)}.err.log");
    public string LocalLogPath(string id) => Path.Combine(DirectoryPath, $"{RequireValidId(id)}.local.jsonl");
    public string EntriesPath(string id) => Path.Combine(DirectoryPath, $"{RequireValidId(id)}.entries.jsonl");
    public string UiStatePath => Path.Combine(DirectoryPath, UiStateFileName);

    public void EnsureDirectory() => Directory.CreateDirectory(DirectoryPath);

    public bool SaveRecord(SessionRecord record)
    {
        if (!IsValidSessionId(record.Id))
            return false;
        lock (_storeLock)
            return SaveRecordUnlocked(record);
    }

    private bool SaveRecordUnlocked(SessionRecord record)
    {
        try
        {
            EnsureDirectory();
            var json = JsonSerializer.Serialize(record, FluoriteJsonContext.Default.SessionRecord);
            AtomicFile.WriteAllText(RecordPath(record.Id), json);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Loads all valid session manifests, ordered oldest to newest.</summary>
    public List<SessionRecord> LoadAllRecords()
    {
        lock (_storeLock)
            return LoadAllRecordsUnlocked();
    }

    private List<SessionRecord> LoadAllRecordsUnlocked()
    {
        var results = new List<(DateTimeOffset SortKey, SessionRecord Record)>();
        if (!Directory.Exists(DirectoryPath))
            return [];

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(DirectoryPath, "*.json").ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        foreach (var file in files)
        {
            var fileName = Path.GetFileName(file);
            if (string.Equals(fileName, UiStateFileName, StringComparison.OrdinalIgnoreCase))
                continue;
            var stem = Path.GetFileNameWithoutExtension(fileName);
            if (!IsValidSessionId(stem))
                continue;
            try
            {
                var record = JsonSerializer.Deserialize(File.ReadAllText(file, Utf8), FluoriteJsonContext.Default.SessionRecord);
                if (record is null
                    || !IsValidSessionId(record.Id)
                    || !string.Equals(record.Id, stem, StringComparison.OrdinalIgnoreCase)
                    || string.IsNullOrWhiteSpace(record.InstanceDirectory))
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
        if (!IsValidSessionId(id))
            return;
        try
        {
            lock (_storeLock)
            {
                EnsureDirectory();
                var line = JsonSerializer.Serialize(entry, SessionLogJsonContext.Default.GameLogEntry) + "\n";
                File.AppendAllText(LocalLogPath(id), line, Utf8);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public List<GameLogEntry> ReadLocalEntries(string id) =>
        IsValidSessionId(id) ? ReadJsonLines(LocalLogPath(id)) : [];

    public bool SaveEntries(string id, IReadOnlyList<GameLogEntry> entries)
    {
        if (!IsValidSessionId(id))
            return false;
        lock (_storeLock)
            return SaveEntriesUnlocked(id, entries);
    }

    private bool SaveEntriesUnlocked(string id, IReadOnlyList<GameLogEntry> entries)
    {
        try
        {
            EnsureDirectory();
            if (entries.Count == 0)
            {
                TryDelete(EntriesPath(id));
                return true;
            }
            AtomicFile.Write(EntriesPath(id), temp =>
            {
                using var writer = new StreamWriter(temp, append: false, Utf8);
                foreach (var entry in entries)
                    writer.WriteLine(JsonSerializer.Serialize(entry, SessionLogJsonContext.Default.GameLogEntry));
            });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Atomically commits a finished session under the store lock: writes entries (if provided), then commits the
    /// finished manifest, and only after both succeed deletes raw logs and prunes old sessions. Prevents concurrent
    /// prunes from deleting in-flight entries and prevents interrupted finalization from losing raw logs.
    /// </summary>
    public bool CommitFinished(SessionRecord record, IReadOnlyList<GameLogEntry>? entries, int maxFinished, int retentionDays, DateTimeOffset now, Func<bool>? isCancelled = null)
    {
        if (!IsValidSessionId(record.Id))
            return false;
        lock (_storeLock)
        {
            if (isCancelled?.Invoke() == true)
            {
                DeleteSessionUnlocked(record.Id);
                return false;
            }
            if (entries is not null && !SaveEntriesUnlocked(record.Id, entries))
                return false;
            if (!SaveRecordUnlocked(record))
                return false;
            DeleteRawLogsUnlocked(record.Id);
            PruneUnlocked(maxFinished, retentionDays, now);
            return true;
        }
    }

    public List<GameLogEntry> ReadEntries(string id) =>
        IsValidSessionId(id) ? ReadJsonLines(EntriesPath(id)) : [];

    public bool HasEntries(string id)
    {
        if (!IsValidSessionId(id))
            return false;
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

    public bool HasRawLogs(string id)
    {
        if (!IsValidSessionId(id))
            return false;
        try
        {
            return File.Exists(StdOutPath(id)) || File.Exists(StdErrPath(id)) || File.Exists(LocalLogPath(id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>True when raw stdout or stderr output files still exist on disk for this session.</summary>
    public bool HasRawOutputLogs(string id)
    {
        if (!IsValidSessionId(id))
            return false;
        try
        {
            return File.Exists(StdOutPath(id)) || File.Exists(StdErrPath(id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Returns the latest modification time among raw stdout/stderr/local files, or null if none exist.</summary>
    public DateTimeOffset? LatestRawLogWriteUtc(string id)
    {
        if (!IsValidSessionId(id))
            return null;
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
        if (!IsValidSessionId(id))
            return;
        lock (_storeLock)
            DeleteRawLogsUnlocked(id);
    }

    private void DeleteRawLogsUnlocked(string id)
    {
        TryDelete(StdOutPath(id));
        TryDelete(StdErrPath(id));
        TryDelete(LocalLogPath(id));
    }

    public void DeleteSession(string id)
    {
        if (!IsValidSessionId(id))
            return;
        lock (_storeLock)
            DeleteSessionUnlocked(id);
    }

    private void DeleteSessionUnlocked(string id)
    {
        TryDelete(RecordPath(id));
        TryDelete(EntriesPath(id));
        DeleteRawLogsUnlocked(id);
    }

    /// <summary>Deletes all non-running sessions from disk.</summary>
    public void ClearFinished()
    {
        lock (_storeLock)
        {
            foreach (var record in LoadAllRecordsUnlocked())
            {
                if (!record.IsRunning)
                    DeleteSessionUnlocked(record.Id);
            }
        }
    }

    /// <summary>
    /// Enforces retention age and maximum finished session count, never deleting running sessions. Also removes
    /// orphaned log files that no longer have a manifest.
    /// </summary>
    public void Prune(int maxFinished, int retentionDays, DateTimeOffset now)
    {
        lock (_storeLock)
            PruneUnlocked(maxFinished, retentionDays, now);
    }

    private void PruneUnlocked(int maxFinished, int retentionDays, DateTimeOffset now)
    {
        if (!Directory.Exists(DirectoryPath))
            return;

        var clampedMax = Math.Clamp(maxFinished, LauncherSettings.MinSessionHistoryLimit, LauncherSettings.MaxSessionHistoryLimit);
        var clampedDays = Math.Clamp(retentionDays, LauncherSettings.MinSessionRetentionDays, LauncherSettings.MaxSessionRetentionDays);
        var cutoff = now - TimeSpan.FromDays(clampedDays);

        var records = LoadAllRecordsUnlocked();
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
                DeleteSessionUnlocked(record.Id);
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
                DeleteSessionUnlocked(ordered[i].Record.Id);
        }

        // Clean up orphaned log files whose session JSON is gone.
        IEnumerable<string> allFiles;
        try
        {
            allFiles = Directory.EnumerateFiles(DirectoryPath).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        foreach (var file in allFiles)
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
        lock (_storeLock)
        {
            try
            {
                var windowIds = state.OpenWindowSessionIds ?? [];
                if (windowIds.Count == 0 && string.IsNullOrWhiteSpace(state.ActivePageSessionId))
                {
                    TryDelete(UiStatePath);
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
    }

    public SessionUiState? LoadUiState()
    {
        lock (_storeLock)
        {
            try
            {
                if (!File.Exists(UiStatePath))
                    return null;
                var state = JsonSerializer.Deserialize(File.ReadAllText(UiStatePath, Utf8), FluoriteJsonContext.Default.SessionUiState);
                if (state is not null && state.OpenWindowSessionIds is null)
                    state.OpenWindowSessionIds = [];
                return state;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }
    }

    public void ClearUiState()
    {
        lock (_storeLock)
            TryDelete(UiStatePath);
    }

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

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidSessionId();
}

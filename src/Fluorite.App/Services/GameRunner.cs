using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using Fluorite.Auth.Accounts;
using Fluorite.Auth.Microsoft;
using Fluorite.Core.Diagnostics;
using Fluorite.Core.Instances;
using Fluorite.Core.Launch;
using Fluorite.Core.Logging;
using Fluorite.Core.Platform;
using Fluorite.Core.Sessions;
using Fluorite.Platform.Windows.Shell;
using Microsoft.UI.Dispatching;

namespace Fluorite.App.Services;

/// <summary>A launch in progress or a running game, observable by the UI.</summary>
public sealed partial class RunningGame : ProgressItem
{
    private readonly Lock _logLoadLock = new();
    private Func<IReadOnlyList<GameLogEntry>>? _logLoader;
    private bool _archiveLoaded = true;
    private bool _uiLogLoaded = true;

    internal RunningGame(GameInstance instance, int number, string? id = null)
    {
        Instance = instance;
        Number = number;
        Id = id ?? $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}";
    }

    public GameInstance Instance { get; }
    public string Name => Instance.Name;

    /// <summary>This session's own, in this run of the app (a toast about it opens it, not another copy's).</summary>
    public string Id { get; }

    /// <summary>
    /// Its number among the instance's sessions: #1, #2… Every session has one, and each is shown the same way (its
    /// own page, or window). The lowest number no session still listed (in Activity) has.
    /// </summary>
    public int Number { get; }

    /// <summary>"#2".</summary>
    public string NumberText => Loc.Format("Session_Number", Number);

    /// <summary>Who plays, once the account is known.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(Title))]
    public partial string? PlayerName { get; set; }

    /// <summary>"#2, Alex" ("#2" until the account is known): in menus, toasts and its window's title.</summary>
    public string Label => PlayerName is { } player ? Loc.Format("Session_Label", Number, player) : NumberText;

    /// <summary>"Survival — #2, Alex": its window's title.</summary>
    public string Title => Loc.Format("Session_Title", Name, Label);

    /// <summary>Who it plays as: a server (or LAN world) lets each account in once at a time.</summary>
    internal string? AccountId { get; set; }

    /// <summary>
    /// Another game ran in the same folder while this one did: the folder's <c>latest.log</c> and newest crash files
    /// may be that game's.
    /// </summary>
    internal bool SharedFolder { get; set; }
    public ObservableCollection<GameLogEntry> Log { get; } = [];
    internal LaunchedGame? Launched { get; set; }
    internal IGameProcess? Process { get; set; }
    internal CancellationTokenSource Cancellation { get; } = new();

    /// <summary>Launched with file-backed output and persisted so a restarted launcher can pick it back up.</summary>
    internal bool CanReattach { get; set; }

    /// <summary>Removed from the list by the user (Clear finished / Remove): pending persistence must not recreate it.</summary>
    internal volatile bool IsRemoved;

    /// <summary>Whether this session's play time and launch count were successfully recorded to instance stats.</summary>
    internal bool StatsRecorded { get; set; }

    /// <summary>Java @argfile path to clean up once the process exits (even after a reattach).</summary>
    internal string? ArgumentFile { get; set; }

    // Diagnostics & crash analysis metadata kept independently of Launched so restored sessions support them too.
    internal string? VersionId { get; set; }
    internal int? JavaMajor { get; set; }
    internal CpuArch JavaArch { get; set; }
    internal string? JavaDescription { get; set; }
    internal int? RequiredJavaMajor { get; set; }
    internal string? RedactedLaunchCommand { get; set; }
    internal bool HasPersistedLog { get; private set; }
    public bool HasAnyLog => Log.Count > 0 || HasPersistedLog;

    /// <summary>
    /// Every line of the session, kept off the UI thread for crash analysis and uploads (<see cref="Log"/> is trimmed
    /// for the view and fills in asynchronously).
    /// </summary>
    internal LogArchive Archive { get; } = new();

    /// <summary>What must never leave the PC in a shared log (the access token, the sign-in name).</summary>
    internal List<string> Secrets { get; } = [];

    /// <summary>Why it crashed, when the analyzer could tell (set before <see cref="GameRunner.GameEnded"/>).</summary>
    [ObservableProperty] public partial Core.Diagnostics.CrashAnalysis? Diagnosis { get; set; }

    /// <summary>The user pressed Stop: the forced exit isn't a crash.</summary>
    public bool StoppedByUser { get; internal set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    public partial bool IsPreparing { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CrashedOrFailed))]
    public partial int? ExitCode { get; set; }

    /// <summary>
    /// The launch itself failed (no account, a download, the loader…): the game never ran. Its <see cref="ExitCode"/> is
    /// -1 then, which Minecraft's own crash exit also is, so this tells the two apart. Set before the exit code.
    /// </summary>
    public bool LaunchFailed { get; internal set; }

    [ObservableProperty] public partial TimeSpan PlayTime { get; set; }

    /// <summary>When the JVM started (null while preparing).</summary>
    public DateTimeOffset? StartedAt { get; internal set; }

    /// <summary>When its JVM exited (null until then): the folder's logs written after are a later game's.</summary>
    public DateTimeOffset? EndedAt { get; internal set; }

    public bool IsActive => IsRunning || IsPreparing;
    public bool CrashedOrFailed => ExitCode is not null and not 0 && !StoppedByUser;

    public void Stop()
    {
        StoppedByUser = true;
        Cancellation.Cancel();
        (Process ?? Launched?.Process)?.Kill();
    }

    internal void SetLazyLog(Func<IReadOnlyList<GameLogEntry>> loader, bool hasEntries)
    {
        lock (_logLoadLock)
        {
            _logLoader = loader;
            HasPersistedLog = hasEntries;
            _archiveLoaded = !hasEntries;
            _uiLogLoaded = !hasEntries;
        }
    }

    /// <summary>Loads persisted log entries into <see cref="Archive"/> on demand (thread-safe).</summary>
    public void EnsureArchiveLoaded()
    {
        lock (_logLoadLock)
        {
            if (_archiveLoaded || _logLoader is null)
                return;
            Archive.AddRange(_logLoader());
            _archiveLoaded = true;
        }
    }

    /// <summary>Loads persisted log entries into <see cref="Log"/> for display on the UI thread.</summary>
    public void EnsureUiLogLoaded(int maxLines = 20_000)
    {
        EnsureArchiveLoaded();
        if (_uiLogLoaded)
            return;
        _uiLogLoaded = true;
        var entries = Archive.Snapshot();
        var start = Math.Max(0, entries.Count - maxLines);
        for (var i = start; i < entries.Count; i++)
            Log.Add(entries[i]);
    }
}

/// <summary>A session's log lines, capped (oldest dropped first), safe to add to from the output thread.</summary>
internal sealed class LogArchive
{
    private const int MaxEntries = 100_000;
    private readonly List<GameLogEntry> _entries = [];
    private readonly Lock _lock = new();

    public void Add(GameLogEntry entry)
    {
        lock (_lock)
        {
            _entries.Add(entry);
            if (_entries.Count > MaxEntries + 10_000)
                _entries.RemoveRange(0, _entries.Count - MaxEntries);
        }
    }

    public void AddRange(IEnumerable<GameLogEntry> entries)
    {
        foreach (var e in entries)
            Add(e);
    }

    public IReadOnlyList<GameLogEntry> Snapshot()
    {
        lock (_lock)
            return _entries.ToArray();
    }

    public string ToText()
    {
        lock (_lock)
            return GameLogFormatter.Format(_entries);
    }
}

/// <summary>Launches instances, streams their logs to the UI thread in batches and records play statistics.</summary>
public sealed class GameRunner(
    LaunchPipeline pipeline, AccountService accounts, AccountSignIn signIn, SettingsService settings, DeveloperService developer, InstanceRegistry registry,
    Fluorite.Modding.Loaders.LoaderService loaders, Fluorite.Modding.Content.ContentService content, HttpClient http,
    SessionStore sessions, IGameProcessLauncher processLauncher)
{
    private const int MaxLogLines = 20_000;
    private const int LogTrimChunk = 2_000;
    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    private bool _restored;

    /// <summary>Per instance: one launch prepares at a time, so a second copy never installs or extracts alongside the first.</summary>
    private readonly Dictionary<string, SemaphoreSlim> _preparing = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Running games per instance (play time) and per game folder (backups, crash files).</summary>
    private readonly Occupancy<RunningGame> _instanceUse = new(), _folderUse = new();

    public SessionStore Sessions => sessions;

    public ObservableCollection<RunningGame> Games { get; } = [];

    /// <summary>Raised on the UI thread as a launch begins (not when Play brings up a game already going).</summary>
    public event EventHandler<RunningGame>? Launching;

    /// <summary>Raised on the UI thread when the JVM has started.</summary>
    public event EventHandler<RunningGame>? GameStarted;

    /// <summary>Raised on the UI thread when a launch finished (exited, crashed, failed or was cancelled).</summary>
    public event EventHandler<RunningGame>? GameEnded;

    /// <summary>Raised on the UI thread after persisted sessions are restored at startup.</summary>
    public event EventHandler? SessionsRestored;

    /// <summary>Raised on the UI thread when any session starts, is restored, or becomes active/inactive.</summary>
    public event EventHandler? ActiveChanged;

    /// <summary>Raised on the UI thread whenever any game's status/progress changes.</summary>
    public event EventHandler? ActivityChanged;

    public int ActiveCount => Games.Count(g => g.IsActive);

    /// <summary>True when restarting Fluorite would interrupt a launch in progress or lose tracking of a running game.</summary>
    public bool HasUnreattachableActiveGames => Games.Any(g =>
        g.IsPreparing || (g.IsRunning && !(g.CanReattach && settings.Current.RememberSessions && settings.Current.ReattachRunningGames)));

    /// <summary>A launch in progress or a running game of the instance (the first, when copies run side by side).</summary>
    public RunningGame? Find(GameInstance instance) =>
        Games.FirstOrDefault(g => SameInstance(g.Instance, instance) && g.IsActive);

    public RunningGame? Latest(GameInstance instance) =>
        Games.LastOrDefault(g => SameInstance(g.Instance, instance));

    /// <summary>Every launch in progress and running game of the instance, in the order they were started.</summary>
    public IReadOnlyList<RunningGame> Active(GameInstance instance) =>
        Games.Where(g => SameInstance(g.Instance, instance) && g.IsActive).ToList();

    /// <summary>Every session of the instance still listed (in Activity), in the order they were started.</summary>
    public IReadOnlyList<RunningGame> SessionsOf(GameInstance instance) =>
        Games.Where(g => SameInstance(g.Instance, instance)).ToList();

    /// <summary>
    /// Plays the instance, or, when it's already launching or running, brings up that game: Play, shortcuts, the tray
    /// and Quick Play never start a second copy by a repeated click. <see cref="LaunchAnother"/> does, when asked to.
    /// </summary>
    /// <param name="accountId">Play as this account this once ("Launch as"); null uses the instance's default or the selected one.</param>
    public RunningGame Launch(GameInstance instance, QuickPlay? quickPlay = null, string? accountId = null) =>
        Find(instance) ?? Start(instance, quickPlay, accountId);

    /// <summary>
    /// Another copy of the instance, alongside the one(s) running: same folder (worlds, settings, mods), its own
    /// process, log and account. It prepares once the copy launching before it has started.
    /// </summary>
    public RunningGame LaunchAnother(GameInstance instance, string? accountId = null) => Start(instance, null, accountId);

    private void Track(RunningGame game) => game.PropertyChanged += (_, e) =>
    {
        ActivityChanged?.Invoke(this, EventArgs.Empty);
        if (e.PropertyName is nameof(RunningGame.IsActive) or null or "")
            ActiveChanged?.Invoke(this, EventArgs.Empty);
    };

    private RunningGame Start(GameInstance instance, QuickPlay? quickPlay, string? accountId)
    {
        var number = NextNumber(instance);
        var game = new RunningGame(instance, number) { Status = Loc.Get("Launch_Preparing") };
        Track(game);
        Games.Add(game);
        ActivityChanged?.Invoke(this, EventArgs.Empty);
        ActiveChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            Launching?.Invoke(this, game);
        }
        finally
        {
            // Even when showing it failed: a launch that never ran would stay "Preparing", and Play would bring it up for good.
            _ = RunAsync(game, quickPlay, accountId);
        }
        return game;
    }

    /// <summary>Sessions on screen (a page, a window), by how many show each: their numbers aren't given out again yet.</summary>
    private readonly Dictionary<RunningGame, int> _shown = [];

    /// <summary>A page or window shows the session; <see cref="Hidden"/> once it doesn't.</summary>
    public void Shown(RunningGame game) => _shown[game] = _shown.GetValueOrDefault(game) + 1;

    public void Hidden(RunningGame game)
    {
        if (_shown.TryGetValue(game, out var count) && count > 1)
            _shown[game] = count - 1;
        else
            _shown.Remove(game);
    }

    public void ClearFinished()
    {
        foreach (var g in Games.Where(g => !g.IsActive).ToList())
        {
            g.IsRemoved = true;
            Games.Remove(g);
            sessions.DeleteSession(g.Id);
        }
        sessions.ClearFinished();
        ActivityChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Takes one finished session off the list (Clear finished, for just it); a running one stays.</summary>
    public void Remove(RunningGame game)
    {
        if (!game.IsActive)
        {
            game.IsRemoved = true;
            if (Games.Remove(game))
            {
                sessions.DeleteSession(game.Id);
                ActivityChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>
    /// Cleans up UI state and all persisted session manifests and raw logs when the user disables session remembering.
    /// Live output files were opened with <c>FileShare.Delete</c>, so deleting them marks them delete-pending on Windows
    /// and prevents further disk access without disturbing the running JVM.
    /// </summary>
    public void CleanupOnOptOut()
    {
        foreach (var g in Games)
            g.CanReattach = false;
        sessions.ClearUiState();
        _ = Task.Run(() =>
        {
            foreach (var record in sessions.LoadAllRecords())
            {
                if (!record.IsRunning || !IsRecordAlive(record))
                    CleanupArgFile(record.ArgumentFile);
                sessions.DeleteSession(record.Id);
            }
        });
    }

    private bool IsRecordAlive(SessionRecord record) =>
        record.ProcessId is { } pid
        && record.ProcessCreationTimeTicks is { } creationTicks
        && processLauncher.IsProcessRunning(pid, creationTicks);

    /// <summary>
    /// Restores persisted running games (reattaching to live JVM processes) and finished session history according to
    /// the user's session settings. Safe to call once at startup on the UI thread; storage errors never escape.
    /// </summary>
    public async Task RestoreAsync()
    {
        if (_restored)
            return;
        _restored = true;

        try
        {
            var s = settings.Current;
            if (!s.RememberSessions)
            {
                CleanupOnOptOut();
                return;
            }

            await Task.Run(() => sessions.Prune(s.SessionHistoryLimit, s.SessionRetentionDays, DateTimeOffset.UtcNow));

            var records = await Task.Run(sessions.LoadAllRecords);
            if (records.Count == 0)
                return;

            IReadOnlyList<GameInstance> instances;
            try
            {
                instances = await registry.GetInstancesAsync();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            IReadOnlyList<Account> accountList = [];
            try
            {
                accountList = await accounts.GetAccountsAsync();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
            }

            var byDir = new Dictionary<string, GameInstance>(StringComparer.OrdinalIgnoreCase);
            var byId = new Dictionary<string, GameInstance>(StringComparer.OrdinalIgnoreCase);
            foreach (var inst in instances)
            {
                byDir[FolderKey(inst.Directory)] = inst;
                byId[inst.Id] = inst;
            }

            var anyRestored = false;
            var endedWhileClosed = new List<(GameInstance Instance, SessionRecord Record, DateTimeOffset StartedAt, DateTimeOffset EndedAt)>();

            foreach (var record in records)
            {
                if (!byDir.TryGetValue(FolderKey(record.InstanceDirectory), out var instance)
                    && !byId.TryGetValue(record.InstanceId, out instance))
                {
                    // Instance is gone: delete the unmatched manifest and raw logs so it never lingers on disk.
                    if (!record.IsRunning || !IsRecordAlive(record))
                        CleanupArgFile(record.ArgumentFile);
                    sessions.DeleteSession(record.Id);
                    continue;
                }

                if (record.IsRunning)
                {
                    if (!s.ReattachRunningGames)
                    {
                        // Reattach is turned off: do NOT finalize or delete logs while the process is still alive.
                        if (IsRecordAlive(record))
                            continue;
                    }
                    else if (record.ProcessId is { } pid && record.ProcessCreationTimeTicks is { } creationTicks
                             && processLauncher.TryAttach(pid, creationTicks, sessions.StdOutPath(record.Id), sessions.StdErrPath(record.Id)) is { } attached)
                    {
                        var game = CreateRestoredGame(instance, record, isRunning: true);
                        game.Process = attached;
                        game.CanReattach = true;
                        game.Status = Loc.Get("Launch_Running");
                        AddAccountSecrets(game, accountList);
                        var localEntries = await Task.Run(() => sessions.ReadLocalEntries(record.Id));
                        if (localEntries.Count > 0)
                        {
                            game.Archive.AddRange(localEntries);
                            foreach (var e in localEntries)
                                game.Log.Add(e);
                        }
                        Track(game);
                        Games.Add(game);
                        Count(game, record.StartedAt ?? DateTimeOffset.UtcNow);
                        anyRestored = true;
                        _ = FollowReattachedAsync(game, attached);
                        continue;
                    }

                    // The process exited while Fluorite was closed.
                    CleanupArgFile(record.ArgumentFile);
                    var (startedAt, endedAt) = EstimateClosedSessionWindow(instance, record);
                    endedWhileClosed.Add((instance, record, startedAt, endedAt));
                }
                else if (s.RememberFinishedSessions)
                {
                    var game = CreateRestoredGame(instance, record, isRunning: false);
                    AddAccountSecrets(game, accountList);
                    var sessionId = record.Id;
                    game.SetLazyLog(() => sessions.ReadEntries(sessionId), sessions.HasEntries(sessionId));
                    Track(game);
                    Games.Add(game);
                    anyRestored = true;
                }
            }

            if (endedWhileClosed.Count > 0)
            {
                await RecordEndedWhileClosedStatsAsync(endedWhileClosed);
                foreach (var (instance, record, startedAt, endedAt) in endedWhileClosed)
                {
                    var finalized = await FinalizeEndedWhileClosedAsync(instance, record, startedAt, endedAt, accountList, s.RememberFinishedSessions);
                    if (finalized is not null)
                    {
                        Track(finalized);
                        Games.Add(finalized);
                        anyRestored = true;
                    }
                }
            }

            if (anyRestored)
            {
                ActivityChanged?.Invoke(this, EventArgs.Empty);
                ActiveChanged?.Invoke(this, EventArgs.Empty);
                SessionsRestored?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Session restoration is best-effort and must never block or crash app startup.
        }
    }

    private (DateTimeOffset StartedAt, DateTimeOffset EndedAt) EstimateClosedSessionWindow(GameInstance instance, SessionRecord record)
    {
        var now = DateTimeOffset.UtcNow;
        var startedAt = record.StartedAt ?? now;
        var candidate = sessions.LatestRawLogWriteUtc(record.Id) ?? startedAt;
        // When no other game shared the folder, Minecraft's own latest.log write time captures clean shutdowns too.
        if (!record.SharedFolder)
        {
            try
            {
                var latestLog = Path.Combine(instance.GameDirectory, "logs", "latest.log");
                if (File.Exists(latestLog))
                {
                    var latestWrite = new DateTimeOffset(File.GetLastWriteTimeUtc(latestLog), TimeSpan.Zero);
                    if (latestWrite > candidate && latestWrite <= now)
                        candidate = latestWrite;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        var endedAt = candidate < startedAt ? startedAt : candidate > now ? now : candidate;
        return (startedAt, endedAt);
    }

    /// <summary>
    /// Records play time and launch count once per instance for sessions that ended while Fluorite was closed, using the
    /// union of overlapping session intervals so side-by-side copies are never double-counted.
    /// </summary>
    private async Task RecordEndedWhileClosedStatsAsync(List<(GameInstance Instance, SessionRecord Record, DateTimeOffset StartedAt, DateTimeOffset EndedAt)> ended)
    {
        foreach (var group in ended.Where(e => !e.Record.StatsRecorded).GroupBy(e => FolderKey(e.Instance.Directory), StringComparer.OrdinalIgnoreCase))
        {
            var items = group.ToList();
            var instance = items[0].Instance;
            var unionPlayed = Occupancy.UnionDuration(items.Select(i => (i.StartedAt, i.EndedAt)));
            var lastSession = items.MaxBy(i => i.EndedAt);
            var lastDuration = lastSession.EndedAt - lastSession.StartedAt;
            if (unionPlayed <= TimeSpan.Zero)
                continue;

            var recorded = await RecordStatsAsync(instance, lastDuration, unionPlayed, launchIncrement: items.Count);
            if (recorded)
            {
                var maxEnded = items.Max(i => i.EndedAt);
                var minStarted = items.Min(i => i.StartedAt);
                // Advance occupancy for any sibling session still running in the same instance/folder so the overlap isn't counted twice.
                _instanceUse.AdvanceCountedTo(instance.Directory, maxEnded, minStarted);
                _folderUse.AdvanceCountedTo(FolderKey(instance.GameDirectory), maxEnded, minStarted);
                foreach (var item in items)
                {
                    item.Record.StatsRecorded = true;
                    // Save immediately so a crash during log rebuild cannot double-count these stats on next start.
                    await Task.Run(() => sessions.SaveRecord(item.Record));
                }
            }
        }
    }

    private RunningGame CreateRestoredGame(GameInstance instance, SessionRecord record, bool isRunning)
    {
        var number = record.Number > 0 ? record.Number : NextNumber(instance);
        var game = new RunningGame(instance, number, record.Id)
        {
            PlayerName = record.PlayerName,
            AccountId = record.AccountId,
            SharedFolder = record.SharedFolder,
            StartedAt = record.StartedAt,
            EndedAt = record.EndedAt,
            IsPreparing = false,
            IsRunning = isRunning,
            StoppedByUser = record.StoppedByUser,
            LaunchFailed = record.LaunchFailed,
            ExitCode = record.ExitCode,
            PlayTime = record.PlayTime,
            Diagnosis = record.Diagnosis,
            StatsRecorded = record.StatsRecorded,
            ArgumentFile = record.ArgumentFile,
            VersionId = record.VersionId,
            JavaMajor = record.JavaMajor,
            JavaArch = record.JavaArch,
            JavaDescription = record.JavaDescription,
            RequiredJavaMajor = record.RequiredJavaMajor,
            RedactedLaunchCommand = record.RedactedLaunchCommand,
        };
        game.Status = isRunning ? Loc.Get("Launch_Running") : record.StatusText ?? DefaultFinishedStatus(record);
        return game;
    }

    private int NextNumber(GameInstance instance)
    {
        var taken = SessionsOf(instance).Concat(_shown.Keys.Where(g => SameInstance(g.Instance, instance)))
            .Select(g => g.Number).ToHashSet();
        var number = 1;
        while (taken.Contains(number))
            number++;
        return number;
    }

    private static void AddAccountSecrets(RunningGame game, IReadOnlyList<Account> accountList)
    {
        if (game.AccountId is { } id && accountList.FirstOrDefault(a => a.Id == id)?.LoginName is { } login)
            game.Secrets.Add(login);
    }

    private static string DefaultFinishedStatus(SessionRecord record) => record.State switch
    {
        SessionState.Stopped => Loc.Get("Launch_Stopped"),
        SessionState.Exited => Loc.Get("Launch_Exited"),
        SessionState.Crashed => record.ExitCode is { } code ? Loc.Format("Launch_Crashed", code) : Loc.Get("Session_StateCrashed"),
        SessionState.Failed => Loc.Get("Session_StateFailed"),
        _ => Loc.Get("Launch_Cancelled"),
    };

    private async Task<RunningGame?> FinalizeEndedWhileClosedAsync(
        GameInstance instance, SessionRecord record, DateTimeOffset startedAt, DateTimeOffset endedAt,
        IReadOnlyList<Account> accountList, bool keepFinished)
    {
        var playTime = endedAt - startedAt;

        if (!keepFinished)
        {
            sessions.DeleteSession(record.Id);
            return null;
        }

        var secrets = new List<string>();
        if (record.AccountId is { } aid && accountList.FirstOrDefault(a => a.Id == aid)?.LoginName is { } login)
            secrets.Add(login);

        var s = settings.Current;
        var (committed, diagnosis) = await Task.Run(() =>
        {
            // If finalization was interrupted after saving entries and deleting raw stdout/stderr, preserve the saved entries.
            List<GameLogEntry>? entriesToSave = null;
            List<GameLogEntry> logEntries;
            if (!sessions.HasRawOutputLogs(record.Id) && sessions.HasEntries(record.Id))
            {
                logEntries = sessions.ReadEntries(record.Id);
            }
            else
            {
                var rebuilt = RebuildRawLog(record.Id);
                logEntries = RedactEntries(rebuilt, secrets);
                entriesToSave = logEntries;
            }

            var text = GameLogFormatter.Format(logEntries);
            CrashAnalysis? diag = null;
            try
            {
                var candidate = CrashAnalyzer.Analyze(new CrashContext
                {
                    Log = text,
                    ExitCode = null,
                    GameDirectory = instance.GameDirectory,
                    Since = startedAt,
                    ProcessId = record.ProcessId,
                    SharedDirectory = record.SharedFolder,
                    JavaMajor = record.JavaMajor,
                    JavaArch = record.JavaArch,
                    RequiredJavaMajor = record.RequiredJavaMajor,
                });
                // Without a live exit code, only treat as a crash when Minecraft or Java wrote a crash report for this session.
                if (candidate.CrashReportFile is not null || candidate.JvmCrashFile is not null)
                    diag = candidate;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
            }

            record.State = diag is not null ? SessionState.Crashed : SessionState.Exited;
            record.EndedAt = endedAt;
            record.PlayTime = playTime;
            record.ExitCode = diag is not null ? -1 : 0;
            record.Diagnosis = diag;
            record.ProcessId = null;
            record.ProcessCreationTimeTicks = null;
            record.ArgumentFile = null;
            record.StatusText = diag is not null ? Loc.Get("Session_StateCrashed") : Loc.Get("Launch_Exited");

            var saved = sessions.CommitFinished(record, entriesToSave, s.SessionHistoryLimit, s.SessionRetentionDays, DateTimeOffset.UtcNow);
            return (saved, diag);
        });

        var game = CreateRestoredGame(instance, record, isRunning: false);
        AddAccountSecrets(game, accountList);
        var sessionId = record.Id;
        game.SetLazyLog(() => sessions.ReadEntries(sessionId), committed && sessions.HasEntries(sessionId));
        return game;
    }

    private List<GameLogEntry> RebuildRawLog(string id)
    {
        var entries = sessions.ReadLocalEntries(id);
        var fallbackTime = sessions.LatestRawLogWriteUtc(id)?.ToLocalTime() ?? DateTimeOffset.Now;
        ParseFileInto(sessions.StdOutPath(id), isError: false, fallbackTime, entries);
        ParseFileInto(sessions.StdErrPath(id), isError: true, fallbackTime, entries);
        // Stable-sort by parsed event timestamp so interleaved log4j stdout, stderr, and local lines align chronologically.
        return entries.OrderBy(e => e.Timestamp).ToList();
    }

    private static void ParseFileInto(string path, bool isError, DateTimeOffset fallbackTime, List<GameLogEntry> destination)
    {
        var lines = FileLogTailer.ReadAllLines(path);
        if (lines.Count == 0)
            return;
        var parser = new GameLogParser();
        foreach (var line in lines)
            destination.AddRange(parser.Feed(line, isError, fallbackTime));
        destination.AddRange(parser.Flush(fallbackTime));
    }

    private async Task FollowReattachedAsync(RunningGame game, IGameProcess attached)
    {
        var counted = true;
        var sessionStart = game.StartedAt ?? DateTimeOffset.UtcNow;
        try
        {
            await PumpAsync(game, attached);
            var exitCode = await attached.Exited;
            CleanupArgFile(game.ArgumentFile);
            game.ArgumentFile = null;
            attached.Dispose();

            var endedAt = DateTimeOffset.UtcNow;
            game.EndedAt = endedAt;
            var (played, backUpSince) = Uncount(game, endedAt);
            counted = false;

            var elapsed = endedAt - sessionStart;
            game.PlayTime = elapsed > TimeSpan.Zero ? elapsed : TimeSpan.Zero;
            if (exitCode != 0 && !game.StoppedByUser)
            {
                game.Status = Loc.Get("Launch_Analyzing");
                game.Diagnosis = await AnalyzeAsync(game, attached.Id, exitCode, sessionStart);
            }
            game.IsRunning = false;
            game.ExitCode = exitCode;
            game.Status = game.StoppedByUser ? Loc.Get("Launch_Stopped")
                : exitCode == 0 ? Loc.Get("Launch_Exited")
                : Loc.Format("Launch_Crashed", exitCode);
            game.StatsRecorded = await RecordStatsAsync(game.Instance, game.PlayTime, played);
            // Checkpoint StatsRecorded before log redaction so a crash mid-finalization cannot double-count stats on next start.
            if (game.CanReattach && game.StatsRecorded && !game.IsRemoved)
                await Task.Run(() => sessions.SaveRecord(ToRecord(game, SessionState.Running)));
            await PersistFinishedAsync(game);
            if (settings.Current.AutoBackupWorlds)
            {
                if (backUpSince is { } since)
                    _ = BackUpPlayedWorldsAsync(game, since);
                else
                    AppendLocal(game, GameLogLevel.Info, Loc.Get("Worlds_BackupAfterOthers"));
            }
        }
        catch (Exception ex)
        {
            AppendLocal(game, GameLogLevel.Error, ex.Message);
        }
        finally
        {
            if (counted)
                Uncount(game, DateTimeOffset.UtcNow);
            game.IsRunning = false;
            GameEnded?.Invoke(this, game);
        }
    }

    private void CleanupArgFile(string? path)
    {
        if (developer.KeepArgFile)
            return;
        if (ClasspathStrategy.IsOwnedArgFile(path, AllowedArgFileRoots()))
            ClasspathStrategy.DeleteArgFile(path!);
    }

    private IEnumerable<string> AllowedArgFileRoots()
    {
        yield return AppPaths.DataRoot;
        foreach (var root in settings.Current.ExternalRoots)
        {
            if (!string.IsNullOrWhiteSpace(root.Path))
                yield return root.Path;
        }
    }

    /// <summary>Combined progress for the taskbar button.</summary>
    public (TaskbarProgressState State, double Value) AggregateProgress()
    {
        var preparing = Games.Where(g => g.IsPreparing).ToList();
        if (preparing.Count == 0)
            return (TaskbarProgressState.None, 0);
        if (preparing.Any(g => g.IsIndeterminate))
            return (TaskbarProgressState.Indeterminate, 0);
        return (TaskbarProgressState.Normal, preparing.Average(g => g.Progress) / 100.0);
    }

    private async Task<Account> ResolveAccountAsync(GameInstance instance, string? chosenId, CancellationToken ct)
    {
        if (chosenId is not null && (await accounts.GetAccountsAsync(ct)).FirstOrDefault(a => a.Id == chosenId) is { } chosen)
            return chosen;
        if (instance.Manifest.Settings.DefaultAccountId is { } id
            && (await accounts.GetAccountsAsync(ct)).FirstOrDefault(a => a.Id == id) is { } preferred)
            return preferred;
        return await accounts.GetSelectedAsync(ct) ?? throw new InvalidOperationException(Loc.Get("Launch_NoAccount"));
    }

    private async Task RunAsync(RunningGame game, QuickPlay? quickPlay, string? accountId)
    {
        var ct = game.Cancellation.Token;
        var started = new Stopwatch();
        var gate = PreparingGate(game.Instance);
        var preparing = false; // Holds the gate.
        var counted = false; // Among the games running in its instance and folder.
        try
        {
            // Before waiting for another session: its card, page and window name who it's for.
            var account = await ResolveAccountAsync(game.Instance, accountId, ct);
            game.PlayerName = account.PlayerName;
            game.AccountId = account.Id;
            if (!gate.Wait(0))
            {
                // Another copy is launching: its loader install, mod check and natives come first.
                game.Status = Loc.Get("Launch_WaitingForOther");
                await gate.WaitAsync(ct);
                game.Status = Loc.Get("Launch_Preparing");
            }
            preparing = true;
            foreach (var w in game.Instance.Warnings)
                AppendLocal(game, GameLogLevel.Warn, w);
            NoteOtherGames(game);
            if (settings.Current.CheckModsBeforeLaunch && !await CheckModsAsync(game, ct))
            {
                game.Status = Loc.Get("Launch_Cancelled");
                return;
            }
            var session = await GetSessionAsync(game, account, ct);
            game.Secrets.Add(session.AccessToken);
            if (account.LoginName is { } login)
                game.Secrets.Add(login);
            var persistRunning = settings.Current.RememberSessions && settings.Current.ReattachRunningGames;
            var options = BuildOptions(game.Instance, session, quickPlay,
                stdOutPath: persistRunning ? sessions.StdOutPath(game.Id) : null,
                stdErrPath: persistRunning ? sessions.StdErrPath(game.Id) : null,
                out var autoMemory);
            if (autoMemory is { } auto)
                AppendLocal(game, GameLogLevel.Info, Loc.Format("Launch_AutoMemory", options.MaxMemoryMb ?? 0, auto.Mods, auto.SystemGb));

            // Install the mod loader profile on first launch (or after the user changed it).
            var versionId = await EnsureLoaderAsync(game, ct);

            var progress = new Progress<LaunchProgress>(p => OnProgress(game, p));
            // Instances of an official/HMCL .minecraft launch from that folder's versions, libraries and assets.
            var launched = await Task.Run(() => pipeline.ForStore(game.Instance.Store, http).LaunchAsync(versionId, options, progress, ct), ct);
            game.Launched = launched;
            game.Process = launched.Process;
            game.ArgumentFile = launched.Prepared.ArgumentFile;
            game.VersionId = launched.Prepared.Version.Id;
            game.JavaMajor = launched.Prepared.Java.Major;
            game.JavaArch = launched.Prepared.Java.Arch;
            game.JavaDescription = launched.Prepared.Java.ToString();
            game.RequiredJavaMajor = launched.Prepared.Version.JavaVersion?.MajorVersion;
            game.RedactedLaunchCommand = launched.Prepared.Command.ToDisplayString(game.Secrets);
            // Its files are in place and its Java has them open: a copy waiting may prepare now.
            gate.Release();
            preparing = false;
            if (developer.LogLaunchCommand)
            {
                AppendLocal(game, GameLogLevel.Info, $"[DEV] Java: {launched.Prepared.Java}");
                AppendLocal(game, GameLogLevel.Info, $"[DEV] Version: {launched.Prepared.Version.Id} | WorkingDir: {launched.Prepared.Command.WorkingDirectory}");
                if (launched.Prepared.ArgumentFile is { } argFilePath)
                    AppendLocal(game, GameLogLevel.Info, $"[DEV] @argfile: {argFilePath}{(developer.KeepArgFile ? " (kept on exit)" : "")}");
                AppendLocal(game, GameLogLevel.Info, $"[DEV] Command: {game.RedactedLaunchCommand}");
            }
            foreach (var w in launched.Prepared.Warnings)
                AppendLocal(game, GameLogLevel.Warn, w);

            // Before the changes that announce the start: a page already open reads it then ("started 14:02").
            var sessionStart = DateTimeOffset.UtcNow;
            game.StartedAt = sessionStart;
            game.ClearDownload();
            // Set IsRunning before clearing IsPreparing so IsActive never momentarily drops to false during the transition.
            game.IsRunning = true;
            game.IsPreparing = false;
            game.Status = Loc.Get("Launch_Running");
            started.Start();
            Count(game, sessionStart);
            counted = true;
            // Persist before raising GameStarted so "Close launcher on game start" has the session on disk before exiting.
            // Only mark CanReattach when the manifest actually wrote successfully.
            if (persistRunning && launched.Process.CreationTimeUtcTicks is not null)
                game.CanReattach = PersistRunning(game);
            GameStarted?.Invoke(this, game);

            await PumpAsync(game, launched.Process);
            var exitCode = await launched.Process.Exited;
            started.Stop();
            // Its process and job handles closed now, not whenever the GC finalizes them: the session stays listed.
            launched.Process.Dispose();
            game.EndedAt = DateTimeOffset.UtcNow;
            var (played, backUpSince) = Uncount(game, DateTimeOffset.UtcNow);
            counted = false;

            game.PlayTime = started.Elapsed;
            if (exitCode != 0 && !game.StoppedByUser)
            {
                // Before the exit is announced, so the page and the toast can say why.
                game.Status = Loc.Get("Launch_Analyzing");
                game.Diagnosis = await AnalyzeAsync(game, launched.Process.Id, exitCode, sessionStart);
            }
            game.IsRunning = false;
            game.ExitCode = exitCode;
            game.Status = game.StoppedByUser ? Loc.Get("Launch_Stopped")
                : exitCode == 0 ? Loc.Get("Launch_Exited")
                : Loc.Format("Launch_Crashed", exitCode);
            game.StatsRecorded = await RecordStatsAsync(game.Instance, started.Elapsed, played);
            if (game.CanReattach && game.StatsRecorded && !game.IsRemoved)
                await Task.Run(() => sessions.SaveRecord(ToRecord(game, SessionState.Running)));
            await PersistFinishedAsync(game);
            if (settings.Current.AutoBackupWorlds)
            {
                // In the background: the window, toast and tray react to the exit without waiting for big worlds to
                // zip. Not while another game in the folder may be writing them: the last one out backs up for all.
                if (backUpSince is { } since)
                    _ = BackUpPlayedWorldsAsync(game, since);
                else
                    AppendLocal(game, GameLogLevel.Info, Loc.Get("Worlds_BackupAfterOthers"));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or AuthException { Failure: AuthFailure.Cancelled })
        {
            // Stopped, or a sign-in Windows asked for was cancelled: not a failure.
            game.EndedAt = DateTimeOffset.UtcNow;
            game.Status = Loc.Get("Launch_Cancelled");
            await PersistFinishedAsync(game);
        }
        catch (Exception ex)
        {
            var message = ex is AuthException auth ? ViewModels.AccountsViewModel.DescribeFailure(auth) : ex.Message;
            game.EndedAt = DateTimeOffset.UtcNow;
            game.Status = Loc.Format("Launch_Failed", message);
            game.LaunchFailed = true;
            game.ExitCode = -1;
            AppendLocal(game, GameLogLevel.Error, ex.ToString());
            await PersistFinishedAsync(game);
        }
        finally
        {
            if (preparing)
                gate.Release();
            if (counted)
                Uncount(game, DateTimeOffset.UtcNow); // Or later games here would wait on it for good.
            game.ClearDownload();
            game.IsPreparing = false;
            game.IsRunning = false;
            GameEnded?.Invoke(this, game);
        }
    }

    private SemaphoreSlim PreparingGate(GameInstance instance)
    {
        if (!_preparing.TryGetValue(instance.Directory, out var gate))
            _preparing[instance.Directory] = gate = new SemaphoreSlim(1, 1);
        return gate;
    }

    /// <summary>Where two games conflict: one folder, however it's written.</summary>
    private static string FolderKey(string path)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    private static bool SameInstance(GameInstance a, GameInstance b) =>
        string.Equals(a.Directory, b.Directory, StringComparison.OrdinalIgnoreCase)
        || string.Equals(FolderKey(a.Directory), FolderKey(b.Directory), StringComparison.OrdinalIgnoreCase);

    private static bool SameFolder(RunningGame a, RunningGame b) =>
        string.Equals(FolderKey(a.Instance.GameDirectory), FolderKey(b.Instance.GameDirectory), StringComparison.OrdinalIgnoreCase);

    /// <summary>Its Java has started: it's among the games running in its instance and folder.</summary>
    private void Count(RunningGame game, DateTimeOffset now)
    {
        _instanceUse.Enter(game.Instance.Directory, game, now);
        var others = _folderUse.Enter(FolderKey(game.Instance.GameDirectory), game, now);
        if (others.Count > 0)
        {
            game.SharedFolder = true;
            foreach (var other in others)
            {
                other.SharedFolder = true;
                if (other.CanReattach)
                    other.CanReattach = PersistRunning(other);
            }
        }
    }

    /// <returns>The play time to add for the instance, and, when it was the last game in its folder, since when to back up worlds.</returns>
    private (TimeSpan Played, DateTimeOffset? BackUpSince) Uncount(RunningGame game, DateTimeOffset now)
    {
        var (played, _) = _instanceUse.Leave(game.Instance.Directory, game, now);
        var (_, firstStart) = _folderUse.Leave(FolderKey(game.Instance.GameDirectory), game, now);
        return (played, firstStart);
    }

    /// <summary>What the log should say when other games are going: sharing the folder, or playing as the same account.</summary>
    private void NoteOtherGames(RunningGame game)
    {
        var others = Games.Where(g => g != game && g.IsActive).ToList();
        if (others.Any(o => SameFolder(o, game)))
            AppendLocal(game, GameLogLevel.Info, Loc.Get("Launch_SharedFolder"));
        if (others.Any(o => o.AccountId == game.AccountId))
            AppendLocal(game, GameLogLevel.Warn, Loc.Format("Launch_SameAccount", game.PlayerName ?? ""));
    }

    /// <summary>
    /// The launch session. When the account's sign-in stopped working (a skin site's token, or a Microsoft sign-in that
    /// Windows or Microsoft no longer renews), it's signed in again, in place, and the launch goes on; cancelling that
    /// cancels the launch.
    /// </summary>
    private async Task<GameSession> GetSessionAsync(RunningGame game, Account account, CancellationToken ct)
    {
        try
        {
            return await accounts.GetSessionAsync(account, ct);
        }
        catch (AuthException ex) when (ex.Failure == AuthFailure.SignInAgain && account.Kind != AccountKind.Offline)
        {
            AppendLocal(game, GameLogLevel.Warn, ex.Message); // Why, for the log.
            game.Status = Loc.Get("Auth_SignInAgain");
            if (await signIn.SignInAgainAsync(account, forLaunch: true, ct) != SignInAgainResult.SignedIn)
                throw new OperationCanceledException();
            game.Status = Loc.Get("Launch_Preparing");
            return await accounts.GetSessionAsync(account, ct);
        }
    }

    /// <summary>
    /// Pre-launch mod checks: everything goes to the log; errors (missing dependencies, wrong loader…) that weren't
    /// dismissed ask the user whether to fix them (when Fix mod problems is on in Settings), or launch anyway. After a
    /// fix the mods are checked again (and asked about again, without the fix, while errors are left). Returns false to
    /// cancel.
    /// </summary>
    private async Task<bool> CheckModsAsync(RunningGame game, CancellationToken ct)
    {
        // Not while another game in the folder runs: fixing replaces mods that game has open.
        var offerFix = settings.Current.FixModProblems && !Games.Any(g => g != game && g.IsRunning && SameFolder(g, game));
        for (var pass = 0; ; pass++)
        {
            game.Status = Loc.Get("Launch_CheckingMods");
            var (choice, asked) = await CheckModsOnceAsync(game, offerFix, log: pass == 0, ct);
            switch (choice)
            {
                case ContentInstallService.LaunchChoice.Launch:
                    return true;
                case ContentInstallService.LaunchChoice.Fix:
                    game.Status = Loc.Get("Launch_FixingMods");
                    var outcome = await App.Get<ModFixService>().FixAsync(game.Instance, asked, forLaunch: true);
                    ct.ThrowIfCancellationRequested(); // Stopped meanwhile.
                    if (outcome is not null)
                    {
                        // Fixed (or nothing could be): checked again, without offering the same fix twice. Cancelled:
                        // asked again as it was.
                        offerFix = false;
                        if (outcome.Changed)
                            AppendLocal(game, GameLogLevel.Info, outcome.Summary);
                    }
                    break;
                default:
                    return false;
            }
        }
    }

    /// <summary>One check, and what the user chose; with the keys of the problems asked about (what Fix fixes).</summary>
    /// <param name="log">Write the problems found to the game's log (once: a check after a fix would repeat them).</param>
    private async Task<(ContentInstallService.LaunchChoice Choice, IReadOnlyList<string> Asked)> CheckModsOnceAsync(RunningGame game, bool offerFix, bool log, CancellationToken ct)
    {
        const ContentInstallService.LaunchChoice Launch = ContentInstallService.LaunchChoice.Launch;
        var instance = game.Instance;
        var manager = content.For(instance);
        IReadOnlyList<Fluorite.Modding.Content.ContentFile> mods;
        IReadOnlyList<Fluorite.Modding.Content.ModIssue> issues;
        IReadOnlySet<string> dismissed;
        try
        {
            mods = await Task.Run(() => manager.ScanAsync(new Fluorite.Modding.Content.ContentLocation(Fluorite.Modding.Content.ContentKind.Mod), ct), ct);
            issues = Fluorite.Modding.Content.ModChecker.Check(mods, instance.Manifest);
            dismissed = await manager.GetDismissedIssuesAsync(instance.Id, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (Launch, []); // A check that can't run never blocks playing.
        }
        try
        {
            // Fixed since: forgotten, so if they come back they're asked about.
            if (Fluorite.Modding.Content.ModChecker.ResolvedDismissals(dismissed, issues, mods) is { Count: > 0 } resolved)
            {
                await manager.SetIssuesDismissedAsync(instance.Id, resolved, dismissed: false, ct);
                App.Get<ContentInstallService>().NotifyDismissalsChanged(instance); // Or an open Mods tab would still hide them.
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Forgotten next time.
        }
        foreach (var issue in log ? issues : [])
        {
            // Dismissed ones too: if the game then crashes, the log still says what was off.
            var text = ContentInstallService.Describe(issue);
            AppendLocal(game, issue.Severity == Fluorite.Modding.Content.ModIssueSeverity.Error ? GameLogLevel.Error : GameLogLevel.Warn,
                dismissed.Contains(issue.Key) ? Loc.Format("ModIssue_Dismissed", text) : text);
        }
        var active = issues.Where(i => !dismissed.Contains(i.Key)).ToList();
        if (!active.Any(i => i.Severity == Fluorite.Modding.Content.ModIssueSeverity.Error))
            return (Launch, []);
        var keys = active.Select(i => i.Key).ToList();
        var (choice, dontAskAgain) = await ContentInstallService.ConfirmLaunchAsync(instance.Name, active, offerFix);
        if (choice == Launch && dontAskAgain)
        {
            try
            {
                // The errors, which are what asks; warnings never do, and stay shown in the Mods tab.
                var errors = active.Where(i => i.Severity == Fluorite.Modding.Content.ModIssueSeverity.Error).Select(i => i.Key);
                await manager.SetIssuesDismissedAsync(instance.Id, errors, dismissed: true, ct);
                App.Get<ContentInstallService>().NotifyDismissalsChanged(instance); // An open Mods tab shows them dismissed.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Asked again next time; nothing worse.
            }
        }
        return (choice, keys);
    }

    private async Task<string> EnsureLoaderAsync(RunningGame game, CancellationToken ct)
    {
        var instance = game.Instance;
        var loader = ComponentResolver.PrimaryLoader(instance.Manifest);
        if (loader is not null)
        {
            var name = loaders.Get(loader.Uid).DisplayName;
            game.Status = Loc.Format("Launch_InstallingLoader", name);
        }
        // Detailed installer steps are English diagnostics; they go to the log, the status line stays localized.
        var status = new Progress<string>(msg => AppendLocal(game, GameLogLevel.Info, msg));
        var download = new Progress<Core.Net.DownloadProgress>(game.Report);
        return await Task.Run(() => loaders.EnsureInstalledAsync(instance, () => registry.SaveAsync(instance), status, download, ct), ct);
    }

    /// <summary>Reads the session's log, Minecraft's crash report and Java's crash log for the cause of a crash.</summary>
    private static async Task<Core.Diagnostics.CrashAnalysis?> AnalyzeAsync(RunningGame game, int processId, int exitCode, DateTimeOffset since)
    {
        try
        {
            return await Task.Run(() => Core.Diagnostics.CrashAnalyzer.Analyze(new Core.Diagnostics.CrashContext
            {
                Log = game.Archive.ToText(),
                ExitCode = exitCode,
                GameDirectory = game.Instance.GameDirectory,
                Since = since,
                ProcessId = processId,
                SharedDirectory = game.SharedFolder,
                JavaMajor = game.JavaMajor,
                JavaArch = game.JavaArch,
                RequiredJavaMajor = game.RequiredJavaMajor,
            }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null; // Analysis is a bonus; the crash itself is still reported.
        }
    }

    /// <summary>
    /// Developer option: resolves the version, Java, classpath and command line without starting Minecraft.
    /// Uses a placeholder session when no account is signed in so dry-run inspection always works.
    /// </summary>
    public async Task<(PreparedLaunch Prepared, string RedactedCommand)> PrepareDryRunAsync(GameInstance instance, CancellationToken ct = default)
    {
        if (Find(instance) is not null)
            throw new InvalidOperationException(Loc.Get("Dev_DryRunActiveError"));

        var gate = PreparingGate(instance);
        await gate.WaitAsync(ct);
        try
        {
            if (Find(instance) is not null)
                throw new InvalidOperationException(Loc.Get("Dev_DryRunActiveError"));

            var secrets = new List<string>();
            GameSession session;
            try
            {
                var account = await ResolveAccountAsync(instance, null, ct);
                session = new GameSession(account.PlayerName, account.Uuid, "00000000000000000000000000000000", account.Kind switch
                {
                    AccountKind.Microsoft => "msa",
                    AccountKind.Yggdrasil => "mojang",
                    _ => "legacy",
                });
                if (account.LoginName is { } login)
                    secrets.Add(login);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                session = new GameSession("DevPreview", "00000000000000000000000000000000", "00000000000000000000000000000000", "legacy");
            }
            secrets.Add(session.AccessToken);

            // Ensure any mod loader profile is installed before resolving, just like a real launch.
            var versionId = await Task.Run(() => loaders.EnsureInstalledAsync(instance, () => registry.SaveAsync(instance), null, null, ct), ct);
            // Force inline arguments for dry-run inspection so the full redacted command is always visible without writing temp argfiles.
            var options = BuildOptions(instance, session, quickPlay: null, stdOutPath: null, stdErrPath: null, out _) with
            {
                ArgFileThreshold = int.MaxValue,
                KeepArgFile = false,
            };
            var prepared = await Task.Run(() => pipeline.ForStore(instance.Store, http).PrepareAsync(versionId, options, null, ct), ct);
            var redacted = prepared.Command.ToDisplayString(secrets);
            return (prepared, redacted);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <param name="autoMemory">Set when the memory was sized automatically: the inputs, for the log.</param>
    private LaunchOptions BuildOptions(GameInstance instance, GameSession session, QuickPlay? quickPlay, string? stdOutPath, string? stdErrPath, out (int Mods, long SystemGb)? autoMemory)
    {
        var g = settings.Current;
        var o = instance.Manifest.Settings;
        var dev = developer.IsEnabled ? developer.Options : null;
        if (developer.ForceDemoMode && !session.IsDemo)
            session = session with { IsDemo = true };
        var jvm = CommandLine.Split(g.JvmArguments);
        jvm.AddRange(CommandLine.Split(o.JvmArguments));
        var env = new Dictionary<string, string?>();
        foreach (var (k, v) in o.Environment ?? [])
            env[k] = v;

        autoMemory = null;
        var maxMemory = o.MaxMemoryMb;
        if (maxMemory is null && g.AutoMemory)
        {
            var mods = MemoryAdvisor.CountMods(instance.GameDirectory);
            var system = MemoryAdvisor.SystemMemoryMb;
            maxMemory = MemoryAdvisor.Recommend(system, mods);
            autoMemory = (mods, (system + 512) / 1024);
        }

        return new LaunchOptions
        {
            GameDirectory = instance.GameDirectory,
            NativesDirectory = instance.NativesDirectory,
            Session = session,
            MaxMemoryMb = maxMemory ?? g.MaxMemoryMb,
            MinMemoryMb = o.MinMemoryMb ?? g.MinMemoryMb,
            Priority = g.ProcessPriority,
            JvmPreset = g.JvmPreset,
            GpuPreference = g.GpuPreference,
            Arm64Mode = o.Arm64Mode ?? Core.Libraries.Arm64Mode.Automatic,
            ExtraJvmArguments = jvm,
            ExtraGameArguments = CommandLine.Split(o.GameArguments),
            JavaPath = o.JavaPath ?? g.JavaPath,
            Resolution = (o.WindowWidth ?? g.WindowWidth, o.WindowHeight ?? g.WindowHeight),
            Fullscreen = o.Fullscreen ?? g.Fullscreen,
            QuickPlay = quickPlay,
            Environment = env,
            WrapperCommand = !string.IsNullOrWhiteSpace(o.WrapperCommand) ? o.WrapperCommand : dev?.GlobalWrapperCommand,
            VersionTypeOverride = dev?.VersionTypeOverride,
            ArgFileThreshold = dev?.ResolveArgFileThreshold(DeveloperService.ForcedByFlag) ?? Core.Settings.DeveloperSettings.DefaultArgFileThreshold,
            KeepArgFile = developer.KeepArgFile,
            Jdwp = dev is { EnableJdwp: true } ? new JdwpOptions(dev.ClampedJdwpPort, dev.JdwpSuspend) : null,
            StdOutPath = stdOutPath,
            StdErrPath = stdErrPath,
        };
    }

    private static void OnProgress(RunningGame game, LaunchProgress p)
    {
        game.Status = p.Stage switch
        {
            LaunchStage.ResolvingVersion => Loc.Get("Launch_Resolving"),
            LaunchStage.PreparingJava => p.Download is null ? Loc.Get("Launch_Java") : Loc.Get("Launch_InstallingJava"),
            LaunchStage.DownloadingLibraries => Loc.Get("Launch_Libraries"),
            LaunchStage.DownloadingAssets => Loc.Get("Launch_Assets"),
            LaunchStage.ExtractingNatives => Loc.Get("Launch_Natives"),
            LaunchStage.Starting => Loc.Get("Launch_Starting"),
            _ => game.Status,
        };
        if (p.Download is { } d)
            game.Report(d);
        else
            game.ClearDownload();
    }

    /// <summary>Reads output on a background thread and appends to the UI collection in ~100 ms batches.</summary>
    private async Task PumpAsync(RunningGame game, IGameProcess process)
    {
        var parser = new GameLogParser();
        var batch = new List<GameLogEntry>();
        var lastFlush = Stopwatch.StartNew();

        await Task.Run(async () =>
        {
            await foreach (var line in process.Output.ReadAllAsync())
            {
                foreach (var entry in parser.Feed(line.Text, line.IsError, line.Timestamp))
                {
                    batch.Add(entry);
                    game.Archive.Add(entry);
                }
                if (lastFlush.ElapsedMilliseconds > 100 || batch.Count > 500)
                {
                    Flush();
                    lastFlush.Restart();
                }
            }
            foreach (var entry in parser.Flush(DateTimeOffset.Now))
            {
                batch.Add(entry);
                game.Archive.Add(entry);
            }
            Flush();
        });

        void Flush()
        {
            if (batch.Count == 0)
                return;
            var items = batch.ToArray();
            batch.Clear();
            _ui.TryEnqueue(() =>
            {
                foreach (var e in items)
                    game.Log.Add(e);
                // Trim in chunks: every removal shifts the list, so doing it per line keeps the view moving.
                if (game.Log.Count > MaxLogLines + LogTrimChunk)
                {
                    while (game.Log.Count > MaxLogLines)
                        game.Log.RemoveAt(0);
                }
            });
        }
    }

    /// <summary>Zips the worlds this session saved (automatic backups, pruned to the configured count).</summary>
    private async Task BackUpPlayedWorldsAsync(RunningGame game, DateTimeOffset since)
    {
        var store = new Core.Worlds.WorldStore(game.Instance.GameDirectory);
        var keep = Math.Max(1, settings.Current.AutoBackupsToKeep);
        var finalStatus = game.Status;
        try
        {
            var worlds = await Task.Run(() => store.GetWorldsSavedSince(since));
            foreach (var world in worlds)
            {
                game.Status = Loc.Format("Worlds_BackingUp", world.Name);
                await Task.Run(() =>
                {
                    store.Backup(world, automatic: true);
                    store.PruneAutomaticBackups(world.FolderName, keep);
                });
                AppendLocal(game, GameLogLevel.Info, Loc.Format("Worlds_AutoBackedUp", world.Name));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppendLocal(game, GameLogLevel.Warn, Loc.Format("Worlds_AutoBackupFailed", ex.Message));
        }
        finally
        {
            game.Status = finalStatus;
            if (!game.IsRemoved && settings.Current.RememberSessions && settings.Current.RememberFinishedSessions)
                await PersistFinishedAsync(game);
        }
    }

    private void AppendLocal(RunningGame game, GameLogLevel level, string message)
    {
        var entry = new GameLogEntry(DateTimeOffset.Now, level, "Fluorite", null, message, null, false);
        game.Archive.Add(entry);
        if (game.IsActive && settings.Current.RememberSessions && settings.Current.ReattachRunningGames)
            sessions.AppendLocalEntry(game.Id, RedactEntry(entry, game.Secrets));
        _ui.TryEnqueue(() => game.Log.Add(entry));
    }

    private bool PersistRunning(RunningGame game) => sessions.SaveRecord(ToRecord(game, SessionState.Running));

    private async Task PersistFinishedAsync(RunningGame game)
    {
        var s = settings.Current;
        if (game.IsRemoved || !s.RememberSessions || !s.RememberFinishedSessions)
        {
            await Task.Run(() => sessions.DeleteSession(game.Id));
            return;
        }
        var state = game switch
        {
            { StoppedByUser: true } => SessionState.Stopped,
            { LaunchFailed: true } => SessionState.Failed,
            { CrashedOrFailed: true } => SessionState.Crashed,
            { ExitCode: not null } => SessionState.Exited,
            _ => SessionState.Cancelled,
        };
        var record = ToRecord(game, state);
        var snapshot = game.Archive.Snapshot();
        var secrets = game.Secrets.ToArray();
        await Task.Run(() =>
        {
            var redacted = RedactEntries(snapshot, secrets);
            sessions.CommitFinished(record, redacted, s.SessionHistoryLimit, s.SessionRetentionDays, DateTimeOffset.UtcNow, isCancelled: () => game.IsRemoved);
        });
    }

    private static SessionRecord ToRecord(RunningGame game, SessionState state) => new()
    {
        Id = game.Id,
        Number = game.Number,
        InstanceId = game.Instance.Id,
        InstanceDirectory = game.Instance.Directory,
        PlayerName = game.PlayerName,
        AccountId = game.AccountId,
        State = state,
        SharedFolder = game.SharedFolder,
        StartedAt = game.StartedAt,
        EndedAt = game.EndedAt,
        ExitCode = game.ExitCode,
        StoppedByUser = game.StoppedByUser,
        LaunchFailed = game.LaunchFailed,
        PlayTime = game.PlayTime,
        StatusText = game.Status,
        StatsRecorded = game.StatsRecorded,
        ProcessId = state == SessionState.Running ? game.Process?.Id : null,
        ProcessCreationTimeTicks = state == SessionState.Running ? game.Process?.CreationTimeUtcTicks : null,
        ArgumentFile = state == SessionState.Running ? game.ArgumentFile : null,
        VersionId = game.VersionId,
        JavaMajor = game.JavaMajor,
        JavaArch = game.JavaArch,
        JavaDescription = game.JavaDescription,
        RequiredJavaMajor = game.RequiredJavaMajor,
        RedactedLaunchCommand = game.RedactedLaunchCommand,
        Diagnosis = game.Diagnosis,
    };

    private static List<GameLogEntry> RedactEntries(IReadOnlyList<GameLogEntry> entries, IReadOnlyList<string> secrets)
    {
        var list = new List<GameLogEntry>(entries.Count);
        foreach (var e in entries)
            list.Add(RedactEntry(e, secrets));
        return list;
    }

    private static GameLogEntry RedactEntry(GameLogEntry entry, IReadOnlyList<string> secrets) =>
        entry with
        {
            Message = LogRedactor.Redact(entry.Message, secrets),
            Throwable = entry.Throwable is { } t ? LogRedactor.Redact(t, secrets) : null,
        };

    /// <param name="session">How long this game ran.</param>
    /// <param name="played">What it adds to the instance's play time: less than <paramref name="session"/> when copies ran side by side.</param>
    /// <returns>True when the updated stats were successfully written.</returns>
    private async Task<bool> RecordStatsAsync(GameInstance instance, TimeSpan session, TimeSpan played, int launchIncrement = 1)
    {
        // Added to what's on disk, one change at a time: copies launched from different places (Library, the palette, a
        // shortcut) each hold their own snapshot of the instance, and the last to exit would save over the others; so
        // would notes saved from its page meanwhile. Another launcher's instance: recorded in Fluorite's sidecar.
        try
        {
            var saved = await registry.UpdateAsync(instance, m =>
            {
                var stats = m.Stats;
                stats.LastPlayed = DateTimeOffset.Now;
                stats.LastSessionSeconds = (long)session.TotalSeconds;
                stats.TotalPlaySeconds += (long)played.TotalSeconds;
                stats.LaunchCount += launchIncrement;
            });
            if (!ReferenceEquals(saved, instance))
                instance.Manifest.Stats = saved.Manifest.Stats; // The one this session was shown with, up to date too.
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }
}

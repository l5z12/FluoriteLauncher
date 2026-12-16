using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fluorite.App.Services;
using Fluorite.Core.Instances;

namespace Fluorite.App.ViewModels;

/// <summary>
/// A session (a launch, then its game) as it's shown: how the launch goes, why the game crashed, its log. Every
/// session alike, on its own page or in its window.
/// </summary>
public sealed partial class SessionViewModel : ObservableObject
{
    private readonly SettingsService _settings = App.Get<SettingsService>();
    private readonly DeveloperService _developer = App.Get<DeveloperService>();
    private readonly DiagnosticsService _diagnostics = App.Get<DiagnosticsService>();
    private readonly GameRunner _runner = App.Get<GameRunner>();
    private readonly Microsoft.UI.Dispatching.DispatcherQueue? _ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
    private bool _detached;
    private bool _devSubscribed;

    /// <summary>The game it follows (while it's on screen): its changes update it, and its number stays taken.</summary>
    private RunningGame? _followed;

    /// <summary>Whose session it is (Fix mod problems works on it).</summary>
    public GameInstance? Instance { get; private set; }

    [ObservableProperty] public partial RunningGame? Game { get; set; }

    partial void OnGameChanged(RunningGame? oldValue, RunningGame? newValue)
    {
        Unfollow();
        if (newValue is not null && !_detached)
        {
            newValue.EnsureUiLogLoaded();
            _followed = newValue;
            newValue.PropertyChanged += OnGamePropertyChanged;
            newValue.Log.CollectionChanged += OnLogChanged;
            if (!_devSubscribed)
            {
                _developer.Changed += OnDeveloperChanged;
                _devSubscribed = true;
            }
            _runner.Shown(newValue);
        }
        if (newValue is not null)
            Instance = newValue.Instance;
        Update();
    }

    /// <summary>Whoever showed it is gone: the game outlives them, and mustn't keep updating what isn't on screen.</summary>
    public void Detach()
    {
        _detached = true;
        Unfollow();
    }

    private void Unfollow()
    {
        if (_devSubscribed)
        {
            _developer.Changed -= OnDeveloperChanged;
            _devSubscribed = false;
        }
        if (_followed is not { } game)
            return;
        _followed = null;
        game.PropertyChanged -= OnGamePropertyChanged;
        game.Log.CollectionChanged -= OnLogChanged;
        _runner.Hidden(game);
    }

    private void OnDeveloperChanged(object? sender, EventArgs e)
    {
        if (_detached)
            return;
        if (_ui is { } ui)
            ui.TryEnqueue(() => { if (!_detached) Update(); });
        else
            Update();
    }

    private void OnGamePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The log and the download's file come often; neither changes what's shown here.
        if (e.PropertyName is not (nameof(RunningGame.CurrentFile) or nameof(RunningGame.Transfer) or nameof(RunningGame.Progress)))
            Update();
    }

    private void OnLogChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => HasLog = Game is { HasAnyLog: true };

    // ── State ────────────────────────────────────────────────────────────

    /// <summary>Launching (status, progress, download details) or crashed; otherwise the status area takes no space.</summary>
    [ObservableProperty] public partial bool ShowLaunchStatus { get; set; }

    [ObservableProperty] public partial bool ShowCrash { get; set; }

    /// <summary>Launching or running: Stop is offered.</summary>
    [ObservableProperty] public partial bool IsActive { get; set; }

    [ObservableProperty] public partial bool IsLaunching { get; set; }
    [ObservableProperty] public partial bool IsRunning { get; set; }

    /// <summary>"Launching", "Running", "Crashed", "Closed"…: a word by its name.</summary>
    [ObservableProperty] public partial string? StateText { get; set; }

    /// <summary>The player name for this session (e.g. "Alex").</summary>
    [ObservableProperty] public partial string? PlayerText { get; set; }

    /// <summary>"started 14:02", then "played 42 min".</summary>
    [ObservableProperty] public partial string? TimingText { get; set; }

    /// <summary>Developer internal IDs ("id:…  pid:…") when enabled.</summary>
    [ObservableProperty] public partial string? DevInfoText { get; set; }

    /// <summary>Whether this session has log lines; without any, an empty state shows instead of a blank list.</summary>
    [ObservableProperty] public partial bool HasLog { get; set; }

    public string LogEmptyHint => Loc.Get(Game?.IsActive == true ? "Instance_LogEmptyStarting" : "Session_LogEmptyEnded");

    public bool ShowDeveloperTools => _developer.IsEnabled;

    [ObservableProperty] public partial bool ShowLaunchCommandButton { get; set; }

    private void Update()
    {
        var game = Game;
        IsActive = game?.IsActive == true;
        IsLaunching = game?.IsPreparing == true;
        IsRunning = game?.IsRunning == true;
        ShowCrash = game is { IsActive: false, CrashedOrFailed: true };
        ShowLaunchStatus = game is { IsPreparing: true } || ShowCrash;
        HasLog = game is { HasAnyLog: true };
        ShowLaunchCommandButton = _developer.IsEnabled && !string.IsNullOrEmpty(game?.RedactedLaunchCommand);
        StateText = game is null ? null : StateOf(game);
        PlayerText = game?.PlayerName;
        TimingText = game?.StartedAt is not { } started ? null
            : game.IsActive ? Loc.Format("Session_Started", started.ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture))
            : Formats.Duration(game.PlayTime) is { Length: > 0 } played ? Loc.Format("Session_Played", played) : null; // Not under a minute.
        DevInfoText = game is null || !_developer.ShowInternalIds ? null
            : game.Process is { Id: > 0 } proc ? $"id:{game.Id}  pid:{proc.Id}" : $"id:{game.Id}";
        UpdateDiagnosis();
        OnPropertyChanged(nameof(LogEmptyHint));
        OnPropertyChanged(nameof(ShowDeveloperTools));
    }

    /// <summary>"Launching", "Running", "Crashed", "Closed"…</summary>
    public static string StateOf(RunningGame game) => Loc.Get(game switch
    {
        { IsPreparing: true } => "Session_StateLaunching",
        { IsRunning: true } => "Instance_RunningBadge/Text",
        { StoppedByUser: true } => "Session_StateStopped",
        { LaunchFailed: true } => "Session_StateFailed", // Not exit code -1: Minecraft's crash exit is -1 too.
        { CrashedOrFailed: true } => "Session_StateCrashed",
        { ExitCode: not null } => "Session_StateClosed",
        _ => "Session_StateCancelled",
    });

    [RelayCommand]
    private void Stop() => Game?.Stop();

    // ── Crash diagnosis ──────────────────────────────────────────────────

    public ObservableCollection<CrashFindingItem> CrashFindings { get; } = [];

    /// <summary>The crash was analyzed: findings (or "not recognised") and the share buttons show.</summary>
    [ObservableProperty] public partial bool HasDiagnosis { get; set; }
    [ObservableProperty] public partial bool NoFindings { get; set; }

    /// <summary>Minecraft's crash report, or Java's crash log, for "Open crash report".</summary>
    [ObservableProperty] public partial string? CrashReportFile { get; set; }

    private Core.Diagnostics.CrashAnalysis? _shownDiagnosis;

    /// <summary>Findings that say the loader refused the mods: what their own details (and so Fix) can tell.</summary>
    private static readonly HashSet<string> s_modFindings = ["FabricIncompatibleMods", "MissingDependencies", "DuplicateMods", "LoaderTooOld", "OptiFineIncompatible"];

    /// <summary>The crash was the mods' (the loader refused them) and Fix is on in Settings: Fix mod problems is offered.</summary>
    [ObservableProperty] public partial bool CrashFromMods { get; set; }

    /// <summary>What Fix mod problems did, by its button.</summary>
    [ObservableProperty] public partial string? FixModsStatus { get; set; }

    [RelayCommand]
    private async Task FixModsAsync()
    {
        if (Instance is null)
            return;
        FixModsStatus = null;
        // The problems were likely dismissed ("Launch anyway, don't ask again"), and they're what crashed it.
        if (await App.Get<ModFixService>().FixAsync(Instance, includeDismissed: true) is { Changed: true } outcome)
            FixModsStatus = $"{outcome.Summary} {Loc.Get("ModFix_PlayAgain")}";
    }

    private void UpdateDiagnosis()
    {
        var diagnosis = ShowCrash ? Game?.Diagnosis : null;
        if (!ReferenceEquals(diagnosis, _shownDiagnosis))
        {
            _shownDiagnosis = diagnosis;
            CrashFindings.Clear();
            foreach (var f in diagnosis?.Findings ?? [])
                CrashFindings.Add(CrashFindingItem.From(f));
            FixModsStatus = null;
        }
        CrashFromMods = _settings.Current.FixModProblems && diagnosis?.Findings.Any(f => s_modFindings.Contains(f.Id)) == true;
        HasDiagnosis = diagnosis is not null;
        NoFindings = diagnosis is { Findings.Count: 0 };
        CrashReportFile = diagnosis?.CrashReportFile ?? diagnosis?.JvmCrashFile;
    }

    [RelayCommand]
    private async Task UploadLogAsync()
    {
        if (Game is { } game)
            await _diagnostics.UploadLogAsync(game);
    }

    [RelayCommand]
    private async Task SaveDiagnosticsAsync()
    {
        if (Game is { } game)
            await _diagnostics.SaveBundleAsync(game);
    }

    [RelayCommand]
    private void OpenCrashReport() => DiagnosticsService.OpenFile(CrashReportFile);

    // ── Log as text ──────────────────────────────────────────────────────

    /// <summary>Plain-text log for copy/upload.</summary>
    public string LogAsText()
    {
        Game?.EnsureUiLogLoaded();
        return FormatLog(Game?.Log ?? []);
    }

    /// <summary>Log lines as text: <c>[time] [thread/LEVEL] message</c>, then any stack trace.</summary>
    public static string FormatLog(IEnumerable<Core.Logging.GameLogEntry> entries) => Core.Logging.GameLogFormatter.Format(entries);
}

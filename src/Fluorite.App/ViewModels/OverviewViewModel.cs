using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fluorite.App.Services;
using Fluorite.Core.Instances;
using Fluorite.Core.Launch;
using Fluorite.Core.Worlds;
using Fluorite.Modding.Content;

namespace Fluorite.App.ViewModels;

/// <summary>A count on the Overview ("24 mods, 2 disabled"): clicked, its tab.</summary>
public sealed partial class OverviewTile(string tab, string glyph, string title) : ObservableObject
{
    /// <summary>The instance page's tab it opens.</summary>
    public string Tab { get; } = tab;
    public string Glyph { get; } = glyph;
    public string Title { get; } = title;

    /// <summary>Empty until counted, so the tiles are there (and keep their place) from the start.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name))]
    public partial string Count { get; set; } = "";

    /// <summary>"2 disabled", "3 updates", "48 MB".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name))]
    public partial string Detail { get; set; } = "";

    /// <summary>Its detail is news (mod updates): in the accent colour.</summary>
    [ObservableProperty] public partial bool IsHighlighted { get; set; }

    /// <summary>What Narrator reads: "Mods, 24, 2 disabled".</summary>
    public string Name => string.Join(", ", new[] { Title, Count, Detail }.Where(s => s.Length > 0));
}

/// <summary>
/// An instance at a glance, the page's first tab: how much it's been played, its sessions, what's in it, the worlds
/// and screenshots it was last played with, notes, and where it lives.
/// </summary>
public sealed partial class OverviewViewModel(GameRunner runner, InstanceRegistry layout, QuickPlaySupport quickPlay, UpdateBadgeService badges, DeveloperService developer)
    : ObservableObject
{
    private const int RecentWorldCount = 3;
    private const int RecentScreenshotCount = 8;
    private static readonly ContentKind[] s_counted = [ContentKind.Mod, ContentKind.ResourcePack, ContentKind.ShaderPack];

    private CancellationTokenSource? _refresh;
    private CancellationTokenSource? _measure;
    private CancellationTokenSource? _notesSave;
    private readonly SemaphoreSlim _savingNotes = new(1, 1);

    /// <summary>Until it's known, no Play on worlds: before 23w14a Quick Play opens the title screen, not the world.</summary>
    private bool _canOpenWorlds;

    private bool _detached;

    public GameInstance? Instance { get; private set; }

    /// <summary>Set by the page: launches the instance (Quick Play into a world).</summary>
    public Action<QuickPlay?>? Launch { get; set; }

    // ── Played ───────────────────────────────────────────────────────────
    [ObservableProperty] public partial string LastPlayed { get; set; } = "";
    [ObservableProperty] public partial string? LastPlayedTip { get; set; }
    [ObservableProperty] public partial string PlayTime { get; set; } = "";
    [ObservableProperty] public partial string? PlayTimeTip { get; set; }
    [ObservableProperty] public partial string Launches { get; set; } = "";
    [ObservableProperty] public partial string? LaunchesTip { get; set; }
    [ObservableProperty] public partial string LastSession { get; set; } = "";

    // ── Sessions ─────────────────────────────────────────────────────────
    /// <summary>Its sessions still listed, as on the Sessions tab: a launch from the header shows here.</summary>
    public ObservableCollection<RunningGame> Sessions { get; } = [];

    [ObservableProperty] public partial bool HasSessions { get; set; }

    /// <summary>A copy is launching or running.</summary>
    [ObservableProperty] public partial bool IsGameRunning { get; set; }

    // ── What's in it ─────────────────────────────────────────────────────
    public OverviewTile Mods { get; } = new(nameof(ContentKind.Mod), "\uEA86", Loc.Get("Instance_TabMods/Text"));
    public OverviewTile ResourcePacks { get; } = new(nameof(ContentKind.ResourcePack), "\uE790", Loc.Get("Instance_TabResourcePacks/Text"));
    public OverviewTile Shaders { get; } = new(nameof(ContentKind.ShaderPack), "\uE706", Loc.Get("Instance_TabShaders/Text"));
    public OverviewTile Worlds { get; } = new("Worlds", "\uE909", Loc.Get("Instance_TabWorlds/Text"));
    public OverviewTile Screenshots { get; } = new("Screenshots", "\uE91B", Loc.Get("Instance_TabScreenshots/Text"));

    /// <summary>A plain list: a collection expression's read-only type isn't one WinUI can show (E_INVALIDARG).</summary>
    public List<OverviewTile> Tiles => field ??= [Mods, ResourcePacks, Shaders, Worlds, Screenshots];

    /// <summary>The worlds played last, newest first.</summary>
    public ObservableCollection<WorldItemViewModel> RecentWorlds { get; } = [];

    [ObservableProperty] public partial bool HasRecentWorlds { get; set; }

    /// <summary>The newest screenshots, their thumbnails loaded (and released when the page goes).</summary>
    public ObservableCollection<ScreenshotItemViewModel> RecentScreenshots { get; } = [];

    [ObservableProperty] public partial bool HasRecentScreenshots { get; set; }

    // ── Notes ────────────────────────────────────────────────────────────
    /// <summary>The instance's notes (also Prism's and MultiMC's, and a modpack's summary): saved as they're typed.</summary>
    [ObservableProperty] public partial string Notes { get; set; } = "";

    [ObservableProperty] public partial string? NotesStatus { get; set; }

    private bool _loadingNotes;

    partial void OnNotesChanged(string value)
    {
        if (_loadingNotes)
            return;
        NotesStatus = null;
        _notesSave?.Cancel();
        var cts = _notesSave = new CancellationTokenSource();
        _ = SaveNotesLaterAsync(cts.Token);
    }

    private async Task SaveNotesLaterAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(800, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        await SaveNotesAsync();
    }

    /// <summary>
    /// Notes as they're kept: Prism's line breaks ("\n"; the box gives Windows' "\r"), no blank lines at the end. Just
    /// clicking into the box then never counts as a change, so notes read from Prism aren't rewritten.
    /// </summary>
    private static string Kept(string? notes) => (notes ?? "").ReplaceLineEndings("\n").TrimEnd();

    /// <summary>Typed and not saved yet (or a save failed): saved when the page goes, or before the app closes.</summary>
    public bool HasUnsavedNotes => Instance is { } instance && Kept(Notes) != Kept(instance.Manifest.Notes);

    /// <summary>Now, not after the pause (the box lost focus, the page is going, the app closing).</summary>
    public async Task SaveNotesAsync()
    {
        _notesSave?.Cancel();
        _notesSave = null;
        // One save at a time (the pause's and the box's losing focus), each of what the box holds by its turn.
        await _savingNotes.WaitAsync();
        try
        {
            if (Instance is not { } instance || !HasUnsavedNotes)
                return;
            var text = Kept(Notes);
            // None: null for Fluorite's own; "" for another launcher's, where null means "its own", bringing them back.
            var notes = text.Length > 0 ? text : instance.IsExternal ? "" : null;
            var before = instance.Manifest.Notes;
            try
            {
                // Into what's on disk, not this page's copy of it, and not while a session's play time is recorded.
                var saved = await layout.UpdateAsync(instance, m => m.Notes = notes);
                instance.Manifest.Notes = notes;
                if (!ReferenceEquals(saved, instance))
                    instance.Manifest.Stats = saved.Manifest.Stats; // Played elsewhere since: shown too.
                UpdateStats();
                NotesStatus = Loc.Get("Settings_Saved");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                or System.Text.Json.JsonException)
            {
                instance.Manifest.Notes = before; // Still unsaved: tried again next time.
                NotesStatus = Loc.Format("Overview_NotesNotSaved", ex.Message);
            }
        }
        finally
        {
            _savingNotes.Release();
        }
    }

    // ── Where it lives ───────────────────────────────────────────────────
    public string Folder => Instance?.GameDirectory ?? "";
    public bool ShowInternalIds => developer.ShowInternalIds;

    [ObservableProperty] public partial string FolderSize { get; set; } = "";
    [ObservableProperty] public partial string Created { get; set; } = "";
    [ObservableProperty] public partial string? CreatedTip { get; set; }
    [ObservableProperty] public partial string InternalIdInfo { get; set; } = "";

    public async Task InitializeAsync(GameInstance instance)
    {
        Instance = instance;
        OnPropertyChanged(nameof(Folder));
        OnPropertyChanged(nameof(ShowInternalIds));
        var parts = new List<string> { $"id={instance.Id}" };
        if (instance.Uuid is { } uuid)
            parts.Add($"uuid={uuid}");
        parts.Add($"root={instance.RootId ?? "native"}");
        if (ComponentResolver.PrimaryLoader(instance.Manifest)?.ProfileId is { } profileId)
            parts.Add($"profile={profileId}");
        InternalIdInfo = string.Join(", ", parts);
        _loadingNotes = true;
        Notes = instance.Manifest.Notes ?? "";
        _loadingNotes = false;
        // Before 2009 (Minecraft's first): a launcher that never wrote one down.
        var created = instance.Manifest.Created;
        Created = created.Year < 2009 ? "—" : Formats.Ago(created);
        CreatedTip = created.Year < 2009 ? null : Formats.When(created);
        runner.ActivityChanged += OnActivityChanged;
        runner.GameEnded += OnGameEnded;
        badges.Changed += OnBadgeChanged;
        UpdateActivity();
        _ = LearnCanOpenWorldsAsync(instance); // Beside the counting (it may look up the version list).
        await RefreshAsync(measure: true);
    }

    private async Task LearnCanOpenWorldsAsync(GameInstance instance)
    {
        _canOpenWorlds = await quickPlay.CanOpenWorldsAsync(instance);
        UpdateWorldPlay();
    }

    /// <summary>Play on a world while a copy runs would only bring that one up: it's back once it's over.</summary>
    private void UpdateWorldPlay()
    {
        foreach (var w in RecentWorlds)
            w.CanPlay = _canOpenWorlds && !w.HasError && !IsGameRunning;
    }

    /// <summary>The page is gone: the games outlive it; its images are freed now, not whenever the GC gets to them.</summary>
    public void Detach()
    {
        _detached = true;
        runner.ActivityChanged -= OnActivityChanged;
        runner.GameEnded -= OnGameEnded;
        badges.Changed -= OnBadgeChanged;
        _refresh?.Cancel();
        _measure?.Cancel();
        if (HasUnsavedNotes)
            _ = SaveNotesAsync(); // Typed just before leaving.
        foreach (var shot in RecentScreenshots)
            shot.ReleaseThumbnail();
        RecentScreenshots.Clear();
        foreach (var world in RecentWorlds)
            world.ReleaseIcon();
        RecentWorlds.Clear();
        Sessions.Clear();
    }

    private void OnBadgeChanged(object? sender, string instanceId)
    {
        if (instanceId == Instance?.Id)
            UpdateModsDetail();
    }

    private void OnActivityChanged(object? sender, EventArgs e) => UpdateActivity();

    /// <summary>
    /// One of its sessions is over, its play time recorded (on the copy of the instance it was launched with, which
    /// may not be this page's): the stats show it, and the worlds and screenshots it made.
    /// </summary>
    private void OnGameEnded(object? sender, RunningGame game)
    {
        if (Instance is not { } instance || !string.Equals(game.Instance.Directory, instance.Directory, StringComparison.OrdinalIgnoreCase))
            return;
        // Only a game that ran was recorded: a launch that failed or was cancelled holds the stats it was read with.
        if (game.EndedAt is not null && !ReferenceEquals(game.Instance, instance))
            instance.Manifest.Stats = game.Instance.Manifest.Stats;
        _ = RefreshAsync(measure: true);
    }

    private void UpdateActivity()
    {
        if (Instance is not { } instance)
            return;
        CollectionSync.Sync(Sessions, runner.SessionsOf(instance));
        HasSessions = Sessions.Count > 0;
        IsGameRunning = runner.Active(instance).Count > 0;
        UpdateWorldPlay();
        UpdateStats();
    }

    private void UpdateStats()
    {
        if (Instance is not { } instance)
            return;
        var stats = instance.Manifest.Stats;
        var running = runner.Active(instance).Any(g => g.IsRunning);
        LastPlayed = running ? Loc.Get("Overview_PlayingNow")
            : stats.LastPlayed is { } t ? Formats.Ago(t)
            : Loc.Get("Overview_Never");
        LastPlayedTip = stats.LastPlayed is { } when ? Formats.When(when) : null;
        var total = TimeSpan.FromSeconds(stats.TotalPlaySeconds);
        PlayTime = Formats.Duration(total) is { Length: > 0 } d ? d : "—";
        // Prism and MultiMC keep the time played but not how often: their count is Fluorite's launches alone, and an
        // average of all the time over those few would be far off.
        var countsAll = !(instance.RootId is { } root && layout.LayoutFor(root) is MultiMCLayout);
        PlayTimeTip = countsAll && stats.LaunchCount > 1 && Formats.Duration(total / stats.LaunchCount) is { Length: > 0 } average
            ? Loc.Format("Overview_AveragePerSession", average)
            : null;
        Launches = stats.LaunchCount > 0 ? stats.LaunchCount.ToString("N0", CultureInfo.CurrentCulture) : "—";
        LaunchesTip = countsAll ? null : Loc.Get("Overview_LaunchesFromFluorite");
        LastSession = Formats.Duration(TimeSpan.FromSeconds(stats.LastSessionSeconds)) is { Length: > 0 } last ? last : "—";
    }

    private int _disabledMods;

    private void UpdateModsDetail()
    {
        var updates = Instance is null ? 0 : badges.CountFor(Instance.Id);
        Mods.IsHighlighted = updates > 0;
        Mods.Detail = updates > 0 ? (updates == 1 ? Loc.Get("Library_UpdateOne") : Loc.Format("Library_Updates", updates))
            : _disabledMods > 0 ? Loc.Format("Overview_Disabled", _disabledMods)
            : "";
    }

    /// <summary>Counts, recent worlds and screenshots again (the tab is shown again, a pack updated, a session ended).</summary>
    public Task RefreshAsync() => RefreshAsync(measure: false);

    private async Task RefreshAsync(bool measure)
    {
        if (Instance is not { } instance || _detached)
            return;
        _refresh?.Cancel();
        var cts = _refresh = new CancellationTokenSource();
        var ct = cts.Token;
        UpdateStats();
        var dir = instance.GameDirectory;
        if (measure)
        {
            _measure?.Cancel();
            _measure = new CancellationTokenSource();
            _ = MeasureAsync(dir, _measure.Token);
        }
        try
        {
            // Each folder on its own: one that can't be read leaves "—" on its tile (its tab says why), not a blank Overview.
            var counts = await Task.Run(() => s_counted.Select(k => TryCount(() => ContentManager.Count(dir, new ContentLocation(k)))).ToArray(), ct);
            var worlds = await Task.Run(() => TryRead(() => new WorldStore(dir).GetWorlds()), ct);
            var shots = await Task.Run(() => TryRead(() => ScreenshotLibrary.List(dir)), ct);
            if (ct.IsCancellationRequested)
                return;

            _disabledMods = counts[0]?.Disabled ?? 0;
            Mods.Count = Counted(counts[0]?.Total);
            UpdateModsDetail();
            ResourcePacks.Count = Counted(counts[1]?.Total);
            ResourcePacks.Detail = counts[1] is { Disabled: > 0 and var packsOff } ? Loc.Format("Overview_Disabled", packsOff) : "";
            Shaders.Count = Counted(counts[2]?.Total);
            Worlds.Count = Counted(worlds?.Count);
            Screenshots.Count = Counted(shots?.Count);
            Screenshots.Detail = shots is { Count: > 0 } ? Formats.Size(shots.Sum(s => s.Size)) : "";

            ShowWorlds(worlds ?? []);
            await ShowScreenshotsAsync(shots ?? [], ct);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>What a folder holds, or null when it can't be read (a broken junction, no access).</summary>
    private static T? TryRead<T>(Func<T> read) where T : class
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static (int Total, int Disabled)? TryCount(Func<(int Total, int Disabled)> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string Counted(int? n) => n is { } count ? Formats.Count(count) : "—";

    private void ShowWorlds(IReadOnlyList<WorldInfo> worlds)
    {
        var recent = worlds.Where(w => w.Error is null).Take(RecentWorldCount).ToList();
        if (recent.Select(w => w.FolderName).SequenceEqual(RecentWorlds.Select(w => w.Info.FolderName), StringComparer.OrdinalIgnoreCase))
        {
            // The same ones, in the same order: what they say is updated, and their icons kept unless one was played
            // since (the game saves a new icon.png) or has one now.
            for (var i = 0; i < recent.Count; i++)
            {
                var world = RecentWorlds[i];
                var played = world.Info.LastPlayed != recent[i].LastPlayed || world.Info.IconPath != recent[i].IconPath;
                world.Info = recent[i];
                if (played || world.Icon is null)
                {
                    world.ResetIcon();
                    _ = world.LoadIconAsync();
                }
            }
        }
        else
        {
            foreach (var old in RecentWorlds)
                old.ReleaseIcon();
            RecentWorlds.Clear();
            foreach (var info in recent)
            {
                var world = new WorldItemViewModel(info);
                RecentWorlds.Add(world);
                _ = world.LoadIconAsync();
            }
        }
        UpdateWorldPlay();
        HasRecentWorlds = RecentWorlds.Count > 0;
    }

    private async Task ShowScreenshotsAsync(IReadOnlyList<Screenshot> shots, CancellationToken ct)
    {
        var newest = shots.Take(RecentScreenshotCount).ToList();
        // The same ones as before keep their thumbnails; new ones replace them all.
        if (!newest.Select(s => s.Path).SequenceEqual(RecentScreenshots.Select(s => s.Shot.Path), StringComparer.OrdinalIgnoreCase))
        {
            foreach (var old in RecentScreenshots)
                old.ReleaseThumbnail();
            RecentScreenshots.Clear();
            foreach (var shot in newest)
                RecentScreenshots.Add(new ScreenshotItemViewModel(shot));
            HasRecentScreenshots = RecentScreenshots.Count > 0;
        }
        // One at a time, and those a refresh cut short too (loading one that's there is a no-op).
        foreach (var item in RecentScreenshots.ToList())
        {
            if (ct.IsCancellationRequested)
                return;
            await item.LoadThumbnailAsync();
        }
    }

    /// <summary>The game folder's size, counted in the background (a big one takes a moment).</summary>
    private async Task MeasureAsync(string dir, CancellationToken ct)
    {
        if (FolderSize.Length == 0)
            FolderSize = Loc.Get("Overview_Measuring");
        try
        {
            var size = await Task.Run(() =>
            {
                long total = 0;
                if (!Directory.Exists(dir))
                    return total;
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (var file in new DirectoryInfo(dir).EnumerateFiles("*", options))
                {
                    ct.ThrowIfCancellationRequested();
                    total += file.Length;
                }
                return total;
            }, ct);
            FolderSize = Formats.Size(size);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FolderSize = "—";
        }
    }

    public void Play(WorldItemViewModel world) => Launch?.Invoke(new QuickPlay(QuickPlayKind.Singleplayer, world.Info.FolderName));

    [RelayCommand]
    private void OpenFolder()
    {
        if (Instance is { } i && Directory.Exists(i.GameDirectory))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(i.GameDirectory) { UseShellExecute = true });
    }
}

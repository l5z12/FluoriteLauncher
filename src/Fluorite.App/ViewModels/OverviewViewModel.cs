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
public sealed partial class OverviewViewModel(GameRunner runner, InstanceRegistry layout, QuickPlaySupport quickPlay, UpdateBadgeService badges)
    : ObservableObject
{
    private const int RecentWorldCount = 3;
    private const int RecentScreenshotCount = 8;

    private CancellationTokenSource? _refresh;
    private CancellationTokenSource? _measure;
    private CancellationTokenSource? _notesSave;
    private bool _canOpenWorlds = true;

    public GameInstance? Instance { get; private set; }

    /// <summary>Set by the page: launches the instance (Quick Play into a world).</summary>
    public Action<QuickPlay?>? Launch { get; set; }

    // ── Played ───────────────────────────────────────────────────────────
    [ObservableProperty] public partial string LastPlayed { get; set; } = "";
    [ObservableProperty] public partial string? LastPlayedTip { get; set; }
    [ObservableProperty] public partial string PlayTime { get; set; } = "";
    [ObservableProperty] public partial string? PlayTimeTip { get; set; }
    [ObservableProperty] public partial string Launches { get; set; } = "";
    [ObservableProperty] public partial string LastSession { get; set; } = "";

    // ── Sessions ─────────────────────────────────────────────────────────
    /// <summary>Its sessions still listed, as on the Sessions tab: a launch from the header shows here.</summary>
    public ObservableCollection<RunningGame> Sessions { get; } = [];

    [ObservableProperty] public partial bool HasSessions { get; set; }

    /// <summary>A copy is launching or running.</summary>
    [ObservableProperty] public partial bool IsGameRunning { get; set; }

    // ── What's in it ─────────────────────────────────────────────────────
    public OverviewTile Mods { get; } = new(nameof(ContentKind.Mod), "", Loc.Get("Instance_TabMods/Text"));
    public OverviewTile ResourcePacks { get; } = new(nameof(ContentKind.ResourcePack), "", Loc.Get("Instance_TabResourcePacks/Text"));
    public OverviewTile Shaders { get; } = new(nameof(ContentKind.ShaderPack), "", Loc.Get("Instance_TabShaders/Text"));
    public OverviewTile Worlds { get; } = new("Worlds", "", Loc.Get("Instance_TabWorlds/Text"));
    public OverviewTile Screenshots { get; } = new("Screenshots", "", Loc.Get("Instance_TabScreenshots/Text"));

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

    /// <summary>Now, not after the pause (the box lost focus, or the page is going).</summary>
    public async Task SaveNotesAsync()
    {
        _notesSave?.Cancel();
        _notesSave = null;
        if (Instance is not { } instance)
            return;
        var notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.TrimEnd();
        if (notes == instance.Manifest.Notes)
            return;
        instance.Manifest.Notes = notes;
        try
        {
            // Into what's on disk, not this page's copy of it: a game launched from elsewhere may have added its play
            // time since, which this copy would save over.
            var saved = await layout.GetAsync(instance.Id) ?? instance;
            saved.Manifest.Notes = notes;
            await layout.SaveAsync(saved);
            if (!ReferenceEquals(saved, instance))
                instance.Manifest.Stats = saved.Manifest.Stats;
            UpdateStats();
            NotesStatus = Loc.Get("Settings_Saved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            NotesStatus = Loc.Format("Overview_NotesNotSaved", ex.Message);
        }
    }

    // ── Where it lives ───────────────────────────────────────────────────
    public string Folder => Instance?.GameDirectory ?? "";

    [ObservableProperty] public partial string FolderSize { get; set; } = "";
    [ObservableProperty] public partial string Created { get; set; } = "";
    [ObservableProperty] public partial string? CreatedTip { get; set; }

    public async Task InitializeAsync(GameInstance instance)
    {
        Instance = instance;
        OnPropertyChanged(nameof(Folder));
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
        await RefreshAsync(measure: true);
        _canOpenWorlds = await quickPlay.CanOpenWorldsAsync(instance);
        UpdateWorldPlay();
    }

    /// <summary>Play on a world while a copy runs would only bring that one up: it's back once it's over.</summary>
    private void UpdateWorldPlay()
    {
        foreach (var w in RecentWorlds)
            w.CanPlay = _canOpenWorlds && !w.HasError && !IsGameRunning;
    }

    /// <summary>The page is gone: the games outlive it, and its thumbnails are let go.</summary>
    public void Detach()
    {
        runner.ActivityChanged -= OnActivityChanged;
        runner.GameEnded -= OnGameEnded;
        badges.Changed -= OnBadgeChanged;
        _refresh?.Cancel();
        _measure?.Cancel();
        if (_notesSave is not null)
            _ = SaveNotesAsync(); // Typed just before leaving.
        foreach (var shot in RecentScreenshots)
            shot.ReleaseThumbnail();
        RecentScreenshots.Clear();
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
        if (!ReferenceEquals(game.Instance, instance))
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
        // Other launchers keep the time but not always the count.
        PlayTimeTip = stats.LaunchCount > 1 && Formats.Duration(total / stats.LaunchCount) is { Length: > 0 } average
            ? Loc.Format("Overview_AveragePerSession", average)
            : null;
        Launches = stats.LaunchCount > 0 ? stats.LaunchCount.ToString("N0", CultureInfo.CurrentCulture) : "—";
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

    /// <summary>Counts, recent worlds and screenshots again (the tab is shown again; a session ended).</summary>
    public Task RefreshAsync() => RefreshAsync(measure: false);

    private async Task RefreshAsync(bool measure)
    {
        if (Instance is not { } instance)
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
            var counts = await Task.Run(() => new[] { ContentKind.Mod, ContentKind.ResourcePack, ContentKind.ShaderPack }
                .Select(k => ContentManager.Count(dir, new ContentLocation(k))).ToArray(), ct);
            var worlds = await Task.Run(() => new WorldStore(dir).GetWorlds(), ct);
            var shots = await Task.Run(() => ScreenshotLibrary.List(dir), ct);
            if (ct.IsCancellationRequested)
                return;

            _disabledMods = counts[0].Disabled;
            Mods.Count = Formats.Count(counts[0].Total);
            UpdateModsDetail();
            ResourcePacks.Count = Formats.Count(counts[1].Total);
            ResourcePacks.Detail = counts[1].Disabled > 0 ? Loc.Format("Overview_Disabled", counts[1].Disabled) : "";
            Shaders.Count = Formats.Count(counts[2].Total);
            Worlds.Count = Formats.Count(worlds.Count);
            Screenshots.Count = Formats.Count(shots.Count);
            Screenshots.Detail = shots.Count > 0 ? Formats.Size(shots.Sum(s => s.Size)) : "";

            ShowWorlds(worlds);
            await ShowScreenshotsAsync(shots, ct);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A folder it can't read: its count stays empty; the tab says why.
        }
    }

    private void ShowWorlds(IReadOnlyList<WorldInfo> worlds)
    {
        var recent = worlds.Where(w => w.Error is null).Take(RecentWorldCount).ToList();
        if (recent.Select(w => w.FolderName).SequenceEqual(RecentWorlds.Select(w => w.Info.FolderName), StringComparer.OrdinalIgnoreCase))
        {
            // The same ones, in the same order: what they say is updated, their icons stay.
            for (var i = 0; i < recent.Count; i++)
                RecentWorlds[i].Info = recent[i];
        }
        else
        {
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
        // The same ones as before: their thumbnails stay.
        if (newest.Select(s => s.Path).SequenceEqual(RecentScreenshots.Select(s => s.Shot.Path), StringComparer.OrdinalIgnoreCase))
            return;
        foreach (var old in RecentScreenshots)
            old.ReleaseThumbnail();
        RecentScreenshots.Clear();
        foreach (var shot in newest)
            RecentScreenshots.Add(new ScreenshotItemViewModel(shot));
        HasRecentScreenshots = RecentScreenshots.Count > 0;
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

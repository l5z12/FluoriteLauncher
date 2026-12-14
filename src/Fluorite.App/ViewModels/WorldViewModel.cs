using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fluorite.App.Services;
using Fluorite.Core.Instances;
using Fluorite.Core.Launch;
using Fluorite.Core.Worlds;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Fluorite.App.ViewModels;

/// <summary>What <see cref="Views.WorldPage"/> is opened with.</summary>
public sealed record WorldNavigation(GameInstance Instance, string WorldFolder);

/// <summary>One dimension shown in a world's details (Overworld, Nether, The End).</summary>
public sealed record WorldDimensionItem(string Name, string FolderName, string SizeText);

/// <summary>
/// A singleplayer world's detail page: metadata from <c>level.dat</c>, disk size and dimensions, backups, editable
/// world settings, and world operations (play, back up, rename, copy, export, shortcut, delete).
/// </summary>
public sealed partial class WorldViewModel(GameRunner runner, ShortcutService shortcuts, QuickPlaySupport quickPlay) : ObservableObject
{
    private WorldStore? _store;
    private CancellationTokenSource? _measure;
    private readonly SemaphoreSlim _backupsGate = new(1, 1);
    private int _iconGeneration;
    private int _refreshGeneration;
    private int _backupsGeneration;
    private bool _syncingEdit;
    private bool _detached;

    public GameInstance? Instance { get; private set; }
    public string WorldFolder { get; private set; } = "";

    public ObservableCollection<WorldBackupItem> Backups { get; } = [];
    public ObservableCollection<WorldDimensionItem> Dimensions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(Name), nameof(Subtitle), nameof(HasError), nameof(ErrorText), nameof(IsHardcore), nameof(IsSnapshot),
        nameof(CheatsEnabled), nameof(HasSeed), nameof(SeedText), nameof(GameModeText), nameof(DifficultyText),
        nameof(CheatsText), nameof(VersionText), nameof(HasSpawn), nameof(SpawnText), nameof(HasGenerator),
        nameof(GeneratorText), nameof(FolderPath), nameof(FolderNote), nameof(LastPlayed), nameof(LastPlayedTip),
        nameof(WorldTime), nameof(WorldTimeTip), nameof(CanPlay), nameof(CanAct), nameof(CanCopy),
        nameof(CanEditSettings), nameof(CanRestoreOldLevelDat), nameof(ShowNoQuickPlay))]
    public partial WorldInfo? World { get; set; }

    [ObservableProperty] public partial ImageSource? Icon { get; set; }
    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanModify), nameof(CanAct), nameof(CanCopy), nameof(CanEditSettings), nameof(CanRestoreOldLevelDat))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPlay), nameof(CanModify), nameof(CanAct), nameof(CanCopy), nameof(CanEditSettings), nameof(CanRestoreOldLevelDat), nameof(ShowNoQuickPlay))]
    public partial bool IsDeleted { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPlay), nameof(CanModify), nameof(CanEditSettings), nameof(CanRestoreOldLevelDat))]
    public partial bool IsGameRunning { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPlay), nameof(ShowNoQuickPlay))]
    public partial bool CanOpenWorlds { get; set; } = true;

    [ObservableProperty] public partial string? Status { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial UndoOffer? PendingUndo { get; set; }

    // ── Stats ────────────────────────────────────────────────────────────
    [ObservableProperty] public partial string SizeText { get; set; } = "—";
    [ObservableProperty] public partial string? SizeTip { get; set; }
    [ObservableProperty] public partial string BackupCountText { get; set; } = "—";
    [ObservableProperty] public partial string? BackupSizeTip { get; set; }
    [ObservableProperty] public partial bool HasNoBackups { get; set; }
    [ObservableProperty] public partial bool HasDimensions { get; set; }

    // ── Header / Details ─────────────────────────────────────────────────
    public string InstanceName => Instance?.Name ?? "";
    public string Name => World?.Name ?? WorldFolder;
    public bool HasError => World?.Error is not null;
    public string? ErrorText => World?.Error is { } err ? Loc.Format("Worlds_Unreadable", err) : null;
    public bool IsHardcore => World?.Hardcore == true;
    public bool IsSnapshot => World?.IsSnapshot == true;
    public bool CheatsEnabled => World?.CheatsEnabled == true;
    public bool CanModify => !IsGameRunning && !IsDeleted && !IsBusy;
    public bool CanPlay => World is not null && !HasError && !IsDeleted && !IsGameRunning && CanOpenWorlds;
    public bool CanAct => World is not null && !IsDeleted && !IsBusy;
    public bool CanCopy => CanAct && !HasError;
    public bool CanEditSettings => World is not null && !HasError && !IsDeleted && !IsGameRunning && !IsBusy;
    public bool CanRestoreOldLevelDat => World is { HasOldLevelDat: true } && HasError && !IsDeleted && !IsGameRunning && !IsBusy;
    public bool ShowNoQuickPlay => !CanOpenWorlds && World is not null && !HasError && !IsDeleted;

    public string Subtitle
    {
        get
        {
            var parts = new List<string>();
            if (Instance is { Name.Length: > 0 } inst)
                parts.Add(inst.Name);
            if (World is { Error: null } w)
            {
                if (w.Hardcore)
                    parts.Add(Loc.Get("Worlds_Hardcore"));
                else if (w.GameMode is { } mode)
                    parts.Add(Loc.Get("Worlds_Mode" + mode));
                if (w.VersionName is { Length: > 0 } v)
                    parts.Add(v);
            }
            return string.Join("  ·  ", parts);
        }
    }

    public string LastPlayed => World?.LastPlayed is { } t ? Formats.Ago(t) : "—";
    public string? LastPlayedTip => World?.LastPlayed is { } t ? Formats.When(t) : null;

    public string WorldTime
    {
        get
        {
            if (World?.WorldTicks is not { } ticks || ticks <= 0)
                return "—";
            var duration = Formats.Duration(TimeSpan.FromSeconds(ticks / 20.0));
            return duration.Length > 0 ? duration : Loc.Get("World_LessThanMinute");
        }
    }

    public string? WorldTimeTip => World?.DayTime is { } dt ? Loc.Format("World_InGameDay", dt / 24_000) : null;

    public bool HasSeed => World?.Seed is not null;
    public string SeedText => World?.Seed is { } s ? s.ToString(CultureInfo.InvariantCulture) : "—";

    public string GameModeText
    {
        get
        {
            if (World is not { Error: null } w)
                return "—";
            if (w.Hardcore)
                return Loc.Get("Worlds_Hardcore");
            return w.GameMode is { } mode ? Loc.Get("Worlds_Mode" + mode) : "—";
        }
    }

    public string DifficultyText
    {
        get
        {
            if (World?.Difficulty is not { } diff)
                return "—";
            var label = Loc.Get("World_Difficulty" + diff);
            return World.DifficultyLocked ? Loc.Format("World_DifficultyLockedFormat", label) : label;
        }
    }

    public string CheatsText => World is not { Error: null } w ? "—" : Loc.Get(w.CheatsEnabled ? "World_CheatsOn" : "World_CheatsOff");

    public string VersionText
    {
        get
        {
            if (World is not { Error: null } w)
                return "—";
            if (w.VersionName is { Length: > 0 } v)
                return w.DataVersion is { } dv ? Loc.Format("World_VersionWithData", v, dv) : v;
            return w.DataVersion is { } id ? Loc.Format("World_DataVersionOnly", id) : "—";
        }
    }

    public bool HasSpawn => World?.Spawn is not null;

    public string SpawnText => World?.Spawn is { } sp
        ? $"{sp.X.ToString(CultureInfo.InvariantCulture)}, {sp.Y.ToString(CultureInfo.InvariantCulture)}, {sp.Z.ToString(CultureInfo.InvariantCulture)}"
        : "—";

    public bool HasGenerator => !string.IsNullOrEmpty(World?.Generator);

    public string GeneratorText => World?.Generator?.ToLowerInvariant() switch
    {
        null or "" => "—",
        "overworld" or "default" or "normal" => Loc.Get("World_GeneratorDefault"),
        "flat" => Loc.Get("World_GeneratorFlat"),
        "large_biomes" or "largebiomes" => Loc.Get("World_GeneratorLargeBiomes"),
        "amplified" => Loc.Get("World_GeneratorAmplified"),
        "single_biome_surface" => Loc.Get("World_GeneratorSingleBiome"),
        "debug" or "debug_all_block_states" => Loc.Get("World_GeneratorDebug"),
        _ => World!.Generator!,
    };

    public string FolderPath => World?.Path ?? (Instance is null ? "" : Path.Combine(Instance.GameDirectory, "saves", WorldFolder));

    public string FolderNote => World is { } w && !string.Equals(w.FolderName, w.Name, StringComparison.Ordinal)
        ? Loc.Format("Worlds_Folder", w.FolderName)
        : "";

    // ── Settings tab (level.dat edits) ───────────────────────────────────
    [ObservableProperty] public partial string EditName { get; set; } = "";
    [ObservableProperty] public partial int EditGameModeIndex { get; set; }
    [ObservableProperty] public partial int EditDifficultyIndex { get; set; } = 2;
    [ObservableProperty] public partial bool EditDifficultyLocked { get; set; }
    [ObservableProperty] public partial bool EditCheatsEnabled { get; set; }
    [ObservableProperty] public partial bool EditHardcore { get; set; }
    [ObservableProperty] public partial bool HasSettingsChanges { get; set; }
    [ObservableProperty] public partial string? SettingsStatus { get; set; }

    partial void OnEditNameChanged(string value) => MarkSettingsDirty();
    partial void OnEditGameModeIndexChanged(int value) => MarkSettingsDirty();
    partial void OnEditDifficultyIndexChanged(int value) => MarkSettingsDirty();
    partial void OnEditDifficultyLockedChanged(bool value) => MarkSettingsDirty();
    partial void OnEditCheatsEnabledChanged(bool value) => MarkSettingsDirty();
    partial void OnEditHardcoreChanged(bool value) => MarkSettingsDirty();

    private void MarkSettingsDirty()
    {
        if (_syncingEdit)
            return;
        SettingsStatus = null;
        HasSettingsChanges = ComputeSettingsDirty();
    }

    private bool ComputeSettingsDirty()
    {
        if (World is not { Error: null } w)
            return false;
        var trimmed = EditName.Trim();
        if (trimmed.Length == 0)
            return false;
        return trimmed != w.Name
            || EditGameModeIndex != (int)(w.GameMode ?? GameMode.Survival)
            || EditDifficultyIndex != (int)(w.Difficulty ?? WorldDifficulty.Normal)
            || EditDifficultyLocked != w.DifficultyLocked
            || EditCheatsEnabled != w.CheatsEnabled
            || EditHardcore != w.Hardcore;
    }

    private void SyncEditFields(bool force = false)
    {
        if (!force && HasSettingsChanges)
            return;
        _syncingEdit = true;
        try
        {
            if (World is { Error: null } w)
            {
                EditName = w.Name;
                EditGameModeIndex = (int)(w.GameMode ?? GameMode.Survival);
                EditDifficultyIndex = (int)(w.Difficulty ?? WorldDifficulty.Normal);
                EditDifficultyLocked = w.DifficultyLocked;
                EditCheatsEnabled = w.CheatsEnabled;
                EditHardcore = w.Hardcore;
            }
            HasSettingsChanges = false;
        }
        finally
        {
            _syncingEdit = false;
        }
    }

    // ── Lifecycle ────────────────────────────────────────────────────────

    public async Task InitializeAsync(WorldNavigation nav)
    {
        Instance = nav.Instance;
        WorldFolder = nav.WorldFolder;
        _store = new WorldStore(nav.Instance.GameDirectory);
        OnPropertyChanged(nameof(InstanceName));
        runner.ActivityChanged += OnActivityChanged;
        runner.GameEnded += OnGameEnded;
        UpdateActivity();
        _ = LearnCanOpenWorldsAsync(nav.Instance);
        await RefreshAsync();
    }

    public void Detach()
    {
        _detached = true;
        runner.ActivityChanged -= OnActivityChanged;
        runner.GameEnded -= OnGameEnded;
        _measure?.Cancel();
        _iconGeneration++;
        var icon = Icon;
        Icon = null;
        ImageLoader.Release(icon);
    }

    private async Task LearnCanOpenWorldsAsync(GameInstance instance)
    {
        var canOpen = await quickPlay.CanOpenWorldsAsync(instance);
        if (!_detached)
            CanOpenWorlds = canOpen;
    }

    private void OnActivityChanged(object? sender, EventArgs e) => UpdateActivity();

    private void OnGameEnded(object? sender, RunningGame game)
    {
        if (Instance is not { } instance || !string.Equals(game.Instance.Directory, instance.Directory, StringComparison.OrdinalIgnoreCase))
            return;
        _ = RefreshAsync();
    }

    private void UpdateActivity() =>
        IsGameRunning = Instance is not null && runner.Find(Instance) is not null;

    // ── Refresh / Measure / Icon ─────────────────────────────────────────

    [RelayCommand]
    public Task RefreshAsync() => RefreshAsync(forceSyncEdit: false);

    private async Task RefreshAsync(bool forceSyncEdit)
    {
        if (_store is not { } store || _detached)
            return;
        var generation = ++_refreshGeneration;
        IsLoading = true;
        Error = null;
        try
        {
            var info = await Task.Run(() => store.Find(WorldFolder));
            if (_detached || generation != _refreshGeneration)
                return;
            World = info;
            IsDeleted = info is null;
            SyncEditFields(force: forceSyncEdit);
            if (info is not null)
            {
                _ = LoadIconAsync(info.IconPath);
                _ = MeasureAsync(info.Path);
            }
            else
            {
                ReleaseIcon();
                SizeText = "—";
                SizeTip = null;
                Dimensions.Clear();
                HasDimensions = false;
            }
            await LoadBackupsAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (generation == _refreshGeneration)
                Error = ex.Message;
        }
        finally
        {
            if (generation == _refreshGeneration)
                IsLoading = false;
        }
    }

    private async Task LoadIconAsync(string? path)
    {
        var generation = ++_iconGeneration;
        if (path is null)
        {
            ReleaseIcon();
            return;
        }
        var loaded = await ImageLoader.LoadAsync(path, 128);
        if (generation != _iconGeneration || _detached)
        {
            ImageLoader.Release(loaded);
            return;
        }
        var old = Icon;
        Icon = loaded;
        ImageLoader.Release(old);
    }

    private void ReleaseIcon()
    {
        _iconGeneration++;
        var old = Icon;
        Icon = null;
        ImageLoader.Release(old);
    }

    private async Task MeasureAsync(string path)
    {
        if (_detached)
            return;
        _measure?.Cancel();
        var cts = _measure = new CancellationTokenSource();
        var ct = cts.Token;
        if (SizeText == "—")
            SizeText = Loc.Get("Overview_Measuring");
        try
        {
            var (size, dims) = await Task.Run(() => (WorldStore.GetSize(path), WorldStore.GetDimensions(path)), ct);
            if (ct.IsCancellationRequested || _detached)
                return;
            SizeText = Formats.Size(size);
            Dimensions.Clear();
            foreach (var d in dims)
                Dimensions.Add(new WorldDimensionItem(DimensionLabel(d.Id), d.FolderName, Formats.Size(d.Size)));
            HasDimensions = Dimensions.Count > 0;
            SizeTip = Dimensions.Count > 0
                ? string.Join("\n", Dimensions.Select(d => $"{d.Name}: {d.SizeText}"))
                : null;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SizeText = "—";
            SizeTip = null;
        }
    }

    private static string DimensionLabel(string id) => id switch
    {
        "overworld" => Loc.Get("World_DimensionOverworld"),
        "nether" => Loc.Get("World_DimensionNether"),
        "the_end" => Loc.Get("World_DimensionEnd"),
        _ => id,
    };

    private async Task LoadBackupsAsync()
    {
        if (_store is not { } store || _detached)
            return;
        var generation = ++_backupsGeneration;
        await _backupsGate.WaitAsync();
        try
        {
            if (_detached || generation != _backupsGeneration)
                return;
            var list = await Task.Run(() => store.GetBackups(WorldFolder));
            if (_detached || generation != _backupsGeneration)
                return;
            Backups.Clear();
            foreach (var b in list)
                Backups.Add(new WorldBackupItem(b));
            UpdateBackupStats();
        }
        finally
        {
            _backupsGate.Release();
        }
    }

    private void UpdateBackupStats()
    {
        HasNoBackups = Backups.Count == 0;
        BackupCountText = Formats.Count(Backups.Count);
        BackupSizeTip = Backups.Count > 0 ? Formats.Size(Backups.Sum(b => b.Backup.Size)) : null;
    }

    // ── Operations ───────────────────────────────────────────────────────

    [RelayCommand]
    private void Play()
    {
        if (Instance is not { } instance || World is not { } world || !CanPlay)
            return;
        runner.Launch(instance, new QuickPlay(QuickPlayKind.Singleplayer, world.FolderName));
    }

    [RelayCommand]
    public async Task BackupAsync()
    {
        if (_store is not { } store || World is not { } world || !CanAct)
            return;
        IsBusy = true;
        Status = null;
        Error = null;
        try
        {
            var backup = await Task.Run(() => store.Backup(world));
            Status = Loc.Format("Worlds_BackedUp", world.Name, backup.FileName);
            await LoadBackupsAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = Loc.Format("Worlds_BackupFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task RenameAsync()
    {
        if (World is not { } world || !EnsureNotRunning())
            return;
        if (await AskNameAsync(Loc.Get("Worlds_RenameTitle"), world.Name, Loc.Get("Worlds_Rename")) is not { } name || name == world.Name)
            return;
        IsBusy = true;
        Status = null;
        Error = null;
        try
        {
            await Task.Run(() => WorldStore.Rename(world, name));
            await RefreshAsync(forceSyncEdit: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task CopyAsync()
    {
        if (_store is not { } store || World is not { } world || !CanCopy)
            return;
        if (await AskNameAsync(Loc.Get("Worlds_CopyTitle"), Loc.Format("Worlds_CopyName", world.Name), Loc.Get("Worlds_Copy")) is not { } name)
            return;
        IsBusy = true;
        Status = null;
        Error = null;
        try
        {
            await Task.Run(() => store.Copy(world, name));
            Status = Loc.Format("Worlds_Copied", name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ExportAsync(string destinationZipPath)
    {
        if (World is not { } world || !CanAct)
            return;
        IsBusy = true;
        Status = null;
        Error = null;
        try
        {
            await Task.Run(() => WorldStore.ExportZip(world, destinationZipPath));
            Status = Loc.Format("World_Exported", Path.GetFileName(destinationZipPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = Loc.Format("World_ExportFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private Task CreateShortcutAsync() => CreateShortcutAtAsync(null);

    public async Task CreateShortcutAtAsync(Core.Settings.ShortcutLocation? location)
    {
        if (Instance is not { } instance || World is not { } world || !CanPlay)
            return;
        Error = null;
        try
        {
            if (await shortcuts.CreateShortcutAsync(instance, new QuickPlay(QuickPlayKind.Singleplayer, world.FolderName), $"{world.Name} - {instance.Name}", location, ShortcutIconSource.FromFile(world.IconPath)) is { } created)
                Status = ShortcutService.FormatCreated(world.Name, created);
        }
        catch (Exception ex) when (ShortcutService.IsWriteError(ex))
        {
            Error = Loc.Format("Shortcut_Failed", ex.Message);
        }
    }

    public async Task CreateShortcutAdvancedAsync()
    {
        if (Instance is not { } instance || World is not { } world || !CanPlay)
            return;
        Error = null;
        try
        {
            if (await shortcuts.CreateShortcutInteractiveAsync(instance, new QuickPlay(QuickPlayKind.Singleplayer, world.FolderName), $"{world.Name} - {instance.Name}", ShortcutIconSource.FromFile(world.IconPath)) is { } created)
                Status = ShortcutService.FormatCreated(created.Label, created);
        }
        catch (Exception ex) when (ShortcutService.IsWriteError(ex))
        {
            Error = Loc.Format("Shortcut_Failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task RestoreOldLevelDatAsync()
    {
        if (World is not { } world || !EnsureNotRunning())
            return;
        IsBusy = true;
        Status = null;
        Error = null;
        try
        {
            await Task.Run(() => WorldStore.RestoreOldLevelDat(world));
            Status = Loc.Get("World_RestoredOldLevelDat");
            await RefreshAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Error = Loc.Format("World_RestoreOldLevelDatFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        if (World is not { Error: null } world || !EnsureNotRunning() || !HasSettingsChanges)
            return;
        var trimmed = EditName.Trim();
        if (trimmed.Length == 0)
            return;
        IsBusy = true;
        Error = null;
        SettingsStatus = null;
        try
        {
            var update = new WorldSettingsUpdate
            {
                Name = trimmed,
                GameMode = (GameMode)Math.Clamp(EditGameModeIndex, 0, 3),
                Difficulty = (WorldDifficulty)Math.Clamp(EditDifficultyIndex, 0, 3),
                DifficultyLocked = EditDifficultyLocked,
                CheatsEnabled = EditCheatsEnabled,
                Hardcore = EditHardcore,
            };
            await Task.Run(() => WorldStore.UpdateSettings(world, update));
            await RefreshAsync(forceSyncEdit: true);
            SettingsStatus = Loc.Get("Settings_Saved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void ResetSettings()
    {
        SyncEditFields(force: true);
        SettingsStatus = null;
    }

    public async Task DeleteWorldAsync(bool permanent = false)
    {
        if (World is not { } world || IsBusy || !EnsureNotRunning())
            return;
        IsBusy = true;
        try
        {
            if (await StashAsync(world.Path, permanent) is not { } stash)
                return;
            var worldName = world.Name;
            Status = null;
            Error = null;
            await RefreshAsync(forceSyncEdit: true);
            OfferUndo(new UndoOffer(UndoOffer.RemovedText([worldName], permanent), async () =>
            {
                var allBack = await Task.Run(stash.Restore);
                await RefreshAsync(forceSyncEdit: true);
                if (!allBack)
                    Error = Loc.Get("Undo_NotAllBack");
            }, stash.Commit));
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ── Backups ──────────────────────────────────────────────────────────

    public async Task RestoreBackupAsync(WorldBackupItem item)
    {
        if (_store is not { } store || Instance is not { } instance || IsBusy)
            return;
        var backup = item.Backup;
        var existing = store.Find(backup.WorldFolder);
        var asCopy = false;
        if (existing is not null)
        {
            var dialog = Dialogs.Create(
                Loc.Format("Worlds_RestoreTitle", existing.Name),
                Dialogs.Text(Loc.Format("Worlds_RestoreBody", item.Title)),
                primary: Loc.Get("Worlds_RestoreReplace"),
                secondary: Loc.Get("Worlds_RestoreAsCopy"));
            void SyncReplaceEnabled(object? _, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName is nameof(CanModify) or nameof(IsGameRunning) or nameof(IsDeleted) or nameof(IsBusy))
                    dialog.IsPrimaryButtonEnabled = CanModify;
            }
            dialog.IsPrimaryButtonEnabled = CanModify;
            PropertyChanged += SyncReplaceEnabled;
            ContentDialogResult result;
            try
            {
                result = await Dialogs.ShowAsync(dialog);
            }
            finally
            {
                PropertyChanged -= SyncReplaceEnabled;
            }
            if (result == ContentDialogResult.None)
                return;
            asCopy = result == ContentDialogResult.Secondary;
            if (!asCopy && !EnsureNotRunning())
                return;
        }

        if (IsBusy)
            return;
        Status = null;
        Error = null;
        IsBusy = true;
        try
        {
            await Task.Run(() =>
            {
                if (existing is null)
                {
                    store.Restore(backup, backup.WorldFolder);
                    return;
                }
                if (asCopy)
                {
                    var copyFolder = WorldStore.AvailableName(store.SavesDirectory, backup.WorldFolder, "");
                    var path = store.Restore(backup, copyFolder);
                    try
                    {
                        WorldStore.Rename(WorldInfo.Read(path), $"{existing.Name} ({backup.Created.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)})");
                    }
                    catch
                    {
                        TryDeleteDirectory(path);
                        throw;
                    }
                    return;
                }
                // Replace: extract next to it first, stash the current world for rollback, move the new one in, then recycle the old one.
                var staging = WorldStore.AvailableName(store.SavesDirectory, backup.WorldFolder + " restoring", "");
                var staged = store.Restore(backup, staging);
                RemovalStash stash;
                try
                {
                    stash = RemovalStash.Create(instance.GameDirectory, [existing.Path]);
                }
                catch
                {
                    TryDeleteDirectory(staged);
                    throw;
                }
                try
                {
                    Directory.Move(staged, existing.Path);
                }
                catch
                {
                    TryDeleteDirectory(staged);
                    stash.Restore();
                    throw;
                }
                stash.Commit();
            });
            Status = Loc.Format("Worlds_Restored", item.Title);
            await RefreshAsync(forceSyncEdit: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            Error = Loc.Format("Worlds_RestoreFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task DeleteBackupAsync(WorldBackupItem item, bool permanent = false)
    {
        _backupsGeneration++;
        await _backupsGate.WaitAsync();
        RemovalStash? stash;
        try
        {
            if (_detached)
                return;
            _backupsGeneration++;
            if (await StashAsync(item.Backup.Path, permanent) is not { } created)
                return;
            stash = created;
            for (var i = Backups.Count - 1; i >= 0; i--)
            {
                if (string.Equals(Backups[i].Backup.Path, item.Backup.Path, StringComparison.OrdinalIgnoreCase))
                    Backups.RemoveAt(i);
            }
            UpdateBackupStats();
        }
        finally
        {
            _backupsGate.Release();
        }
        OfferUndo(new UndoOffer(UndoOffer.RemovedText([item.Title], permanent), async () =>
        {
            var allBack = await Task.Run(stash.Restore);
            await LoadBackupsAsync();
            if (!allBack)
                Error = Loc.Get("Undo_NotAllBack");
        }, stash.Commit));
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    // ── Folders & helpers ────────────────────────────────────────────────

    [RelayCommand]
    private void OpenFolder()
    {
        var path = FolderPath;
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            return;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
    }

    [RelayCommand]
    private void OpenBackupsFolder()
    {
        if (_store?.BackupsDirectory is not { } path)
            return;
        Directory.CreateDirectory(path);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
    }

    private bool EnsureNotRunning()
    {
        if (!IsGameRunning)
            return true;
        Error = Loc.Get("Worlds_StopFirst");
        return false;
    }

    private void OfferUndo(UndoOffer offer)
    {
        _ = PendingUndo?.CommitAsync();
        offer.Finished += (_, _) =>
        {
            if (PendingUndo == offer)
                PendingUndo = null;
        };
        PendingUndo = offer;
    }

    private async Task<RemovalStash?> StashAsync(string path, bool permanent)
    {
        if (Instance is not { } instance)
            return null;
        try
        {
            return await Task.Run(() => RemovalStash.Create(instance.GameDirectory, [path], permanent));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = ex.Message;
            return null;
        }
    }

    private static async Task<string?> AskNameAsync(string title, string initial, string primary)
    {
        var box = new TextBox { Text = initial, MinWidth = 360, MaxLength = 120 };
        box.Loaded += (_, _) =>
        {
            box.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
            box.SelectAll();
        };
        var dialog = Dialogs.Create(title, box, primary);
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        return await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }
}

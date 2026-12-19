using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fluorite.App.Services;
using Fluorite.Auth.Accounts;
using Fluorite.Core.Instances;

namespace Fluorite.App.ViewModels;

/// <summary>An entry in the per-instance account picker; <see cref="Id"/> null means "use the selected account".</summary>
public sealed record AccountChoice(string? Id, string Label);

public sealed partial class InstanceViewModel(
    GameRunner runner, InstanceRegistry layout, AccountService accounts, ShortcutService shortcuts,
    Core.Versions.VersionRepository versions, LoaderPickerViewModel loaderPicker,
    Core.Java.JavaManager java, SettingsService settings, DeveloperService developer) : ObservableObject
{
    /// <summary>
    /// Its sessions still listed (in Activity), #1 first: each a card on the Sessions tab, opening its own page or
    /// window. The page shows none of them itself; they're all alike.
    /// </summary>
    public ObservableCollection<RunningGame> Sessions { get; } = [];

    [ObservableProperty] public partial bool HasSessions { get; set; }

    /// <summary>The game's own <c>logs/latest.log</c> from before (no session listed): the empty Sessions tab opens it.</summary>
    [ObservableProperty] public partial string? LastLogFile { get; set; }

    [RelayCommand]
    private void OpenLastLog()
    {
        if (LastLogFile is { } path && File.Exists(path))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
    }

    /// <summary>Play, Launch as, Launch another from the header: the page shows the Sessions tab, where it's launching.</summary>
    public event EventHandler? Launched;

    public GameInstance? Instance { get; private set; }

    public ObservableCollection<AccountChoice> AccountChoices { get; } = [];

    // ── Version tab ──────────────────────────────────────────────────────
    public LoaderPickerViewModel LoaderPicker { get; } = loaderPicker;
    public ObservableCollection<string> MinecraftVersions { get; } = [];

    [ObservableProperty] public partial string? SelectedMinecraftVersion { get; set; }
    [ObservableProperty] public partial string? InstanceMinecraftVersion { get; set; }
    [ObservableProperty] public partial bool ShowSnapshots { get; set; }
    [ObservableProperty] public partial string? VersionStatus { get; set; }
    [ObservableProperty] public partial string? InstalledProfile { get; set; }

    partial void OnSelectedMinecraftVersionChanged(string? value) => LoaderPicker.MinecraftVersion = value;

    partial void OnShowSnapshotsChanged(bool value) => _ = LoadMinecraftVersionsAsync();

    private async Task LoadMinecraftVersionsAsync()
    {
        var current = Instance?.Manifest.MinecraftVersion;
        try
        {
            var manifest = await versions.GetManifestAsync();
            var list = manifest.Versions
                .Where(v => v.Type == Core.Versions.VersionTypes.Release || (ShowSnapshots && v.Type == Core.Versions.VersionTypes.Snapshot) || v.Id == current)
                .OrderByDescending(v => v.ParsedReleaseTime)
                .Select(v => v.Id)
                .ToList();
            MinecraftVersions.Clear();
            foreach (var v in list)
                MinecraftVersions.Add(v);
        }
        catch (Exception ex) when (Core.Versions.VersionRepository.IsManifestUnavailable(ex))
        {
            // Just the instance's own version. Thrown from here (async void), it would end the app.
            MinecraftVersions.Clear();
            if (current is not null)
                MinecraftVersions.Add(current);
        }
        SelectedMinecraftVersion = current;
    }

    [RelayCommand]
    private async Task ApplyVersionAsync()
    {
        if (Instance is null || SelectedMinecraftVersion is null || !CanEditVersion)
            return;
        if (LoaderPicker.IsIncomplete)
        {
            VersionStatus = Loc.Get("Loader_PickVersion");
            return;
        }
        if (!CanPlay)
        {
            VersionStatus = Loc.Get("Version_StopFirst");
            return;
        }
        // Another version changes what loads: something to go back to.
        VersionStatus = Loc.Get("Snapshot_Taking");
        await App.Get<SnapshotService>().TakeBeforeUpdateAsync(Instance, Loc.Get("Snapshot_BeforeVersion"));
        LoaderPicker.ApplyTo(Instance.Manifest, SelectedMinecraftVersion);
        await layout.SaveAsync(Instance);
        InstanceMinecraftVersion = Instance.Manifest.MinecraftVersion;
        Item?.Refresh();
        InstalledProfile = null;
        VersionStatus = Loc.Get("Version_Applied");
    }

    /// <summary>The Version tab shows the instance's setup again (after a snapshot put an older one back).</summary>
    public async Task ReloadVersionAsync()
    {
        if (Instance is null)
            return;
        LoaderPicker.Load(Instance.Manifest);
        InstanceMinecraftVersion = Instance.Manifest.MinecraftVersion;
        InstalledProfile = ComponentResolver.PrimaryLoader(Instance.Manifest)?.ProfileId;
        VersionStatus = null;
        await LoadMinecraftVersionsAsync();
    }

    // ── Origin: another launcher's folder, a modpack ─────────────────────
    [ObservableProperty] public partial bool IsExternal { get; set; }
    [ObservableProperty] public partial string? ExternalTitle { get; set; }
    [ObservableProperty] public partial string? ExternalInfo { get; set; }
    [ObservableProperty] public partial bool HasWarnings { get; set; }
    [ObservableProperty] public partial string? WarningsText { get; set; }
    [ObservableProperty] public partial bool IsModpack { get; set; }
    [ObservableProperty] public partial string? PackInfo { get; set; }
    [ObservableProperty] public partial bool CanEditVersion { get; set; } = true;

    private void LoadOrigin()
    {
        if (Instance is null)
            return;
        IsExternal = Instance.IsExternal;
        CanEditVersion = Instance.CanEditComponents;
        if (Instance.Launcher is { } launcher)
        {
            ExternalTitle = Loc.Format("Instance_ExternalTitle", Loc.Get("Launcher_" + launcher));
            ExternalInfo = Loc.Format(Instance.CanEditComponents ? "Instance_ExternalWriteBack" : "Instance_ExternalSidecar", Instance.Directory);
        }
        HasWarnings = Instance.Warnings.Count > 0;
        WarningsText = string.Join("\n", Instance.Warnings);
        RefreshPackInfo();
    }

    public void RefreshPackInfo()
    {
        var state = Instance is null ? null : ModpackInstallService.StateOf(Instance);
        IsModpack = state is not null && state.Format is not Fluorite.Modding.Modpacks.PackFormat.MultiMC;
        PackInfo = state is null ? null : Loc.Format("Instance_PackInfo", state.Name, state.Version ?? "", state.Format switch
        {
            Fluorite.Modding.Modpacks.PackFormat.Modrinth => "Modrinth",
            Fluorite.Modding.Modpacks.PackFormat.CurseForge => "CurseForge",
            Fluorite.Modding.Modpacks.PackFormat.Ftb => "FTB",
            Fluorite.Modding.Modpacks.PackFormat.Technic => "Technic",
            Fluorite.Modding.Modpacks.PackFormat.Packwiz => "packwiz",
            _ => "Prism",
        });
    }

    [ObservableProperty] public partial InstanceItem? Item { get; set; }

    /// <summary>No session is launching or running: Play shows, otherwise Stop.</summary>
    [ObservableProperty] public partial bool CanPlay { get; set; } = true;

    /// <summary>Sessions launching or running.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StopText))]
    public partial int ActiveCount { get; set; }

    /// <summary>"Stop", or "Stop all" with sessions side by side (one alone is stopped from the ▾ menu, its card or its page).</summary>
    public string StopText => Loc.Get(ActiveCount > 1 ? "Instance_StopAll" : "Common_Stop/Text");

    /// <summary>"Launching", "Running", or "2 running": the badge by the name, which shows the Sessions tab.</summary>
    [ObservableProperty] public partial string? RunningText { get; set; }

    /// <summary>Sessions launching or running, in the order they started (for the ▾ menu's Stop entries).</summary>
    public IReadOnlyList<RunningGame> ActiveSessions => Instance is null ? [] : runner.Active(Instance);

    // Settings overrides (empty = inherit global).
    /// <summary>Empty (NaN) uses the global setting, which the box shows as its placeholder.</summary>
    [ObservableProperty] public partial double MaxMemory { get; set; } = double.NaN;
    [ObservableProperty] public partial string? GlobalMemory { get; set; }
    [ObservableProperty] public partial string JvmArguments { get; set; } = "";
    [ObservableProperty] public partial int AccountIndex { get; set; }

    /// <summary>Empty (NaN) uses the global size, which the box shows as its placeholder.</summary>
    [ObservableProperty] public partial double WindowWidth { get; set; } = double.NaN;
    [ObservableProperty] public partial double WindowHeight { get; set; } = double.NaN;
    [ObservableProperty] public partial string? GlobalWindowWidth { get; set; }
    [ObservableProperty] public partial string? GlobalWindowHeight { get; set; }

    // ── Windows on ARM ───────────────────────────────────────────────────

    /// <summary>An ARM64 PC, or <c>--pretend-arm64</c> / Developer Options › Pretend ARM64 (which only shows this UI).</summary>
    public bool IsArm64Pc => Core.Platform.RuntimePlatform.Current.OsArch == Core.Platform.CpuArch.Arm64 || developer.EffectivePretendArm64;

    /// <summary>Reveals developer-only per-instance settings (min memory, game args, wrapper, env vars, dry-run preview).</summary>
    public bool ShowDeveloperInstanceSettings => developer.ShowAdvancedInstanceSettings;

    [ObservableProperty] public partial double MinMemory { get; set; } = double.NaN;
    [ObservableProperty] public partial int FullscreenModeIndex { get; set; }
    [ObservableProperty] public partial string GameArguments { get; set; } = "";
    [ObservableProperty] public partial string WrapperCommand { get; set; } = "";
    [ObservableProperty] public partial string EnvironmentText { get; set; } = "";

    /// <summary>0: native where possible; 1: always x64 emulation.</summary>
    [ObservableProperty] public partial int Arm64ModeIndex { get; set; }
    [ObservableProperty] public partial string? Arm64Explanation { get; set; }
    [ObservableProperty] public partial bool CanChooseArm64Mode { get; set; } = true;

    private Core.Libraries.Arm64Support? _arm64Support;

    /// <summary>How this instance's Minecraft version runs here, from its LWJGL (the vanilla JSON decides it).</summary>
    private async Task LoadArm64Async()
    {
        if (!IsArm64Pc || Instance?.Manifest.MinecraftVersion is not { } minecraft)
            return;
        try
        {
            var json = await versions.GetOrFetchAsync(minecraft);
            _arm64Support = Core.Libraries.Arm64Lwjgl.Classify(json.Libraries ?? []);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or Core.Versions.VersionNotFoundException or System.Text.Json.JsonException)
        {
            _arm64Support = null;
        }
        UpdateArm64Explanation();
    }

    partial void OnArm64ModeIndexChanged(int value) => UpdateArm64Explanation();

    private void UpdateArm64Explanation()
    {
        var minecraft = Instance?.Manifest.MinecraftVersion ?? "";
        CanChooseArm64Mode = _arm64Support is not Core.Libraries.Arm64Support.Emulated;
        Arm64Explanation = Arm64ModeIndex == 1 && CanChooseArm64Mode
            ? Loc.Get("Arm64_EmulateChosen")
            : _arm64Support switch
            {
                Core.Libraries.Arm64Support.Native => Loc.Format("Arm64_Native", minecraft),
                Core.Libraries.Arm64Support.SwappedLwjgl => Loc.Format("Arm64_Swapped", minecraft),
                Core.Libraries.Arm64Support.Emulated => Loc.Format("Arm64_Emulated", minecraft),
                _ => Loc.Get("Arm64_Unknown"),
            };
    }

    /// <summary>"Use the global setting", the runtimes found on this PC, a custom path, "Browse…".</summary>
    public ObservableCollection<JavaChoice> JavaChoices { get; } = [];

    [ObservableProperty] public partial int JavaIndex { get; set; } = -1;

    private async Task LoadJavaChoicesAsync(string? current)
    {
        var global = settings.Current.JavaPath;
        var first = new JavaChoice(null, Loc.Get("Java_UseGlobal"), string.IsNullOrWhiteSpace(global) ? Loc.Get("Java_Automatic") : global);
        IReadOnlyList<Core.Java.JavaInstallation> found;
        try
        {
            found = await java.GetInstallationsAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            found = [];
        }
        JavaIndex = -1;
        JavaIndex = JavaChoice.Fill(JavaChoices, first, found, current);
    }

    partial void OnJavaIndexChanged(int oldValue, int newValue)
    {
        if (newValue >= 0 && newValue < JavaChoices.Count && JavaChoices[newValue].IsBrowse)
            _ = BrowseJavaAsync(oldValue);
    }

    private async Task BrowseJavaAsync(int previous)
    {
        var picked = await JavaChoice.PickAsync();
        // Back to the previous entry first: adding before "Browse…" would otherwise move the selection onto it again.
        JavaIndex = previous >= 0 && previous < JavaChoices.Count && !JavaChoices[previous].IsBrowse ? previous : 0;
        if (picked is not null)
            JavaIndex = JavaChoice.Add(JavaChoices, picked);
    }
    [ObservableProperty] public partial string? SaveStatus { get; set; }

    public async Task InitializeAsync(InstanceItem item)
    {
        Item = item;
        Instance = item.Instance;
        InstanceMinecraftVersion = Instance.Manifest.MinecraftVersion;
        // Removals an earlier run left waiting for Undo (it closed or crashed first) become final.
        var gameDirectory = Instance.GameDirectory;
        _ = Task.Run(() => Services.RemovalStash.CommitLeftovers(gameDirectory));
        var s = Instance.Manifest.Settings;
        MaxMemory = s.MaxMemoryMb ?? double.NaN;
        MinMemory = s.MinMemoryMb ?? double.NaN;
        GlobalMemory = settings.Current.AutoMemory
            ? Loc.Get("Instance_MemoryAutomatic")
            : settings.Current.MaxMemoryMb.ToString(System.Globalization.CultureInfo.CurrentCulture);
        JvmArguments = s.JvmArguments ?? "";
        GameArguments = s.GameArguments ?? "";
        WrapperCommand = s.WrapperCommand ?? "";
        EnvironmentText = Core.Settings.DeveloperSettings.FormatEnvironmentText(s.Environment);
        FullscreenModeIndex = s.Fullscreen switch { false => 1, true => 2, null => 0 };
        WindowWidth = s.WindowWidth ?? double.NaN;
        WindowHeight = s.WindowHeight ?? double.NaN;
        GlobalWindowWidth = settings.Current.WindowWidth.ToString(System.Globalization.CultureInfo.CurrentCulture);
        GlobalWindowHeight = settings.Current.WindowHeight.ToString(System.Globalization.CultureInfo.CurrentCulture);
        _ = LoadJavaChoicesAsync(s.JavaPath);
        Arm64ModeIndex = s.Arm64Mode == Core.Libraries.Arm64Mode.Emulate ? 1 : 0;
        _ = LoadArm64Async();
        runner.ActivityChanged += OnActivityChanged; // Every session's: Play/Stop, the badge and the list are the instance's.
        UpdateState();
        LoadOrigin();

        AccountChoices.Clear();
        AccountChoices.Add(new AccountChoice(null, Loc.Get("Account_UseSelected")));
        foreach (var a in await accounts.GetAccountsAsync())
            AccountChoices.Add(new AccountChoice(a.Id, $"{a.PlayerName} ({(a.Kind == AccountKind.Microsoft ? Loc.Get("Account_KindMicrosoft") : Loc.Get("Account_KindOffline"))})"));
        var index = AccountChoices.ToList().FindIndex(c => c.Id is not null && c.Id == s.DefaultAccountId);
        AccountIndex = index < 0 ? 0 : index;

        LoaderPicker.Load(Instance.Manifest);
        InstanceMinecraftVersion = Instance.Manifest.MinecraftVersion;
        InstalledProfile = ComponentResolver.PrimaryLoader(Instance.Manifest)?.ProfileId;
        await LoadMinecraftVersionsAsync();
    }

    /// <summary>Any game's status changed (this page's among them): raised on the UI thread.</summary>
    private void OnActivityChanged(object? sender, EventArgs e) => UpdateState();

    /// <summary>The page is gone: the games outlive it, and mustn't keep updating it.</summary>
    public void Detach() => runner.ActivityChanged -= OnActivityChanged;

    /// <summary>A game is running (the badge by the name is green; only launching, it's the accent's).</summary>
    [ObservableProperty] public partial bool IsGameRunning { get; set; }

    [ObservableProperty] public partial bool IsLaunching { get; set; }

    /// <summary>The sessions were listed once already (with the instance loaded).</summary>
    private bool _sessionsKnown;

    private void UpdateState()
    {
        // The instance: any copy.
        var active = ActiveSessions;
        ActiveCount = active.Count;
        CanPlay = active.Count == 0;
        var running = active.Count(g => g.IsRunning);
        IsGameRunning = running > 0;
        IsLaunching = active.Count > 0 && running == 0;
        RunningText = running > 1 ? Loc.Format("Instance_RunningCount", running)
            : Loc.Get(running == 1 ? "Instance_RunningBadge/Text" : "Session_StateLaunching");
        if (Instance is not null)
            CollectionSync.Sync(Sessions, runner.SessionsOf(Instance));
        // The last log is looked for as the list empties (or the page opens), not at every other game's download tick.
        var hadSessions = _sessionsKnown && HasSessions;
        HasSessions = Sessions.Count > 0;
        if (!HasSessions && (hadSessions || !_sessionsKnown) && Instance is not null)
        {
            var path = Path.Combine(Instance.GameDirectory, "logs", "latest.log");
            LastLogFile = File.Exists(path) ? path : null;
        }
        _sessionsKnown = Instance is not null;
        if (Item is not null)
            Item.IsRunning = !CanPlay;
    }

    [RelayCommand]
    private void Play()
    {
        Launch(null);
        Launched?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Starts the instance, optionally straight into a world or server (Quick Play).</summary>
    public void Launch(Core.Launch.QuickPlay? quickPlay)
    {
        if (Instance is not null)
            runner.Launch(Instance, quickPlay);
    }

    /// <summary>Plays as <paramref name="accountId"/> this once ("Launch as"); the instance's default is unchanged.</summary>
    public void LaunchAs(string accountId)
    {
        if (Instance is null)
            return;
        runner.Launch(Instance, accountId: accountId);
        Launched?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Another session alongside the running one(s), as <paramref name="accountId"/> or the usual account.</summary>
    public void LaunchAnother(string? accountId = null)
    {
        if (Instance is null)
            return;
        runner.LaunchAnother(Instance, accountId);
        Launched?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Stops every copy (the one, usually).</summary>
    [RelayCommand]
    private void Stop()
    {
        foreach (var game in ActiveSessions)
            game.Stop();
    }

    [RelayCommand]
    private Task CreateShortcutAsync() => CreateShortcutAtAsync(null);

    public Task CreateShortcutAtAsync(Core.Settings.ShortcutLocation? location) =>
        RunShortcutAsync(instance => shortcuts.CreateShortcutAsync(instance, locationOverride: location));

    public Task CreateShortcutAdvancedAsync() =>
        RunShortcutAsync(instance => shortcuts.CreateShortcutInteractiveAsync(instance));

    private async Task RunShortcutAsync(Func<GameInstance, Task<ShortcutResult?>> create)
    {
        if (Instance is not { } instance)
            return;
        try
        {
            if (await create(instance) is { } created)
                SaveStatus = ShortcutService.FormatCreated(created.Label, created);
        }
        catch (Exception ex) when (ShortcutService.IsWriteError(ex))
        {
            SaveStatus = Loc.Format("Shortcut_Failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        if (Instance is null)
            return;
        var s = Instance.Manifest.Settings;
        s.MaxMemoryMb = double.IsNaN(MaxMemory) ? null : (int)MaxMemory;
        s.JvmArguments = Core.Launch.CommandLine.ToSingleLine(JvmArguments);
        if (ShowDeveloperInstanceSettings)
        {
            s.MinMemoryMb = double.IsNaN(MinMemory) ? null : (int)MinMemory;
            s.Fullscreen = FullscreenModeIndex switch { 1 => false, 2 => true, _ => null };
            s.GameArguments = Core.Launch.CommandLine.ToSingleLine(GameArguments);
            s.WrapperCommand = Core.Launch.CommandLine.ToSingleLine(WrapperCommand);
            s.Environment = Core.Settings.DeveloperSettings.ParseEnvironmentText(EnvironmentText);
        }
        s.WindowWidth = double.IsNaN(WindowWidth) ? null : (int)WindowWidth;
        s.WindowHeight = double.IsNaN(WindowHeight) ? null : (int)WindowHeight;
        if (JavaIndex >= 0 && JavaIndex < JavaChoices.Count && !JavaChoices[JavaIndex].IsBrowse)
            s.JavaPath = JavaChoices[JavaIndex].Path; // Until the list has loaded, the saved one stays.
        if (IsArm64Pc)
            s.Arm64Mode = Arm64ModeIndex == 1 ? Core.Libraries.Arm64Mode.Emulate : null;
        s.DefaultAccountId = AccountIndex > 0 && AccountIndex < AccountChoices.Count ? AccountChoices[AccountIndex].Id : null;
        await layout.SaveAsync(Instance);
        SaveStatus = Loc.Get("Settings_Saved");
    }

    /// <summary>Refreshes the Settings tab fields from the current instance and launcher settings (e.g. after applying a config template).</summary>
    public async Task ReloadSettingsFromInstanceAsync()
    {
        if (Instance is null)
            return;
        if (await layout.GetAsync(Instance.Id) is { } fresh)
        {
            Core.Settings.ConfigTemplateEngine.CopyInPlace(fresh.Manifest.Settings, Instance.Manifest.Settings);
        }
        var s = Instance.Manifest.Settings;
        MaxMemory = s.MaxMemoryMb ?? double.NaN;
        MinMemory = s.MinMemoryMb ?? double.NaN;
        GlobalMemory = settings.Current.AutoMemory
            ? Loc.Get("Instance_MemoryAutomatic")
            : settings.Current.MaxMemoryMb.ToString(System.Globalization.CultureInfo.CurrentCulture);
        JvmArguments = s.JvmArguments ?? "";
        GameArguments = s.GameArguments ?? "";
        WrapperCommand = s.WrapperCommand ?? "";
        EnvironmentText = Core.Settings.DeveloperSettings.FormatEnvironmentText(s.Environment);
        FullscreenModeIndex = s.Fullscreen switch { false => 1, true => 2, null => 0 };
        WindowWidth = s.WindowWidth ?? double.NaN;
        WindowHeight = s.WindowHeight ?? double.NaN;
        GlobalWindowWidth = settings.Current.WindowWidth.ToString(System.Globalization.CultureInfo.CurrentCulture);
        GlobalWindowHeight = settings.Current.WindowHeight.ToString(System.Globalization.CultureInfo.CurrentCulture);
        Arm64ModeIndex = s.Arm64Mode == Core.Libraries.Arm64Mode.Emulate ? 1 : 0;
        if (AccountChoices.Count > 0)
        {
            var index = AccountChoices.ToList().FindIndex(c => c.Id is not null && c.Id == s.DefaultAccountId);
            AccountIndex = index < 0 ? 0 : index;
        }
        await LoadJavaChoicesAsync(s.JavaPath);
        OnPropertyChanged(nameof(IsArm64Pc));
        if (IsArm64Pc)
            await LoadArm64Async();
        OnPropertyChanged(nameof(ShowDeveloperInstanceSettings));
        SaveStatus = null;
    }

    public Task<(Core.Launch.PreparedLaunch Prepared, string RedactedCommand)> PrepareDryRunAsync(CancellationToken ct = default) =>
        Instance is null
            ? throw new InvalidOperationException("No instance loaded.")
            : runner.PrepareDryRunAsync(Instance, ct);
}

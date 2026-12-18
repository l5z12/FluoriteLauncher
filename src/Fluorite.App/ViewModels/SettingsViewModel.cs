using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fluorite.App.Services;
using Fluorite.Core;
using Fluorite.Core.Java;
using Fluorite.Core.Net;

namespace Fluorite.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settings;
    private readonly JavaManager _java;
    private bool _loading;

    private readonly DiscordService _discord;
    private readonly DeveloperService _developer;
    private readonly ShortcutService _shortcuts;

    public SettingsViewModel(SettingsService settings, JavaManager java, DiscordService discord, DeveloperService developer, ShortcutService shortcuts)
    {
        _settings = settings;
        _java = java;
        _discord = discord;
        _developer = developer;
        _shortcuts = shortcuts;
        SyncFromCurrent();
    }

    /// <summary>Reloads all view-model properties from <see cref="SettingsService.Current"/> without re-saving.</summary>
    public void SyncFromCurrent(bool markRestartRequired = false)
    {
        _loading = true;
        try
        {
            var s = _settings.Current;
            ShowDiscordPresence = s.ShowDiscordPresence;
            DownloadSourceIndex = Math.Clamp((int)s.DownloadSource, 0, 2);
            MaxParallelDownloads = s.MaxParallelDownloads;
            ShowDownloadDetails = s.ShowDownloadDetails;
            MaxMemoryMb = s.MaxMemoryMb;
            JvmArguments = s.JvmArguments ?? "";
            // The default shows as the empty box's placeholder, so a box with a number in it is always a change.
            WindowWidth = s.WindowWidth == DefaultWidth ? double.NaN : s.WindowWidth;
            WindowHeight = s.WindowHeight == DefaultHeight ? double.NaN : s.WindowHeight;
            ThemeIndex = s.Theme switch { "Light" => 1, "Dark" => 2, _ => 0 };
            var iconColor = Core.Instances.IconColors.Normalize(s.IconColor);
            IconColorIndex = iconColor switch
            {
                null or Core.Instances.IconColors.Brand => 0,
                Core.Instances.IconColors.Accent => 1,
                Core.Instances.IconColors.Transparent => 2,
                _ => 3,
            };
            IconCustomColor = IconColorIndex == 3 ? iconColor! : DefaultCustomIconColor;
            LanguageIndex = Array.IndexOf(s_languages, s.Language) is var li and >= 0 ? li : 0;
            OnGameStartIndex = Math.Clamp((int)s.OnGameStart, 0, 3);
            HomeLoadingIndex = Math.Clamp((int)s.HomeLoading, 0, 2);
            VersionCardClickIndex = Math.Clamp((int)s.VersionCardClick, 0, 2);
            ConfirmPermanentDeleteIndex = Math.Clamp((int)s.ConfirmPermanentDelete, 0, 2);
            SyncShortcutSettingsFromCurrent();
            LauncherWindowIndex = Math.Clamp((int)s.LauncherWindow, 0, 2);
            LauncherWidth = s.LauncherWidth == DefaultLauncherWidth ? double.NaN : s.LauncherWidth;
            LauncherHeight = s.LauncherHeight == DefaultLauncherHeight ? double.NaN : s.LauncherHeight;
            CloseToTray = s.CloseToTray;
            ShowLogOnCrash = s.ShowLogOnCrash;
            OpenGameLogInIndex = Math.Clamp((int)s.OpenGameLogIn, 0, 1);
            ShowLogOnLaunch = s.ShowLogOnLaunch;
            CloseLogWindowOnExit = s.CloseLogWindowOnExit;
            RememberSessions = s.RememberSessions;
            ReattachRunningGames = s.ReattachRunningGames;
            RememberFinishedSessions = s.RememberFinishedSessions;
            SessionHistoryLimit = s.SessionHistoryLimit == DefaultSessionHistoryLimit ? double.NaN : s.SessionHistoryLimit;
            SessionRetentionDays = s.SessionRetentionDays == DefaultSessionRetentionDays ? double.NaN : s.SessionRetentionDays;
            RestoreSessionWindows = s.RestoreSessionWindows;
            NotifyOnGameExit = s.NotifyOnGameExit;
            CheckModsBeforeLaunch = s.CheckModsBeforeLaunch;
            FixModProblems = s.FixModProblems;
            SnapshotBeforeUpdates = s.SnapshotBeforeUpdates;
            ExportLocalOnly = s.ExportLocalOnly;
            ShowLoaderAvailability = s.ShowLoaderAvailability;
            AutoBackupWorlds = s.AutoBackupWorlds;
            AutoBackupsToKeep = s.AutoBackupsToKeep;
            LogRetentionDays = s.LogRetentionDays == DefaultLogRetention ? double.NaN : s.LogRetentionDays;
            AutoMemory = s.AutoMemory;
            JvmPresetIndex = Math.Clamp((int)s.JvmPreset, 0, 2);
            GpuPreferenceIndex = Math.Clamp((int)s.GpuPreference, 0, 2);
            PriorityIndex = Math.Max(0, Array.IndexOf(s_priorities, s.ProcessPriority));

            if (JavaChoices.Count > 0)
            {
                _fillingJava = true;
                try
                {
                    var match = JavaChoice.IndexOf(JavaChoices, s.JavaPath);
                    if (match < 0 && !string.IsNullOrWhiteSpace(s.JavaPath))
                    {
                        var trimmed = s.JavaPath.Trim().Trim('"');
                        var at = JavaChoices[^1].IsBrowse ? JavaChoices.Count - 1 : JavaChoices.Count;
                        JavaChoices.Insert(at, new JavaChoice(trimmed, trimmed, Loc.Get("Java_CustomPath")));
                        match = at;
                    }
                    JavaIndex = Math.Max(0, match);
                }
                finally
                {
                    _fillingJava = false;
                }
            }
        }
        finally
        {
            _loading = false;
        }
        OnPropertyChanged(nameof(ManualMemory));
        OnPropertyChanged(nameof(MemorySizeText));
        OnPropertyChanged(nameof(CustomLauncherSize));
        OnPropertyChanged(nameof(IsDefaultLauncherSize));
        RefreshDeveloperState();
        if (markRestartRequired)
            RestartRequired = true;
    }

    // ── Performance ──────────────────────────────────────────────────────

    /// <summary>Priority choices in the order the combo box lists them.</summary>
    private static readonly Core.Launch.GameProcessPriority[] s_priorities =
    [
        Core.Launch.GameProcessPriority.BelowNormal,
        Core.Launch.GameProcessPriority.Normal,
        Core.Launch.GameProcessPriority.AboveNormal,
        Core.Launch.GameProcessPriority.High,
    ];

    [ObservableProperty] public partial bool AutoMemory { get; set; }
    [ObservableProperty] public partial int JvmPresetIndex { get; set; }
    [ObservableProperty] public partial int GpuPreferenceIndex { get; set; }
    [ObservableProperty] public partial int PriorityIndex { get; set; }

    public bool ManualMemory => !AutoMemory;

    /// <summary>What automatic memory gives on this PC, for vanilla and for a modpack.</summary>
    public static string AutoMemoryHint
    {
        get
        {
            var system = Core.Launch.MemoryAdvisor.SystemMemoryMb;
            return Loc.Format("Settings_AutoMemoryHint", (system + 512) / 1024,
                Core.Launch.MemoryAdvisor.Recommend(system, 0), Core.Launch.MemoryAdvisor.Recommend(system, 100));
        }
    }

    partial void OnAutoMemoryChanged(bool value)
    {
        Persist(s => s.AutoMemory = value);
        OnPropertyChanged(nameof(ManualMemory));
    }

    partial void OnJvmPresetIndexChanged(int value) => Persist(s => s.JvmPreset = (Core.Launch.JvmPreset)Math.Clamp(value, 0, 2));
    partial void OnGpuPreferenceIndexChanged(int value) => Persist(s => s.GpuPreference = (Core.Launch.GpuPreference)Math.Clamp(value, 0, 2));
    partial void OnPriorityIndexChanged(int value) => Persist(s => s.ProcessPriority = s_priorities[Math.Clamp(value, 0, s_priorities.Length - 1)]);

    /// <summary>Index 0 follows Windows; the rest are the shipped UI languages.</summary>
    private static readonly string?[] s_languages = [null, "en-US", "zh-Hans"];

    /// <summary>The language choices in the order the combo boxes list them (Settings, the welcome screen).</summary>
    public static IReadOnlyList<string?> Languages => s_languages;

    [ObservableProperty] public partial int LanguageIndex { get; set; }
    [ObservableProperty] public partial int OnGameStartIndex { get; set; }
    [ObservableProperty] public partial bool CloseToTray { get; set; }
    [ObservableProperty] public partial bool ShowLogOnCrash { get; set; }

    /// <summary>0: in the launcher (the instance's page, or a copy's own); 1: in a window of its own.</summary>
    [ObservableProperty] public partial int OpenGameLogInIndex { get; set; }
    [ObservableProperty] public partial bool ShowLogOnLaunch { get; set; }
    [ObservableProperty] public partial bool CloseLogWindowOnExit { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfigureFinishedSessions))]
    public partial bool RememberSessions { get; set; }
    [ObservableProperty] public partial bool ReattachRunningGames { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfigureFinishedSessions))]
    public partial bool RememberFinishedSessions { get; set; }
    [ObservableProperty] public partial double SessionHistoryLimit { get; set; }
    [ObservableProperty] public partial double SessionRetentionDays { get; set; }
    [ObservableProperty] public partial bool RestoreSessionWindows { get; set; }
    [ObservableProperty] public partial bool NotifyOnGameExit { get; set; }

    public bool CanConfigureFinishedSessions => RememberSessions && RememberFinishedSessions;

    private const int DefaultSessionHistoryLimit = Core.Settings.LauncherSettings.DefaultSessionHistoryLimit;
    private const int DefaultSessionRetentionDays = Core.Settings.LauncherSettings.DefaultSessionRetentionDays;

    public static string DefaultSessionHistoryLimitText => DefaultSessionHistoryLimit.ToString(System.Globalization.CultureInfo.CurrentCulture);
    public static string DefaultSessionRetentionDaysText => DefaultSessionRetentionDays.ToString(System.Globalization.CultureInfo.CurrentCulture);
    [ObservableProperty] public partial bool CheckModsBeforeLaunch { get; set; }
    [ObservableProperty] public partial bool FixModProblems { get; set; }
    [ObservableProperty] public partial bool SnapshotBeforeUpdates { get; set; }

    /// <summary>Exported modpacks copy every file in instead of linking (each export can change it under Advanced).</summary>
    [ObservableProperty] public partial bool ExportLocalOnly { get; set; }
    [ObservableProperty] public partial bool ShowLoaderAvailability { get; set; }

    /// <summary>Raised when a setting affecting the tray icon changes.</summary>
    public event EventHandler? TrayRelevantChanged;

    partial void OnLanguageIndexChanged(int value) =>
        Persist(s => s.Language = s_languages[Math.Clamp(value, 0, s_languages.Length - 1)], restart: true);

    /// <summary>Settings › While Home loads, in <see cref="Core.Settings.HomeLoadingStyle"/>'s order.</summary>
    [ObservableProperty] public partial int HomeLoadingIndex { get; set; }

    partial void OnHomeLoadingIndexChanged(int value) =>
        Persist(s => s.HomeLoading = (Core.Settings.HomeLoadingStyle)Math.Clamp(value, 0, 2));

    /// <summary>Settings › Clicking a version card, in <see cref="Core.Settings.VersionCardAction"/>'s order.</summary>
    [ObservableProperty] public partial int VersionCardClickIndex { get; set; }

    partial void OnVersionCardClickIndexChanged(int value) =>
        Persist(s => s.VersionCardClick = (Core.Settings.VersionCardAction)Math.Clamp(value, 0, 2));

    /// <summary>Settings › Deleting instances for good, in <see cref="Core.Settings.PermanentDeleteConfirm"/>'s order.</summary>
    [ObservableProperty] public partial int ConfirmPermanentDeleteIndex { get; set; }

    partial void OnConfirmPermanentDeleteIndexChanged(int value) =>
        Persist(s => s.ConfirmPermanentDelete = (Core.Settings.PermanentDeleteConfirm)Math.Clamp(value, 0, 2));

    // ── Launcher window ──────────────────────────────────────────────────

    private const int DefaultLauncherWidth = Core.Settings.LauncherSettings.DefaultLauncherWidth;
    private const int DefaultLauncherHeight = Core.Settings.LauncherSettings.DefaultLauncherHeight;

    /// <summary>Settings › Launcher window size, in <see cref="Core.Settings.LauncherWindowMode"/>'s order.</summary>
    [ObservableProperty] public partial int LauncherWindowIndex { get; set; }

    /// <summary>In DIPs; empty (NaN) is the default, shown as the placeholder.</summary>
    [ObservableProperty] public partial double LauncherWidth { get; set; }

    [ObservableProperty] public partial double LauncherHeight { get; set; }

    public bool CustomLauncherSize => LauncherWindowIndex == (int)Core.Settings.LauncherWindowMode.Custom;

    public static string DefaultLauncherWidthText => DefaultLauncherWidth.ToString(System.Globalization.CultureInfo.CurrentCulture);
    public static string DefaultLauncherHeightText => DefaultLauncherHeight.ToString(System.Globalization.CultureInfo.CurrentCulture);
    public static double MinLauncherWidth => Core.Settings.LauncherSettings.MinLauncherWidth;
    public static double MinLauncherHeight => Core.Settings.LauncherSettings.MinLauncherHeight;

    /// <summary>A size was typed: the window takes it now, so the size is seen as it's set (width, height in DIPs).</summary>
    public event EventHandler<(int Width, int Height)>? LauncherSizeChanged;

    private bool _takingWindowSize;

    partial void OnLauncherWindowIndexChanged(int value)
    {
        Persist(s => s.LauncherWindow = (Core.Settings.LauncherWindowMode)Math.Clamp(value, 0, 2));
        OnPropertyChanged(nameof(CustomLauncherSize));
    }

    partial void OnLauncherWidthChanged(double value) =>
        SetLauncherSize(s => s.LauncherWidth = double.IsNaN(value) ? DefaultLauncherWidth : Math.Max((int)MinLauncherWidth, (int)value));

    partial void OnLauncherHeightChanged(double value) =>
        SetLauncherSize(s => s.LauncherHeight = double.IsNaN(value) ? DefaultLauncherHeight : Math.Max((int)MinLauncherHeight, (int)value));

    private void SetLauncherSize(Action<Core.Settings.LauncherSettings> apply)
    {
        if (_loading)
            return;
        Persist(apply);
        if (!_takingWindowSize)
            LauncherSizeChanged?.Invoke(this, (_settings.Current.LauncherWidth, _settings.Current.LauncherHeight));
    }

    /// <summary>Reset size: the boxes go back to the default (empty). The window is reset by the page, centred.</summary>
    public void ClearLauncherSize() => TakeLauncherSize(DefaultLauncherWidth, DefaultLauncherHeight);

    /// <summary>The custom size is the default one (both boxes empty).</summary>
    public bool IsDefaultLauncherSize => double.IsNaN(LauncherWidth) && double.IsNaN(LauncherHeight);

    /// <summary>"Use current size": the boxes take the window's size, and the window stays as it is (maximized too).</summary>
    public void TakeLauncherSize(int width, int height)
    {
        _takingWindowSize = true;
        try
        {
            LauncherWidth = Math.Max(width, (int)MinLauncherWidth) is var w && w == DefaultLauncherWidth ? double.NaN : w;
            LauncherHeight = Math.Max(height, (int)MinLauncherHeight) is var h && h == DefaultLauncherHeight ? double.NaN : h;
        }
        finally
        {
            _takingWindowSize = false;
        }
    }

    partial void OnOnGameStartIndexChanged(int value)
    {
        Persist(s => s.OnGameStart = (Core.Settings.GameStartBehavior)Math.Clamp(value, 0, 3));
        TrayRelevantChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnCloseToTrayChanged(bool value)
    {
        Persist(s => s.CloseToTray = value);
        TrayRelevantChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnShowLogOnCrashChanged(bool value) => Persist(s => s.ShowLogOnCrash = value);
    partial void OnOpenGameLogInIndexChanged(int value) => Persist(s => s.OpenGameLogIn = (Core.Settings.GameLogPlace)Math.Clamp(value, 0, 1));
    partial void OnShowLogOnLaunchChanged(bool value) => Persist(s => s.ShowLogOnLaunch = value);
    partial void OnCloseLogWindowOnExitChanged(bool value) => Persist(s => s.CloseLogWindowOnExit = value);
    partial void OnRememberSessionsChanged(bool value)
    {
        Persist(s => s.RememberSessions = value);
        if (!_loading && !value)
            App.Get<GameRunner>().CleanupOnOptOut();
    }
    partial void OnReattachRunningGamesChanged(bool value) => Persist(s => s.ReattachRunningGames = value);
    partial void OnRememberFinishedSessionsChanged(bool value) => Persist(s => s.RememberFinishedSessions = value);
    partial void OnRestoreSessionWindowsChanged(bool value) => Persist(s => s.RestoreSessionWindows = value);

    partial void OnSessionHistoryLimitChanged(double value)
    {
        var limit = DefaultSessionHistoryLimit;
        if (!double.IsNaN(value))
        {
            limit = Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero),
                Core.Settings.LauncherSettings.MinSessionHistoryLimit, Core.Settings.LauncherSettings.MaxSessionHistoryLimit);
            if (value != limit)
            {
                SessionHistoryLimit = limit;
                return;
            }
        }
        Persist(s => s.SessionHistoryLimit = limit);
    }

    partial void OnSessionRetentionDaysChanged(double value)
    {
        var days = DefaultSessionRetentionDays;
        if (!double.IsNaN(value))
        {
            days = Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero),
                Core.Settings.LauncherSettings.MinSessionRetentionDays, Core.Settings.LauncherSettings.MaxSessionRetentionDays);
            if (value != days)
            {
                SessionRetentionDays = days;
                return;
            }
        }
        Persist(s => s.SessionRetentionDays = days);
    }

    partial void OnNotifyOnGameExitChanged(bool value) => Persist(s => s.NotifyOnGameExit = value);

    /// <summary>Only builds with a Discord application can show Rich Presence; the setting is hidden otherwise.</summary>
    public bool DiscordAvailable => _discord.IsAvailable;

    [ObservableProperty] public partial bool ShowDiscordPresence { get; set; }

    partial void OnShowDiscordPresenceChanged(bool value)
    {
        Persist(s => s.ShowDiscordPresence = value);
        if (!_loading)
            _discord.Update(); // Shows or clears it right away for a game already running.
    }
    partial void OnCheckModsBeforeLaunchChanged(bool value) => Persist(s => s.CheckModsBeforeLaunch = value);
    partial void OnFixModProblemsChanged(bool value) => Persist(s => s.FixModProblems = value);
    partial void OnSnapshotBeforeUpdatesChanged(bool value) => Persist(s => s.SnapshotBeforeUpdates = value);

    partial void OnExportLocalOnlyChanged(bool value) => Persist(s => s.ExportLocalOnly = value);
    partial void OnShowLoaderAvailabilityChanged(bool value) => Persist(s => s.ShowLoaderAvailability = value);

    [ObservableProperty] public partial bool ShowDownloadDetails { get; set; }

    partial void OnShowDownloadDetailsChanged(bool value) => Persist(s => s.ShowDownloadDetails = value);

    [ObservableProperty] public partial bool AutoBackupWorlds { get; set; }
    [ObservableProperty] public partial double AutoBackupsToKeep { get; set; }

    partial void OnAutoBackupWorldsChanged(bool value) => Persist(s => s.AutoBackupWorlds = value);

    partial void OnAutoBackupsToKeepChanged(double value)
    {
        if (!double.IsNaN(value))
            Persist(s => s.AutoBackupsToKeep = Math.Clamp((int)value, 1, 100));
    }

    private const int DefaultLogRetention = Core.Settings.LauncherSettings.DefaultLogRetentionDays;

    /// <summary>Placeholder for the log box: an empty box means the default.</summary>
    public static string DefaultLogRetentionText => DefaultLogRetention.ToString(System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>Days Fluorite keeps its own logs; NaN (an empty box) is the default.</summary>
    [ObservableProperty] public partial double LogRetentionDays { get; set; }

    partial void OnLogRetentionDaysChanged(double value)
    {
        var days = DefaultLogRetention;
        if (!double.IsNaN(value))
        {
            days = Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero), Core.Diagnostics.LogRetention.MinDays, Core.Diagnostics.LogRetention.MaxDays);
            if (value != days)
            {
                LogRetentionDays = days; // Show whole days, as saved; this comes back here with them.
                return;
            }
        }
        if (days != _settings.Current.LogRetentionDays)
            Persist(s => s.LogRetentionDays = days, restart: true); // The log file sink reads it at startup.
    }

    [RelayCommand]
    private static void OpenLogsFolder()
    {
        Directory.CreateDirectory(AppPaths.LogsDir);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppPaths.LogsDir) { UseShellExecute = true });
    }

    public string DataRoot => AppPaths.DataRoot;
    public string Version => FluoriteInfo.Version;
    public static string BuildBadge => DeveloperService.BuildBuildBadge();
    public bool DeveloperOptionsUnlocked => _developer.IsEnabled;

    public string DeveloperSummary
    {
        get
        {
            var count = _developer.ActiveOverrideCount;
            return count == 0
                ? Loc.Get("Dev_ActiveOverridesNone")
                : Loc.Format("Dev_ActiveOverridesCount", count);
        }
    }

    public void UnlockDeveloperOptions()
    {
        _developer.Unlock();
        RefreshDeveloperState();
    }

    public void RefreshDeveloperState()
    {
        OnPropertyChanged(nameof(DeveloperOptionsUnlocked));
        OnPropertyChanged(nameof(DeveloperSummary));
    }

    // ── About ────────────────────────────────────────────────────────────

    public static string CloneCommand => $"git clone {FluoriteInfo.ProjectUrl}";
    public static Uri IssuesUri { get; } = new($"{FluoriteInfo.ProjectUrl}/issues/new/choose");
    public static Uri SourceUri { get; } = new(FluoriteInfo.ProjectUrl);
    public static Uri LicenseUri { get; } = new($"{FluoriteInfo.ProjectUrl}/blob/main/LICENSE");
    public static Uri NoticesUri { get; } = new($"{FluoriteInfo.ProjectUrl}/blob/main/THIRD-PARTY-NOTICES.md");
    public static Uri TermsUri { get; } = new($"{FluoriteInfo.WebsiteUrl}/terms/");
    public static Uri PrivacyUri { get; } = new($"{FluoriteInfo.WebsiteUrl}/privacy/");

    private static readonly Uri s_websiteEnUri = new($"{FluoriteInfo.WebsiteUrl}/");
    private static readonly Uri s_websiteZhUri = new($"{FluoriteInfo.WebsiteUrl}/zh-hans/");

    public static Uri WebsiteUri =>
        System.Globalization.CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? s_websiteZhUri
            : s_websiteEnUri;

    public static string DotNetRuntimeDetails => System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;

    public static string WinAppSdkRuntimeDetails { get; } = FormatWinAppSdkRuntimeDetails(
        Microsoft.WindowsAppSDK.Release.Major,
        Microsoft.WindowsAppSDK.Release.Minor,
        Microsoft.WindowsAppSDK.Release.Channel,
        Microsoft.WindowsAppSDK.Release.VersionTag,
        Microsoft.WindowsAppSDK.Runtime.Version.DotQuadString);

    internal static string FormatWinAppSdkRuntimeDetails(ushort major, ushort minor, string channel, string versionTag, string runtimeDotQuad)
    {
        var release = $"Windows App SDK {major}.{minor}";
        if (!string.IsNullOrEmpty(versionTag))
            release += $" ({versionTag})";
        else if (!string.IsNullOrEmpty(channel) && !string.Equals(channel, "stable", StringComparison.OrdinalIgnoreCase))
            release += $" ({channel})";
        return $"{release}, Windows App Runtime {runtimeDotQuad}";
    }

    /// <summary>"Automatic", the runtimes found on this PC, a custom path, "Browse…".</summary>
    public ObservableCollection<JavaChoice> JavaChoices { get; } = [];

    [ObservableProperty] public partial int JavaIndex { get; set; } = -1;

    private bool _fillingJava;

    partial void OnJavaIndexChanged(int oldValue, int newValue)
    {
        if (_fillingJava || newValue < 0 || newValue >= JavaChoices.Count)
            return;
        if (JavaChoices[newValue].IsBrowse)
            _ = BrowseJavaAsync(oldValue);
        else
            Persist(s => s.JavaPath = JavaChoices[newValue].Path);
    }

    private async Task BrowseJavaAsync(int previous)
    {
        var picked = await JavaChoice.PickAsync();
        _fillingJava = true;
        // Back to the previous entry first: adding before "Browse…" would otherwise move the selection onto it again.
        JavaIndex = previous >= 0 && previous < JavaChoices.Count && !JavaChoices[previous].IsBrowse ? previous : 0;
        _fillingJava = false;
        if (picked is not null)
            JavaIndex = JavaChoice.Add(JavaChoices, picked);
    }

    [ObservableProperty] public partial int DownloadSourceIndex { get; set; }
    [ObservableProperty] public partial double MaxParallelDownloads { get; set; }
    [ObservableProperty] public partial double MaxMemoryMb { get; set; }
    [ObservableProperty] public partial string JvmArguments { get; set; } = "";
    [ObservableProperty] public partial double WindowWidth { get; set; }
    [ObservableProperty] public partial double WindowHeight { get; set; }
    [ObservableProperty] public partial int ThemeIndex { get; set; }
    [ObservableProperty] public partial bool RestartRequired { get; set; }
    [ObservableProperty] public partial bool IsScanningJava { get; set; }

    public static double SystemMemoryMb => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1048576.0;

    public event EventHandler<int>? ThemeChanged;

    partial void OnDownloadSourceIndexChanged(int value) => Persist(s => s.DownloadSource = (DownloadSourceKind)value, restart: true);
    partial void OnMaxParallelDownloadsChanged(double value)
    {
        if (double.IsNaN(value)) // Cleared: back to the default, as memory does.
        {
            MaxParallelDownloads = Core.Settings.LauncherSettings.DefaultMaxParallelDownloads;
            return;
        }
        Persist(s => s.MaxParallelDownloads = (int)value, restart: true);
    }
    partial void OnMaxMemoryMbChanged(double value)
    {
        if (double.IsNaN(value)) // Cleared: back to the default (the slider can't show an empty value).
        {
            MaxMemoryMb = Core.Settings.LauncherSettings.DefaultMaxMemoryMb;
            return;
        }
        Persist(s => s.MaxMemoryMb = (int)value);
        OnPropertyChanged(nameof(MemorySizeText));
    }

    /// <summary>"4 GB of 32 GB", beside the megabytes.</summary>
    public string MemorySizeText => double.IsNaN(MaxMemoryMb) ? "" : Loc.Format("Settings_MemoryOf", Formats.Gigabytes(MaxMemoryMb), Math.Round(SystemMemoryMb / 1024));
    partial void OnJvmArgumentsChanged(string value) => Persist(s => s.JvmArguments = Core.Launch.CommandLine.ToSingleLine(value));
    private const int DefaultWidth = Core.Settings.LauncherSettings.DefaultWindowWidth;
    private const int DefaultHeight = Core.Settings.LauncherSettings.DefaultWindowHeight;

    /// <summary>Placeholders for the window size boxes: an empty box means Minecraft's default.</summary>
    public static string DefaultWidthText => DefaultWidth.ToString(System.Globalization.CultureInfo.CurrentCulture);
    public static string DefaultHeightText => DefaultHeight.ToString(System.Globalization.CultureInfo.CurrentCulture);

    partial void OnWindowWidthChanged(double value) => Persist(s => s.WindowWidth = double.IsNaN(value) ? DefaultWidth : (int)value);
    partial void OnWindowHeightChanged(double value) => Persist(s => s.WindowHeight = double.IsNaN(value) ? DefaultHeight : (int)value);

    partial void OnThemeIndexChanged(int value)
    {
        Persist(s => s.Theme = value switch { 1 => "Light", 2 => "Dark", _ => "System" });
        ThemeChanged?.Invoke(this, value);
    }

    // ── Icon color ─────────────────────────────────────────────────────────

    /// <summary>Where the custom colour starts before one is picked: Fluorite's green.</summary>
    private const string DefaultCustomIconColor = "#1F7F62";

    /// <summary>Letter tiles' default: 0 Fluorite's green, 1 the Windows accent, 2 transparent, 3 <see cref="IconCustomColor"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomIconColor))]
    public partial int IconColorIndex { get; set; }

    /// <summary>The custom colour (<c>#RRGGBB</c>): kept while another choice is made, so switching back finds it.</summary>
    [ObservableProperty] public partial string IconCustomColor { get; set; } = DefaultCustomIconColor;

    public bool IsCustomIconColor => IconColorIndex == 3;

    partial void OnIconColorIndexChanged(int value) => SaveIconColor();

    /// <summary>Saves the choice; every tile showing repaints. The picker calls it once it closes, not on every move.</summary>
    public void SaveIconColor()
    {
        Persist(s => s.IconColor = IconColorIndex switch
        {
            1 => Core.Instances.IconColors.Accent,
            2 => Core.Instances.IconColors.Transparent,
            3 => IconCustomColor,
            _ => null,
        });
        if (!_loading)
            _ = RefreshShortcutIconPreviewAsync();
    }

    private void Persist(Action<Core.Settings.LauncherSettings> apply, bool restart = false)
    {
        if (_loading)
            return;
        apply(_settings.Current);
        _settings.Save();
        if (restart)
            RestartRequired = true;
    }

    [RelayCommand]
    public async Task ScanJavaAsync()
    {
        IsScanningJava = true;
        try
        {
            var found = await _java.GetInstallationsAsync(refresh: true);
            _fillingJava = true;
            JavaIndex = -1;
            var index = JavaChoice.Fill(JavaChoices, new JavaChoice(null, Loc.Get("Java_Automatic"), Loc.Get("Java_AutomaticDetail")), found, _settings.Current.JavaPath);
            JavaIndex = index;
        }
        finally
        {
            _fillingJava = false;
            IsScanningJava = false;
        }
    }

    [RelayCommand]
    private static void OpenDataFolder() =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppPaths.DataRoot) { UseShellExecute = true });

    public void ChangeDataRoot(string path)
    {
        AppPaths.SetDataRoot(path);
        RestartRequired = true;
    }

    // ── Shortcut location ────────────────────────────────────────────────

    /// <summary>Settings › Shortcut location, in <see cref="Core.Settings.ShortcutLocation"/>'s order.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomShortcutFolder))]
    [NotifyPropertyChangedFor(nameof(ShortcutFolderDisplay))]
    [NotifyPropertyChangedFor(nameof(CanOpenShortcutFolder))]
    public partial int ShortcutLocationIndex { get; set; }

    /// <summary>Custom shortcut folder; kept while another choice is active so switching back finds it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShortcutFolderDisplay))]
    [NotifyPropertyChangedFor(nameof(CanOpenShortcutFolder))]
    public partial string? ShortcutFolder { get; set; }

    public bool IsCustomShortcutFolder => ShortcutLocationIndex == (int)Core.Settings.ShortcutLocation.CustomFolder;

    private Core.Settings.ShortcutLocation CurrentShortcutLocation =>
        (Core.Settings.ShortcutLocation)Math.Clamp(ShortcutLocationIndex, 0, 3);

    private string? ResolvedShortcutFolder => ShortcutService.ResolveFolder(CurrentShortcutLocation, ShortcutFolder);

    public bool CanOpenShortcutFolder => !string.IsNullOrEmpty(ResolvedShortcutFolder);

    public string ShortcutFolderDisplay => ShortcutService.FormatFolderDisplay(CurrentShortcutLocation, ShortcutFolder);

    partial void OnShortcutLocationIndexChanged(int value) =>
        Persist(s => s.ShortcutLocation = (Core.Settings.ShortcutLocation)Math.Clamp(value, 0, 3));

    public void SetShortcutFolder(string path)
    {
        var normalized = Core.Settings.ShortcutPaths.NormalizeFolder(path);
        ShortcutFolder = normalized;
        Persist(s => s.ShortcutFolder = normalized);
        if (normalized is not null && !IsCustomShortcutFolder)
            ShortcutLocationIndex = (int)Core.Settings.ShortcutLocation.CustomFolder;
    }

    [RelayCommand]
    private void OpenShortcutFolder()
    {
        if (ResolvedShortcutFolder is not { } folder)
            return;
        try
        {
            Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ShortcutService.IsWriteError(ex) || ex is System.ComponentModel.Win32Exception)
        {
            // The folder couldn't be created or opened (e.g. disconnected drive).
        }
    }

    // ── Shortcut icon ────────────────────────────────────────────────────

    /// <summary>Settings › Shortcut icon, in <see cref="Core.Settings.ShortcutIconKind"/>'s order.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsItemShortcutIcon))]
    [NotifyPropertyChangedFor(nameof(IsLauncherShortcutIcon))]
    [NotifyPropertyChangedFor(nameof(IsCustomShortcutIcon))]
    [NotifyPropertyChangedFor(nameof(ShortcutIconDisplay))]
    public partial int ShortcutIconIndex { get; set; }

    /// <summary>Custom shortcut icon file; kept while another choice is active so switching back finds it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomShortcutIcon))]
    [NotifyPropertyChangedFor(nameof(ShortcutIconDisplay))]
    public partial string? ShortcutIconPath { get; set; }

    /// <summary>Built-in icon key when no custom file is picked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomShortcutIcon))]
    [NotifyPropertyChangedFor(nameof(ShortcutIconDisplay))]
    public partial string? ShortcutIconKey { get; set; }

    /// <summary>0 = Letter tile, 1 = Fluorite Launcher (when an item and its instance have no icon).</summary>
    [ObservableProperty] public partial int ShortcutIconFallbackIndex { get; set; }

    /// <summary>0 = Original, 1 = Rounded square, 2 = Circle.</summary>
    [ObservableProperty] public partial int ShortcutIconShapeIndex { get; set; }

    /// <summary>0 = Transparent, 1 = Fluorite green, 2 = Windows accent, 3 = Custom.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomShortcutIconBackground))]
    public partial int ShortcutIconBackgroundIndex { get; set; }

    /// <summary>Custom background colour (<c>#RRGGBB</c>); kept when switching away so switching back finds it.</summary>
    [ObservableProperty] public partial string ShortcutIconCustomBackground { get; set; } = DefaultCustomIconColor;

    /// <summary>Inset padding percentage (0–25).</summary>
    [ObservableProperty] public partial double ShortcutIconPadding { get; set; }

    /// <summary>Draw a small Fluorite emblem in the bottom-right corner of non-launcher shortcut icons.</summary>
    [ObservableProperty] public partial bool ShortcutIconBadge { get; set; }

    [ObservableProperty] public partial Microsoft.UI.Xaml.Media.ImageSource? ShortcutIconPreview { get; set; }
    [ObservableProperty] public partial Microsoft.UI.Xaml.Media.ImageSource? ShortcutIconFallbackPreview { get; set; }

    public bool IsItemShortcutIcon => ShortcutIconIndex == (int)Core.Settings.ShortcutIconKind.ItemIcon;
    public bool IsLauncherShortcutIcon => ShortcutIconIndex == (int)Core.Settings.ShortcutIconKind.LauncherIcon;
    public bool IsCustomShortcutIcon => ShortcutIconIndex == (int)Core.Settings.ShortcutIconKind.CustomIcon;
    public bool HasCustomShortcutIcon => !string.IsNullOrEmpty(ShortcutIconPath) || !string.IsNullOrEmpty(ShortcutIconKey);
    public bool IsCustomShortcutIconBackground => ShortcutIconBackgroundIndex == 3;

    public string ShortcutIconDisplay => ShortcutService.FormatCustomIconDisplay(ShortcutIconPath, ShortcutIconKey);

    partial void OnShortcutIconIndexChanged(int value)
    {
        Persist(s => s.ShortcutIcon = (Core.Settings.ShortcutIconKind)Math.Clamp(value, 0, 2));
        if (!_loading)
            _ = RefreshShortcutIconPreviewAsync();
    }

    partial void OnShortcutIconFallbackIndexChanged(int value)
    {
        Persist(s => s.ShortcutIconFallback = (Core.Settings.ShortcutIconFallback)Math.Clamp(value, 0, 1));
        if (!_loading)
            _ = RefreshShortcutIconPreviewAsync();
    }

    partial void OnShortcutIconShapeIndexChanged(int value)
    {
        Persist(s => s.ShortcutIconShape = (Core.Settings.ShortcutIconShape)Math.Clamp(value, 0, 2));
        if (!_loading)
            _ = RefreshShortcutIconPreviewAsync();
    }

    partial void OnShortcutIconBackgroundIndexChanged(int value) => SaveShortcutIconBackground();

    public void SaveShortcutIconBackground()
    {
        Persist(s => s.ShortcutIconBackground = ShortcutIconBackgroundIndex switch
        {
            1 => Core.Instances.IconColors.Brand,
            2 => Core.Instances.IconColors.Accent,
            3 => ShortcutIconCustomBackground,
            _ => null,
        });
        if (!_loading)
            _ = RefreshShortcutIconPreviewAsync();
    }

    partial void OnShortcutIconPaddingChanged(double value)
    {
        if (double.IsNaN(value))
        {
            ShortcutIconPadding = 0;
            return;
        }
        var pad = Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero), 0, Core.Settings.LauncherSettings.MaxShortcutIconPadding);
        if (value != pad)
        {
            ShortcutIconPadding = pad;
            return;
        }
        Persist(s => s.ShortcutIconPadding = pad);
        if (!_loading)
            _ = RefreshShortcutIconPreviewAsync();
    }

    partial void OnShortcutIconBadgeChanged(bool value)
    {
        Persist(s => s.ShortcutIconBadge = value);
        if (!_loading)
            _ = RefreshShortcutIconPreviewAsync();
    }

    public void SetShortcutIcon(string path)
    {
        var normalized = Core.Settings.ShortcutPaths.NormalizeIconPath(path);
        ShortcutIconPath = normalized;
        ShortcutIconKey = null;
        Persist(s =>
        {
            s.ShortcutIconPath = normalized;
            s.ShortcutIconKey = null;
        });
        if (normalized is not null && !IsCustomShortcutIcon)
            ShortcutIconIndex = (int)Core.Settings.ShortcutIconKind.CustomIcon;
        else
            _ = RefreshShortcutIconPreviewAsync();
    }

    public void SetShortcutIconKey(string key)
    {
        ShortcutIconPath = null;
        ShortcutIconKey = key;
        Persist(s =>
        {
            s.ShortcutIconPath = null;
            s.ShortcutIconKey = key;
        });
        if (!IsCustomShortcutIcon)
            ShortcutIconIndex = (int)Core.Settings.ShortcutIconKind.CustomIcon;
        else
            _ = RefreshShortcutIconPreviewAsync();
    }

    [RelayCommand]
    private void ClearShortcutIcon()
    {
        ShortcutIconPath = null;
        ShortcutIconKey = null;
        Persist(s =>
        {
            s.ShortcutIconPath = null;
            s.ShortcutIconKey = null;
        });
        _ = RefreshShortcutIconPreviewAsync();
    }

    private int _shortcutPreviewGeneration;

    /// <summary>Loads shortcut settings from <see cref="SettingsService.Current"/> without re-saving.</summary>
    public void SyncShortcutSettingsFromCurrent()
    {
        var wasLoading = _loading;
        _loading = true;
        try
        {
            var s = _settings.Current;
            ShortcutLocationIndex = Math.Clamp((int)s.ShortcutLocation, 0, 3);
            ShortcutFolder = Core.Settings.ShortcutPaths.NormalizeFolder(s.ShortcutFolder);
            ShortcutIconIndex = Math.Clamp((int)s.ShortcutIcon, 0, 2);
            ShortcutIconPath = Core.Settings.ShortcutPaths.NormalizeIconPath(s.ShortcutIconPath);
            ShortcutIconKey = string.IsNullOrWhiteSpace(s.ShortcutIconKey) ? null : s.ShortcutIconKey.Trim();
            ShortcutIconFallbackIndex = Math.Clamp((int)s.ShortcutIconFallback, 0, 1);
            ShortcutIconShapeIndex = Math.Clamp((int)s.ShortcutIconShape, 0, 2);
            var shortcutBg = Core.Instances.IconColors.Normalize(s.ShortcutIconBackground);
            ShortcutIconBackgroundIndex = shortcutBg switch
            {
                null or Core.Instances.IconColors.Transparent => 0,
                Core.Instances.IconColors.Brand => 1,
                Core.Instances.IconColors.Accent => 2,
                _ => 3,
            };
            if (ShortcutIconBackgroundIndex == 3)
                ShortcutIconCustomBackground = shortcutBg!;
            ShortcutIconPadding = Math.Clamp(s.ShortcutIconPadding, 0, Core.Settings.LauncherSettings.MaxShortcutIconPadding);
            ShortcutIconBadge = s.ShortcutIconBadge;
            ShortcutInstanceNameTemplate = s.ShortcutInstanceNameTemplate ?? "";
            ShortcutWorldNameTemplate = s.ShortcutWorldNameTemplate ?? "";
            ShortcutServerNameTemplate = s.ShortcutServerNameTemplate ?? "";
            ShortcutAvoidOverwrite = s.ShortcutAvoidOverwrite;
        }
        finally
        {
            _loading = wasLoading;
        }
    }

    // ── Advanced shortcut settings (name templates & collisions) ─────────

    private static readonly ShortcutNameContext s_sampleInstanceContext = new(
        DisplayName: "Survival",
        InstanceName: "Survival",
        MinecraftVersion: "1.21.4",
        Loader: "Fabric",
        LoaderVersion: "0.16.10",
        Group: "Modpacks");

    private static readonly ShortcutNameContext s_sampleWorldContext = new(
        DisplayName: "Overworld",
        InstanceName: "Survival",
        MinecraftVersion: "1.21.4",
        Loader: "Fabric",
        LoaderVersion: "0.16.10",
        Group: "Modpacks",
        WorldName: "Overworld");

    private static readonly ShortcutNameContext s_sampleServerContext = new(
        DisplayName: "Hypixel",
        InstanceName: "Survival",
        MinecraftVersion: "1.21.4",
        Loader: "Fabric",
        LoaderVersion: "0.16.10",
        Group: "Modpacks",
        ServerName: "Hypixel",
        ServerAddress: "mc.hypixel.net");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShortcutInstanceTemplatePreview))]
    [NotifyPropertyChangedFor(nameof(HasCustomAdvancedShortcutSettings))]
    [NotifyPropertyChangedFor(nameof(ShortcutAdvancedSummary))]
    public partial string ShortcutInstanceNameTemplate { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShortcutWorldTemplatePreview))]
    [NotifyPropertyChangedFor(nameof(HasCustomAdvancedShortcutSettings))]
    [NotifyPropertyChangedFor(nameof(ShortcutAdvancedSummary))]
    public partial string ShortcutWorldNameTemplate { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShortcutServerTemplatePreview))]
    [NotifyPropertyChangedFor(nameof(HasCustomAdvancedShortcutSettings))]
    [NotifyPropertyChangedFor(nameof(ShortcutAdvancedSummary))]
    public partial string ShortcutServerNameTemplate { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomAdvancedShortcutSettings))]
    [NotifyPropertyChangedFor(nameof(ShortcutAdvancedSummary))]
    public partial bool ShortcutAvoidOverwrite { get; set; }

    public string ShortcutInstanceTemplatePreview =>
        FormatTemplatePreview(ShortcutInstanceNameTemplate, s_sampleInstanceContext, ShortcutNameTemplate.DefaultInstance);

    public string ShortcutWorldTemplatePreview =>
        FormatTemplatePreview(ShortcutWorldNameTemplate, s_sampleWorldContext, ShortcutNameTemplate.DefaultWorld);

    public string ShortcutServerTemplatePreview =>
        FormatTemplatePreview(ShortcutServerNameTemplate, s_sampleServerContext, ShortcutNameTemplate.DefaultServer);

    public bool HasCustomAdvancedShortcutSettings =>
        ShortcutNameTemplate.Normalize(ShortcutInstanceNameTemplate, ShortcutNameTemplate.DefaultInstance) is not null
        || ShortcutNameTemplate.Normalize(ShortcutWorldNameTemplate, ShortcutNameTemplate.DefaultWorld) is not null
        || ShortcutNameTemplate.Normalize(ShortcutServerNameTemplate, ShortcutNameTemplate.DefaultServer) is not null
        || ShortcutAvoidOverwrite;

    public string ShortcutAdvancedSummary
    {
        get
        {
            if (ShortcutNameTemplate.Normalize(ShortcutInstanceNameTemplate, ShortcutNameTemplate.DefaultInstance) is { } inst)
                return inst;
            if (HasCustomAdvancedShortcutSettings)
                return Loc.Get("Settings_ShortcutAdvancedCustom");
            return Loc.Get("Settings_ShortcutAdvancedDefault");
        }
    }

    /// <summary>Persists edited shortcut name templates to <c>settings.json</c> when any value changed.</summary>
    public void SaveShortcutTemplates()
    {
        if (_loading)
            return;
        var nextInstance = ShortcutNameTemplate.Normalize(ShortcutInstanceNameTemplate, ShortcutNameTemplate.DefaultInstance);
        var nextWorld = ShortcutNameTemplate.Normalize(ShortcutWorldNameTemplate, ShortcutNameTemplate.DefaultWorld);
        var nextServer = ShortcutNameTemplate.Normalize(ShortcutServerNameTemplate, ShortcutNameTemplate.DefaultServer);
        var current = _settings.Current;
        if (string.Equals(current.ShortcutInstanceNameTemplate, nextInstance, StringComparison.Ordinal)
            && string.Equals(current.ShortcutWorldNameTemplate, nextWorld, StringComparison.Ordinal)
            && string.Equals(current.ShortcutServerNameTemplate, nextServer, StringComparison.Ordinal))
            return;

        Persist(s =>
        {
            s.ShortcutInstanceNameTemplate = nextInstance;
            s.ShortcutWorldNameTemplate = nextWorld;
            s.ShortcutServerNameTemplate = nextServer;
        });
    }

    partial void OnShortcutAvoidOverwriteChanged(bool value) =>
        Persist(s => s.ShortcutAvoidOverwrite = value);

    [RelayCommand]
    private void ResetShortcutAdvancedSettings()
    {
        var wasLoading = _loading;
        _loading = true;
        try
        {
            ShortcutInstanceNameTemplate = "";
            ShortcutWorldNameTemplate = "";
            ShortcutServerNameTemplate = "";
            ShortcutAvoidOverwrite = false;
        }
        finally
        {
            _loading = wasLoading;
        }
        Persist(s =>
        {
            s.ShortcutInstanceNameTemplate = null;
            s.ShortcutWorldNameTemplate = null;
            s.ShortcutServerNameTemplate = null;
            s.ShortcutAvoidOverwrite = false;
        });
    }

    private static bool IsNetworkPath(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal)
        || path.StartsWith("//", StringComparison.Ordinal)
        || (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsUnc);

    private static string FormatTemplatePreview(string? template, ShortcutNameContext sample, string defaultTemplate)
    {
        var rendered = ShortcutNameTemplate.Render(template, sample, defaultTemplate);
        var fileName = Platform.Windows.Shell.ShellIntegration.SafeShortcutFileName(rendered) + UrlShortcutFile.Extension;
        return Loc.Format("Settings_ShortcutTemplatePreview", fileName);
    }

    /// <summary>Re-renders the live shortcut icon preview(s) through the same compositor used to build <c>.ico</c> files.</summary>
    public async Task RefreshShortcutIconPreviewAsync()
    {
        var generation = ++_shortcutPreviewGeneration;
        var s = _settings.Current;
        var itemStyle = ShortcutIconBuilder.StyleFrom(s, allowBadge: true);
        var launcherStyle = ShortcutIconBuilder.StyleFrom(s, allowBadge: false);

        Microsoft.UI.Xaml.Media.ImageSource? primary;
        Microsoft.UI.Xaml.Media.ImageSource? fallback = null;

        switch (s.ShortcutIcon)
        {
            case Core.Settings.ShortcutIconKind.LauncherIcon:
                primary = await ShortcutIconBuilder.RenderFilePreviewAsync(ShortcutIconBuilder.LauncherSvgPath, launcherStyle);
                break;

            case Core.Settings.ShortcutIconKind.CustomIcon:
                if (Core.Settings.ShortcutPaths.NormalizeIconPath(s.ShortcutIconPath) is { } file
                    && !IsNetworkPath(file)
                    && File.Exists(file))
                    primary = await ShortcutIconBuilder.RenderFilePreviewAsync(file, itemStyle);
                else if (InstanceItem.BuiltInIconPath(s.ShortcutIconKey) is { } builtIn && File.Exists(builtIn))
                    primary = await ShortcutIconBuilder.RenderFilePreviewAsync(builtIn, itemStyle);
                else
                    primary = await ShortcutIconBuilder.RenderFilePreviewAsync(ShortcutIconBuilder.LauncherSvgPath, launcherStyle);
                break;

            case Core.Settings.ShortcutIconKind.ItemIcon:
            default:
                var sample = InstanceItem.BuiltInIconPath("grass") ?? ShortcutIconBuilder.LauncherSvgPath;
                primary = await ShortcutIconBuilder.RenderFilePreviewAsync(sample, itemStyle);
                if (s.ShortcutIconFallback == Core.Settings.ShortcutIconFallback.LetterTile)
                {
                    var tileColor = ShortcutIconBuilder.ResolveColor(Core.Instances.IconColors.Effective(null, s.IconColor));
                    fallback = await ShortcutIconBuilder.RenderLetterTilePreviewAsync("F", tileColor, itemStyle);
                }
                else
                {
                    fallback = await ShortcutIconBuilder.RenderFilePreviewAsync(ShortcutIconBuilder.LauncherSvgPath, launcherStyle);
                }
                break;
        }

        if (generation != _shortcutPreviewGeneration)
        {
            ImageLoader.Release(primary);
            ImageLoader.Release(fallback);
            return;
        }

        var oldPrimary = ShortcutIconPreview;
        var oldFallback = ShortcutIconFallbackPreview;
        ShortcutIconPreview = primary;
        ShortcutIconFallbackPreview = fallback;
        ImageLoader.Release(oldPrimary);
        ImageLoader.Release(oldFallback);
    }

    // ── Start menu shortcuts ─────────────────────────────────────────────

    public ObservableCollection<StartMenuShortcutItem> StartMenuShortcuts { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStartMenuProgress))]
    [NotifyPropertyChangedFor(nameof(CanRunStartMenuBulkAction))]
    [NotifyPropertyChangedFor(nameof(ShowStartMenuLoadingState))]
    [NotifyPropertyChangedFor(nameof(ShowStartMenuEmptyState))]
    [NotifyPropertyChangedFor(nameof(StartMenuShortcutsSummary))]
    public partial bool IsLoadingStartMenuShortcuts { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStartMenuProgress))]
    [NotifyPropertyChangedFor(nameof(CanRunStartMenuBulkAction))]
    public partial bool IsBusyStartMenuShortcuts { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunStartMenuBulkAction))]
    public partial bool IsStartMenuDialogOpen { get; set; }

    private CancellationTokenSource? _startMenuLoadCts;
    private bool _startMenuFolderExists;
    private bool _hasLoadedStartMenuShortcuts;

    public bool ShowStartMenuProgress => IsLoadingStartMenuShortcuts || IsBusyStartMenuShortcuts;

    public bool CanRunStartMenuBulkAction => !IsLoadingStartMenuShortcuts && !IsBusyStartMenuShortcuts && !IsStartMenuDialogOpen;

    private bool CanMutateStartMenuRows => !IsBusyStartMenuShortcuts && !IsStartMenuDialogOpen;

    partial void OnIsBusyStartMenuShortcutsChanged(bool value) => SyncStartMenuRowActionsEnabled();
    partial void OnIsStartMenuDialogOpenChanged(bool value) => SyncStartMenuRowActionsEnabled();

    private void SyncStartMenuRowActionsEnabled()
    {
        var enabled = CanMutateStartMenuRows;
        foreach (var item in StartMenuShortcuts)
            item.AreActionsEnabled = enabled;
    }

    public bool CanOpenStartMenuFolder => _startMenuFolderExists;

    public bool HasStartMenuShortcuts => StartMenuShortcuts.Count > 0;

    public int BrokenStartMenuCount => StartMenuShortcuts.Count(s => s.IsBroken);

    public bool HasBrokenStartMenuShortcuts => BrokenStartMenuCount > 0;

    public bool HasRefreshableStartMenuShortcuts => StartMenuShortcuts.Any(s => s.CanEdit);

    public bool HasStartMenuBulkActions => _hasLoadedStartMenuShortcuts;

    public bool ShowStartMenuLoadingState => IsLoadingStartMenuShortcuts && StartMenuShortcuts.Count == 0;

    public bool ShowStartMenuEmptyState => _hasLoadedStartMenuShortcuts && !IsLoadingStartMenuShortcuts && StartMenuShortcuts.Count == 0;

    public string RemoveBrokenStartMenuText => Loc.Format("Settings_StartMenuRemoveBroken", BrokenStartMenuCount);

    public string StartMenuShortcutsSummary
    {
        get
        {
            if (IsLoadingStartMenuShortcuts && StartMenuShortcuts.Count == 0)
                return Loc.Get("Settings_StartMenuShortcutsLoadingSummary");
            if (!_hasLoadedStartMenuShortcuts)
                return Loc.Get("Settings_StartMenuShortcuts/Description");

            var total = StartMenuShortcuts.Count;
            if (total == 0)
                return Loc.Get("Settings_StartMenuShortcutsEmptySummary");
            var broken = BrokenStartMenuCount;
            if (broken > 0)
                return Loc.Format(total == 1 ? "Settings_StartMenuShortcutsSummaryOneBroken" : "Settings_StartMenuShortcutsSummaryManyBroken", total, broken);
            return Loc.Format(total == 1 ? "Settings_StartMenuShortcutsSummaryOne" : "Settings_StartMenuShortcutsSummaryMany", total);
        }
    }

    /// <summary>Cancels any in-flight Start menu shortcut scan or icon decoding (e.g. when leaving Settings).</summary>
    public void CancelStartMenuShortcutsLoad()
    {
        if (_startMenuLoadCts is { } cts)
        {
            _startMenuLoadCts = null;
            cts.Cancel();
        }
        IsLoadingStartMenuShortcuts = false;
    }

    public async Task RefreshStartMenuShortcutsAsync()
    {
        CancelStartMenuShortcutsLoad();
        var cts = new CancellationTokenSource();
        _startMenuLoadCts = cts;
        var ct = cts.Token;

        IsLoadingStartMenuShortcuts = true;
        List<StartMenuShortcutItem>? itemsToLoadIcons = null;
        try
        {
            try
            {
                var snapshot = await _shortcuts.ListStartMenuShortcutsAsync(ct);
                if (ct.IsCancellationRequested)
                    return;

                _startMenuFolderExists = snapshot.FolderExists;
                _hasLoadedStartMenuShortcuts = true;

                foreach (var existing in StartMenuShortcuts)
                    existing.Dispose();
                StartMenuShortcuts.Clear();

                var actionsEnabled = CanMutateStartMenuRows;
                itemsToLoadIcons = new List<StartMenuShortcutItem>(snapshot.Entries.Count);
                foreach (var entry in snapshot.Entries)
                {
                    var item = new StartMenuShortcutItem(entry) { AreActionsEnabled = actionsEnabled };
                    StartMenuShortcuts.Add(item);
                    if (entry.HasExistingIcon)
                        itemsToLoadIcons.Add(item);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                if (ReferenceEquals(_startMenuLoadCts, cts))
                {
                    IsLoadingStartMenuShortcuts = false;
                    NotifyStartMenuProperties();
                }
            }

            if (itemsToLoadIcons is { Count: > 0 } && !ct.IsCancellationRequested)
            {
                using var gate = new SemaphoreSlim(4, 4);
                var tasks = itemsToLoadIcons.Select(async item =>
                {
                    await gate.WaitAsync(ct);
                    try
                    {
                        await item.LoadIconAsync(ct);
                    }
                    finally
                    {
                        gate.Release();
                    }
                });
                try
                {
                    await Task.WhenAll(tasks);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_startMenuLoadCts, cts))
                _startMenuLoadCts = null;
            cts.Dispose();
        }
    }

    [RelayCommand]
    private void OpenStartMenuFolder()
    {
        if (ShortcutService.StartMenuFolder is not { } folder || !Directory.Exists(folder))
            return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ShortcutService.IsWriteError(ex) || ex is System.ComponentModel.Win32Exception)
        {
        }
    }

    public async Task AddStartMenuShortcutAsync()
    {
        if (!CanRunStartMenuBulkAction)
            return;
        SaveShortcutTemplates();
        IsStartMenuDialogOpen = true;
        try
        {
            await _shortcuts.AddStartMenuShortcutInteractiveAsync();
            SyncShortcutSettingsFromCurrent();
            await RefreshShortcutIconPreviewAsync();
        }
        catch (Exception ex) when (ShortcutService.IsWriteError(ex))
        {
            await Dialogs.ShowMessageAsync(Loc.Get("StartMenu_AddTitle"), Loc.Format("Shortcut_Failed", ex.Message));
        }
        finally
        {
            IsStartMenuDialogOpen = false;
        }
    }

    public async Task LaunchStartMenuShortcutAsync(StartMenuShortcutItem item)
    {
        try
        {
            if (item.Entry.Instance is { } inst && App.Window is { } window)
            {
                await window.OpenInstanceAsync(inst.Id, launch: true, item.Entry.LaunchTarget?.QuickPlay);
                return;
            }
            if (item.Entry.Url is { Length: > 0 } url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                if (uri.Scheme.Equals(UrlShortcutFile.Scheme, StringComparison.OrdinalIgnoreCase) && App.Window is { } win)
                {
                    await win.HandleActivationAsync(ActivationRequest.FromUri(uri));
                    return;
                }
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(item.FilePath) { UseShellExecute = true });
            }
        }
        catch (Exception ex) when (ShortcutService.IsWriteError(ex) || ex is System.ComponentModel.Win32Exception)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("Settings_StartMenuShortcuts/Header"), ex.Message);
        }
    }

    public async Task RenameStartMenuShortcutAsync(StartMenuShortcutItem item)
    {
        if (!CanMutateStartMenuRows)
            return;
        IsStartMenuDialogOpen = true;
        try
        {
            var renamed = await Dialogs.PromptAsync(
                Loc.Get("StartMenu_RenameTitle"),
                Loc.Get("StartMenu_RenameAction"),
                Loc.Get("ShortcutDialog_Name"),
                initial: item.Name,
                validate: text => UrlShortcutFile.ValidateRename(item.FilePath, text, File.Exists, out _) switch
                {
                    ShortcutRenameValidation.AlreadyExists => Loc.Get("StartMenu_RenameExists"),
                    _ => null,
                });
            if (renamed is null)
                return;

            _shortcuts.RenameStartMenuShortcut(item.FilePath, renamed);
        }
        catch (Exception ex) when (ShortcutService.IsWriteError(ex))
        {
            await Dialogs.ShowMessageAsync(Loc.Get("StartMenu_RenameTitle"), ex.Message);
        }
        finally
        {
            IsStartMenuDialogOpen = false;
        }
    }

    public async Task EditStartMenuShortcutAsync(StartMenuShortcutItem item)
    {
        if (!CanMutateStartMenuRows)
            return;
        IsStartMenuDialogOpen = true;
        try
        {
            await _shortcuts.EditStartMenuShortcutAsync(item.Entry);
            SyncShortcutSettingsFromCurrent();
            await RefreshShortcutIconPreviewAsync();
        }
        catch (Exception ex) when (ShortcutService.IsWriteError(ex))
        {
            await Dialogs.ShowMessageAsync(Loc.Get("StartMenu_EditTitle"), Loc.Format("Shortcut_Failed", ex.Message));
        }
        finally
        {
            IsStartMenuDialogOpen = false;
        }
    }

    public async Task RefreshStartMenuShortcutAsync(StartMenuShortcutItem item)
    {
        if (!CanMutateStartMenuRows)
            return;
        IsBusyStartMenuShortcuts = true;
        try
        {
            await _shortcuts.RefreshStartMenuShortcutAsync(item.Entry);
        }
        catch (Exception ex) when (ShortcutService.IsWriteError(ex))
        {
            await Dialogs.ShowMessageAsync(Loc.Get("Settings_StartMenuShortcuts/Header"), Loc.Format("Shortcut_Failed", ex.Message));
        }
        finally
        {
            IsBusyStartMenuShortcuts = false;
        }
    }

    public async Task AddAllStartMenuShortcutsAsync()
    {
        if (!CanRunStartMenuBulkAction)
            return;
        SaveShortcutTemplates();
        IsStartMenuDialogOpen = true;
        try
        {
            await _shortcuts.AddAllMissingStartMenuShortcutsAsync(
                StartMenuShortcuts.Select(i => i.Entry).ToList(),
                onWriteStarted: () => IsBusyStartMenuShortcuts = true);
        }
        catch (Exception ex) when (ShortcutService.IsWriteError(ex))
        {
            await Dialogs.ShowMessageAsync(Loc.Get("StartMenu_AddAllTitle"), Loc.Format("Shortcut_Failed", ex.Message));
        }
        finally
        {
            IsBusyStartMenuShortcuts = false;
            IsStartMenuDialogOpen = false;
        }
    }

    public async Task RefreshAllStartMenuShortcutsAsync()
    {
        if (!CanRunStartMenuBulkAction)
            return;
        IsBusyStartMenuShortcuts = true;
        try
        {
            await _shortcuts.RefreshAllStartMenuShortcutsAsync(StartMenuShortcuts.Select(i => i.Entry).ToList());
        }
        catch (Exception ex) when (ShortcutService.IsWriteError(ex))
        {
            await Dialogs.ShowMessageAsync(Loc.Get("Settings_StartMenuShortcuts/Header"), Loc.Format("Shortcut_Failed", ex.Message));
        }
        finally
        {
            IsBusyStartMenuShortcuts = false;
        }
    }

    public static void RevealStartMenuShortcut(StartMenuShortcutItem item)
    {
        if (!File.Exists(item.FilePath))
            return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{item.FilePath}\"") { UseShellExecute = false });
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }

    public async Task RemoveStartMenuShortcutAsync(StartMenuShortcutItem item)
    {
        if (!CanMutateStartMenuRows)
            return;
        IsBusyStartMenuShortcuts = true;
        try
        {
            await Task.Run(() => _shortcuts.DeleteStartMenuShortcut(item.FilePath));
        }
        catch (Exception ex) when (ShortcutService.IsWriteError(ex) || ex is System.ComponentModel.Win32Exception)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("Settings_StartMenuShortcuts/Header"), ex.Message);
        }
        finally
        {
            IsBusyStartMenuShortcuts = false;
        }
    }

    public async Task RemoveBrokenStartMenuShortcutsAsync()
    {
        if (!CanRunStartMenuBulkAction)
            return;
        var broken = StartMenuShortcuts.Where(s => s.IsBroken).Select(s => s.FilePath).ToList();
        if (broken.Count == 0)
            return;

        IsStartMenuDialogOpen = true;
        try
        {
            var message = broken.Count == 1
                ? Loc.Get("StartMenu_RemoveBrokenConfirmOne")
                : Loc.Format("StartMenu_RemoveBrokenConfirmMany", broken.Count);
            if (await Dialogs.ShowAsync(Loc.Get("StartMenu_RemoveBrokenTitle"), Dialogs.Text(message), Loc.Get("StartMenu_RemoveBrokenAction"))
                != Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary)
                return;

            IsBusyStartMenuShortcuts = true;
            await Task.Run(() => _shortcuts.DeleteStartMenuShortcuts(broken));
        }
        catch (Exception ex) when (ShortcutService.IsWriteError(ex) || ex is System.ComponentModel.Win32Exception)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("StartMenu_RemoveBrokenTitle"), ex.Message);
        }
        finally
        {
            IsBusyStartMenuShortcuts = false;
            IsStartMenuDialogOpen = false;
        }
    }

    public async Task RemoveAllStartMenuShortcutsAsync()
    {
        if (!CanRunStartMenuBulkAction)
            return;
        var all = StartMenuShortcuts.Select(s => s.FilePath).ToList();
        if (all.Count == 0)
            return;

        IsStartMenuDialogOpen = true;
        try
        {
            var message = all.Count == 1
                ? Loc.Get("StartMenu_RemoveAllConfirmOne")
                : Loc.Format("StartMenu_RemoveAllConfirmMany", all.Count);
            if (await Dialogs.ShowAsync(Loc.Get("StartMenu_RemoveAllTitle"), Dialogs.Text(message), Loc.Get("StartMenu_RemoveAllAction"))
                != Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary)
                return;

            IsBusyStartMenuShortcuts = true;
            await Task.Run(() => _shortcuts.DeleteStartMenuShortcuts(all));
        }
        catch (Exception ex) when (ShortcutService.IsWriteError(ex) || ex is System.ComponentModel.Win32Exception)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("StartMenu_RemoveAllTitle"), ex.Message);
        }
        finally
        {
            IsBusyStartMenuShortcuts = false;
            IsStartMenuDialogOpen = false;
        }
    }

    private void NotifyStartMenuProperties()
    {
        OnPropertyChanged(nameof(ShowStartMenuProgress));
        OnPropertyChanged(nameof(CanRunStartMenuBulkAction));
        OnPropertyChanged(nameof(CanOpenStartMenuFolder));
        OnPropertyChanged(nameof(HasStartMenuShortcuts));
        OnPropertyChanged(nameof(BrokenStartMenuCount));
        OnPropertyChanged(nameof(HasBrokenStartMenuShortcuts));
        OnPropertyChanged(nameof(HasRefreshableStartMenuShortcuts));
        OnPropertyChanged(nameof(HasStartMenuBulkActions));
        OnPropertyChanged(nameof(ShowStartMenuLoadingState));
        OnPropertyChanged(nameof(ShowStartMenuEmptyState));
        OnPropertyChanged(nameof(RemoveBrokenStartMenuText));
        OnPropertyChanged(nameof(StartMenuShortcutsSummary));
    }
}

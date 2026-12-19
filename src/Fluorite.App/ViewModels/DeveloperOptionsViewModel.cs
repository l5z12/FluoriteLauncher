using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fluorite.App.Services;
using Fluorite.Auth.Accounts;
using Fluorite.Auth.Microsoft;
using Fluorite.Core;
using Fluorite.Core.Diagnostics;
using Fluorite.Core.Instances;
using Fluorite.Core.Java;
using Fluorite.Core.Net;
using Fluorite.Core.Settings;
using Fluorite.Modding.Content;

namespace Fluorite.App.ViewModels;

public sealed partial class DeveloperOptionsViewModel : ObservableObject
{
    private readonly DeveloperService _dev;
    private readonly SettingsService _settings;
    private readonly InstanceRegistry _instances;
    private readonly JavaManager _java;
    private readonly GameRunner _runner;
    private readonly DiscordService _discord;
    private readonly ContentService _content;
    private readonly AccountService _accounts;
    private readonly MirrorTable _mirrors;
    private readonly NotificationService _notifications;
    private bool _loading;

    public DeveloperOptionsViewModel(
        DeveloperService dev,
        SettingsService settings,
        InstanceRegistry instances,
        JavaManager java,
        GameRunner runner,
        DiscordService discord,
        ContentService content,
        AccountService accounts,
        MirrorTable mirrors,
        NotificationService notifications)
    {
        _dev = dev;
        _settings = settings;
        _instances = instances;
        _java = java;
        _runner = runner;
        _discord = discord;
        _content = content;
        _accounts = accounts;
        _mirrors = mirrors;
        _notifications = notifications;
        SyncFromSettings();
    }

    public void SyncFromSettings(bool markRestartRequired = false)
    {
        _loading = true;
        try
        {
            var d = _dev.Options;
            Enabled = d.Enabled;
            VerboseLogging = d.VerboseLogging;
            TraceFirstChanceExceptions = d.TraceFirstChanceExceptions;
            ShowDeveloperBadge = d.ShowDeveloperBadge;
            EnableJdwp = d.EnableJdwp;
            JdwpPort = d.ClampedJdwpPort;
            JdwpSuspend = d.JdwpSuspend;
            ArgFileModeIndex = Math.Clamp((int)d.ArgFileMode, 0, 2);
            KeepArgFile = d.KeepArgFile;
            LogLaunchCommand = d.LogLaunchCommand;
            ForceDemoMode = d.ForceDemoMode;
            VersionTypeOverride = d.VersionTypeOverride ?? "";
            GlobalWrapperCommand = d.GlobalWrapperCommand ?? "";
            FullHashVerification = d.FullHashVerification;
            DownloadRetryAttempts = d.ClampedDownloadRetryAttempts;
            ShowPerformanceOverlay = d.ShowPerformanceOverlay;
            WinUiFrameRateCounter = d.WinUiFrameRateCounter;
            WinUiTextPerformance = d.WinUiTextPerformance;
            WinUiFailFastOnErrors = d.WinUiFailFastOnErrors;
            PretendArm64 = d.PretendArm64;
            ShowInternalIds = d.ShowInternalIds;
            ShowAdvancedInstanceSettings = d.ShowAdvancedInstanceSettings;
            MicrosoftClientIdOverride = d.MicrosoftClientIdOverride ?? "";
            MicrosoftAuthorityOverride = d.MicrosoftAuthorityOverride ?? "";
            CurseForgeApiKeyOverride = d.CurseForgeApiKeyOverride ?? "";
            DiscordAppIdOverride = d.DiscordAppIdOverride ?? "";
            MclogsEndpointOverride = d.MclogsEndpointOverride ?? "";
            BmclapiMirrorOverride = d.BmclapiMirrorOverride ?? "";
            McimMirrorOverride = d.McimMirrorOverride ?? "";
            HttpUserAgentOverride = d.HttpUserAgentOverride ?? "";
            HttpProxyOverride = d.HttpProxyOverride ?? "";
        }
        finally
        {
            _loading = false;
        }
        if (markRestartRequired)
            RestartRequired = true;
        RefreshMemory();
        RefreshIntegrations();
    }

    // ── Header & master toggle ───────────────────────────────────────────

    public static bool ForcedByFlag => DeveloperService.ForcedByFlag;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEffectiveEnabled))]
    [NotifyPropertyChangedFor(nameof(WillHideOnLeave))]
    public partial bool Enabled { get; set; }

    public bool IsEffectiveEnabled => Enabled || ForcedByFlag;
    public bool WillHideOnLeave => !Enabled && !ForcedByFlag;

    [ObservableProperty] public partial bool RestartRequired { get; set; }

    // ── Debugging & logging ──────────────────────────────────────────────

    [ObservableProperty] public partial bool VerboseLogging { get; set; }
    [ObservableProperty] public partial bool TraceFirstChanceExceptions { get; set; }
    [ObservableProperty] public partial bool ShowDeveloperBadge { get; set; }

    // ── Game launch & JVM ────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JdwpPreview))]
    public partial bool EnableJdwp { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JdwpPreview))]
    public partial double JdwpPort { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JdwpPreview))]
    public partial bool JdwpSuspend { get; set; }

    public string JdwpPreview =>
        DeveloperSettings.BuildJdwpArgument(
            double.IsNaN(JdwpPort) ? DeveloperSettings.DefaultJdwpPort : (int)JdwpPort,
            JdwpSuspend,
            javaMajor: 21);

    [ObservableProperty] public partial int ArgFileModeIndex { get; set; }
    [ObservableProperty] public partial bool KeepArgFile { get; set; }
    [ObservableProperty] public partial bool LogLaunchCommand { get; set; }
    [ObservableProperty] public partial bool ForceDemoMode { get; set; }
    [ObservableProperty] public partial string VersionTypeOverride { get; set; } = "";
    [ObservableProperty] public partial string GlobalWrapperCommand { get; set; } = "";

    // ── Networking & downloads ───────────────────────────────────────────

    [ObservableProperty] public partial bool FullHashVerification { get; set; }
    [ObservableProperty] public partial double DownloadRetryAttempts { get; set; }

    [ObservableProperty] public partial string MirrorSummary { get; set; } = "";
    [ObservableProperty] public partial string PlatformsSummary { get; set; } = "";
    [ObservableProperty] public partial string DiscordSummary { get; set; } = "";
    [ObservableProperty] public partial string BrokerSummary { get; set; } = "";

    // ── UI, rendering & layout ───────────────────────────────────────────

    [ObservableProperty] public partial bool ShowPerformanceOverlay { get; set; }
    [ObservableProperty] public partial bool WinUiFrameRateCounter { get; set; }
    [ObservableProperty] public partial bool WinUiTextPerformance { get; set; }
    [ObservableProperty] public partial bool WinUiFailFastOnErrors { get; set; }
    [ObservableProperty] public partial bool PretendArm64 { get; set; }
    [ObservableProperty] public partial bool ShowInternalIds { get; set; }
    [ObservableProperty] public partial bool ShowAdvancedInstanceSettings { get; set; }

    // ── Advanced configuration (Client IDs, API keys, endpoints, HTTP) ───

    public static string DefaultMicrosoftClientId => MicrosoftAuthOptions.FluoriteClientId;
    public static string DefaultMicrosoftAuthority => "https://login.microsoftonline.com/consumers/oauth2/v2.0";
    public static string DefaultDiscordAppId => DiscordService.FluoriteApplicationId;
    public static string DefaultMclogsEndpoint => MclogsClient.DefaultEndpointUrl;
    public static string DefaultBmclapiMirror => MirrorTable.DefaultBmclapiBase;
    public static string DefaultMcimMirror => MirrorTable.DefaultMcimBase;
    public static string DefaultUserAgent => FluoriteInfo.UserAgent;

    [ObservableProperty] public partial string MicrosoftClientIdOverride { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMicrosoftAuthorityInvalid))]
    public partial string MicrosoftAuthorityOverride { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurseForgeApiKeyOverride))]
    public partial string CurseForgeApiKeyOverride { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDiscordAppIdInvalid))]
    public partial string DiscordAppIdOverride { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMclogsEndpointInvalid))]
    public partial string MclogsEndpointOverride { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBmclapiMirrorInvalid))]
    public partial string BmclapiMirrorOverride { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMcimMirrorInvalid))]
    public partial string McimMirrorOverride { get; set; } = "";

    [ObservableProperty] public partial string HttpUserAgentOverride { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHttpProxyInvalid))]
    public partial string HttpProxyOverride { get; set; } = "";

    public bool HasCurseForgeApiKeyOverride => !string.IsNullOrEmpty(CurseForgeApiKeyOverride);
    public bool IsMicrosoftAuthorityInvalid => !string.IsNullOrWhiteSpace(MicrosoftAuthorityOverride) && DeveloperSettings.NormalizeHttpUrl(MicrosoftAuthorityOverride) is null;
    public bool IsDiscordAppIdInvalid => !string.IsNullOrWhiteSpace(DiscordAppIdOverride) && DeveloperSettings.NormalizeDiscordAppId(DiscordAppIdOverride) is null;
    public bool IsMclogsEndpointInvalid => !string.IsNullOrWhiteSpace(MclogsEndpointOverride) && DeveloperSettings.NormalizeHttpUrl(MclogsEndpointOverride) is null;
    public bool IsBmclapiMirrorInvalid => !string.IsNullOrWhiteSpace(BmclapiMirrorOverride) && DeveloperSettings.NormalizeHttpUrl(BmclapiMirrorOverride) is null;
    public bool IsMcimMirrorInvalid => !string.IsNullOrWhiteSpace(McimMirrorOverride) && DeveloperSettings.NormalizeHttpUrl(McimMirrorOverride) is null;
    public bool IsHttpProxyInvalid => !string.IsNullOrWhiteSpace(HttpProxyOverride) && DeveloperSettings.NormalizeHttpUrl(HttpProxyOverride) is null;

    // ── Memory & storage ─────────────────────────────────────────────────

    [ObservableProperty] public partial string MemorySummary { get; set; } = "";
    [ObservableProperty] public partial string MemoryProcessInfo { get; set; } = "";
    [ObservableProperty] public partial string MemoryBreakdownText { get; set; } = "";
    [ObservableProperty] public partial string MemoryGcInfo { get; set; } = "";
    [ObservableProperty] public partial string? MemoryTrimStatus { get; set; }

    [ObservableProperty] public partial string CacheTotalText { get; set; } = "";
    [ObservableProperty] public partial string NewsCacheSize { get; set; } = "";
    [ObservableProperty] public partial string SkinsCacheSize { get; set; } = "";
    [ObservableProperty] public partial string ManifestCacheSize { get; set; } = "";
    [ObservableProperty] public partial string WebView2CacheSize { get; set; } = "";
    [ObservableProperty] public partial bool IsBusyCache { get; set; }
    [ObservableProperty] public partial string? CacheStatus { get; set; }
    [ObservableProperty] public partial string? NotificationStatus { get; set; }
    [ObservableProperty] public partial string? ResetStatus { get; set; }

    // ── Property change handlers ─────────────────────────────────────────

    partial void OnEnabledChanged(bool value) => Persist(d => d.Enabled = value, restart: HasStartupOverrides());
    partial void OnVerboseLoggingChanged(bool value) => Persist(d => d.VerboseLogging = value);
    partial void OnTraceFirstChanceExceptionsChanged(bool value) => Persist(d => d.TraceFirstChanceExceptions = value);
    partial void OnShowDeveloperBadgeChanged(bool value) => Persist(d => d.ShowDeveloperBadge = value);
    partial void OnEnableJdwpChanged(bool value) => Persist(d => d.EnableJdwp = value);

    partial void OnJdwpPortChanged(double value)
    {
        if (double.IsNaN(value))
        {
            JdwpPort = DeveloperSettings.DefaultJdwpPort;
            return;
        }
        var port = Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero), DeveloperSettings.MinJdwpPort, DeveloperSettings.MaxJdwpPort);
        if (value != port)
        {
            JdwpPort = port;
            return;
        }
        Persist(d => d.JdwpPort = port);
    }

    partial void OnJdwpSuspendChanged(bool value) => Persist(d => d.JdwpSuspend = value);
    partial void OnArgFileModeIndexChanged(int value) => Persist(d => d.ArgFileMode = (ArgFileMode)Math.Clamp(value, 0, 2));
    partial void OnKeepArgFileChanged(bool value) => Persist(d => d.KeepArgFile = value);
    partial void OnLogLaunchCommandChanged(bool value) => Persist(d => d.LogLaunchCommand = value);
    partial void OnForceDemoModeChanged(bool value) => Persist(d => d.ForceDemoMode = value);

    partial void OnVersionTypeOverrideChanged(string value) =>
        Persist(d => d.VersionTypeOverride = string.IsNullOrWhiteSpace(value) ? null : value.Trim());

    partial void OnGlobalWrapperCommandChanged(string value) =>
        Persist(d => d.GlobalWrapperCommand = Core.Launch.CommandLine.ToSingleLine(value));

    partial void OnFullHashVerificationChanged(bool value) => Persist(d => d.FullHashVerification = value);

    partial void OnDownloadRetryAttemptsChanged(double value)
    {
        if (double.IsNaN(value))
        {
            DownloadRetryAttempts = DeveloperSettings.DefaultDownloadRetryAttempts;
            return;
        }
        var attempts = Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero),
            DeveloperSettings.MinDownloadRetryAttempts, DeveloperSettings.MaxDownloadRetryAttempts);
        if (value != attempts)
        {
            DownloadRetryAttempts = attempts;
            return;
        }
        Persist(d => d.DownloadRetryAttempts = attempts);
    }

    partial void OnShowPerformanceOverlayChanged(bool value) => Persist(d => d.ShowPerformanceOverlay = value);
    partial void OnWinUiFrameRateCounterChanged(bool value) => Persist(d => d.WinUiFrameRateCounter = value);
    partial void OnWinUiTextPerformanceChanged(bool value) => Persist(d => d.WinUiTextPerformance = value);
    partial void OnWinUiFailFastOnErrorsChanged(bool value) => Persist(d => d.WinUiFailFastOnErrors = value);
    partial void OnPretendArm64Changed(bool value) => Persist(d => d.PretendArm64 = value);
    partial void OnShowInternalIdsChanged(bool value) => Persist(d => d.ShowInternalIds = value);
    partial void OnShowAdvancedInstanceSettingsChanged(bool value) => Persist(d => d.ShowAdvancedInstanceSettings = value);

    partial void OnMicrosoftClientIdOverrideChanged(string value) =>
        Persist(d => d.MicrosoftClientIdOverride = DeveloperSettings.NormalizeText(value), restart: true);

    partial void OnMicrosoftAuthorityOverrideChanged(string value) =>
        Persist(d => d.MicrosoftAuthorityOverride = DeveloperSettings.NormalizeText(value), restart: true);

    partial void OnCurseForgeApiKeyOverrideChanged(string value) =>
        Persist(d => d.CurseForgeApiKeyOverride = DeveloperSettings.NormalizeText(value), restart: true);

    partial void OnDiscordAppIdOverrideChanged(string value) =>
        Persist(d => d.DiscordAppIdOverride = DeveloperSettings.NormalizeText(value), restart: true);

    partial void OnMclogsEndpointOverrideChanged(string value) =>
        Persist(d => d.MclogsEndpointOverride = DeveloperSettings.NormalizeText(value));

    partial void OnBmclapiMirrorOverrideChanged(string value) =>
        Persist(d => d.BmclapiMirrorOverride = DeveloperSettings.NormalizeText(value), restart: true);

    partial void OnMcimMirrorOverrideChanged(string value) =>
        Persist(d => d.McimMirrorOverride = DeveloperSettings.NormalizeText(value), restart: true);

    partial void OnHttpUserAgentOverrideChanged(string value) =>
        Persist(d => d.HttpUserAgentOverride = DeveloperSettings.NormalizeText(value), restart: true);

    partial void OnHttpProxyOverrideChanged(string value) =>
        Persist(d => d.HttpProxyOverride = DeveloperSettings.NormalizeText(value), restart: true);

    [RelayCommand]
    private void ClearCurseForgeApiKey() => CurseForgeApiKeyOverride = "";

    private void Persist(Action<DeveloperSettings> apply, bool restart = false)
    {
        if (_loading)
            return;
        apply(_dev.Options);
        _dev.SaveAndApply();
        if (restart)
            RestartRequired = true;
    }

    public void RefreshIntegrations()
    {
        MirrorSummary = $"{_mirrors.Kind} (prefer mirror: {_mirrors.Prefer}), parallel: {_settings.Current.MaxParallelDownloads}";
        PlatformsSummary = string.Join(", ", _content.Platforms.Select(p => p.Platform.ToString()));
        DiscordSummary = _discord.IsAvailable
            ? (_settings.Current.ShowDiscordPresence ? Loc.Get("Dev_StatusEnabled") : Loc.Get("Dev_StatusAvailableOff"))
            : Loc.Get("Dev_StatusUnavailable");
        BrokerSummary = _accounts.Broker is not null ? Loc.Get("Dev_StatusAvailable") : Loc.Get("Dev_StatusUnavailable");
    }

    // ── Commands ─────────────────────────────────────────────────────────

    [RelayCommand]
    public void RefreshMemory()
    {
        var snap = DeveloperService.CaptureMemory();
        MemorySummary = Loc.Format("Dev_MemorySummary", snap.ManagedHeapMb, snap.WorkingSetMb);
        MemoryProcessInfo = Loc.Format("Dev_MemoryProcessInfo", Environment.ProcessId, snap.ThreadCount, snap.HandleCount, FormatUptime(snap.Uptime));
        MemoryBreakdownText = Loc.Format("Dev_MemoryBreakdownInfo", snap.ManagedHeapMb, snap.PrivateBytesMb, snap.WorkingSetMb, snap.PeakWorkingSetMb);
        MemoryGcInfo = Loc.Format("Dev_MemoryGcInfo", snap.Gen0, snap.Gen1, snap.Gen2, snap.GcMode);
    }

    private static string FormatUptime(TimeSpan span) =>
        span.TotalHours >= 1
            ? string.Format(CultureInfo.InvariantCulture, "{0:0}h {1:00}m {2:00}s", Math.Floor(span.TotalHours), span.Minutes, span.Seconds)
            : span.TotalMinutes >= 1
                ? string.Format(CultureInfo.InvariantCulture, "{0}m {1:00}s", span.Minutes, span.Seconds)
                : string.Format(CultureInfo.InvariantCulture, "{0}s", span.Seconds);

    [RelayCommand]
    private void TrimMemory()
    {
        var report = DeveloperService.TrimMemoryNow();
        RefreshMemory();
        var freedWs = Math.Max(0, report.Before.WorkingSetMb - report.After.WorkingSetMb);
        var freedHeap = Math.Max(0, report.Before.ManagedHeapMb - report.After.ManagedHeapMb);
        MemoryTrimStatus = Loc.Format("Dev_MemoryTrimmed", freedHeap, freedWs);
    }

    [RelayCommand]
    public async Task RefreshCachesAsync()
    {
        if (IsBusyCache)
            return;
        CacheStatus = null;
        await MeasureCachesCoreAsync();
    }

    private async Task MeasureCachesCoreAsync()
    {
        IsBusyCache = true;
        try
        {
            var summary = await DeveloperService.MeasureCachesAsync();
            CacheTotalText = string.IsNullOrEmpty(CacheStatus)
                ? Formats.Size(summary.TotalBytes)
                : $"{Formats.Size(summary.TotalBytes)} ({CacheStatus})";
            NewsCacheSize = Formats.Size(summary.NewsBytes);
            SkinsCacheSize = Formats.Size(summary.SkinsBytes);
            ManifestCacheSize = Formats.Size(summary.VersionManifestBytes);
            WebView2CacheSize = Formats.Size(summary.WebView2Bytes);
        }
        finally
        {
            IsBusyCache = false;
        }
    }

    [RelayCommand]
    private Task ClearCachesAsync() => RunClearCacheAsync(DeveloperService.ClearCachesAsync);

    [RelayCommand]
    private Task ClearNewsCacheAsync() => RunClearCacheAsync(DeveloperService.ClearNewsCacheAsync);

    [RelayCommand]
    private Task ClearSkinsCacheAsync() => RunClearCacheAsync(DeveloperService.ClearSkinsCacheAsync);

    [RelayCommand]
    private Task ClearManifestCacheAsync() => RunClearCacheAsync(DeveloperService.ClearVersionManifestCacheAsync);

    [RelayCommand]
    private Task ClearWebView2CacheAsync() => RunClearCacheAsync(DeveloperService.ClearWebView2CacheAsync);

    private async Task RunClearCacheAsync(Func<CancellationToken, Task<int>> clearAction)
    {
        if (IsBusyCache)
            return;
        IsBusyCache = true;
        CacheStatus = null;
        try
        {
            var deleted = await clearAction(CancellationToken.None);
            CacheStatus = Loc.Format("Dev_CacheCleared", deleted);
        }
        finally
        {
            IsBusyCache = false;
        }
        await MeasureCachesCoreAsync();
    }

    [RelayCommand]
    private static void OpenSettingsJson() => DeveloperService.OpenPath(DeveloperService.SettingsFilePath);

    [RelayCommand]
    private static void OpenDataFolder() => DeveloperService.OpenPath(AppPaths.DataRoot, createDir: true);

    [RelayCommand]
    private static void OpenLogsFolder() => DeveloperService.OpenPath(AppPaths.LogsDir, createDir: true);

    [RelayCommand]
    private static void OpenSessionsFolder() => DeveloperService.OpenPath(DeveloperService.SessionsDir, createDir: true);

    [RelayCommand]
    private static void OpenRuntimesFolder() => DeveloperService.OpenPath(DeveloperService.RuntimesDir, createDir: true);

    [RelayCommand]
    private static void OpenVersionsFolder() => DeveloperService.OpenPath(DeveloperService.VersionsDir, createDir: true);

    [RelayCommand]
    private static void LaunchFresh() => DeveloperService.LaunchFreshProcess();

    [RelayCommand]
    private void SendTestNotification()
    {
        var sent = _notifications.ShowTestNotification();
        NotificationStatus = Loc.Get(sent ? "Dev_TestNotificationSent" : "Dev_TestNotificationUnavailable");
    }

    [RelayCommand]
    private void ResetDefaults()
    {
        var hadStartupOverrides = HasStartupOverrides();
        _dev.Options.ResetToDefaults(keepEnabled: Enabled);
        _dev.SaveAndApply();
        SyncFromSettings();
        if (hadStartupOverrides)
            RestartRequired = true;
        ResetStatus = Loc.Get("Dev_ResetDone");
    }

    private bool HasStartupOverrides() =>
        !string.IsNullOrWhiteSpace(_dev.Options.MicrosoftClientIdOverride)
        || !string.IsNullOrWhiteSpace(_dev.Options.MicrosoftAuthorityOverride)
        || !string.IsNullOrWhiteSpace(_dev.Options.CurseForgeApiKeyOverride)
        || !string.IsNullOrWhiteSpace(_dev.Options.DiscordAppIdOverride)
        || !string.IsNullOrWhiteSpace(_dev.Options.BmclapiMirrorOverride)
        || !string.IsNullOrWhiteSpace(_dev.Options.McimMirrorOverride)
        || !string.IsNullOrWhiteSpace(_dev.Options.HttpUserAgentOverride)
        || !string.IsNullOrWhiteSpace(_dev.Options.HttpProxyOverride);

    public Task<string> BuildEnvironmentReportAsync() =>
        _dev.BuildEnvironmentReportAsync(_instances, _java, _runner, _discord, _content, _accounts, _mirrors);
}

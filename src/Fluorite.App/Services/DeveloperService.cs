using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using Fluorite.Auth.Accounts;
using Fluorite.Auth.Microsoft;
using Fluorite.Core;
using Fluorite.Core.Diagnostics;
using Fluorite.Core.Instances;
using Fluorite.Core.Java;
using Fluorite.Core.Net;
using Fluorite.Core.Platform;
using Fluorite.Core.Settings;
using Fluorite.Modding.Content;
using Fluorite.Platform.Windows;
using Fluorite.Platform.Windows.Diagnostics;
using Microsoft.UI.Xaml;
using Serilog.Core;
using Serilog.Events;

namespace Fluorite.App.Services;

public sealed record HudMemorySnapshot(double ManagedHeapMb, double WorkingSetMb, int Gen0, int Gen1, int Gen2);

public sealed record MemorySnapshot(
    double ManagedHeapMb,
    double WorkingSetMb,
    double PrivateBytesMb,
    double PeakWorkingSetMb,
    int Gen0,
    int Gen1,
    int Gen2,
    int ThreadCount,
    int HandleCount,
    TimeSpan Uptime,
    string GcMode);

public sealed record MemoryTrimReport(MemorySnapshot Before, MemorySnapshot After);

public sealed record CacheSummary(long NewsBytes, long SkinsBytes, long VersionManifestBytes, long WebView2Bytes)
{
    public long TotalBytes => NewsBytes + SkinsBytes + VersionManifestBytes + WebView2Bytes;
}

/// <summary>
/// Runtime coordinator for Developer Options: live Serilog log level, first-chance exception tracing,
/// WinUI DebugSettings, DownloadEngine verification/retries, caches, log reading, and environment reports.
/// </summary>
public sealed class DeveloperService
{
    private readonly SettingsService _settings;
    private readonly LoggingLevelSwitch _logLevel;
    private readonly DownloadEngineOptions _downloadOptions;
    private readonly MicrosoftAuthOptions _microsoftAuth;
    private readonly MclogsClient _mclogs;
    private readonly string? _startupProxyRedacted;
    private readonly string? _startupUserAgent;
    private static readonly Lock s_exceptionLogGate = new();
    [ThreadStatic] private static bool s_inFirstChance;
    private bool _firstChanceHooked;

    public DeveloperService(
        SettingsService settings,
        LoggingLevelSwitch logLevel,
        DownloadEngineOptions downloadOptions,
        MicrosoftAuthOptions microsoftAuth,
        MclogsClient mclogs)
    {
        _settings = settings;
        _logLevel = logLevel;
        _downloadOptions = downloadOptions;
        _microsoftAuth = microsoftAuth;
        _mclogs = mclogs;
        var dev = settings.Current.Developer;
        var forceDev = StartupFlags.Current.Developer;
        _startupProxyRedacted = DeveloperSettings.RedactProxyUrl(dev.EffectiveOverride(dev.HttpProxyOverride, forceDev));
        _startupUserAgent = dev.EffectiveOverride(dev.HttpUserAgentOverride, forceDev);
        ApplyAll();
    }

    public DeveloperSettings Options => _settings.Current.Developer;

    /// <summary>True when developer options are turned on in settings or forced for this session via <c>--dev</c>.</summary>
    public bool IsEnabled => StartupFlags.Current.Developer || Options.Enabled;

    /// <summary>True when <c>--dev</c> forced developer options on for this process.</summary>
    public static bool ForcedByFlag => StartupFlags.Current.Developer;

    public bool EffectiveVerboseLogging => StartupFlags.Current.Verbose || (IsEnabled && Options.VerboseLogging);
    public bool EffectiveTraceExceptions => StartupFlags.Current.TraceExceptions || (IsEnabled && Options.TraceFirstChanceExceptions);
    public bool EffectivePretendArm64 => StartupFlags.Current.PretendArm64 || (IsEnabled && Options.PretendArm64);
    public bool ShowDeveloperBadge => IsEnabled && Options.ShowDeveloperBadge;
    public bool ShowPerformanceOverlay => IsEnabled && Options.ShowPerformanceOverlay;
    public bool ShowInternalIds => IsEnabled && Options.ShowInternalIds;
    public bool ShowAdvancedInstanceSettings => IsEnabled && Options.ShowAdvancedInstanceSettings;
    public bool LogLaunchCommand => IsEnabled && Options.LogLaunchCommand;
    public bool KeepArgFile => IsEnabled && Options.KeepArgFile;
    public bool ForceDemoMode => IsEnabled && Options.ForceDemoMode;

    public int ActiveOverrideCount => Options.CountActiveOverrides(forceEnabled: StartupFlags.Current.Developer);

    /// <summary>Raised whenever developer options are toggled or modified.</summary>
    public event EventHandler? Changed;

    /// <summary>Unlocks and turns on Developer Options (7 clicks on version in Settings › About).</summary>
    public void Unlock()
    {
        if (!Options.Enabled)
        {
            Options.Enabled = true;
            _settings.Save();
        }
        ApplyAll();
        NotifyChanged();
    }

    /// <summary>Persists settings, reapplies every live runtime hook, and notifies UI listeners.</summary>
    public void SaveAndApply()
    {
        _settings.Save();
        ApplyAll();
        NotifyChanged();
    }

    public void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>Applies all live runtime developer hooks (logging, exceptions, downloads, mclo.gs endpoint, WinUI DebugSettings).</summary>
    public void ApplyAll()
    {
        _logLevel.MinimumLevel = EffectiveVerboseLogging ? LogEventLevel.Debug : LogEventLevel.Information;
        _downloadOptions.VerifyMode = Options.EffectiveVerifyMode(StartupFlags.Current.Developer);
        _downloadOptions.AttemptsPerSource = Options.EffectiveDownloadAttempts(StartupFlags.Current.Developer);
        var mclogsUrl = DeveloperSettings.NormalizeHttpUrl(Options.EffectiveOverride(Options.MclogsEndpointOverride, StartupFlags.Current.Developer));
        _mclogs.Endpoint = mclogsUrl is not null ? new Uri(mclogsUrl) : new Uri(MclogsClient.DefaultEndpointUrl);
        ApplyFirstChanceTracing();
        ApplyWinUiDebugSettings();
    }

    /// <summary>Applies WinUI <see cref="DebugSettings"/> flags once <see cref="Application.Current"/> is initialized.</summary>
    public void ApplyWinUiDebugSettings()
    {
        try
        {
            if (Application.Current?.DebugSettings is not { } debug)
                return;
            var active = IsEnabled;
            debug.EnableFrameRateCounter = active && Options.WinUiFrameRateCounter;
            debug.IsTextPerformanceVisualizationEnabled = active && Options.WinUiTextPerformance;
            debug.FailFastOnErrors = active && Options.WinUiFailFastOnErrors;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            // Called before the UI thread / Application is ready; App.OnLaunched calls ApplyWinUiDebugSettings again.
        }
    }

    private void ApplyFirstChanceTracing()
    {
        var shouldHook = EffectiveTraceExceptions;
        if (shouldHook && !_firstChanceHooked)
        {
            Directory.CreateDirectory(AppPaths.LogsDir);
            AppDomain.CurrentDomain.FirstChanceException += OnFirstChanceException;
            _firstChanceHooked = true;
        }
        else if (!shouldHook && _firstChanceHooked)
        {
            AppDomain.CurrentDomain.FirstChanceException -= OnFirstChanceException;
            _firstChanceHooked = false;
        }
    }

    private void OnFirstChanceException(object? sender, FirstChanceExceptionEventArgs e)
    {
        // Guard against re-entrant exceptions thrown while writing to exceptions.log (would otherwise StackOverflow).
        if (s_inFirstChance)
            return;
        s_inFirstChance = true;
        try
        {
            var path = ExceptionsLogPath;
            lock (s_exceptionLogGate)
            {
                Directory.CreateDirectory(AppPaths.LogsDir);
                File.AppendAllText(path,
                    $"{DateTime.Now:HH:mm:ss.fff} [T{Environment.CurrentManagedThreadId}] {e.Exception.GetType().FullName}: {e.Exception.Message}\n{Environment.StackTrace}\n\n");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            s_inFirstChance = false;
        }
    }

    // ── Paths & logs ─────────────────────────────────────────────────────

    public static string SettingsFilePath => Path.Combine(AppPaths.DataRoot, "settings.json");
    public static string ExceptionsLogPath => Path.Combine(AppPaths.LogsDir, "exceptions.log");
    public static string CacheDir => Path.Combine(AppPaths.DataRoot, "cache");
    public static string SessionsDir => Path.Combine(AppPaths.DataRoot, "sessions");
    public static string RuntimesDir => Path.Combine(AppPaths.DataRoot, "runtime");
    public static string VersionsDir => Path.Combine(AppPaths.DataRoot, "versions");

    public static string? GetLatestLauncherLogPath()
    {
        try
        {
            if (!Directory.Exists(AppPaths.LogsDir))
                return null;
            return new DirectoryInfo(AppPaths.LogsDir)
                .EnumerateFiles("launcher-*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault()?.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Reads the last <paramref name="maxLines"/> lines of a log file without locking out active writers.</summary>
    public static (string Text, string? Error) TryReadLogTail(string? path, int maxLines = 400)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return ("", null);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            const long maxReadBytes = 512 * 1024;
            if (stream.Length > maxReadBytes)
                stream.Seek(-maxReadBytes, SeekOrigin.End);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var text = reader.ReadToEnd();
            var lines = text.Split('\n');
            if (lines.Length <= maxLines)
                return (text, null);
            return (string.Join('\n', lines[^maxLines..]), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ("", ex.Message);
        }
    }

    public static bool ClearExceptionsLog()
    {
        lock (s_exceptionLogGate)
        {
            try
            {
                if (File.Exists(ExceptionsLogPath))
                    File.WriteAllText(ExceptionsLogPath, "");
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    // ── Memory & GC ──────────────────────────────────────────────────────

    /// <summary>Lightweight allocation-free snapshot for the 1s title-bar HUD (avoids Process.Threads enumeration).</summary>
    public static HudMemorySnapshot CaptureHudMemory() => new(
        GC.GetTotalMemory(forceFullCollection: false) / 1_048_576.0,
        Environment.WorkingSet / 1_048_576.0,
        GC.CollectionCount(0),
        GC.CollectionCount(1),
        GC.CollectionCount(2));

    public static MemorySnapshot CaptureMemory()
    {
        var managedMb = GC.GetTotalMemory(forceFullCollection: false) / 1_048_576.0;
        double wsMb = 0, privateMb = 0, peakWsMb = 0;
        int threads = 0, handles = 0;
        var uptime = TimeSpan.Zero;
        try
        {
            using var proc = Process.GetCurrentProcess();
            wsMb = proc.WorkingSet64 / 1_048_576.0;
            privateMb = proc.PrivateMemorySize64 / 1_048_576.0;
            peakWsMb = proc.PeakWorkingSet64 / 1_048_576.0;
            threads = proc.Threads.Count;
            handles = proc.HandleCount;
            uptime = DateTime.Now - proc.StartTime;
            if (uptime < TimeSpan.Zero)
                uptime = TimeSpan.Zero;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        var gcMode = $"{(GCSettings.IsServerGC ? "Server" : "Workstation")} ({GCSettings.LatencyMode})";
        return new MemorySnapshot(
            managedMb, wsMb, privateMb, peakWsMb,
            GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2),
            threads, handles, uptime, gcMode);
    }

    public static MemoryTrimReport TrimMemoryNow()
    {
        var before = CaptureMemory();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        NativeHeap.Compact();
        var after = CaptureMemory();
        return new MemoryTrimReport(before, after);
    }

    // ── Caches ───────────────────────────────────────────────────────────

    private static string NewsCacheDir => Path.Combine(CacheDir, "news");
    private static string SkinsCacheDir => Path.Combine(CacheDir, "skins");
    private static string WebView2CacheDir => Path.Combine(CacheDir, "webview2");
    private static string VersionManifestCacheFile => Path.Combine(VersionsDir, "version_manifest_v2.json");

    public static Task<CacheSummary> MeasureCachesAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        var news = DirectorySize(NewsCacheDir, ct);
        var skins = DirectorySize(SkinsCacheDir, ct);
        var manifest = File.Exists(VersionManifestCacheFile) ? new FileInfo(VersionManifestCacheFile).Length : 0;
        var webview = DirectorySize(WebView2CacheDir, ct);
        return new CacheSummary(news, skins, manifest, webview);
    }, ct);

    public static Task<int> ClearCachesAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        var deleted = 0;
        deleted += DeleteDirectoryContents(NewsCacheDir, ct);
        deleted += DeleteDirectoryContents(SkinsCacheDir, ct);
        deleted += DeleteDirectoryContents(WebView2CacheDir, ct);
        deleted += DeleteVersionManifestCache();
        return deleted;
    }, ct);

    public static Task<int> ClearNewsCacheAsync(CancellationToken ct = default) =>
        Task.Run(() => DeleteDirectoryContents(NewsCacheDir, ct), ct);

    public static Task<int> ClearSkinsCacheAsync(CancellationToken ct = default) =>
        Task.Run(() => DeleteDirectoryContents(SkinsCacheDir, ct), ct);

    public static Task<int> ClearVersionManifestCacheAsync(CancellationToken ct = default) =>
        Task.Run(DeleteVersionManifestCache, ct);

    public static Task<int> ClearWebView2CacheAsync(CancellationToken ct = default) =>
        Task.Run(() => DeleteDirectoryContents(WebView2CacheDir, ct), ct);

    private static int DeleteVersionManifestCache()
    {
        try
        {
            if (File.Exists(VersionManifestCacheFile))
            {
                File.Delete(VersionManifestCacheFile);
                return 1;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return 0;
    }

    private static long DirectorySize(string path, CancellationToken ct)
    {
        if (!Directory.Exists(path))
            return 0;
        long total = 0;
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", opts))
            {
                ct.ThrowIfCancellationRequested();
                total += file.Length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return total;
    }

    private static int DeleteDirectoryContents(string path, CancellationToken ct)
    {
        if (!Directory.Exists(path))
            return 0;
        var count = 0;
        var dir = new DirectoryInfo(path);
        var fileOpts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try
        {
            foreach (var file in dir.EnumerateFiles("*", fileOpts))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    file.Delete();
                    count++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
            var dirOpts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var sub in dir.EnumerateDirectories("*", dirOpts))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    sub.Delete(recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return count;
    }

    // ── Actions & diagnostics ────────────────────────────────────────────

    public static void LaunchFreshProcess()
    {
        if (Environment.ProcessPath is not { Length: > 0 } exe)
            return;
        try
        {
            using var proc = Process.Start(new ProcessStartInfo(exe, "--fresh") { UseShellExecute = false });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
        }
    }

    public static void OpenPath(string path, bool createDir = false)
    {
        try
        {
            if (createDir)
                Directory.CreateDirectory(path);
            if (!Directory.Exists(path) && !File.Exists(path))
                return;
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
        }
    }

    public static string BuildBuildBadge()
    {
#if DEBUG
        const string config = "Debug";
#else
        const string config = "Release";
#endif
        var packaging = PackageInfo.HasPackageIdentity ? "MSIX" : "Unpackaged";
        return $"{FluoriteInfo.Version} ({RuntimeInformation.ProcessArchitecture}, {config}, {packaging})";
    }

    public async Task<string> BuildEnvironmentReportAsync(
        InstanceRegistry instances,
        JavaManager java,
        GameRunner runner,
        DiscordService discord,
        ContentService content,
        AccountService accounts,
        MirrorTable mirrors)
    {
        var inv = CultureInfo.InvariantCulture;
        var d = Options;
        var mem = CaptureMemory();
        var sb = new StringBuilder();
        sb.AppendLine("=== Fluorite Launcher Developer Report ===");
        sb.AppendLine(inv, $"Timestamp: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine(inv, $"Build: {BuildBuildBadge()}");
        sb.AppendLine(inv, $".NET: {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine(inv, $"WinAppSDK: {ViewModels.SettingsViewModel.WinAppSdkRuntimeDetails}");
        sb.AppendLine(inv, $"OS: {SystemInfo.WindowsVersion} ({RuntimePlatform.Current.OsArch})");
        if (SystemInfo.ProcessorName is { } cpu)
            sb.AppendLine(inv, $"CPU: {cpu}");
        sb.AppendLine(inv, $"System RAM: {Core.Launch.MemoryAdvisor.SystemMemoryMb / 1024.0:0.0} GB");
        sb.AppendLine(inv, $"Process Memory: Managed {mem.ManagedHeapMb:0.0} MB | Working Set {mem.WorkingSetMb:0.0} MB | GC {mem.Gen0}/{mem.Gen1}/{mem.Gen2}");
        sb.AppendLine(inv, $"PID: {Environment.ProcessId}");
        sb.AppendLine(inv, $"Executable: {Environment.ProcessPath ?? "?"}");
        sb.AppendLine(inv, $"Data Root: {AppPaths.DataRoot}");
        sb.AppendLine(inv, $"Default Root: {AppPaths.DefaultRoot}");
        sb.AppendLine(inv, $"UI Culture: {CultureInfo.CurrentUICulture.Name}");
        sb.AppendLine();

        sb.AppendLine("--- Integrations & Network ---");
        sb.AppendLine(inv, $"Download Source: {mirrors.Kind} (Prefer mirror: {mirrors.Prefer})");
        sb.AppendLine(inv, $"BMCLAPI Mirror: {mirrors.BmclapiBase} | MCIM Mirror: {mirrors.McimBase}");
        sb.AppendLine(inv, $"Max Parallel Downloads: {_settings.Current.MaxParallelDownloads}");
        sb.AppendLine(inv, $"Verify Mode: {_downloadOptions.VerifyMode} | Retries: {_downloadOptions.AttemptsPerSource}");
        sb.AppendLine(inv, $"Content Platforms: {string.Join(", ", content.Platforms.Select(p => p.Platform))}");
        sb.AppendLine(inv, $"CurseForge API Key: {(d.EffectiveOverride(d.CurseForgeApiKeyOverride, StartupFlags.Current.Developer) is not null ? "Custom override" : content.Has(Fluorite.Modding.Platforms.ContentPlatform.CurseForge) ? "Env / Build" : "Not configured")}");
        sb.AppendLine(inv, $"Microsoft Client ID: {_microsoftAuth.ClientId}{(_microsoftAuth.ClientId == MicrosoftAuthOptions.FluoriteClientId ? " (built-in)" : " (custom)")}");
        sb.AppendLine(inv, $"Microsoft Authority: {_microsoftAuth.Authority}");
        sb.AppendLine(inv, $"Discord RPC: {(discord.IsAvailable ? $"AppId {discord.ActiveApplicationId}{(discord.ActiveApplicationId == DiscordService.FluoriteApplicationId ? " (built-in)" : " (custom)")}" : "Unavailable")} (Enabled: {_settings.Current.ShowDiscordPresence})");
        sb.AppendLine(inv, $"mclo.gs Endpoint: {_mclogs.Endpoint}");
        sb.AppendLine(inv, $"HTTP Proxy: {_startupProxyRedacted ?? "(system)"}");
        sb.AppendLine(inv, $"HTTP User-Agent: {_startupUserAgent ?? "(default)"}");
        sb.AppendLine(inv, $"WAM Broker Present: {accounts.Broker is not null}");
        sb.AppendLine();

        sb.AppendLine("--- Startup Flags ---");
        var f = StartupFlags.Current;
        sb.AppendLine(inv, $"Developer (--dev): {f.Developer} | Fresh: {f.Fresh} | Verbose: {f.Verbose} | TraceExceptions: {f.TraceExceptions} | PretendArm64: {f.PretendArm64}");
        if (f.Root is not null) sb.AppendLine(inv, $"Root override: {f.Root}");
        if (f.Language is not null) sb.AppendLine(inv, $"Language override: {f.Language}");
        if (f.Theme is not null) sb.AppendLine(inv, $"Theme override: {f.Theme}");
        sb.AppendLine();

        sb.AppendLine("--- Developer Options ---");
        sb.AppendLine(inv, $"Enabled: {d.Enabled} (Effective: {IsEnabled}, Active overrides: {ActiveOverrideCount})");
        sb.AppendLine(inv, $"VerboseLogging: {d.VerboseLogging} | TraceFirstChanceExceptions: {d.TraceFirstChanceExceptions}");
        sb.AppendLine(inv, $"JDWP: {d.EnableJdwp} (Port: {d.ClampedJdwpPort}, Suspend: {d.JdwpSuspend})");
        sb.AppendLine(inv, $"ArgFileMode: {d.ArgFileMode} | KeepArgFile: {d.KeepArgFile} | LogLaunchCommand: {d.LogLaunchCommand}");
        sb.AppendLine(inv, $"ForceDemoMode: {d.ForceDemoMode} | VersionTypeOverride: {d.VersionTypeOverride ?? "(none)"} | GlobalWrapper: {d.GlobalWrapperCommand ?? "(none)"}");
        sb.AppendLine(inv, $"FullHashVerification: {d.FullHashVerification} | DownloadRetryAttempts: {d.ClampedDownloadRetryAttempts}");
        sb.AppendLine(inv, $"HUD: {d.ShowPerformanceOverlay} | WinUI FPS: {d.WinUiFrameRateCounter} | TextPerf: {d.WinUiTextPerformance} | FailFast: {d.WinUiFailFastOnErrors}");
        sb.AppendLine(inv, $"PretendArm64: {d.PretendArm64} | ShowInternalIds: {d.ShowInternalIds} | AdvancedInstanceSettings: {d.ShowAdvancedInstanceSettings}");
        sb.AppendLine();

        sb.AppendLine("--- State ---");
        try
        {
            var list = await instances.GetInstancesAsync();
            sb.AppendLine(inv, $"Instances: {list.Count} ({list.Count(i => i.IsExternal)} external)");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            sb.AppendLine(inv, $"Instances: error ({ex.Message})");
        }
        try
        {
            var javas = await java.GetInstallationsAsync();
            sb.AppendLine(inv, $"Java Runtimes: {javas.Count}");
            foreach (var j in javas)
                sb.AppendLine(inv, $"  Java {j.Major} ({j.Version}, {j.Arch}) — {j.LaunchExecutable}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            sb.AppendLine(inv, $"Java Runtimes: error ({ex.Message})");
        }
        sb.AppendLine(inv, $"Sessions: {runner.Games.Count} total, {runner.ActiveCount} active");

        return sb.ToString();
    }
}

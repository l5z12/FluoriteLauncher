using System.Globalization;
using System.Text;
using Fluorite.Core.Net;

namespace Fluorite.Core.Settings;

/// <summary>When <see cref="Launch.LaunchPipeline"/> writes JVM/game arguments to a Java @argfile (or pathing jar on Java 8).</summary>
public enum ArgFileMode
{
    /// <summary>Use an @argfile only when the command line exceeds the Windows length threshold (30,000 chars).</summary>
    Default,

    /// <summary>Always pass arguments through an @argfile (Java 9+) or pathing jar (Java 8).</summary>
    Always,

    /// <summary>Pass all arguments directly on the command line (may fail on very long classpaths).</summary>
    Never,
}

/// <summary>
/// Hidden developer-facing options unlocked from Settings › About (7 clicks on the version, like Android), or via
/// <c>--dev</c> / <c>FLUORITE_DEV=1</c>. Stored under <c>developer</c> in <c>settings.json</c>.
/// </summary>
public sealed class DeveloperSettings
{
    public const int DefaultJdwpPort = 5005;
    public const int MinJdwpPort = 1024;
    public const int MaxJdwpPort = 65535;
    public const int DefaultDownloadRetryAttempts = 3;
    public const int MinDownloadRetryAttempts = 1;
    public const int MaxDownloadRetryAttempts = 10;
    public const int DefaultArgFileThreshold = 30_000;

    /// <summary>Master switch: when false, Developer options are hidden and all developer overrides are inactive.</summary>
    [ConfigOption(ConfigOptionTraits.SensitiveWhenEnabled, "Dev_MasterToggle/Header")]
    public bool Enabled { get; set; }

    // ── Debugging & logging ──────────────────────────────────────────────

    /// <summary>Write Debug-level entries to <c>logs/launcher-*.log</c> without restarting.</summary>
    [ConfigOption("Dev_VerboseLogging/Header")]
    public bool VerboseLogging { get; set; }

    /// <summary>Log every thrown exception (including handled ones) to <c>logs/exceptions.log</c>.</summary>
    [ConfigOption("Dev_TraceExceptions/Header")]
    public bool TraceFirstChanceExceptions { get; set; }

    /// <summary>Show a subtle DEV badge in the title bar while developer options are active.</summary>
    [ConfigOption("Dev_ShowBadge/Header")]
    public bool ShowDeveloperBadge { get; set; } = true;

    // ── Game launch & JVM ────────────────────────────────────────────────

    /// <summary>Attach a JDWP remote debugging agent to every launched Minecraft JVM.</summary>
    [ConfigOption(ConfigOptionTraits.SensitiveWhenEnabled, "Dev_Jdwp/Header")]
    public bool EnableJdwp { get; set; }

    /// <summary>TCP port the JDWP agent listens on (1024–65535).</summary>
    [ConfigOption("Dev_JdwpPort/Header")]
    public int JdwpPort { get; set; } = DefaultJdwpPort;

    /// <summary>Wait for a debugger to attach before starting Minecraft (<c>suspend=y</c>).</summary>
    [ConfigOption("Dev_JdwpSuspend/Header")]
    public bool JdwpSuspend { get; set; }

    /// <summary>Controls when the launcher uses a Java @argfile (or Java 8 pathing jar).</summary>
    [ConfigOption("Dev_ArgFileMode/Header")]
    public ArgFileMode ArgFileMode { get; set; } = ArgFileMode.Default;

    /// <summary>Keep generated Java @argfile files on disk after the game exits for inspection (contains session token).</summary>
    [ConfigOption(ConfigOptionTraits.SensitiveWhenEnabled, "Dev_KeepArgFile/Header")]
    public bool KeepArgFile { get; set; }

    /// <summary>Print the redacted launch command, Java runtime and working directory into each game session's log.</summary>
    [ConfigOption("Dev_LogLaunchCommand/Header")]
    public bool LogLaunchCommand { get; set; }

    /// <summary>Launch Minecraft in demo mode (<c>--demo</c>).</summary>
    [ConfigOption("Dev_ForceDemoMode/Header")]
    public bool ForceDemoMode { get; set; }

    /// <summary>Replaces <c>${version_type}</c> on Minecraft's title screen when non-empty.</summary>
    [ConfigOption("Dev_VersionTypeOverride/Header")]
    public string? VersionTypeOverride { get; set; }

    /// <summary>Global wrapper command prepended to every game launch unless an instance sets its own.</summary>
    [ConfigOption(ConfigOptionTraits.Sensitive, "Dev_GlobalWrapper/Header")]
    public string? GlobalWrapperCommand { get; set; }

    // ── Networking & downloads ───────────────────────────────────────────

    /// <summary>Verify full SHA-1 hashes of every existing library, asset and jar on launch instead of size-only fast checks.</summary>
    [ConfigOption("Dev_FullHashVerify/Header")]
    public bool FullHashVerification { get; set; }

    /// <summary>Number of download retry attempts per mirror/source (1–10).</summary>
    [ConfigOption("Dev_DownloadRetries/Header")]
    public int DownloadRetryAttempts { get; set; } = DefaultDownloadRetryAttempts;

    // ── UI, rendering & layout ───────────────────────────────────────────

    /// <summary>Show live heap, working set and GC telemetry in the title bar.</summary>
    [ConfigOption("Dev_PerfHud/Header")]
    public bool ShowPerformanceOverlay { get; set; }

    /// <summary>Enable WinUI's built-in compositor frame rate counter.</summary>
    [ConfigOption("Dev_WinUiFps/Header")]
    public bool WinUiFrameRateCounter { get; set; }

    /// <summary>Highlight text rendered through WinUI's text fast-path visualization.</summary>
    [ConfigOption("Dev_WinUiTextPerf/Header")]
    public bool WinUiTextPerformance { get; set; }

    /// <summary>Fail fast immediately on XAML / WinRT framework errors.</summary>
    [ConfigOption("Dev_WinUiFailFast/Header")]
    public bool WinUiFailFastOnErrors { get; set; }

    /// <summary>Show Windows on ARM instance UI on non-ARM64 PCs (persisted equivalent of <c>--pretend-arm64</c>).</summary>
    [ConfigOption("Dev_PretendArm64/Header")]
    public bool PretendArm64 { get; set; }

    /// <summary>Show internal IDs (instance ID, root, profile ID, session ID, process PID) on Instance and Session views.</summary>
    [ConfigOption("Dev_ShowInternalIds/Header")]
    public bool ShowInternalIds { get; set; }

    /// <summary>Reveal advanced per-instance launch settings (min memory, game args, env vars, wrapper, dry run).</summary>
    [ConfigOption("Dev_AdvancedInstanceSettings/Header")]
    public bool ShowAdvancedInstanceSettings { get; set; } = true;

    // ── Advanced configuration (Client IDs, API keys, endpoints, HTTP) ───

    /// <summary>Overrides the Azure / Microsoft OAuth client ID (empty = Fluorite&apos;s built-in client ID).</summary>
    [ConfigOption(ConfigOptionTraits.RequiresRestart | ConfigOptionTraits.Sensitive, "Dev_MsClientId/Header")]
    public string? MicrosoftClientIdOverride { get; set; }

    /// <summary>Overrides the Microsoft OAuth authority URL (empty = consumers v2.0 endpoint).</summary>
    [ConfigOption(ConfigOptionTraits.RequiresRestart | ConfigOptionTraits.Sensitive, "Dev_MsAuthority/Header")]
    public string? MicrosoftAuthorityOverride { get; set; }

    /// <summary>Overrides the CurseForge for Studios API key (empty = env var or build-time key).</summary>
    [ConfigOption(ConfigOptionTraits.RequiresRestart | ConfigOptionTraits.Sensitive | ConfigOptionTraits.MayContainSecrets, "Dev_CurseForgeKey/Header")]
    public string? CurseForgeApiKeyOverride { get; set; }

    /// <summary>Overrides the Discord Rich Presence application ID (numeric snowflake; empty = env var or build-time ID).</summary>
    [ConfigOption(ConfigOptionTraits.RequiresRestart | ConfigOptionTraits.Sensitive, "Dev_DiscordAppId/Header")]
    public string? DiscordAppIdOverride { get; set; }

    /// <summary>Overrides the mclo.gs upload API endpoint (empty = https://api.mclo.gs/1/log).</summary>
    [ConfigOption(ConfigOptionTraits.Sensitive, "Dev_MclogsEndpoint/Header")]
    public string? MclogsEndpointOverride { get; set; }

    /// <summary>Overrides the BMCLAPI mirror base URL (empty = https://bmclapi2.bangbang93.com).</summary>
    [ConfigOption(ConfigOptionTraits.RequiresRestart | ConfigOptionTraits.Sensitive, "Dev_BmclapiMirror/Header")]
    public string? BmclapiMirrorOverride { get; set; }

    /// <summary>Overrides the MCIM content mirror base URL (empty = https://mod.mcimirror.top).</summary>
    [ConfigOption(ConfigOptionTraits.RequiresRestart | ConfigOptionTraits.Sensitive, "Dev_McimMirror/Header")]
    public string? McimMirrorOverride { get; set; }

    /// <summary>Overrides the HTTP User-Agent header sent by the launcher (empty = default Fluorite UA).</summary>
    [ConfigOption(ConfigOptionTraits.RequiresRestart | ConfigOptionTraits.Sensitive, "Dev_HttpUserAgent/Header")]
    public string? HttpUserAgentOverride { get; set; }

    /// <summary>Explicit HTTP/HTTPS proxy URI (e.g. http://127.0.0.1:8888 for Fiddler/mitmproxy; empty = system proxy).</summary>
    [ConfigOption(ConfigOptionTraits.RequiresRestart | ConfigOptionTraits.Sensitive | ConfigOptionTraits.MayContainSecrets, "Dev_HttpProxy/Header")]
    public string? HttpProxyOverride { get; set; }

    public int ClampedJdwpPort => Math.Clamp(JdwpPort, MinJdwpPort, MaxJdwpPort);

    public int ClampedDownloadRetryAttempts => Math.Clamp(DownloadRetryAttempts, MinDownloadRetryAttempts, MaxDownloadRetryAttempts);

    /// <summary>Builds the JDWP JVM agent argument for <paramref name="javaMajor"/>, or null if JDWP is inactive.</summary>
    public string? BuildJdwpArgument(int javaMajor, bool forceEnabled = false)
    {
        if ((!Enabled && !forceEnabled) || !EnableJdwp)
            return null;
        return BuildJdwpArgument(ClampedJdwpPort, JdwpSuspend, javaMajor);
    }

    public static string BuildJdwpArgument(int port, bool suspend, int javaMajor)
    {
        _ = javaMajor; // Loopback 127.0.0.1:<port> is valid on Java 8 and Java 9+ and never exposes JDWP to the LAN.
        var clampedPort = Math.Clamp(port, MinJdwpPort, MaxJdwpPort);
        var suspendFlag = suspend ? "y" : "n";
        return $"-agentlib:jdwp=transport=dt_socket,server=y,suspend={suspendFlag},address=127.0.0.1:{clampedPort}";
    }

    public int ResolveArgFileThreshold(bool forceEnabled = false)
    {
        if (!Enabled && !forceEnabled)
            return DefaultArgFileThreshold;
        return ArgFileMode switch
        {
            ArgFileMode.Always => 0,
            ArgFileMode.Never => int.MaxValue,
            _ => DefaultArgFileThreshold,
        };
    }

    public VerifyMode EffectiveVerifyMode(bool forceEnabled = false) =>
        (Enabled || forceEnabled) && FullHashVerification ? VerifyMode.Full : VerifyMode.Fast;

    public int EffectiveDownloadAttempts(bool forceEnabled = false) =>
        Enabled || forceEnabled ? ClampedDownloadRetryAttempts : DefaultDownloadRetryAttempts;

    /// <summary>Count of developer overrides currently differing from normal user defaults.</summary>
    public int CountActiveOverrides(bool forceEnabled = false)
    {
        if (!Enabled && !forceEnabled)
            return 0;
        var count = 0;
        if (VerboseLogging) count++;
        if (TraceFirstChanceExceptions) count++;
        if (EnableJdwp) count++;
        if (ArgFileMode != ArgFileMode.Default) count++;
        if (KeepArgFile) count++;
        if (LogLaunchCommand) count++;
        if (ForceDemoMode) count++;
        if (!string.IsNullOrWhiteSpace(VersionTypeOverride)) count++;
        if (!string.IsNullOrWhiteSpace(GlobalWrapperCommand)) count++;
        if (FullHashVerification) count++;
        if (ClampedDownloadRetryAttempts != DefaultDownloadRetryAttempts) count++;
        if (ShowPerformanceOverlay) count++;
        if (WinUiFrameRateCounter) count++;
        if (WinUiTextPerformance) count++;
        if (WinUiFailFastOnErrors) count++;
        if (PretendArm64) count++;
        if (ShowInternalIds) count++;
        if (!string.IsNullOrWhiteSpace(MicrosoftClientIdOverride)) count++;
        if (NormalizeHttpUrl(MicrosoftAuthorityOverride) is not null) count++;
        if (!string.IsNullOrWhiteSpace(CurseForgeApiKeyOverride)) count++;
        if (NormalizeDiscordAppId(DiscordAppIdOverride) is not null) count++;
        if (NormalizeHttpUrl(MclogsEndpointOverride) is not null) count++;
        if (NormalizeHttpUrl(BmclapiMirrorOverride) is not null) count++;
        if (NormalizeHttpUrl(McimMirrorOverride) is not null) count++;
        if (!string.IsNullOrWhiteSpace(HttpUserAgentOverride)) count++;
        if (NormalizeHttpUrl(HttpProxyOverride) is not null) count++;
        return count;
    }

    /// <summary>Normalizes an optional string override (trimmed, or null when empty).</summary>
    public static string? NormalizeText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// Validates an absolute HTTP(S) base URL override (trailing slash trimmed, non-empty host, no query/fragment),
    /// or returns null if invalid/empty.
    /// </summary>
    public static string? NormalizeHttpUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var trimmed = value.Trim().TrimEnd('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return null;
        if (string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            return null;
        return trimmed;
    }

    /// <summary>Removes any embedded <c>user:pass@</c> credentials from a proxy URL before logging or copying.</summary>
    public static string? RedactProxyUrl(string? value)
    {
        if (NormalizeHttpUrl(value) is not { } valid || !Uri.TryCreate(valid, UriKind.Absolute, out var uri))
            return null;
        return string.IsNullOrEmpty(uri.UserInfo)
            ? valid
            : new UriBuilder(uri) { UserName = "", Password = "" }.Uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    /// <summary>Validates a Discord application ID override (ASCII digits only), or null if invalid/empty.</summary>
    public static string? NormalizeDiscordAppId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var trimmed = value.Trim();
        return trimmed.All(char.IsAsciiDigit) ? trimmed : null;
    }

    /// <summary>Returns the effective override value only when developer options are active.</summary>
    public string? EffectiveOverride(string? raw, bool forceEnabled = false) =>
        Enabled || forceEnabled ? NormalizeText(raw) : null;

    /// <summary>Resets every individual developer option back to its default value.</summary>
    public void ResetToDefaults(bool keepEnabled = true)
    {
        Enabled = keepEnabled;
        VerboseLogging = false;
        TraceFirstChanceExceptions = false;
        ShowDeveloperBadge = true;
        EnableJdwp = false;
        JdwpPort = DefaultJdwpPort;
        JdwpSuspend = false;
        ArgFileMode = ArgFileMode.Default;
        KeepArgFile = false;
        LogLaunchCommand = false;
        ForceDemoMode = false;
        VersionTypeOverride = null;
        GlobalWrapperCommand = null;
        FullHashVerification = false;
        DownloadRetryAttempts = DefaultDownloadRetryAttempts;
        ShowPerformanceOverlay = false;
        WinUiFrameRateCounter = false;
        WinUiTextPerformance = false;
        WinUiFailFastOnErrors = false;
        PretendArm64 = false;
        ShowInternalIds = false;
        ShowAdvancedInstanceSettings = true;
        MicrosoftClientIdOverride = null;
        MicrosoftAuthorityOverride = null;
        CurseForgeApiKeyOverride = null;
        DiscordAppIdOverride = null;
        MclogsEndpointOverride = null;
        BmclapiMirrorOverride = null;
        McimMirrorOverride = null;
        HttpUserAgentOverride = null;
        HttpProxyOverride = null;
    }

    /// <summary>
    /// Parses multiline <c>KEY=VALUE</c> environment variable entries (ignoring blank lines and <c>#</c> comments).
    /// Returns null when no valid entries are present.
    /// </summary>
    public static Dictionary<string, string>? ParseEnvironmentText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        Dictionary<string, string>? map = null;
        foreach (var raw in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            var eq = line.IndexOf('=');
            if (eq <= 0)
                continue;
            var key = line[..eq].Trim();
            if (key.Length == 0)
                continue;
            var value = line[(eq + 1)..];
            map ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            map[key] = value;
        }
        return map is { Count: > 0 } ? map : null;
    }

    /// <summary>Formats environment variables as sorted <c>KEY=VALUE</c> lines for editing.</summary>
    public static string FormatEnvironmentText(IReadOnlyDictionary<string, string>? env)
    {
        if (env is null || env.Count == 0)
            return "";
        var sb = new StringBuilder();
        var first = true;
        foreach (var (key, value) in env.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!first)
                sb.AppendLine();
            first = false;
            sb.Append(key).Append('=').Append(value);
        }
        return sb.ToString();
    }
}

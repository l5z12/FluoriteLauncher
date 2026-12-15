using System.Net;
using System.Text;
using System.Text.Json;
using Fluorite.Core.Diagnostics;
using Fluorite.Core.Json;
using Fluorite.Core.Launch;
using Fluorite.Core.Net;
using Fluorite.Core.Settings;

namespace Fluorite.Core.Tests;

public sealed class DeveloperSettingsTests
{
    [Fact]
    public void DeveloperSettings_DefaultsAndRoundTrip()
    {
        var defaults = new LauncherSettings();
        Assert.NotNull(defaults.Developer);
        Assert.False(defaults.Developer.Enabled);
        Assert.Equal(DeveloperSettings.DefaultJdwpPort, defaults.Developer.JdwpPort);
        Assert.Equal(ArgFileMode.Default, defaults.Developer.ArgFileMode);
        Assert.Equal(DeveloperSettings.DefaultDownloadRetryAttempts, defaults.Developer.DownloadRetryAttempts);
        Assert.True(defaults.Developer.ShowDeveloperBadge);
        Assert.True(defaults.Developer.ShowAdvancedInstanceSettings);
        Assert.Equal(0, defaults.Developer.CountActiveOverrides());

        var custom = new LauncherSettings
        {
            Developer = new DeveloperSettings
            {
                Enabled = true,
                VerboseLogging = true,
                TraceFirstChanceExceptions = true,
                ShowDeveloperBadge = false,
                EnableJdwp = true,
                JdwpPort = 5006,
                JdwpSuspend = true,
                ArgFileMode = ArgFileMode.Always,
                KeepArgFile = true,
                LogLaunchCommand = true,
                ForceDemoMode = true,
                VersionTypeOverride = "Fluorite Dev",
                GlobalWrapperCommand = "cmd /c",
                FullHashVerification = true,
                DownloadRetryAttempts = 5,
                ShowPerformanceOverlay = true,
                WinUiFrameRateCounter = true,
                WinUiTextPerformance = true,
                WinUiFailFastOnErrors = true,
                PretendArm64 = true,
                ShowInternalIds = true,
                ShowAdvancedInstanceSettings = false,
            },
        };

        var json = JsonSerializer.Serialize(custom, FluoriteJsonContext.Default.LauncherSettings);
        Assert.Contains("\"argFileMode\": \"Always\"", json, StringComparison.Ordinal);

        var back = JsonSerializer.Deserialize(json, FluoriteJsonContext.Default.LauncherSettings);
        Assert.NotNull(back?.Developer);
        Assert.True(back.Developer.Enabled);
        Assert.True(back.Developer.VerboseLogging);
        Assert.True(back.Developer.TraceFirstChanceExceptions);
        Assert.False(back.Developer.ShowDeveloperBadge);
        Assert.True(back.Developer.EnableJdwp);
        Assert.Equal(5006, back.Developer.JdwpPort);
        Assert.True(back.Developer.JdwpSuspend);
        Assert.Equal(ArgFileMode.Always, back.Developer.ArgFileMode);
        Assert.True(back.Developer.KeepArgFile);
        Assert.True(back.Developer.LogLaunchCommand);
        Assert.True(back.Developer.ForceDemoMode);
        Assert.Equal("Fluorite Dev", back.Developer.VersionTypeOverride);
        Assert.Equal("cmd /c", back.Developer.GlobalWrapperCommand);
        Assert.True(back.Developer.FullHashVerification);
        Assert.Equal(5, back.Developer.DownloadRetryAttempts);
        Assert.True(back.Developer.ShowPerformanceOverlay);
        Assert.True(back.Developer.WinUiFrameRateCounter);
        Assert.True(back.Developer.WinUiTextPerformance);
        Assert.True(back.Developer.WinUiFailFastOnErrors);
        Assert.True(back.Developer.PretendArm64);
        Assert.True(back.Developer.ShowInternalIds);
        Assert.False(back.Developer.ShowAdvancedInstanceSettings);
        Assert.Equal(17, back.Developer.CountActiveOverrides());
    }

    [Fact]
    public void BuildJdwpArgument_AlwaysBindsLoopbackAndClampsPort()
    {
        var dev = new DeveloperSettings { Enabled = false, EnableJdwp = true, JdwpPort = 5005, JdwpSuspend = false };
        Assert.Null(dev.BuildJdwpArgument(21));
        Assert.Equal("-agentlib:jdwp=transport=dt_socket,server=y,suspend=n,address=127.0.0.1:5005", dev.BuildJdwpArgument(21, forceEnabled: true));

        dev.Enabled = true;
        Assert.Equal("-agentlib:jdwp=transport=dt_socket,server=y,suspend=n,address=127.0.0.1:5005", dev.BuildJdwpArgument(8));
        Assert.Equal("-agentlib:jdwp=transport=dt_socket,server=y,suspend=n,address=127.0.0.1:5005", dev.BuildJdwpArgument(9));

        dev.JdwpSuspend = true;
        dev.JdwpPort = 99999; // clamped to 65535
        Assert.Equal("-agentlib:jdwp=transport=dt_socket,server=y,suspend=y,address=127.0.0.1:65535", dev.BuildJdwpArgument(17));

        dev.JdwpPort = 80; // clamped to 1024
        Assert.Equal("-agentlib:jdwp=transport=dt_socket,server=y,suspend=y,address=127.0.0.1:1024", dev.BuildJdwpArgument(8));
    }

    [Fact]
    public void ArgFileAndDownloadOptions_RespectMasterSwitch()
    {
        var dev = new DeveloperSettings
        {
            Enabled = false,
            ArgFileMode = ArgFileMode.Always,
            FullHashVerification = true,
            DownloadRetryAttempts = 7,
        };

        Assert.Equal(DeveloperSettings.DefaultArgFileThreshold, dev.ResolveArgFileThreshold());
        Assert.Equal(VerifyMode.Fast, dev.EffectiveVerifyMode());
        Assert.Equal(DeveloperSettings.DefaultDownloadRetryAttempts, dev.EffectiveDownloadAttempts());

        Assert.Equal(0, dev.ResolveArgFileThreshold(forceEnabled: true));
        Assert.Equal(VerifyMode.Full, dev.EffectiveVerifyMode(forceEnabled: true));
        Assert.Equal(7, dev.EffectiveDownloadAttempts(forceEnabled: true));

        dev.Enabled = true;
        dev.ArgFileMode = ArgFileMode.Never;
        Assert.Equal(int.MaxValue, dev.ResolveArgFileThreshold());
    }

    [Fact]
    public void EnvironmentText_ParsesLfCrLfAndWinUiCrOnly()
    {
        Assert.Null(DeveloperSettings.ParseEnvironmentText(""));
        Assert.Null(DeveloperSettings.ParseEnvironmentText("  # comment only\r\ninvalidline"));

        // LF
        var parsedLf = DeveloperSettings.ParseEnvironmentText("# comment\nFOO=bar\n  BAZ = qux=1 \n=emptykey\n");
        Assert.NotNull(parsedLf);
        Assert.Equal(2, parsedLf.Count);
        Assert.Equal("bar", parsedLf["FOO"]);
        Assert.Equal(" qux=1", parsedLf["BAZ"]);

        // WinUI multiline TextBox uses standalone '\r' line breaks
        var parsedCr = DeveloperSettings.ParseEnvironmentText("A=1\r# skipped\rB=2\rC=three=3");
        Assert.NotNull(parsedCr);
        Assert.Equal(3, parsedCr.Count);
        Assert.Equal("1", parsedCr["A"]);
        Assert.Equal("2", parsedCr["B"]);
        Assert.Equal("three=3", parsedCr["C"]);

        // CRLF
        var parsedCrLf = DeveloperSettings.ParseEnvironmentText("X=10\r\nY=20\r\n");
        Assert.NotNull(parsedCrLf);
        Assert.Equal(2, parsedCrLf.Count);
        Assert.Equal("10", parsedCrLf["X"]);
        Assert.Equal("20", parsedCrLf["Y"]);

        var formatted = DeveloperSettings.FormatEnvironmentText(new Dictionary<string, string>
        {
            ["Z_KEY"] = "2",
            ["A_KEY"] = "1",
        });
        Assert.Equal($"A_KEY=1{Environment.NewLine}Z_KEY=2", formatted);
    }

    [Fact]
    public void ResetToDefaults_ClearsAllOverrides()
    {
        var dev = new DeveloperSettings
        {
            Enabled = true,
            VerboseLogging = true,
            EnableJdwp = true,
            JdwpPort = 6000,
            ArgFileMode = ArgFileMode.Always,
            VersionTypeOverride = "custom",
            FullHashVerification = true,
            DownloadRetryAttempts = 9,
            ShowPerformanceOverlay = true,
            MicrosoftClientIdOverride = "id",
            CurseForgeApiKeyOverride = "key",
            DiscordAppIdOverride = "123456",
            HttpProxyOverride = "http://127.0.0.1:8888",
        };
        Assert.True(dev.CountActiveOverrides() > 0);

        dev.ResetToDefaults(keepEnabled: true);
        Assert.True(dev.Enabled);
        Assert.Equal(0, dev.CountActiveOverrides());
        Assert.Equal(DeveloperSettings.DefaultJdwpPort, dev.JdwpPort);
        Assert.Equal(DeveloperSettings.DefaultDownloadRetryAttempts, dev.DownloadRetryAttempts);
        Assert.Null(dev.VersionTypeOverride);
        Assert.Null(dev.MicrosoftClientIdOverride);
        Assert.Null(dev.CurseForgeApiKeyOverride);
        Assert.Null(dev.DiscordAppIdOverride);
        Assert.Null(dev.HttpProxyOverride);
    }

    [Fact]
    public void AdvancedConfigOverrides_ValidateNormalizeRedactAndRoundTrip()
    {
        Assert.Equal("https://example.com/api", DeveloperSettings.NormalizeHttpUrl("  https://example.com/api/  "));
        Assert.Equal("http://127.0.0.1:8888", DeveloperSettings.NormalizeHttpUrl("http://127.0.0.1:8888/"));
        Assert.Null(DeveloperSettings.NormalizeHttpUrl("ftp://example.com"));
        Assert.Null(DeveloperSettings.NormalizeHttpUrl("https://example.com/api?foo=1"));
        Assert.Null(DeveloperSettings.NormalizeHttpUrl("https://example.com/api#frag"));
        Assert.Null(DeveloperSettings.NormalizeHttpUrl("not a url"));
        Assert.Null(DeveloperSettings.NormalizeHttpUrl("   "));

        Assert.Equal("http://127.0.0.1:8888", DeveloperSettings.RedactProxyUrl("http://user:secret@127.0.0.1:8888/"));
        Assert.Equal("https://proxy.example.com:3128", DeveloperSettings.RedactProxyUrl("https://proxy.example.com:3128"));
        Assert.Null(DeveloperSettings.RedactProxyUrl("invalid"));

        Assert.Equal("123456789012345678", DeveloperSettings.NormalizeDiscordAppId("  123456789012345678  "));
        Assert.Null(DeveloperSettings.NormalizeDiscordAppId("123abc"));
        Assert.Null(DeveloperSettings.NormalizeDiscordAppId(""));

        var settings = new LauncherSettings
        {
            Developer = new DeveloperSettings
            {
                Enabled = true,
                MicrosoftClientIdOverride = "11111111-2222-3333-4444-555555555555",
                MicrosoftAuthorityOverride = "https://login.example.com/oauth2/v2.0",
                CurseForgeApiKeyOverride = "$2a$10$examplekey",
                DiscordAppIdOverride = "123456789012345678",
                MclogsEndpointOverride = "https://logs.example.com/1/log",
                BmclapiMirrorOverride = "https://mirror.example.com/bmcl",
                McimMirrorOverride = "https://mirror.example.com/mcim",
                HttpUserAgentOverride = "CustomAgent/1.0",
                HttpProxyOverride = "http://127.0.0.1:8888",
            },
        };

        Assert.Equal(9, settings.Developer.CountActiveOverrides());
        var json = JsonSerializer.Serialize(settings, FluoriteJsonContext.Default.LauncherSettings);
        var back = JsonSerializer.Deserialize(json, FluoriteJsonContext.Default.LauncherSettings);
        Assert.NotNull(back?.Developer);
        Assert.Equal("11111111-2222-3333-4444-555555555555", back.Developer.MicrosoftClientIdOverride);
        Assert.Equal("https://login.example.com/oauth2/v2.0", back.Developer.MicrosoftAuthorityOverride);
        Assert.Equal("$2a$10$examplekey", back.Developer.CurseForgeApiKeyOverride);
        Assert.Equal("123456789012345678", back.Developer.DiscordAppIdOverride);
        Assert.Equal("https://logs.example.com/1/log", back.Developer.MclogsEndpointOverride);
        Assert.Equal("https://mirror.example.com/bmcl", back.Developer.BmclapiMirrorOverride);
        Assert.Equal("https://mirror.example.com/mcim", back.Developer.McimMirrorOverride);
        Assert.Equal("CustomAgent/1.0", back.Developer.HttpUserAgentOverride);
        Assert.Equal("http://127.0.0.1:8888", back.Developer.HttpProxyOverride);

        // Invalid URLs / Discord IDs don't inflate CountActiveOverrides
        back.Developer.MclogsEndpointOverride = "not-a-url";
        back.Developer.DiscordAppIdOverride = "abc";
        Assert.Equal(7, back.Developer.CountActiveOverrides());

        // Disabled master switch suppresses overrides unless forced by --dev.
        back.Developer.Enabled = false;
        Assert.Null(back.Developer.EffectiveOverride(back.Developer.CurseForgeApiKeyOverride));
        Assert.Equal("$2a$10$examplekey", back.Developer.EffectiveOverride(back.Developer.CurseForgeApiKeyOverride, forceEnabled: true));
    }

    [Fact]
    public void MirrorTable_SupportsCustomAndFallsBackOnInvalidMirrorBaseUrls()
    {
        var table = new MirrorTable(DownloadSourceKind.Bmclapi, "https://bmcl.local:8443/", "https://mcim.local:8443/");
        Assert.Equal("https://bmcl.local:8443", table.BmclapiBase);
        Assert.Equal("https://mcim.local:8443", table.McimBase);

        var mojangCandidates = table.Candidates("https://piston-meta.mojang.com/mc/game/version_manifest_v2.json");
        Assert.Equal(new Uri("https://bmcl.local:8443/mc/game/version_manifest_v2.json"), mojangCandidates[0]);

        var modrinthCandidates = table.Candidates("https://api.modrinth.com/v2/search");
        Assert.Equal(new Uri("https://mcim.local:8443/modrinth/v2/search"), modrinthCandidates[0]);

        var fallback = new MirrorTable(DownloadSourceKind.Bmclapi, "ftp://bad", "https://bad?query=1");
        Assert.Equal(MirrorTable.DefaultBmclapiBase, fallback.BmclapiBase);
        Assert.Equal(MirrorTable.DefaultMcimBase, fallback.McimBase);
    }

    [Fact]
    public void DownloadEngine_CreateDefaultHttpClient_AppliesCustomUserAgentAndIgnoresInvalid()
    {
        using var custom = DownloadEngine.CreateDefaultHttpClient("MyDevAgent/2.0", "http://127.0.0.1:8888");
        Assert.Equal("MyDevAgent/2.0", custom.DefaultRequestHeaders.UserAgent.ToString());

        using var fallback = DownloadEngine.CreateDefaultHttpClient("invalid\r\nheader", "not-a-proxy");
        Assert.Contains("FluoriteLauncher/", fallback.DefaultRequestHeaders.UserAgent.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MclogsClient_ValidatesEndpointAndReturnSchemes()
    {
        using var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"success":true,"id":"abc","url":"http://localhost:8080/abc"}""", Encoding.UTF8, "application/json"),
        }));
        var client = new MclogsClient(http);

        Assert.Throws<ArgumentException>(() => client.Endpoint = new Uri("ftp://example.com/1/log"));
        Assert.Throws<ArgumentException>(() => client.Endpoint = null!);

        // Default HTTPS endpoint must reject an HTTP response URL.
        await Assert.ThrowsAsync<MclogsException>(() => client.UploadAsync("hello", TestContext.Current.CancellationToken));

        // Local HTTP endpoint allows HTTP response URLs.
        client.Endpoint = new Uri("http://localhost:8080/1/log");
        var uploaded = await client.UploadAsync("hello", TestContext.Current.CancellationToken);
        Assert.Equal(new Uri("http://localhost:8080/abc"), uploaded);
    }

    [Fact]
    public void ClasspathStrategy_WriteArgFile_RespectsPruneOldFlag()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fluorite-argfile-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var stale = Path.Combine(dir, "launch-args-stale001.txt");
            File.WriteAllText(stale, "\"old\"");
            File.SetLastWriteTimeUtc(stale, DateTime.UtcNow - TimeSpan.FromHours(1));

            var kept = ClasspathStrategy.WriteArgFile(["-Xmx2G"], dir, pruneOld: false);
            Assert.True(File.Exists(stale));
            Assert.True(File.Exists(kept));

            _ = ClasspathStrategy.WriteArgFile(["-Xmx2G"], dir, pruneOld: true);
            Assert.False(File.Exists(stale));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}

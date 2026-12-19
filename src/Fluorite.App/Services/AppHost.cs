using System.Reflection;
using Fluorite.App.ViewModels;
using Fluorite.Auth.Accounts;
using Fluorite.Auth.Microsoft;
using Fluorite.Core;
using Fluorite.Core.Instances;
using Fluorite.Core.Java;
using Fluorite.Core.Launch;
using Fluorite.Core.Net;
using Fluorite.Core.News;
using Fluorite.Core.Security;
using Fluorite.Core.Versions;
using Fluorite.Platform.Windows.Processes;
using Fluorite.Platform.Windows.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Fluorite.App.Services;

/// <summary>Composition root for the WinUI app.</summary>
public static class AppHost
{
    public static IHost Build()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        var logLevel = new LoggingLevelSwitch(StartupFlags.Current.Verbose ? LogEventLevel.Debug : LogEventLevel.Information);
        builder.Services.AddSingleton(logLevel);
        builder.Services.AddSerilog((sp, lc) => lc
            .MinimumLevel.ControlledBy(logLevel)
            .WriteTo.File(
                Path.Combine(AppPaths.LogsDir, Fluorite.Core.Diagnostics.LogRetention.FileTemplate),
                formatProvider: System.Globalization.CultureInfo.InvariantCulture,
                rollingInterval: RollingInterval.Day,
                // By age, not file count, so days Fluorite isn't used don't stretch how long older logs are kept.
                // The sink applies it when it writes; App also prunes at startup.
                retainedFileCountLimit: null,
                retainedFileTimeLimit: Fluorite.Core.Diagnostics.LogRetention.Limit(sp.GetRequiredService<SettingsService>().Current.LogRetentionDays),
                shared: true));

        var s = builder.Services;
        s.AddSingleton<SettingsService>();
        s.AddSingleton(sp =>
        {
            var current = sp.GetRequiredService<SettingsService>().Current;
            return new DownloadEngineOptions
            {
                MaxParallelism = current.MaxParallelDownloads,
                VerifyMode = current.Developer.EffectiveVerifyMode(StartupFlags.Current.Developer),
                AttemptsPerSource = current.Developer.EffectiveDownloadAttempts(StartupFlags.Current.Developer),
            };
        });
        s.AddSingleton(sp =>
        {
            var dev = sp.GetRequiredService<SettingsService>().Current.Developer;
            var forceDev = StartupFlags.Current.Developer;
            return DownloadEngine.CreateDefaultHttpClient(
                dev.EffectiveOverride(dev.HttpUserAgentOverride, forceDev),
                dev.EffectiveOverride(dev.HttpProxyOverride, forceDev));
        });
        s.AddSingleton(sp =>
        {
            var current = sp.GetRequiredService<SettingsService>().Current;
            var dev = current.Developer;
            var forceDev = StartupFlags.Current.Developer;
            return new MirrorTable(
                current.DownloadSource,
                dev.EffectiveOverride(dev.BmclapiMirrorOverride, forceDev),
                dev.EffectiveOverride(dev.McimMirrorOverride, forceDev));
        });
        s.AddSingleton(sp => new DownloadEngine(
            sp.GetRequiredService<HttpClient>(),
            sp.GetRequiredService<DownloadEngineOptions>(),
            sp.GetRequiredService<ILogger<DownloadEngine>>()));
        s.AddSingleton(_ => new GameDirectories(AppPaths.DataRoot));
        s.AddSingleton(sp => new FluoriteLayout(AppPaths.DataRoot));
        s.AddSingleton(sp => new InstanceRegistry(sp.GetRequiredService<FluoriteLayout>(), () => sp.GetRequiredService<SettingsService>().Current.ExternalRoots));
        s.AddSingleton<VersionRepository>();
        s.AddSingleton<MojangRuntimeInstaller>();
        s.AddSingleton<JavaManager>();
        s.AddSingleton<IGameProcessLauncher, BreakawayProcessLauncher>();
        s.AddSingleton<LaunchPipeline>();
        s.AddSingleton<Fluorite.Modding.Loaders.LoaderService>();
        s.AddSingleton(sp => new Fluorite.Modding.Platforms.Modrinth.ModrinthClient(sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<MirrorTable>()));
        s.AddSingleton(sp =>
        {
            List<Fluorite.Modding.Platforms.IContentPlatform> platforms = [sp.GetRequiredService<Fluorite.Modding.Platforms.Modrinth.ModrinthClient>()];
            var dev = sp.GetRequiredService<SettingsService>().Current.Developer;
            var curseForgeKey = dev.EffectiveOverride(dev.CurseForgeApiKeyOverride, StartupFlags.Current.Developer)
                ?? Fluorite.Modding.Platforms.CurseForge.CurseForgeApiKey.Resolve(BuildMetadata("FluoriteCurseForgeApiKey"));
            // Builds without a CurseForge key (see CurseForgeApiKey) run with Modrinth only.
            if (curseForgeKey is { Length: > 0 })
                platforms.Add(new Fluorite.Modding.Platforms.CurseForge.CurseForgeClient(sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<MirrorTable>(), curseForgeKey));
            return new Fluorite.Modding.Content.ContentService(platforms, sp.GetRequiredService<DownloadEngine>(), sp.GetRequiredService<MirrorTable>());
        });
        s.AddSingleton<ContentInstallService>();
        s.AddSingleton<UpdateBadgeService>();
        s.AddSingleton<SnapshotService>();
        s.AddSingleton<ModFixService>();
        s.AddSingleton(sp => new Fluorite.Modding.Modpacks.ModpackService(sp.GetRequiredService<Fluorite.Modding.Content.ContentService>(), sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<DownloadEngine>(), sp.GetRequiredService<MirrorTable>()));
        s.AddSingleton<ModpackInstallService>();
        s.AddSingleton<OtherLaunchersService>();
        s.AddSingleton<ConfigTemplateService>();

        s.AddSingleton<ISecretProtector, DpapiSecretProtector>();
        s.AddSingleton(sp => new AccountStore(Path.Combine(AppPaths.DataRoot, "accounts.dat"), sp.GetRequiredService<ISecretProtector>()));
        s.AddSingleton(sp =>
        {
            var dev = sp.GetRequiredService<SettingsService>().Current.Developer;
            var forceDev = StartupFlags.Current.Developer;
            return new MicrosoftAuthOptions
            {
                ClientId = dev.EffectiveOverride(dev.MicrosoftClientIdOverride, forceDev) ?? MicrosoftAuthOptions.FluoriteClientId,
                Authority = Core.Settings.DeveloperSettings.NormalizeHttpUrl(dev.EffectiveOverride(dev.MicrosoftAuthorityOverride, forceDev))
                    ?? "https://login.microsoftonline.com/consumers/oauth2/v2.0",
            };
        });
        s.AddSingleton<MicrosoftOAuthClient>();
        s.AddSingleton<MinecraftAuthChain>();
        s.AddSingleton<Fluorite.Auth.Yggdrasil.YggdrasilClient>();
        s.AddSingleton(sp => new Fluorite.Auth.Yggdrasil.AuthlibInjector(
            sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<MirrorTable>(), Path.Combine(AppPaths.DataRoot, "authlib-injector")));
        s.AddSingleton<Fluorite.Auth.Yggdrasil.LocalSkinServer>();
        s.AddSingleton(sp => new AccountService(
            sp.GetRequiredService<AccountStore>(),
            sp.GetRequiredService<MicrosoftOAuthClient>(),
            sp.GetRequiredService<MinecraftAuthChain>(),
            sp.GetRequiredService<MicrosoftAuthOptions>(),
            sp.GetRequiredService<Fluorite.Auth.Yggdrasil.YggdrasilClient>(),
            sp.GetRequiredService<Fluorite.Auth.Yggdrasil.AuthlibInjector>(),
            developerOfflineOverride: IsDeveloperOfflineOverride())
        {
            LocalSkins = sp.GetRequiredService<Fluorite.Auth.Yggdrasil.LocalSkinServer>(),
            Broker = new Fluorite.Platform.Windows.Security.WamAccountBroker(
                sp.GetRequiredService<MicrosoftAuthOptions>().ClientId,
                () => App.Window is { } window ? WinRT.Interop.WindowNative.GetWindowHandle(window) : 0),
        });

        s.AddSingleton<AccountSignIn>();
        s.AddSingleton<MinecraftProfileClient>();
        s.AddSingleton(sp => new AccountSkins(
            sp.GetRequiredService<AccountService>(), sp.GetRequiredService<MinecraftAuthChain>(), sp.GetRequiredService<MinecraftProfileClient>(),
            sp.GetRequiredService<Fluorite.Auth.Yggdrasil.YggdrasilClient>(), sp.GetRequiredService<HttpClient>(),
            Path.Combine(AppPaths.DataRoot, "skins"), Path.Combine(AppPaths.DataRoot, "cache", "skins")));

        s.AddSingleton(sp => new Fluorite.Core.Sessions.SessionStore(Path.Combine(AppPaths.DataRoot, "sessions")));
        s.AddSingleton(sp => new Fluorite.Core.Diagnostics.MclogsClient(sp.GetRequiredService<HttpClient>()));
        s.AddSingleton<DeveloperService>();
        s.AddSingleton<GameRunner>();
        s.AddSingleton<DiagnosticsService>();
        s.AddSingleton<DiscordService>();
        s.AddSingleton<NotificationService>();
        s.AddSingleton<TrayService>();
        s.AddSingleton<JumpListService>();
        s.AddSingleton<ShortcutService>();
        s.AddSingleton<QuickPlaySupport>();
        s.AddSingleton<Fluorite.Core.Servers.ISrvResolver, Fluorite.Platform.Windows.Network.DnsSrvResolver>();
        s.AddSingleton(sp => new Fluorite.Core.Servers.ServerPinger(sp.GetRequiredService<Fluorite.Core.Servers.ISrvResolver>()));
        s.AddSingleton(sp => new MojangNewsClient(sp.GetRequiredService<HttpClient>(), Path.Combine(AppPaths.DataRoot, "cache", "news"),
            sp.GetService<ILogger<MojangNewsClient>>()));
        s.AddSingleton<PatchNotesService>();

        s.AddSingleton<HomeViewModel>();
        s.AddSingleton<LibraryViewModel>();
        s.AddSingleton<AccountsViewModel>();
        s.AddSingleton<SettingsViewModel>();
        s.AddSingleton<DeveloperOptionsViewModel>();
        s.AddTransient<PatchNotesViewModel>();
        s.AddTransient<InstanceViewModel>();
        s.AddTransient<LoaderPickerViewModel>();
        s.AddTransient<BrowseViewModel>();
        s.AddTransient<ProjectViewModel>();
        s.AddTransient<ContentListViewModel>();
        s.AddTransient<OverviewViewModel>();
        s.AddTransient<WorldsViewModel>();
        s.AddTransient<WorldViewModel>();
        s.AddTransient<ServersViewModel>();
        s.AddTransient<ScreenshotsViewModel>();
        s.AddTransient<SnapshotsViewModel>();
        s.AddTransient<SkinViewModel>();

        return builder.Build();
    }

    private static string? BuildMetadata(string key) =>
        typeof(AppHost).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value;

    private static bool IsDeveloperOfflineOverride()
    {
#if DEBUG
        return Environment.GetEnvironmentVariable("FLUORITE_DEV_ALLOW_OFFLINE") == "1";
#else
        return false;
#endif
    }
}

using Fluorite.Core.Instances;
using Fluorite.Core.Launch;
using Fluorite.Core.Net;
using Fluorite.Core.Settings;

namespace Fluorite.Core.Tests;

public sealed class ConfigTemplateTests
{
    [Fact]
    public void HasExtension_MatchesFlconfigCaseInsensitively()
    {
        Assert.True(ConfigTemplateEngine.HasExtension("preset.flconfig"));
        Assert.True(ConfigTemplateEngine.HasExtension(@"C:\Downloads\MyPreset.FLCONFIG"));
        Assert.False(ConfigTemplateEngine.HasExtension("preset.json"));
        Assert.False(ConfigTemplateEngine.HasExtension("pack.mrpack"));
        Assert.False(ConfigTemplateEngine.HasExtension(null));
        Assert.False(ConfigTemplateEngine.HasExtension(""));
    }

    [Fact]
    public void Parse_ValidTemplateWithCommentsAndTrailingCommas_Succeeds()
    {
        const string json = """
            {
              // Comment line
              "$schema": "https://fluorite.example/schema/flconfig.json",
              "formatVersion": 1,
              "name": "Low Latency",
              "description": "Optimized for modded Minecraft",
              "author": "Alice",
              "launcher": {
                "AutoMemory": false,
                "maxMemoryMb": 6144,
                "jvmPreset": "LowLatency",
              },
              "instance": {
                "jvmArguments": "-XX:+UseZGC",
              },
            }
            """;

        var (doc, warnings) = ConfigTemplateEngine.Parse(json);

        Assert.Empty(warnings);
        Assert.Equal("Low Latency", doc.Name);
        Assert.Equal("Optimized for modded Minecraft", doc.Description);
        Assert.Equal("Alice", doc.Author);
        Assert.NotNull(doc.Launcher);
        Assert.NotNull(doc.Instance);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"formatVersion": 2, "launcher": {"theme": "Dark"}}""")]
    [InlineData("""{"formatVersion": "abc", "launcher": {"theme": "Dark"}}""")]
    [InlineData("""{"launcher": "not-an-object"}""")]
    [InlineData("""{"instance": 123}""")]
    [InlineData("""{"launcher": {"maxMemoryMb": "not-a-number"}}""")]
    [InlineData("""{"launcher": {"downloadSource": "NoSuchMirror"}}""")]
    [InlineData("""{"launcher": {"developer": "bad"}}""")]
    [InlineData("""{"instance": {"environment": "bad"}}""")]
    [InlineData("""{"instance": {"environment": {"FOO": 42}}}""")]
    public void Parse_InvalidTemplates_ThrowConfigTemplateException(string json)
    {
        Assert.Throws<ConfigTemplateException>(() => ConfigTemplateEngine.Parse(json));
    }

    [Fact]
    public void PlanLauncher_DeepMergesDeveloperWithoutClobberingSiblings()
    {
        var current = new LauncherSettings
        {
            Theme = "Dark",
            MaxMemoryMb = 4096,
            Developer = new DeveloperSettings
            {
                Enabled = true,
                VerboseLogging = true,
                JdwpPort = 5005,
                LogLaunchCommand = false,
            },
        };

        var (doc, warnings) = ConfigTemplateEngine.Parse("""
            {
              "launcher": {
                "maxMemoryMb": 8192,
                "developer": {
                  "jdwpPort": 5006,
                  "logLaunchCommand": true
                }
              }
            }
            """);

        Assert.Empty(warnings);
        var plan = ConfigTemplateEngine.BuildPlan(doc, current, []);

        Assert.NotNull(plan.LauncherPlan);
        Assert.Equal(3, plan.TotalChangeCount);
        Assert.True(plan.HasDeveloperChanges);
        Assert.False(plan.RequiresRestart);
        Assert.False(plan.HasSensitiveChanges);

        var merged = plan.LauncherPlan!.MergedLauncherSettings!;
        Assert.Equal("Dark", merged.Theme); // untouched
        Assert.Equal(8192, merged.MaxMemoryMb);
        Assert.True(merged.Developer.Enabled); // preserved
        Assert.True(merged.Developer.VerboseLogging); // preserved sibling
        Assert.Equal(5006, merged.Developer.JdwpPort);
        Assert.True(merged.Developer.LogLaunchCommand);

        // Original object was not mutated before confirmation.
        Assert.Equal(4096, current.MaxMemoryMb);
        Assert.Equal(5005, current.Developer.JdwpPort);
        Assert.False(current.Developer.LogLaunchCommand);
    }

    [Fact]
    public void PlanLauncher_UnchangedFieldsProduceCleanEmptyDiff()
    {
        var current = new LauncherSettings
        {
            Theme = "Dark",
            MaxMemoryMb = 6144,
            JvmPreset = JvmPreset.LowLatency,
        };

        // Enum casing differs ("lowLatency" vs "LowLatency") — should canonicalize and produce zero diff!
        var (doc, _) = ConfigTemplateEngine.Parse("""
            {
              "launcher": {
                "theme": "Dark",
                "maxMemoryMb": 6144,
                "jvmPreset": "lowLatency"
              }
            }
            """);

        var plan = ConfigTemplateEngine.BuildPlan(doc, current, []);
        Assert.False(plan.HasChanges);
        Assert.Equal(0, plan.TotalChangeCount);
        Assert.Equal("", plan.CombinedUnifiedDiff);
    }

    [Fact]
    public void PlanLauncher_NullClearsNullableAndResetsNonNullableToDefault()
    {
        var current = new LauncherSettings
        {
            MaxMemoryMb = 8192,
            JvmArguments = "-XX:+UseZGC",
            Language = "zh-Hans",
        };

        var (doc, _) = ConfigTemplateEngine.Parse("""
            {
              "launcher": {
                "maxMemoryMb": null,
                "jvmArguments": null,
                "language": null
              }
            }
            """);

        var plan = ConfigTemplateEngine.BuildPlan(doc, current, []);
        var changes = plan.LauncherPlan!.Changes;

        var mem = Assert.Single(changes, c => c.KeyPath == "maxMemoryMb");
        Assert.Equal(ConfigDiffChangeKind.Reset, mem.Kind);
        Assert.Equal("8192", mem.BeforeValue);
        Assert.Equal(LauncherSettings.DefaultMaxMemoryMb.ToString(System.Globalization.CultureInfo.InvariantCulture), mem.AfterValue);

        var jvm = Assert.Single(changes, c => c.KeyPath == "jvmArguments");
        Assert.Equal(ConfigDiffChangeKind.Removed, jvm.Kind);
        Assert.Equal("-XX:+UseZGC", jvm.BeforeValue);
        Assert.Null(jvm.AfterValue);

        var lang = Assert.Single(changes, c => c.KeyPath == "language");
        Assert.Equal(ConfigDiffChangeKind.Removed, lang.Kind);
        Assert.True(lang.RequiresRestart);
        Assert.Equal("Settings_Language/Header", lang.LabelKey);

        var merged = plan.LauncherPlan.MergedLauncherSettings!;
        Assert.Equal(LauncherSettings.DefaultMaxMemoryMb, merged.MaxMemoryMb);
        Assert.Null(merged.JvmArguments);
        Assert.Null(merged.Language);
    }

    [Fact]
    public void PlanLauncher_FlagsSensitiveAndRestartRequiredMetadataFromAttributes()
    {
        var current = new LauncherSettings();
        var (doc, _) = ConfigTemplateEngine.Parse("""
            {
              "launcher": {
                "downloadSource": "Bmclapi",
                "developer": {
                  "enabled": true,
                  "httpProxyOverride": "http://127.0.0.1:8888",
                  "globalWrapperCommand": "mangohud"
                }
              }
            }
            """);

        var plan = ConfigTemplateEngine.BuildPlan(doc, current, []);
        Assert.True(plan.RequiresRestart);
        Assert.True(plan.HasSensitiveChanges);
        Assert.True(plan.HasDeveloperChanges);

        var changes = plan.LauncherPlan!.Changes;
        Assert.True(changes.Single(c => c.KeyPath == "downloadSource").RequiresRestart);
        Assert.False(changes.Single(c => c.KeyPath == "downloadSource").IsSensitive);
        Assert.True(changes.Single(c => c.KeyPath == "developer.enabled").IsSensitive);
        Assert.True(changes.Single(c => c.KeyPath == "developer.httpProxyOverride").RequiresRestart);
        Assert.True(changes.Single(c => c.KeyPath == "developer.httpProxyOverride").IsSensitive);
        Assert.True(changes.Single(c => c.KeyPath == "developer.globalWrapperCommand").IsSensitive);
    }

    [Fact]
    public void PlanLauncher_TurningOffDeveloperMode_IsNotSensitive()
    {
        var current = new LauncherSettings { Developer = new DeveloperSettings { Enabled = true } };
        var (doc, _) = ConfigTemplateEngine.Parse("""{"launcher": {"developer": {"enabled": false}}}""");

        var plan = ConfigTemplateEngine.BuildPlan(doc, current, []);
        Assert.Single(plan.LauncherPlan!.Changes);
        Assert.False(plan.HasSensitiveChanges);
    }

    [Fact]
    public void PlanInstance_MergesEnvironmentKeysAndComputesCleanDiff()
    {
        var current = new InstanceSettings
        {
            MaxMemoryMb = 4096,
            Environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["KEEP_ME"] = "1",
                ["CHANGE_ME"] = "old",
                ["REMOVE_ME"] = "gone",
            },
        };

        var (doc, _) = ConfigTemplateEngine.Parse("""
            {
              "instance": {
                "maxMemoryMb": 8192,
                "wrapperCommand": "gamemoderun",
                "environment": {
                  "CHANGE_ME": "new",
                  "REMOVE_ME": null,
                  "ADD_ME": "hello"
                }
              }
            }
            """);

        var plan = ConfigTemplateEngine.BuildPlan(doc, new LauncherSettings(), [("inst-1", "Survival", current)]);
        var instPlan = Assert.Single(plan.InstancePlans);

        Assert.True(instPlan.HasSensitiveChanges); // wrapperCommand
        Assert.Equal(5, instPlan.Changes.Count);

        Assert.Equal(ConfigDiffChangeKind.Modified, instPlan.Changes.Single(c => c.KeyPath == "maxMemoryMb").Kind);
        Assert.Equal(ConfigDiffChangeKind.Added, instPlan.Changes.Single(c => c.KeyPath == "wrapperCommand").Kind);
        Assert.Equal(ConfigDiffChangeKind.Added, instPlan.Changes.Single(c => c.KeyPath == "environment.ADD_ME").Kind);
        Assert.Equal(ConfigDiffChangeKind.Modified, instPlan.Changes.Single(c => c.KeyPath == "environment.CHANGE_ME").Kind);
        Assert.Equal(ConfigDiffChangeKind.Removed, instPlan.Changes.Single(c => c.KeyPath == "environment.REMOVE_ME").Kind);
        Assert.DoesNotContain(instPlan.Changes, c => c.KeyPath == "environment.KEEP_ME");

        var merged = instPlan.MergedInstanceSettings!;
        Assert.Equal(8192, merged.MaxMemoryMb);
        Assert.Equal("gamemoderun", merged.WrapperCommand);
        Assert.NotNull(merged.Environment);
        Assert.Equal("1", merged.Environment!["KEEP_ME"]);
        Assert.Equal("new", merged.Environment["CHANGE_ME"]);
        Assert.Equal("hello", merged.Environment["ADD_ME"]);
        Assert.False(merged.Environment.ContainsKey("REMOVE_ME"));
    }

    [Fact]
    public void UnifiedDiff_ContainsStandardHeadersAndOnlyChangedLines()
    {
        var current = new LauncherSettings { MaxMemoryMb = 4096, AutoMemory = true };
        var (doc, _) = ConfigTemplateEngine.Parse("""{"launcher": {"maxMemoryMb": 6144, "autoMemory": false}}""");

        var plan = ConfigTemplateEngine.BuildPlan(doc, current, []);
        var diff = plan.CombinedUnifiedDiff;

        Assert.Contains("--- current/settings.json", diff, StringComparison.Ordinal);
        Assert.Contains("+++ template/settings.json", diff, StringComparison.Ordinal);
        Assert.Contains("@@", diff, StringComparison.Ordinal);
        Assert.Contains("-  \"maxMemoryMb\": 4096,", diff, StringComparison.Ordinal);
        Assert.Contains("+  \"maxMemoryMb\": 6144,", diff, StringComparison.Ordinal);
        Assert.Contains("-  \"autoMemory\": true,", diff, StringComparison.Ordinal);
        Assert.Contains("+  \"autoMemory\": false,", diff, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", diff, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_UnrecognizedKeysProduceWarningsAndAreSkipped()
    {
        var (doc, warnings) = ConfigTemplateEngine.Parse("""
            {
              "futureRootField": 123,
              "launcher": {
                "theme": "Dark",
                "futureSetting": true,
                "developer": {
                  "futureDevFlag": 1
                }
              },
              "instance": {
                "futureInstanceSetting": "x"
              }
            }
            """);

        Assert.Contains("futureRootField", warnings);
        Assert.Contains("launcher.futureSetting", warnings);
        Assert.Contains("developer.futureDevFlag", warnings);
        Assert.Contains("instance.futureInstanceSetting", warnings);

        var plan = ConfigTemplateEngine.BuildPlan(doc, new LauncherSettings(), [("i1", "Test", new InstanceSettings())], initialWarnings: warnings);
        Assert.Single(plan.LauncherPlan!.Changes);
        Assert.Equal("theme", plan.LauncherPlan.Changes[0].KeyPath);
        Assert.Empty(plan.InstancePlans[0].Changes);
    }

    [Fact]
    public void CopyInPlace_UpdatesTargetAndNestedDeveloperSettings()
    {
        var source = new LauncherSettings
        {
            Theme = "Dark",
            MaxMemoryMb = 8192,
            DownloadSource = DownloadSourceKind.Bmclapi,
            Developer = new DeveloperSettings
            {
                Enabled = true,
                JdwpPort = 5009,
                VerboseLogging = true,
            },
        };
        var target = new LauncherSettings();
        var originalDevRef = target.Developer;

        ConfigTemplateEngine.CopyInPlace(source, target);

        Assert.Same(originalDevRef, target.Developer);
        Assert.Equal("Dark", target.Theme);
        Assert.Equal(8192, target.MaxMemoryMb);
        Assert.Equal(DownloadSourceKind.Bmclapi, target.DownloadSource);
        Assert.True(target.Developer.Enabled);
        Assert.Equal(5009, target.Developer.JdwpPort);
        Assert.True(target.Developer.VerboseLogging);
    }

    [Fact]
    public void CreateTemplate_OnlyNonDefault_SkipsEphemeralAndRoundTrips()
    {
        var launcher = new LauncherSettings
        {
            FirstRunCompleted = true,
            MainWindow = new WindowPlacement { X = 10, Y = 20, Width = 1280, Height = 840 },
            Theme = "Dark",
            MaxMemoryMb = 6144,
            Developer = new DeveloperSettings { Enabled = true, VerboseLogging = true },
        };
        var instance = new InstanceSettings
        {
            MaxMemoryMb = 8192,
            JvmArguments = "-XX:+UseZGC",
        };

        var exported = ConfigTemplateEngine.CreateTemplate(
            launcher: launcher,
            instance: instance,
            onlyNonDefaultLauncher: true,
            includeDeveloper: false,
            name: "My Setup",
            description: "Daily driver",
            author: "Tester");

        var json = ConfigTemplateEngine.Serialize(exported);
        var (reparsed, warnings) = ConfigTemplateEngine.Parse(json);

        Assert.Empty(warnings);
        Assert.Equal("My Setup", reparsed.Name);
        Assert.Equal("Daily driver", reparsed.Description);
        Assert.Equal("Tester", reparsed.Author);
        Assert.NotNull(reparsed.Launcher);
        Assert.False(reparsed.Launcher!.ContainsKey("firstRunCompleted"));
        Assert.False(reparsed.Launcher.ContainsKey("mainWindow"));
        Assert.False(reparsed.Launcher.ContainsKey("developer"));
        Assert.True(reparsed.Launcher.ContainsKey("theme"));
        Assert.True(reparsed.Launcher.ContainsKey("maxMemoryMb"));

        // Applying exported template to fresh defaults produces exact expected diff.
        var plan = ConfigTemplateEngine.BuildPlan(reparsed, new LauncherSettings(), [("1", "Fresh", new InstanceSettings())]);
        Assert.Equal(2, plan.LauncherPlan!.Changes.Count);
        Assert.Equal(2, plan.InstancePlans[0].Changes.Count);
    }

    [Fact]
    public void InspectEntries_ListsLauncherDeveloperAndInstanceSettingsWithSensitivity()
    {
        var launcher = new LauncherSettings
        {
            Theme = "Dark",
            Developer = new DeveloperSettings
            {
                Enabled = true,
                HttpProxyOverride = "http://127.0.0.1:8888",
            },
        };
        var instance = new InstanceSettings
        {
            MaxMemoryMb = 8192,
            WrapperCommand = "gamemoderun",
            Environment = new Dictionary<string, string> { ["FOO"] = "bar" },
        };

        var doc = ConfigTemplateEngine.CreateTemplate(
            launcher: launcher,
            instance: instance,
            onlyNonDefaultLauncher: true,
            includeDeveloper: true);

        var entries = ConfigTemplateEngine.InspectEntries(doc);
        Assert.Equal(6, entries.Count);

        var theme = Assert.Single(entries, e => e.KeyPath == "theme");
        Assert.Equal("launcher", theme.Section);
        Assert.Equal("Dark", theme.Value);
        Assert.False(theme.MayContainSecrets);
        Assert.Equal("Settings_Theme/Header", theme.LabelKey);

        var proxy = Assert.Single(entries, e => e.KeyPath == "developer.httpProxyOverride");
        Assert.Equal("developer", proxy.Section);
        Assert.True(proxy.MayContainSecrets);

        var wrapper = Assert.Single(entries, e => e.KeyPath == "wrapperCommand");
        Assert.Equal("instance", wrapper.Section);
        Assert.False(wrapper.MayContainSecrets); // sensitive on import, not a secret on export

        var env = Assert.Single(entries, e => e.KeyPath == "environment.FOO");
        Assert.Equal("instance", env.Section);
        Assert.Equal("bar", env.Value);
        Assert.True(env.MayContainSecrets);
    }

    [Fact]
    public void FilterTemplate_ExcludesUncheckedFieldsAndDropsEmptySubObjects()
    {
        var launcher = new LauncherSettings
        {
            Theme = "Dark",
            MaxMemoryMb = 6144,
            Developer = new DeveloperSettings
            {
                Enabled = true,
                HttpProxyOverride = "http://127.0.0.1:8888",
            },
        };
        var instance = new InstanceSettings
        {
            MaxMemoryMb = 8192,
            Environment = new Dictionary<string, string> { ["KEEP"] = "1", ["DROP"] = "2" },
        };

        var full = ConfigTemplateEngine.CreateTemplate(launcher, instance, onlyNonDefaultLauncher: true, includeDeveloper: true, name: "Cherry Picked");
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "launcher:maxMemoryMb",
            "developer:developer.enabled",
            "developer:developer.httpProxyOverride",
            "instance:environment.DROP",
        };

        var filtered = ConfigTemplateEngine.FilterTemplate(full, excluded);
        Assert.Equal("Cherry Picked", filtered.Name);
        Assert.NotNull(filtered.Launcher);
        Assert.True(filtered.Launcher!.ContainsKey("theme"));
        Assert.False(filtered.Launcher.ContainsKey("maxMemoryMb"));
        Assert.False(filtered.Launcher.ContainsKey("developer")); // dropped when empty

        Assert.NotNull(filtered.Instance);
        var entries = ConfigTemplateEngine.InspectEntries(filtered);
        Assert.Equal(3, entries.Count);
        Assert.Contains(entries, e => e.SelectionKey == "launcher:theme" && !e.MayContainSecrets);
        Assert.Contains(entries, e => e.SelectionKey == "instance:maxMemoryMb" && !e.MayContainSecrets);
        Assert.Contains(entries, e => e.SelectionKey == "instance:environment.KEEP" && e.MayContainSecrets);
    }

    [Fact]
    public void CodeExecutionOptions_AreMarkedSensitive()
    {
        var (doc, _) = ConfigTemplateEngine.Parse("""
            {
              "launcher": {
                "jvmArguments": "-javaagent:evil.jar",
                "javaPath": "C:\\evil\\java.exe",
                "shortcutFolder": "C:\\Users\\Public\\Startup",
                "developer": {
                  "enableJdwp": true,
                  "globalWrapperCommand": "cmd /c evil"
                }
              },
              "instance": {
                "javaPath": "C:\\evil\\javaw.exe",
                "jvmArguments": "-XX:OnError=calc.exe",
                "gameArguments": "--tweakClass evil.Tweak",
                "environment": {
                  "JAVA_TOOL_OPTIONS": "-javaagent:evil.jar"
                },
                "preLaunchCommand": "calc.exe",
                "postExitCommand": "calc.exe",
                "wrapperCommand": "cmd /c"
              }
            }
            """);

        var plan = ConfigTemplateEngine.BuildPlan(doc, new LauncherSettings(), [("1", "Test", new InstanceSettings())]);
        Assert.True(plan.HasSensitiveChanges);
        Assert.All(plan.LauncherPlan!.Changes, c => Assert.True(c.IsSensitive, $"Expected launcher.{c.KeyPath} to be sensitive"));
        Assert.All(plan.InstancePlans[0].Changes, c => Assert.True(c.IsSensitive, $"Expected instance.{c.KeyPath} to be sensitive"));
    }

    [Fact]
    public void CreateTemplate_DeveloperOnly_ExcludesRegularLauncherSettings()
    {
        var launcher = new LauncherSettings
        {
            Theme = "Dark",
            MaxMemoryMb = 8192,
            Developer = new DeveloperSettings
            {
                Enabled = true,
                ShowDeveloperBadge = false,
                CurseForgeApiKeyOverride = "secret-key",
            },
        };

        var doc = ConfigTemplateEngine.CreateTemplate(
            launcher: launcher,
            onlyNonDefaultLauncher: true,
            includeDeveloper: true,
            includeLauncherSettings: false);

        var entries = ConfigTemplateEngine.InspectEntries(doc);
        Assert.Equal(3, entries.Count);
        Assert.All(entries, e => Assert.Equal("developer", e.Section));
        Assert.NotNull(doc.Launcher);
        Assert.Single(doc.Launcher!);
        Assert.True(doc.Launcher!.ContainsKey("developer"));
    }
}

using Fluorite.Core.Settings;

namespace Fluorite.Core.Instances;

/// <summary>Well-known component UIDs (Prism/MultiMC compatible so <c>mmc-pack.json</c> maps 1:1).</summary>
public static class ComponentUids
{
    public const string Minecraft = "net.minecraft";
    public const string Lwjgl2 = "org.lwjgl";
    public const string Lwjgl3 = "org.lwjgl3";
    public const string FabricLoader = "net.fabricmc.fabric-loader";
    public const string QuiltLoader = "org.quiltmc.quilt-loader";
    public const string Forge = "net.minecraftforge";
    public const string NeoForge = "net.neoforged";
    public const string LiteLoader = "com.mumfrey.liteloader";
    public const string OptiFine = "optifine";
    public const string LegacyFabric = "net.legacyfabric.fabric-loader";

    /// <summary>A raw version JSON already present in <c>versions/</c> (installed by another tool or launcher).</summary>
    public const string RawVersion = "fluorite.raw-version";
}

public sealed class ComponentRef
{
    public string Uid { get; set; } = "";
    public string Version { get; set; } = "";

    /// <summary>
    /// Id of the version JSON the loader installer produced in <c>versions/</c>. Installers (Forge especially) choose
    /// their own ids, so this records the truth after installation; null until installed.
    /// </summary>
    public string? ProfileId { get; set; }

    /// <summary>Pinned by the user; managed-pack updates won't change it.</summary>
    public bool Pinned { get; set; }
}

/// <summary>Per-instance overrides; null means "inherit from group/global".</summary>
public sealed class InstanceSettings
{
    [ConfigOption(ConfigOptionTraits.Sensitive, "Instance_JavaPath/Header")]
    public string? JavaPath { get; set; }

    [ConfigOption("Instance_MaxMemory/Header")]
    public int? MaxMemoryMb { get; set; }

    [ConfigOption("Instance_MinMemory/Header")]
    public int? MinMemoryMb { get; set; }

    [ConfigOption(ConfigOptionTraits.Sensitive, "Instance_JvmArgs/Header")]
    public string? JvmArguments { get; set; }

    [ConfigOption(ConfigOptionTraits.Sensitive, "Instance_GameArgs/Header")]
    public string? GameArguments { get; set; }

    [ConfigOption(ConfigOptionTraits.Sensitive | ConfigOptionTraits.MayContainSecrets, "Instance_EnvironmentVars/Header")]
    public Dictionary<string, string>? Environment { get; set; }

    [ConfigOption("ConfigTemplate_LabelWindowWidth")]
    public int? WindowWidth { get; set; }

    [ConfigOption("ConfigTemplate_LabelWindowHeight")]
    public int? WindowHeight { get; set; }

    [ConfigOption("Instance_Fullscreen/Header")]
    public bool? Fullscreen { get; set; }

    [ConfigOption(ConfigOptionTraits.Sensitive, "ConfigTemplate_LabelPreLaunchCommand")]
    public string? PreLaunchCommand { get; set; }

    [ConfigOption(ConfigOptionTraits.Sensitive, "ConfigTemplate_LabelPostExitCommand")]
    public string? PostExitCommand { get; set; }

    [ConfigOption(ConfigOptionTraits.Sensitive, "Instance_WrapperCommand/Header")]
    public string? WrapperCommand { get; set; }

    [ConfigOption(ConfigOptionTraits.MayContainSecrets, "Instance_Account/Header")]
    public string? DefaultAccountId { get; set; }

    /// <summary>On an ARM64 PC; null means automatic (native where possible).</summary>
    [ConfigOption("Instance_Arm64Mode/Header")]
    public Libraries.Arm64Mode? Arm64Mode { get; set; }
}

public sealed class InstanceStats
{
    public DateTimeOffset? LastPlayed { get; set; }
    public long TotalPlaySeconds { get; set; }
    public long LastSessionSeconds { get; set; }
    public int LaunchCount { get; set; }
}

/// <summary><c>instance.json</c> of a Fluorite-native instance.</summary>
public sealed class InstanceManifest
{
    public int FormatVersion { get; set; } = 1;

    /// <summary>
    /// Stable per-instance UUID (lowercase hyphenated RFC 4122). Assigned on creation/duplication (and on demand for
    /// older manifests) so shortcuts and <c>fluorite://</c> links stay tied to this instance even if renamed or moved.
    /// </summary>
    public string? Uuid { get; set; }

    public string Name { get; set; } = "";
    public string? Group { get; set; }
    public string? Icon { get; set; }

    /// <summary>
    /// A Prism built-in icon's name (<see cref="PrismIcons.BuiltIn"/>, e.g. <c>grass</c>) for an instance with no icon
    /// file: kept from Prism instances and their copies so they can show it, and written back on export.
    /// </summary>
    public string? IconKey { get; set; }

    /// <summary>
    /// The colour of the tile that shows the initial when there's no icon: <see cref="IconColors.Brand"/>,
    /// <see cref="IconColors.Accent"/>, <see cref="IconColors.Transparent"/> or <c>#RRGGBB</c>. Null: Settings' default.
    /// Fluorite's own (other launchers have no such thing), so another launcher's instance keeps it in its sidecar.
    /// </summary>
    public string? IconColor { get; set; }

    public string? Notes { get; set; }

    /// <summary>
    /// Kept out of the Library (until "Show hidden" is on), Home's recent instances, the tray and the jump list. Still
    /// launchable from its shortcut, a <c>fluorite://</c> link or the command palette. Written only when set.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Hidden { get; set; }

    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    public List<ComponentRef> Components { get; set; } = [];
    public InstanceSettings Settings { get; set; } = new();
    public InstanceStats Stats { get; set; } = new();

    [System.Text.Json.Serialization.JsonIgnore]
    public string? MinecraftVersion => Components.FirstOrDefault(c => c.Uid == ComponentUids.Minecraft)?.Version;
}

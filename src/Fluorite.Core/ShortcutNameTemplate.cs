using System.Text.RegularExpressions;
using Fluorite.Core.Instances;
using Fluorite.Core.Launch;

namespace Fluorite.Core;

/// <summary>Context values supplied when rendering a shortcut name template.</summary>
public sealed record ShortcutNameContext(
    string DisplayName,
    string InstanceName,
    string? MinecraftVersion = null,
    string? Loader = null,
    string? LoaderVersion = null,
    string? Group = null,
    string? WorldName = null,
    string? ServerName = null,
    string? ServerAddress = null,
    string LauncherName = ShortcutNameTemplate.DefaultLauncherName)
{
    /// <summary>Builds a template context from an instance and optional Quick Play target.</summary>
    public static ShortcutNameContext FromInstance(
        GameInstance instance,
        QuickPlay? quickPlay = null,
        string? itemDisplayName = null)
    {
        var (loader, loaderVersion) = ShortcutNameTemplate.ResolveLoader(instance.Manifest);
        var worldName = quickPlay is { Kind: QuickPlayKind.Singleplayer } sp
            ? (!string.IsNullOrWhiteSpace(itemDisplayName) ? itemDisplayName.Trim() : sp.Target)
            : null;
        var serverName = quickPlay is { Kind: QuickPlayKind.Multiplayer } mp
            ? (!string.IsNullOrWhiteSpace(itemDisplayName) ? itemDisplayName.Trim() : mp.Target)
            : null;
        var serverAddress = quickPlay is { Kind: QuickPlayKind.Multiplayer } mpAddr ? mpAddr.Target : null;
        var displayName = worldName ?? serverName ?? instance.Name;

        var version = !string.IsNullOrWhiteSpace(instance.Manifest.MinecraftVersion)
            ? instance.Manifest.MinecraftVersion
            : string.IsNullOrWhiteSpace(instance.LaunchVersionId) ? null : instance.LaunchVersionId;

        return new ShortcutNameContext(
            DisplayName: displayName,
            InstanceName: instance.Name,
            MinecraftVersion: version,
            Loader: loader,
            LoaderVersion: loaderVersion,
            Group: string.IsNullOrWhiteSpace(instance.Manifest.Group) ? null : instance.Manifest.Group.Trim(),
            WorldName: worldName,
            ServerName: serverName,
            ServerAddress: serverAddress);
    }
}

/// <summary>
/// Renders user-customizable shortcut name templates such as <c>Minecraft {$display_name}</c> or
/// <c>Launch MC {$display_name}</c>. Accepts both <c>{$token}</c> and <c>{token}</c> (case-insensitive).
/// </summary>
public static partial class ShortcutNameTemplate
{
    public const string DefaultLauncherName = "Fluorite Launcher";

    public const string DefaultInstance = "{$display_name}";
    public const string DefaultWorld = "{$display_name} - {$instance}";
    public const string DefaultServer = "{$display_name} - {$instance}";

    /// <summary>Canonical placeholder tokens offered in Settings.</summary>
    public static IReadOnlyList<string> Tokens { get; } =
    [
        "{$display_name}",
        "{$instance}",
        "{$version}",
        "{$loader}",
        "{$loader_version}",
        "{$group}",
        "{$world}",
        "{$server}",
        "{$address}",
        "{$launcher}",
    ];

    /// <summary>Trims a user-configured template; blank or equal to <paramref name="defaultTemplate"/> becomes <c>null</c>.</summary>
    public static string? Normalize(string? template, string defaultTemplate)
    {
        if (string.IsNullOrWhiteSpace(template))
            return null;
        var trimmed = template.Trim();
        return string.Equals(trimmed, defaultTemplate, StringComparison.Ordinal) ? null : trimmed;
    }

    /// <summary>
    /// Renders <paramref name="template"/> (or <paramref name="defaultTemplate"/> when blank) against
    /// <paramref name="context"/>, collapsing redundant spaces and falling back if the result is empty.
    /// </summary>
    public static string Render(string? template, ShortcutNameContext context, string defaultTemplate = DefaultInstance)
    {
        var effective = string.IsNullOrWhiteSpace(template) ? defaultTemplate : template.Trim();
        var rendered = ReplaceTokens(effective, context);
        if (rendered.Length > 0)
            return rendered;

        var fallback = ReplaceTokens(defaultTemplate, context);
        if (fallback.Length > 0)
            return fallback;

        return !string.IsNullOrWhiteSpace(context.DisplayName) ? context.DisplayName.Trim() : context.InstanceName;
    }

    /// <summary>Extracts the primary mod loader display name and version from an instance manifest, if any.</summary>
    public static (string? Loader, string? Version) ResolveLoader(InstanceManifest manifest)
    {
        if (ComponentResolver.PrimaryLoader(manifest) is not { } primary)
            return (null, null);

        var name = primary.Uid switch
        {
            ComponentUids.FabricLoader => "Fabric",
            ComponentUids.LegacyFabric => "Legacy Fabric",
            ComponentUids.QuiltLoader => "Quilt",
            ComponentUids.NeoForge => "NeoForge",
            ComponentUids.Forge => "Forge",
            ComponentUids.LiteLoader => "LiteLoader",
            ComponentUids.OptiFine => "OptiFine",
            _ => null,
        };
        return name is null
            ? (null, null)
            : (name, string.IsNullOrWhiteSpace(primary.Version) ? null : primary.Version.Trim());
    }

    private static string ReplaceTokens(string template, ShortcutNameContext context)
    {
        var replaced = PlaceholderRegex().Replace(template, match =>
        {
            var key = match.Groups["key"].Value.ToLowerInvariant();
            return key switch
            {
                "display_name" or "name" => context.DisplayName ?? "",
                "instance" or "instance_name" => context.InstanceName ?? "",
                "version" or "mc_version" => context.MinecraftVersion ?? "",
                "loader" => context.Loader ?? "",
                "loader_version" => context.LoaderVersion ?? "",
                "group" => context.Group ?? "",
                "world" => context.WorldName ?? "",
                "server" => context.ServerName ?? "",
                "address" or "server_address" => context.ServerAddress ?? "",
                "launcher" => context.LauncherName ?? DefaultLauncherName,
                _ => match.Value,
            };
        });
        return MultiSpaceRegex().Replace(replaced, " ").Trim();
    }

    [GeneratedRegex(@"\{\$?(?<key>[a-zA-Z_][a-zA-Z0-9_]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex(@"[ \t]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpaceRegex();
}

using Fluorite.App.ViewModels;
using Fluorite.App.Views;
using Fluorite.Core;
using Fluorite.Core.Instances;
using Fluorite.Core.Launch;
using Fluorite.Core.Settings;
using Fluorite.Platform.Windows.Shell;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;

namespace Fluorite.App.Services;

/// <summary>Result of creating a shortcut: where it was written, which mode placed it there, and its label.</summary>
public readonly record struct ShortcutResult(string Path, ShortcutLocation Location, string Label);

/// <summary>An item-specific icon (world <c>icon.png</c> or server base64 PNG) passed to <see cref="ShortcutService"/>.</summary>
public readonly record struct ShortcutIconSource(string? FilePath, byte[]? Bytes)
{
    public static ShortcutIconSource? FromFile(string? path) =>
        !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? new(path, null) : null;

    public static ShortcutIconSource? FromBase64(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
            return null;
        try
        {
            return new(null, Convert.FromBase64String(base64));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

/// <summary>Full per-shortcut configuration (initialized from <see cref="LauncherSettings"/> or customized in the Advanced dialog).</summary>
public sealed record ShortcutCreationOptions
{
    public required string Label { get; init; }
    public ShortcutLocation Location { get; init; }
    public string? CustomFolder { get; init; }
    public ShortcutIconKind IconKind { get; init; }
    public string? CustomIconPath { get; init; }
    public string? CustomIconKey { get; init; }
    public ShortcutIconFallback IconFallback { get; init; }
    public ShortcutIconShape IconShape { get; init; }
    public string? IconBackground { get; init; }
    public int IconPadding { get; init; }
    public bool IconBadge { get; init; }

    public ShortcutIconStyle ToStyle(bool allowBadge) => new(
        IconShape,
        ShortcutIconBuilder.ResolveColor(IconBackground),
        IconPadding,
        allowBadge && IconBadge);

    public static ShortcutCreationOptions FromSettings(LauncherSettings settings, string label, ShortcutLocation? locationOverride = null) => new()
    {
        Label = label,
        Location = locationOverride ?? settings.ShortcutLocation,
        CustomFolder = ShortcutPaths.NormalizeFolder(settings.ShortcutFolder),
        IconKind = settings.ShortcutIcon,
        CustomIconPath = ShortcutPaths.NormalizeIconPath(settings.ShortcutIconPath),
        CustomIconKey = string.IsNullOrWhiteSpace(settings.ShortcutIconKey) ? null : settings.ShortcutIconKey.Trim(),
        IconFallback = settings.ShortcutIconFallback,
        IconShape = settings.ShortcutIconShape,
        IconBackground = IconColors.Normalize(settings.ShortcutIconBackground),
        IconPadding = Math.Clamp(settings.ShortcutIconPadding, 0, LauncherSettings.MaxShortcutIconPadding),
        IconBadge = settings.ShortcutIconBadge,
    };

    public void ApplyTo(LauncherSettings settings)
    {
        settings.ShortcutLocation = Location;
        settings.ShortcutFolder = ShortcutPaths.NormalizeFolder(CustomFolder);
        settings.ShortcutIcon = IconKind;
        settings.ShortcutIconPath = ShortcutPaths.NormalizeIconPath(CustomIconPath);
        settings.ShortcutIconKey = string.IsNullOrWhiteSpace(CustomIconKey) ? null : CustomIconKey.Trim();
        settings.ShortcutIconFallback = IconFallback;
        settings.ShortcutIconShape = IconShape;
        settings.ShortcutIconBackground = IconColors.Normalize(IconBackground);
        settings.ShortcutIconPadding = Math.Clamp(IconPadding, 0, LauncherSettings.MaxShortcutIconPadding);
        settings.ShortcutIconBadge = IconBadge;
    }
}

/// <summary>Shortcuts that launch an instance via <c>fluorite://launch/&lt;id&gt;</c>, optionally into a world or server.</summary>
public sealed class ShortcutService(SettingsService settings)
{
    public static string DesktopFolder => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    public static string StartMenuProgramsFolder => Environment.GetFolderPath(Environment.SpecialFolder.Programs);

    public static string? ResolveFolder(ShortcutLocation location, string? customFolder) =>
        ShortcutPaths.ResolveFolder(location, customFolder, DesktopFolder, StartMenuProgramsFolder);

    /// <summary>
    /// Creates a shortcut at <paramref name="locationOverride"/>, or at the configured location when null (Desktop, Start
    /// Menu, custom folder, or via a Save dialog). Returns <c>null</c> if the user cancels the Save dialog.
    /// </summary>
    /// <param name="label">Shortcut name; the instance name when null.</param>
    public Task<ShortcutResult?> CreateShortcutAsync(
        GameInstance instance,
        QuickPlay? quickPlay = null,
        string? label = null,
        ShortcutLocation? locationOverride = null,
        ShortcutIconSource? itemIcon = null)
    {
        var options = ShortcutCreationOptions.FromSettings(settings.Current, label ?? instance.Name, locationOverride);
        return CreateShortcutAsync(instance, quickPlay, options, itemIcon);
    }

    /// <summary>
    /// Opens the Advanced shortcut dialog prefilled with current defaults, then creates the shortcut with the chosen
    /// options (and optionally saves them as defaults). Returns <c>null</c> if cancelled.
    /// </summary>
    public async Task<ShortcutResult?> CreateShortcutInteractiveAsync(
        GameInstance instance,
        QuickPlay? quickPlay = null,
        string? label = null,
        ShortcutIconSource? itemIcon = null)
    {
        var initial = ShortcutCreationOptions.FromSettings(settings.Current, label ?? instance.Name);
        if (await ShortcutDialog.ShowAsync(this, instance, initial, itemIcon) is not { } choice)
            return null;
        if (choice.SaveAsDefaults)
        {
            choice.Options.ApplyTo(settings.Current);
            settings.Save();
        }
        return await CreateShortcutAsync(instance, quickPlay, choice.Options, itemIcon);
    }

    /// <summary>Creates a shortcut using explicit <paramref name="options"/>.</summary>
    public async Task<ShortcutResult?> CreateShortcutAsync(
        GameInstance instance,
        QuickPlay? quickPlay,
        ShortcutCreationOptions options,
        ShortcutIconSource? itemIcon = null)
    {
        var name = string.IsNullOrWhiteSpace(options.Label) ? instance.Name : options.Label.Trim();
        var uri = ActivationRequest.LaunchUri(instance.Id, quickPlay);
        var folder = ResolveFolder(options.Location, options.CustomFolder);

        if (folder is null)
        {
            var picked = await PickSavePathAsync(name);
            if (picked is null)
                return null;
            EnsureProtocolRegistered();
            var iconPath = await ResolveIconPathAsync(instance, options, itemIcon);
            var saved = ShellIntegration.CreateUrlShortcutAt(picked, uri, iconPath);
            return new ShortcutResult(saved, ShortcutLocation.AskEachTime, name);
        }

        EnsureProtocolRegistered();
        var resolvedIcon = await ResolveIconPathAsync(instance, options, itemIcon);
        var path = ShellIntegration.CreateUrlShortcut(folder, name, uri, resolvedIcon);
        return new ShortcutResult(path, options.Location, name);
    }

    /// <summary>Renders a live preview of how a shortcut for <paramref name="instance"/> will look under <paramref name="options"/>.</summary>
    public async Task<ImageSource?> RenderPreviewAsync(
        GameInstance instance,
        ShortcutCreationOptions options,
        ShortcutIconSource? itemIcon = null,
        int size = 96)
    {
        var itemStyle = options.ToStyle(allowBadge: true);
        var launcherStyle = options.ToStyle(allowBadge: false);

        switch (options.IconKind)
        {
            case ShortcutIconKind.LauncherIcon:
                return await ShortcutIconBuilder.RenderFilePreviewAsync(ShortcutIconBuilder.LauncherSvgPath, launcherStyle, size);

            case ShortcutIconKind.CustomIcon:
                if (ShortcutPaths.NormalizeIconPath(options.CustomIconPath) is { } custom
                    && await ShortcutIconBuilder.RenderFilePreviewAsync(custom, itemStyle, size) is { } customPreview)
                    return customPreview;
                if (InstanceItem.BuiltInIconPath(options.CustomIconKey) is { } customBuiltIn
                    && await ShortcutIconBuilder.RenderFilePreviewAsync(customBuiltIn, itemStyle, size) is { } builtInPreview)
                    return builtInPreview;
                return await ShortcutIconBuilder.RenderFilePreviewAsync(ShortcutIconBuilder.LauncherSvgPath, launcherStyle, size);

            case ShortcutIconKind.ItemIcon:
            default:
                if (itemIcon is { } src)
                {
                    var preview = src.FilePath is { } fp
                        ? await ShortcutIconBuilder.RenderFilePreviewAsync(fp, itemStyle, size)
                        : src.Bytes is { } b ? await ShortcutIconBuilder.RenderBytesPreviewAsync(b, itemStyle, size: size) : null;
                    if (preview is not null)
                        return preview;
                }
                if (instance.Manifest.Icon is { } instanceIcon
                    && await ShortcutIconBuilder.RenderFilePreviewAsync(instanceIcon, itemStyle, size) is { } instancePreview)
                    return instancePreview;
                if (InstanceItem.BuiltInIconPath(instance.Manifest.IconKey) is { } builtIn
                    && await ShortcutIconBuilder.RenderFilePreviewAsync(builtIn, itemStyle, size) is { } biPreview)
                    return biPreview;
                if (options.IconFallback == ShortcutIconFallback.LetterTile)
                {
                    var initial = string.IsNullOrEmpty(instance.Name) ? "?" : instance.Name[..1].ToUpperInvariant();
                    var colorName = IconColors.Effective(instance.Manifest.IconColor, settings.Current.IconColor);
                    var tileBg = ShortcutIconBuilder.ResolveColor(colorName);
                    if (await ShortcutIconBuilder.RenderLetterTilePreviewAsync(initial, tileBg, itemStyle, size) is { } tilePreview)
                        return tilePreview;
                }
                return await ShortcutIconBuilder.RenderFilePreviewAsync(ShortcutIconBuilder.LauncherSvgPath, launcherStyle, size);
        }
    }

    private async Task<string> ResolveIconPathAsync(GameInstance instance, ShortcutCreationOptions options, ShortcutIconSource? itemIcon)
    {
        var itemStyle = options.ToStyle(allowBadge: true);
        var launcherStyle = options.ToStyle(allowBadge: false);

        switch (options.IconKind)
        {
            case ShortcutIconKind.LauncherIcon:
                return await ResolveLauncherIconAsync(launcherStyle);

            case ShortcutIconKind.CustomIcon:
                if (ShortcutPaths.NormalizeIconPath(options.CustomIconPath) is { } custom
                    && await ShortcutIconBuilder.BuildFromFileAsync(custom, itemStyle) is { } customIco)
                    return customIco;
                if (InstanceItem.BuiltInIconPath(options.CustomIconKey) is { } customBuiltIn
                    && await ShortcutIconBuilder.BuildFromFileAsync(customBuiltIn, itemStyle) is { } customBuiltInIco)
                    return customBuiltInIco;
                return await ResolveLauncherIconAsync(launcherStyle);

            case ShortcutIconKind.ItemIcon:
            default:
                if (itemIcon is { } src)
                {
                    var built = src.FilePath is { } fp
                        ? await ShortcutIconBuilder.BuildFromFileAsync(fp, itemStyle)
                        : src.Bytes is { } b ? await ShortcutIconBuilder.BuildFromBytesAsync(b, itemStyle) : null;
                    if (built is not null)
                        return built;
                }
                if (instance.Manifest.Icon is { } instanceIcon
                    && await ShortcutIconBuilder.BuildFromFileAsync(instanceIcon, itemStyle) is { } instanceIco)
                    return instanceIco;
                if (InstanceItem.BuiltInIconPath(instance.Manifest.IconKey) is { } builtIn
                    && await ShortcutIconBuilder.BuildFromFileAsync(builtIn, itemStyle) is { } builtInIco)
                    return builtInIco;
                if (options.IconFallback == ShortcutIconFallback.LetterTile)
                {
                    var initial = string.IsNullOrEmpty(instance.Name) ? "?" : instance.Name[..1].ToUpperInvariant();
                    var colorName = IconColors.Effective(instance.Manifest.IconColor, settings.Current.IconColor);
                    var tileBg = ShortcutIconBuilder.ResolveColor(colorName);
                    if (await ShortcutIconBuilder.BuildLetterTileAsync(initial, tileBg, itemStyle) is { } tileIco)
                        return tileIco;
                }
                return await ResolveLauncherIconAsync(launcherStyle);
        }
    }

    private static async Task<string> ResolveLauncherIconAsync(ShortcutIconStyle style)
    {
        if (!style.IsPlain
            && File.Exists(ShortcutIconBuilder.LauncherSvgPath)
            && await ShortcutIconBuilder.BuildFromFileAsync(ShortcutIconBuilder.LauncherSvgPath, style) is { } styled)
            return styled;
        return StableLauncherIconPath();
    }

    /// <summary>Formats the confirmation message shown after a shortcut is created.</summary>
    public static string FormatCreated(string subject, ShortcutResult result) => result.Location switch
    {
        ShortcutLocation.Desktop => Loc.Format("Shortcut_CreatedDesktop", subject),
        ShortcutLocation.StartMenu => Loc.Format("Shortcut_CreatedStartMenu", subject),
        _ => Loc.Format("Shortcut_CreatedIn", subject, Path.GetDirectoryName(result.Path) ?? result.Path),
    };

    /// <summary>Exceptions that can occur when writing a shortcut to disk (e.g. unwritable folder or missing drive).</summary>
    public static bool IsWriteError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException;

    private static void EnsureProtocolRegistered()
    {
        // Packaged: the protocol comes from the manifest. Unpackaged: register it per-user on first use.
        if (Environment.ProcessPath is { } exe)
            ShellIntegration.EnsureProtocolRegistered(exe);
    }

    private static async Task<string?> PickSavePathAsync(string displayName)
    {
        if ((Dialogs.Owner ?? App.Window) is not { } window)
            return null;
        var picker = new FileSavePicker(window.AppWindow.Id)
        {
            SuggestedStartLocation = PickerLocationId.Desktop,
            SuggestedFileName = ShellIntegration.SafeShortcutFileName(displayName),
            DefaultFileExtension = ".url",
        };
        picker.FileTypeChoices.Add(Loc.Get("Shortcut_UrlFileType"), new List<string> { ".url" });
        return (await picker.PickSaveFileAsync())?.Path;
    }

    /// <summary>The MSIX install folder changes on every update, so shortcuts point at a copy in the data root.</summary>
    private static string StableLauncherIconPath()
    {
        var target = Path.Combine(AppPaths.DataRoot, "icons", "fluorite.ico");
        var source = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (!File.Exists(target) || new FileInfo(target).Length != new FileInfo(source).Length)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, overwrite: true);
        }
        return target;
    }
}

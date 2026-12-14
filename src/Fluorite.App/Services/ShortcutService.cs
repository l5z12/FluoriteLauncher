using Fluorite.App.ViewModels;
using Fluorite.Core.Instances;
using Fluorite.Core.Launch;
using Fluorite.Core.Settings;
using Fluorite.Platform.Windows.Shell;
using Microsoft.Windows.Storage.Pickers;

namespace Fluorite.App.Services;

/// <summary>Result of creating a shortcut: where it was written and which mode placed it there.</summary>
public readonly record struct ShortcutResult(string Path, ShortcutLocation Location);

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
    public async Task<ShortcutResult?> CreateShortcutAsync(
        GameInstance instance,
        QuickPlay? quickPlay = null,
        string? label = null,
        ShortcutLocation? locationOverride = null,
        ShortcutIconSource? itemIcon = null)
    {
        var name = label ?? instance.Name;
        var uri = ActivationRequest.LaunchUri(instance.Id, quickPlay);
        var current = settings.Current;
        var location = locationOverride ?? current.ShortcutLocation;
        var folder = ResolveFolder(location, current.ShortcutFolder);

        if (folder is null)
        {
            var picked = await PickSavePathAsync(name);
            if (picked is null)
                return null;
            EnsureProtocolRegistered();
            var iconPath = await ResolveIconPathAsync(instance, itemIcon);
            var saved = ShellIntegration.CreateUrlShortcutAt(picked, uri, iconPath);
            return new ShortcutResult(saved, ShortcutLocation.AskEachTime);
        }

        EnsureProtocolRegistered();
        var resolvedIcon = await ResolveIconPathAsync(instance, itemIcon);
        var path = ShellIntegration.CreateUrlShortcut(folder, name, uri, resolvedIcon);
        return new ShortcutResult(path, location);
    }

    private async Task<string> ResolveIconPathAsync(GameInstance instance, ShortcutIconSource? itemIcon)
    {
        var current = settings.Current;
        var itemStyle = ShortcutIconBuilder.StyleFrom(current, allowBadge: true);
        var launcherStyle = ShortcutIconBuilder.StyleFrom(current, allowBadge: false);

        switch (current.ShortcutIcon)
        {
            case ShortcutIconKind.LauncherIcon:
                return await ResolveLauncherIconAsync(launcherStyle);

            case ShortcutIconKind.CustomIcon:
                if (ShortcutPaths.NormalizeIconPath(current.ShortcutIconPath) is { } custom
                    && await ShortcutIconBuilder.BuildFromFileAsync(custom, itemStyle) is { } customIco)
                    return customIco;
                if (InstanceItem.BuiltInIconPath(current.ShortcutIconKey) is { } customBuiltIn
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
                if (current.ShortcutIconFallback == ShortcutIconFallback.LetterTile)
                {
                    var initial = string.IsNullOrEmpty(instance.Name) ? "?" : instance.Name[..1].ToUpperInvariant();
                    var colorName = IconColors.Effective(instance.Manifest.IconColor, current.IconColor);
                    var tileBg = ShortcutIconBuilder.ResolveColor(colorName);
                    if (await ShortcutIconBuilder.BuildLetterTileAsync(initial, tileBg, itemStyle) is { } tileIco)
                        return tileIco;
                }
                return await ResolveLauncherIconAsync(launcherStyle);
        }
    }

    private static async Task<string> ResolveLauncherIconAsync(Core.ShortcutIconStyle style)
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

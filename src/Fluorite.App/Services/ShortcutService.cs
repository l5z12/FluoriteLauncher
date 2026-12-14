using Fluorite.Core.Instances;
using Fluorite.Core.Launch;
using Fluorite.Core.Settings;
using Fluorite.Platform.Windows.Shell;
using Microsoft.Windows.Storage.Pickers;

namespace Fluorite.App.Services;

/// <summary>Result of creating a shortcut: where it was written and which mode placed it there.</summary>
public readonly record struct ShortcutResult(string Path, ShortcutLocation Location);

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
        ShortcutLocation? locationOverride = null)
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
            var saved = ShellIntegration.CreateUrlShortcutAt(picked, uri, StableIconPath());
            return new ShortcutResult(saved, ShortcutLocation.AskEachTime);
        }

        EnsureProtocolRegistered();
        var path = ShellIntegration.CreateUrlShortcut(folder, name, uri, StableIconPath());
        return new ShortcutResult(path, location);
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
    private static string StableIconPath()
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

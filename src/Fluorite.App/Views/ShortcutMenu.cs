using Fluorite.App.Services;
using Fluorite.Core.Settings;
using Microsoft.UI.Xaml.Controls;

namespace Fluorite.App.Views;

/// <summary>
/// "Create shortcut" sub-items: Desktop, Start menu, the configured custom folder (when set), "Choose location…", and
/// "Advanced…" (opens the full shortcut dialog), plus a link to Settings › Shortcut location. Filled each time the
/// menu opens so it reflects current settings.
/// </summary>
internal static class ShortcutMenu
{
    public static void Fill(
        IList<MenuFlyoutItemBase> items,
        Func<ShortcutLocation, Task> create,
        Func<Task> createAdvanced)
    {
        var current = App.Get<SettingsService>().Current;
        var customFolder = ShortcutPaths.NormalizeFolder(current.ShortcutFolder);

        items.Clear();
        Add(items, Loc.Get("Settings_ShortcutLocationDesktop/Content"), "\uE7F4", ShortcutLocation.Desktop, create);
        Add(items, Loc.Get("Settings_ShortcutLocationStartMenu/Content"), "\uE8A9", ShortcutLocation.StartMenu, create);
        if (customFolder is not null)
        {
            var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(customFolder));
            var label = string.IsNullOrEmpty(folderName)
                ? Loc.Get("Settings_ShortcutLocationCustom/Content")
                : Loc.Format("Shortcut_MenuCustomFolder", folderName);
            var customItem = Add(items, label, "\uE8B7", ShortcutLocation.CustomFolder, create);
            ToolTipService.SetToolTip(customItem, customFolder);
        }
        Add(items, Loc.Get("Shortcut_MenuChooseLocation"), "\uE792", ShortcutLocation.AskEachTime, create);

        var advanced = new MenuFlyoutItem
        {
            Text = Loc.Get("Shortcut_MenuAdvanced"),
            Icon = new FontIcon { Glyph = "\uE9E9" },
        };
        advanced.Click += async (_, _) => await createAdvanced();
        items.Add(advanced);

        items.Add(new MenuFlyoutSeparator());
        var settingsItem = new MenuFlyoutItem
        {
            Text = Loc.Get("Shortcut_MenuSettings"),
            Icon = new FontIcon { Glyph = "\uE713" },
        };
        settingsItem.Click += (_, _) => App.Window?.NavigateTo("Settings", "Setting:Settings_ShortcutLocation");
        items.Add(settingsItem);
    }

    private static MenuFlyoutItem Add(
        IList<MenuFlyoutItemBase> items,
        string text,
        string glyph,
        ShortcutLocation location,
        Func<ShortcutLocation, Task> create)
    {
        var item = new MenuFlyoutItem
        {
            Text = text,
            Icon = new FontIcon { Glyph = glyph },
        };
        item.Click += async (_, _) => await create(location);
        items.Add(item);
        return item;
    }
}

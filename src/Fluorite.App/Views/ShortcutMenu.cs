using Fluorite.App.Services;
using Fluorite.App.ViewModels;
using Fluorite.Core.Instances;
using Fluorite.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace Fluorite.App.Views;

/// <summary>
/// Shared UI helpers for shortcuts: the "Create shortcut" submenu items, row-menu lookup, folder/icon pickers, and
/// built-in icon gallery population used by both Settings and the Advanced shortcut dialog.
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
        var startMenuItem = new MenuFlyoutItem
        {
            Text = Loc.Get("Shortcut_MenuStartMenuManager"),
            Icon = new FontIcon { Glyph = "\uE8A9" },
        };
        startMenuItem.Click += (_, _) => App.Window?.NavigateTo("Settings", "Setting:Settings_StartMenuShortcuts");
        items.Add(startMenuItem);

        var settingsItem = new MenuFlyoutItem
        {
            Text = Loc.Get("Shortcut_MenuSettings"),
            Icon = new FontIcon { Glyph = "\uE713" },
        };
        settingsItem.Click += (_, _) => App.Window?.NavigateTo("Settings", "Setting:Settings_ShortcutLocation");
        items.Add(settingsItem);
    }

    /// <summary>Finds the <c>Shortcut</c> submenu inside a row's <see cref="MenuFlyout"/> and fills it for its bound item.</summary>
    public static void FillRowMenu<TItem>(
        object sender,
        Func<TItem, ShortcutLocation?, Task> create,
        Func<TItem, Task> createAdvanced) where TItem : class
    {
        if (sender is not MenuFlyout menu)
            return;
        if (menu.Items.FirstOrDefault(i => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(i) == "Shortcut") is MenuFlyoutSubItem shortcut
            && Bind.ItemOf<TItem>(shortcut) is { } item)
        {
            Fill(shortcut.Items, location => create(item, location), () => createAdvanced(item));
        }
    }

    /// <summary>Opens a folder picker for choosing a custom shortcut folder.</summary>
    public static async Task<string?> PickFolderAsync()
    {
        if ((Dialogs.Owner ?? App.Window) is not { } window)
            return null;
        var picker = new FolderPicker(window.AppWindow.Id) { SuggestedStartLocation = PickerLocationId.Desktop };
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    /// <summary>Opens an image/ICO/SVG file picker for choosing a custom shortcut icon.</summary>
    public static async Task<string?> PickIconFileAsync()
    {
        if ((Dialogs.Owner ?? App.Window) is not { } window)
            return null;
        var picker = new FileOpenPicker(window.AppWindow.Id) { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        foreach (var ext in InstanceIcons.Extensions)
            picker.FileTypeFilter.Add(ext);
        return (await picker.PickSingleFileAsync())?.Path;
    }

    /// <summary>Populates a <see cref="GridView"/> once with all built-in instance icons.</summary>
    public static void PopulateBuiltInIcons(GridView grid)
    {
        if (grid.Items.Count > 0)
            return;
        foreach (var key in InstanceItem.BuiltInIcons)
        {
            var label = key.Replace('_', ' ');
            var cell = new GridViewItem
            {
                Tag = key,
                Content = new Image { Width = 40, Height = 40, Source = InstanceItem.LoadIcon(InstanceItem.BuiltInIcon(key)!) },
            };
            ToolTipService.SetToolTip(cell, label);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell, label);
            grid.Items.Add(cell);
        }
    }

    /// <summary>Extracts the built-in icon key from a <see cref="GridView.ItemClick"/> event populated by <see cref="PopulateBuiltInIcons"/>.</summary>
    public static string? ClickedBuiltInIconKey(ItemClickEventArgs e) =>
        (e.ClickedItem as GridViewItem)?.Tag as string
        ?? ((e.ClickedItem as FrameworkElement)?.Parent as GridViewItem)?.Tag as string;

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

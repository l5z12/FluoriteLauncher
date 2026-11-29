using Fluorite.App.Services;
using Fluorite.App.ViewModels;
using Fluorite.Core.Instances;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Fluorite.App.Views;

/// <summary>
/// "Change icon": an image of the user's (picked, or dropped on the dialog), one of the built-in icons, or none, which
/// shows the letter tile, in the colour picked here. Double-clicking a built-in icon saves it straight away.
/// </summary>
public static class IconPicker
{
    /// <summary>Where the custom colour starts when none was picked before: Fluorite's green.</summary>
    private const string FirstCustomColor = "#1F7F62";

    /// <summary>Shows the picker and applies what's chosen. True when the icon changed.</summary>
    public static async Task<bool> ChangeAsync(InstanceItem item)
    {
        var registry = App.Get<InstanceRegistry>();
        var instance = item.Instance;
        var (currentIcon, currentKey, currentColor) = (instance.Manifest.Icon, instance.Manifest.IconKey, IconColors.Normalize(instance.Manifest.IconColor));
        string? image = null, key = null, color = currentColor;
        bool chosen = false, broken = false, quiet = false;

        // The preview: the icon as chosen so far, or the letter tile the lists show without one.
        var letter = new LetterTile { Text = item.Initial, Color = currentColor, FontSize = 28 };
        var picture = new Image { Stretch = Stretch.Uniform };
        var previewGrid = new Grid();
        previewGrid.Children.Add(letter);
        previewGrid.Children.Add(picture);
        var preview = new Border { Width = 64, Height = 64, CornerRadius = new CornerRadius(8), Child = previewGrid };

        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"] };
        var browse = new Button { Content = Loc.Get("IconDialog_Browse") };
        var none = new Button { Content = Loc.Get("IconDialog_None") };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(browse);
        buttons.Children.Add(none);
        var side = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        side.Children.Add(buttons);
        side.Children.Add(Dialogs.Text(Loc.Get("IconDialog_Hint"), secondary: true));
        var top = new Grid { ColumnSpacing = 16 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.Children.Add(preview);
        Grid.SetColumn(side, 1);
        top.Children.Add(side);

        var grid = new GridView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 264 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grid, Loc.Get("IconDialog_BuiltIn"));
        foreach (var k in InstanceItem.BuiltInIcons)
        {
            var name = k.Replace('_', ' ');
            var cell = new GridViewItem
            {
                Tag = k,
                Content = new Image { Width = 40, Height = 40, Source = InstanceItem.LoadIcon(InstanceItem.BuiltInIcon(k)!) },
            };
            ToolTipService.SetToolTip(cell, name);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell, name);
            grid.Items.Add(cell);
        }

        // The letter tile's colours, each swatch the tile as it would look. The custom one opens a colour picker, and
        // starts from the colour last used (this instance's, else Settings').
        var custom = IconColors.TryParse(currentColor) is not null ? currentColor!
            : IconColors.TryParse(LetterTile.DefaultColor) is not null ? LetterTile.DefaultColor!
            : FirstCustomColor;
        var swatchStyle = (Style)Application.Current.Resources["IconColorSwatchStyle"];
        var colors = new GridView { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(colors, Loc.Get("IconDialog_Color"));
        static void Name(GridViewItem cell, string? value)
        {
            var name = LetterTile.Describe(value);
            ToolTipService.SetToolTip(cell, name);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell, name);
        }
        GridViewItem Swatch(string? value, LetterTile tile)
        {
            var cell = new GridViewItem { Tag = value, Content = new Border { Width = 32, Height = 32, Style = swatchStyle, Child = tile } };
            Name(cell, value);
            colors.Items.Add(cell);
            return cell;
        }
        foreach (var value in new[] { null, IconColors.Brand, IconColors.Accent, IconColors.Transparent })
            Swatch(value, new LetterTile { Text = item.Initial, Color = value, FontSize = 14 });
        var customTile = new LetterTile
        {
            Text = "", // A palette.
            Color = custom, FontSize = 14, FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
        };
        var customCell = Swatch(custom, customTile);
        var colorName = Dialogs.Text(LetterTile.Describe(currentColor), secondary: true);
        colorName.VerticalAlignment = VerticalAlignment.Center;
        colorName.Margin = new Thickness(0, 0, 0, 4); // Level with the swatches, above their cells' bottom margin.
        var colorRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        colorRow.Children.Add(colors);
        colorRow.Children.Add(colorName);

        var colorPicker = new ColorPicker
        {
            IsAlphaEnabled = false, IsMoreButtonVisible = false, IsColorChannelTextInputVisible = false, IsHexInputVisible = true,
            Color = ToColor(custom),
        };
        var colorFlyout = new Flyout { Content = colorPicker };

        var panel = new StackPanel { Spacing = 12, Width = 480, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), AllowDrop = true };
        panel.Children.Add(top);
        panel.Children.Add(error);
        panel.Children.Add(Dialogs.Header(Loc.Get("IconDialog_Color")));
        panel.Children.Add(colorRow);
        panel.Children.Add(Dialogs.Header(Loc.Get("IconDialog_BuiltIn")));
        panel.Children.Add(grid);
        // Another launcher's instance: say whether that launcher sees the change.
        if (instance.IsExternal)
        {
            var note = registry.WritesBack(instance) ? "IconDialog_AlsoSaved"
                : instance.Layout == LayoutKind.MultiMC ? "IconDialog_FluoriteOnlyCanWrite" // Only Prism/MultiMC folders can be made writable.
                : "IconDialog_FluoriteOnly";
            panel.Children.Add(Dialogs.Text(Loc.Format(note, item.SourceLabel), secondary: true));
        }

        var dialog = Dialogs.Create(Loc.Get("IconDialog_Title"), panel, Loc.Get("IconDialog_Save"));

        void Show(ImageSource? source, string? message = null)
        {
            broken = message is not null;
            picture.Source = source;
            letter.Visibility = source is null ? Visibility.Visible : Visibility.Collapsed;
            error.Text = message ?? "";
            error.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
            dialog.IsPrimaryButtonEnabled = chosen && !broken
                && (image is not null || key != currentKey || (key is null && currentIcon is not null) || color != currentColor);
        }

        void Choose(string? newImage, string? newKey)
        {
            (image, key, chosen) = (newImage, newKey, true);
            quiet = true;
            if (newKey is null)
                grid.SelectedItem = null;
            quiet = false;
            Show(newImage is not null ? InstanceItem.LoadIcon(new Uri(newImage))
                : newKey is not null ? InstanceItem.LoadIcon(InstanceItem.BuiltInIcon(newKey)!)
                : null);
        }

        // A colour is the letter tile's, so picking one picks the tile (in place of an icon) to show it on.
        void ChooseColor(string? newColor)
        {
            color = newColor;
            letter.Color = newColor;
            colorName.Text = LetterTile.Describe(newColor);
            Choose(null, null);
        }

        // A file that can't be used is only mentioned: what was chosen before stays chosen.
        void Warn(string message)
        {
            error.Text = message;
            error.Visibility = Visibility.Visible;
        }

        void ChooseFile(string path)
        {
            long size;
            try
            {
                size = new FileInfo(path).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Warn(ex.Message);
                return;
            }
            if (!InstanceIcons.IsImage(path))
                Warn(Loc.Get("IconDialog_NotImage"));
            else if (size > InstanceIcons.MaxBytes)
                Warn(Loc.Get("IconDialog_TooLarge"));
            else
                Choose(path, null);
        }

        picture.ImageFailed += (_, _) =>
        {
            if (image is not null)
                Show(null, Loc.Get("IconDialog_Unreadable"));
        };
        grid.SelectionChanged += (_, _) =>
        {
            if (!quiet && grid.SelectedItem is GridViewItem { Tag: string k })
                Choose(null, k);
        };
        colors.SelectionChanged += (_, _) =>
        {
            if (!quiet && colors.SelectedItem is GridViewItem cell)
                ChooseColor(cell == customCell ? custom : (string?)cell.Tag);
        };
        // Clicking the custom swatch, chosen or not, opens the picker; the tile follows it as it moves.
        colors.ItemClick += (_, e) =>
        {
            if (ReferenceEquals(e.ClickedItem, customCell) || ReferenceEquals(e.ClickedItem, customCell.Content))
                colorFlyout.ShowAt(customCell);
        };
        colorPicker.ColorChanged += (_, e) =>
        {
            custom = IconColors.ToHex((e.NewColor.R, e.NewColor.G, e.NewColor.B));
            customTile.Color = custom;
            customCell.Tag = custom;
            Name(customCell, custom);
            if (ReferenceEquals(colors.SelectedItem, customCell))
                ChooseColor(custom);
        };
        none.Click += (_, _) => Choose(null, null);
        browse.Click += async (_, _) =>
        {
            if (App.Window is not { } window)
                return;
            var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(window.AppWindow.Id)
            {
                SuggestedStartLocation = Microsoft.Windows.Storage.Pickers.PickerLocationId.PicturesLibrary,
            };
            foreach (var ext in InstanceIcons.Extensions)
                picker.FileTypeFilter.Add(ext);
            if ((await picker.PickSingleFileAsync())?.Path is { } path)
                ChooseFile(path);
        };
        panel.DragOver += (_, e) =>
        {
            if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
                e.DragUIOverride.Caption = Loc.Get("IconDialog_DropCaption");
            }
        };
        panel.Drop += async (_, e) =>
        {
            if (!e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
                return;
            var items = await e.DataView.GetStorageItemsAsync();
            if (items.OfType<Windows.Storage.StorageFile>().FirstOrDefault() is { } file)
                ChooseFile(file.Path);
        };
        var commit = false;
        grid.DoubleTapped += (_, _) =>
        {
            if (dialog.IsPrimaryButtonEnabled)
            {
                commit = true;
                dialog.Hide();
            }
        };

        // Opens on the icon it has now, its built-in one selected.
        quiet = true;
        grid.SelectedItem = grid.Items.OfType<GridViewItem>().FirstOrDefault(c => currentIcon is null && (string)c.Tag == currentKey);
        colors.SelectedItem = IconColors.TryParse(currentColor) is not null ? customCell
            : colors.Items.OfType<GridViewItem>().First(c => (string?)c.Tag == currentColor);
        quiet = false;
        Show(item.Icon);
        dialog.Opened += (_, _) =>
        {
            if (grid.SelectedItem is { } selected)
                grid.ScrollIntoView(selected);
        };

        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary && !commit)
            return false;
        try
        {
            await registry.SetIconAsync(instance, image, key, color);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("IconDialog_Failed"), ex.Message);
            return false;
        }
        item.RefreshIcon();
        return true;
    }

    public static Windows.UI.Color ToColor(string hex) =>
        IconColors.TryParse(hex) is { } c ? Windows.UI.Color.FromArgb(255, c.R, c.G, c.B) : Microsoft.UI.Colors.Transparent;
}

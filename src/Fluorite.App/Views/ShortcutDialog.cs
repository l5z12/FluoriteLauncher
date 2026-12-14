using Fluorite.App.Services;
using Fluorite.App.ViewModels;
using Fluorite.Core.Instances;
using Fluorite.Core.Settings;
using Fluorite.Platform.Windows.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;

namespace Fluorite.App.Views;

/// <summary>Result of the Advanced shortcut dialog: the chosen options and whether to save them as defaults.</summary>
public sealed record ShortcutDialogResult(ShortcutCreationOptions Options, bool SaveAsDefaults);

/// <summary>
/// "Advanced…" shortcut dialog: configures shortcut name, destination folder, icon source/fallback/custom image or
/// built-in icon, shape, background, padding, and Fluorite corner badge with a live preview of the actual target item.
/// </summary>
public static class ShortcutDialog
{
    private const string DefaultCustomBg = "#1F7F62";

    public static async Task<ShortcutDialogResult?> ShowAsync(
        ShortcutService shortcuts,
        GameInstance instance,
        ShortcutCreationOptions initial,
        ShortcutIconSource? itemIcon = null)
    {
        var customFolder = initial.CustomFolder;
        var customIconPath = initial.CustomIconPath;
        var customIconKey = initial.CustomIconKey;
        var initialBg = IconColors.Normalize(initial.IconBackground);
        var customBgHex = IconColors.TryParse(initialBg) is not null ? initialBg! : DefaultCustomBg;
        var hasResolvedItemIcon =
            (itemIcon is { FilePath: { } fp } && File.Exists(fp))
            || (itemIcon is { Bytes.Length: > 0 })
            || (instance.Manifest.Icon is { } instIcon && File.Exists(instIcon))
            || (InstanceItem.BuiltInIconPath(instance.Manifest.IconKey) is { } builtInPath && File.Exists(builtInPath));
        var hasOpaqueLetterTile = ShortcutIconBuilder.ResolveColor(
            IconColors.Effective(instance.Manifest.IconColor, App.Get<SettingsService>().Current.IconColor)) is not null;

        // ── Header: live preview + shortcut name ─────────────────────────
        var previewImage = new Image { Width = 56, Height = 56, Stretch = Stretch.Uniform };
        var previewBox = new Border
        {
            Width = 68,
            Height = 68,
            CornerRadius = new CornerRadius(10),
            Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
            VerticalAlignment = VerticalAlignment.Center,
            Child = previewImage,
        };

        var nameBox = new TextBox
        {
            Header = Loc.Get("ShortcutDialog_Name"),
            Text = initial.Label,
            MaxLength = 120,
        };
        var fileNameHint = new TextBlock
        {
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var nameColumn = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { nameBox, fileNameHint } };

        var topGrid = new Grid { ColumnSpacing = 16 };
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.Children.Add(previewBox);
        Grid.SetColumn(nameColumn, 1);
        topGrid.Children.Add(nameColumn);

        // ── Location ─────────────────────────────────────────────────────
        var locationCombo = new ComboBox
        {
            Header = Loc.Get("ShortcutDialog_Location"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        locationCombo.Items.Add(Loc.Get("Settings_ShortcutLocationDesktop/Content"));
        locationCombo.Items.Add(Loc.Get("Settings_ShortcutLocationStartMenu/Content"));
        locationCombo.Items.Add(Loc.Get("Settings_ShortcutLocationCustom/Content"));
        locationCombo.SelectedIndex = initial.Location == ShortcutLocation.AskEachTime
            ? (int)ShortcutLocation.CustomFolder
            : Math.Clamp((int)initial.Location, 0, 2);

        var folderText = new TextBlock
        {
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var pickFolderButton = new Button { Content = Loc.Get("Settings_ChangeFolder/Content"), VerticalAlignment = VerticalAlignment.Center };
        var folderRow = new Grid { ColumnSpacing = 8 };
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        folderRow.Children.Add(folderText);
        Grid.SetColumn(pickFolderButton, 1);
        folderRow.Children.Add(pickFolderButton);

        // ── Icon source, fallback & custom picker ────────────────────────
        var iconKindCombo = new ComboBox
        {
            Header = Loc.Get("Settings_ShortcutIcon/Header"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        iconKindCombo.Items.Add(Loc.Get("Settings_ShortcutIconItem/Content"));
        iconKindCombo.Items.Add(Loc.Get("Settings_ShortcutIconLauncher/Content"));
        iconKindCombo.Items.Add(Loc.Get("Settings_ShortcutIconCustom/Content"));
        iconKindCombo.SelectedIndex = Math.Clamp((int)initial.IconKind, 0, 2);

        var fallbackCombo = new ComboBox
        {
            Header = Loc.Get("Settings_ShortcutIconFallback/Header"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        fallbackCombo.Items.Add(Loc.Get("Settings_ShortcutIconFallbackTile/Content"));
        fallbackCombo.Items.Add(Loc.Get("Settings_ShortcutIconFallbackLauncher/Content"));
        fallbackCombo.SelectedIndex = Math.Clamp((int)initial.IconFallback, 0, 1);

        var customIconLabel = new TextBlock
        {
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var clearIconButton = new Button { Content = Loc.Get("Settings_ClearShortcutIcon/Content") };
        var builtInGrid = new GridView { Width = 360, MaxHeight = 264, SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true };
        var builtInFlyout = new Flyout { Content = builtInGrid };
        var builtInButton = new Button { Content = Loc.Get("Settings_ShortcutIconBuiltIn/Content"), Flyout = builtInFlyout };
        var browseIconButton = new Button { Content = Loc.Get("Settings_ShortcutIconBrowse/Content") };
        var customIconButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { clearIconButton, builtInButton, browseIconButton },
        };
        var customIconRow = new Grid { ColumnSpacing = 8 };
        customIconRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        customIconRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        customIconRow.Children.Add(customIconLabel);
        Grid.SetColumn(customIconButtons, 1);
        customIconRow.Children.Add(customIconButtons);

        // ── Style: shape, background, padding, badge ─────────────────────
        var shapeCombo = new ComboBox
        {
            Header = Loc.Get("Settings_ShortcutIconShape/Header"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        shapeCombo.Items.Add(Loc.Get("Settings_ShortcutIconShapeOriginal/Content"));
        shapeCombo.Items.Add(Loc.Get("Settings_ShortcutIconShapeRounded/Content"));
        shapeCombo.Items.Add(Loc.Get("Settings_ShortcutIconShapeCircle/Content"));
        shapeCombo.SelectedIndex = Math.Clamp((int)initial.IconShape, 0, 2);

        var swatchStyle = (Style)Application.Current.Resources["IconColorSwatchStyle"];
        var customBgSwatchTile = new LetterTile { Color = customBgHex };
        var customBgComboTile = new LetterTile { Color = customBgHex };

        ComboBoxItem SwatchItem(string color, string labelKey, LetterTile? existingTile = null)
        {
            var tile = existingTile ?? new LetterTile { Color = color };
            var border = new Border { Width = 16, Height = 16, Style = swatchStyle, Child = tile };
            var stack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { border, new TextBlock { Text = Loc.Get(labelKey) } } };
            return new ComboBoxItem { Content = stack };
        }

        var bgCombo = new ComboBox
        {
            Header = Loc.Get("Settings_ShortcutIconBackground/Header"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        bgCombo.Items.Add(SwatchItem(IconColors.Transparent, "Settings_IconColorTransparent/Text"));
        bgCombo.Items.Add(SwatchItem(IconColors.Brand, "Settings_IconColorBrand/Text"));
        bgCombo.Items.Add(SwatchItem(IconColors.Accent, "Settings_IconColorAccent/Text"));
        bgCombo.Items.Add(SwatchItem(customBgHex, "Settings_IconColorCustom/Text", customBgComboTile));
        bgCombo.SelectedIndex = initialBg switch
        {
            null or IconColors.Transparent => 0,
            IconColors.Brand => 1,
            IconColors.Accent => 2,
            _ => 3,
        };

        var bgColorPicker = new ColorPicker
        {
            IsAlphaEnabled = false,
            IsMoreButtonVisible = false,
            IsColorChannelTextInputVisible = false,
            IsHexInputVisible = true,
            Color = IconPicker.ToColor(customBgHex),
        };
        var bgColorFlyout = new Flyout { Content = bgColorPicker };
        var bgColorButton = new Button
        {
            Padding = new Thickness(6),
            VerticalAlignment = VerticalAlignment.Bottom,
            Content = new Border { Width = 28, Height = 20, Style = swatchStyle, Child = customBgSwatchTile },
            Flyout = bgColorFlyout,
        };
        ToolTipService.SetToolTip(bgColorButton, Loc.Get("Settings_IconColorPick/[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip"));

        var bgRow = new Grid { ColumnSpacing = 8 };
        bgRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bgRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bgRow.Children.Add(bgCombo);
        Grid.SetColumn(bgColorButton, 1);
        bgRow.Children.Add(bgColorButton);

        var styleRow = new Grid { ColumnSpacing = 12 };
        styleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        styleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        styleRow.Children.Add(shapeCombo);
        Grid.SetColumn(bgRow, 1);
        styleRow.Children.Add(bgRow);

        var paddingLabel = new TextBlock { Text = Loc.Get("Settings_ShortcutIconPadding/Header") };
        var paddingSlider = new Slider
        {
            Minimum = 0,
            Maximum = LauncherSettings.MaxShortcutIconPadding,
            StepFrequency = 1,
            Value = initial.IconPadding,
            Margin = new Thickness(4, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(paddingSlider, Loc.Get("Settings_ShortcutIconPadding/Header"));
        var paddingBox = new NumberBox
        {
            Width = 76,
            Minimum = 0,
            Maximum = LauncherSettings.MaxShortcutIconPadding,
            Value = initial.IconPadding,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(paddingBox, Loc.Get("Settings_ShortcutIconPaddingBox/[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name"));
        var paddingUnit = new TextBlock
        {
            Text = "%",
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
        var paddingControls = new Grid { ColumnSpacing = 10 };
        paddingControls.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        paddingControls.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        paddingControls.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        paddingControls.Children.Add(paddingSlider);
        Grid.SetColumn(paddingBox, 1);
        paddingControls.Children.Add(paddingBox);
        Grid.SetColumn(paddingUnit, 2);
        paddingControls.Children.Add(paddingUnit);
        var paddingRow = new StackPanel { Spacing = 4, Children = { paddingLabel, paddingControls } };

        var badgeToggle = new ToggleSwitch
        {
            Header = Loc.Get("Settings_ShortcutIconBadge/Header"),
            IsOn = initial.IconBadge,
        };

        var saveDefaults = new CheckBox
        {
            Content = Loc.Get("ShortcutDialog_SaveDefaults"),
            Margin = new Thickness(0, 4, 0, 0),
        };

        var panel = new StackPanel
        {
            Spacing = 12,
            Width = 480,
            Children =
            {
                topGrid,
                locationCombo,
                folderRow,
                iconKindCombo,
                fallbackCombo,
                customIconRow,
                styleRow,
                paddingRow,
                badgeToggle,
                saveDefaults,
            },
        };

        var dialog = Dialogs.Create(Loc.Get("ShortcutDialog_Title"), Dialogs.Scroll(panel, 520), Loc.Get("ShortcutDialog_Create"));

        // ── Live state & preview synchronization ─────────────────────────
        var previewGeneration = 0;
        var closed = false;

        ShortcutCreationOptions BuildOptions()
        {
            var loc = (ShortcutLocation)Math.Clamp(locationCombo.SelectedIndex, 0, 2);
            var kind = (ShortcutIconKind)Math.Clamp(iconKindCombo.SelectedIndex, 0, 2);
            var fallback = (ShortcutIconFallback)Math.Clamp(fallbackCombo.SelectedIndex, 0, 1);
            var shape = (ShortcutIconShape)Math.Clamp(shapeCombo.SelectedIndex, 0, 2);
            var bg = bgCombo.SelectedIndex switch
            {
                1 => IconColors.Brand,
                2 => IconColors.Accent,
                3 => customBgHex,
                _ => null,
            };
            return new ShortcutCreationOptions
            {
                Label = nameBox.Text.Trim(),
                Location = loc,
                CustomFolder = customFolder,
                IconKind = kind,
                CustomIconPath = customIconPath,
                CustomIconKey = customIconKey,
                IconFallback = fallback,
                IconShape = shape,
                IconBackground = bg,
                IconPadding = Math.Clamp((int)Math.Round(paddingSlider.Value), 0, LauncherSettings.MaxShortcutIconPadding),
                IconBadge = badgeToggle.IsOn,
            };
        }

        async Task RefreshPreviewAsync()
        {
            var generation = ++previewGeneration;
            var opts = BuildOptions();
            var next = await shortcuts.RenderPreviewAsync(instance, opts, itemIcon, size: 112);
            if (closed || generation != previewGeneration)
            {
                ImageLoader.Release(next);
                return;
            }
            var old = previewImage.Source;
            previewImage.Source = next;
            ImageLoader.Release(old);
        }

        void UpdateUi(bool refreshPreview)
        {
            var trimmedName = nameBox.Text.Trim();
            dialog.IsPrimaryButtonEnabled = trimmedName.Length > 0;
            fileNameHint.Text = trimmedName.Length > 0 ? ShellIntegration.SafeShortcutFileName(trimmedName) + ".url" : "";

            var loc = (ShortcutLocation)Math.Clamp(locationCombo.SelectedIndex, 0, 2);
            var resolvedFolder = ShortcutService.ResolveFolder(loc, customFolder);
            folderText.Text = loc == ShortcutLocation.CustomFolder && string.IsNullOrEmpty(customFolder)
                ? Loc.Get("Settings_ShortcutFolderNotSet")
                : resolvedFolder ?? "";
            pickFolderButton.Visibility = loc == ShortcutLocation.CustomFolder ? Visibility.Visible : Visibility.Collapsed;

            var kind = (ShortcutIconKind)Math.Clamp(iconKindCombo.SelectedIndex, 0, 2);
            var fallback = (ShortcutIconFallback)Math.Clamp(fallbackCombo.SelectedIndex, 0, 1);
            var savingDefaults = saveDefaults.IsChecked == true;
            var hasCustomIcon = !string.IsNullOrEmpty(customIconPath) || !string.IsNullOrEmpty(customIconKey);
            var usesLetterTile = kind == ShortcutIconKind.ItemIcon && !hasResolvedItemIcon && fallback == ShortcutIconFallback.LetterTile;
            var usesLauncherIcon = kind == ShortcutIconKind.LauncherIcon
                || (kind == ShortcutIconKind.ItemIcon && !hasResolvedItemIcon && fallback == ShortcutIconFallback.LauncherIcon)
                || (kind == ShortcutIconKind.CustomIcon && !hasCustomIcon);

            fallbackCombo.Visibility = kind == ShortcutIconKind.ItemIcon && (!hasResolvedItemIcon || savingDefaults)
                ? Visibility.Visible
                : Visibility.Collapsed;
            customIconRow.Visibility = kind == ShortcutIconKind.CustomIcon ? Visibility.Visible : Visibility.Collapsed;
            customIconLabel.Text = !string.IsNullOrEmpty(customIconPath) ? customIconPath
                : !string.IsNullOrEmpty(customIconKey) ? Loc.Format("Settings_ShortcutIconBuiltInNamed", customIconKey.Replace('_', ' '))
                : Loc.Get("Settings_ShortcutIconNotSet");
            clearIconButton.Visibility = hasCustomIcon ? Visibility.Visible : Visibility.Collapsed;

            var bgApplicable = !(usesLetterTile && hasOpaqueLetterTile) || savingDefaults;
            bgCombo.IsEnabled = bgApplicable;
            bgColorButton.IsEnabled = bgApplicable;
            bgColorButton.Visibility = bgCombo.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
            badgeToggle.IsEnabled = !usesLauncherIcon || savingDefaults;

            if (refreshPreview)
                _ = RefreshPreviewAsync();
        }

        nameBox.TextChanged += (_, _) => UpdateUi(refreshPreview: false);
        locationCombo.SelectionChanged += (_, _) => UpdateUi(refreshPreview: false);
        iconKindCombo.SelectionChanged += (_, _) => UpdateUi(refreshPreview: true);
        fallbackCombo.SelectionChanged += (_, _) => UpdateUi(refreshPreview: true);
        shapeCombo.SelectionChanged += (_, _) => UpdateUi(refreshPreview: true);
        bgCombo.SelectionChanged += (_, _) => UpdateUi(refreshPreview: true);
        var syncingPadding = false;
        paddingSlider.ValueChanged += (_, _) =>
        {
            if (syncingPadding)
                return;
            syncingPadding = true;
            paddingBox.Value = Math.Clamp((int)Math.Round(paddingSlider.Value), 0, LauncherSettings.MaxShortcutIconPadding);
            syncingPadding = false;
            UpdateUi(refreshPreview: true);
        };
        paddingBox.ValueChanged += (_, _) =>
        {
            if (syncingPadding)
                return;
            syncingPadding = true;
            var pad = double.IsNaN(paddingBox.Value)
                ? 0
                : Math.Clamp((int)Math.Round(paddingBox.Value, MidpointRounding.AwayFromZero), 0, LauncherSettings.MaxShortcutIconPadding);
            paddingBox.Value = pad;
            paddingSlider.Value = pad;
            syncingPadding = false;
            UpdateUi(refreshPreview: true);
        };
        badgeToggle.Toggled += (_, _) => UpdateUi(refreshPreview: true);
        saveDefaults.Checked += (_, _) => UpdateUi(refreshPreview: false);
        saveDefaults.Unchecked += (_, _) => UpdateUi(refreshPreview: false);

        pickFolderButton.Click += async (_, _) =>
        {
            if ((Dialogs.Owner ?? App.Window) is not { } window)
                return;
            var picker = new FolderPicker(window.AppWindow.Id) { SuggestedStartLocation = PickerLocationId.Desktop };
            if ((await picker.PickSingleFolderAsync())?.Path is { } path)
            {
                customFolder = ShortcutPaths.NormalizeFolder(path);
                UpdateUi(refreshPreview: false);
            }
        };

        builtInFlyout.Opening += (_, _) =>
        {
            if (builtInGrid.Items.Count > 0)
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
                builtInGrid.Items.Add(cell);
            }
        };
        builtInGrid.ItemClick += (_, e) =>
        {
            var key = (e.ClickedItem as GridViewItem)?.Tag as string
                ?? ((e.ClickedItem as FrameworkElement)?.Parent as GridViewItem)?.Tag as string;
            if (key is null)
                return;
            customIconPath = null;
            customIconKey = key;
            builtInFlyout.Hide();
            UpdateUi(refreshPreview: true);
        };

        browseIconButton.Click += async (_, _) =>
        {
            if ((Dialogs.Owner ?? App.Window) is not { } window)
                return;
            var picker = new FileOpenPicker(window.AppWindow.Id) { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            foreach (var ext in InstanceIcons.Extensions)
                picker.FileTypeFilter.Add(ext);
            if ((await picker.PickSingleFileAsync())?.Path is { } path)
            {
                customIconPath = ShortcutPaths.NormalizeIconPath(path);
                customIconKey = null;
                UpdateUi(refreshPreview: true);
            }
        };

        clearIconButton.Click += (_, _) =>
        {
            customIconPath = null;
            customIconKey = null;
            UpdateUi(refreshPreview: true);
        };

        var bgPickerOpening = false;
        bgColorFlyout.Opening += (_, _) =>
        {
            bgPickerOpening = true;
            bgColorPicker.Color = IconPicker.ToColor(customBgHex);
            bgPickerOpening = false;
        };
        bgColorPicker.ColorChanged += (_, args) =>
        {
            if (bgPickerOpening)
                return;
            customBgHex = IconColors.ToHex((args.NewColor.R, args.NewColor.G, args.NewColor.B));
            customBgSwatchTile.Color = customBgHex;
            customBgComboTile.Color = customBgHex;
        };
        bgColorFlyout.Closed += (_, _) => UpdateUi(refreshPreview: true);

        UpdateUi(refreshPreview: true);
        try
        {
            if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary)
                return null;
            return new ShortcutDialogResult(BuildOptions(), saveDefaults.IsChecked == true);
        }
        finally
        {
            closed = true;
            var old = previewImage.Source;
            previewImage.Source = null;
            ImageLoader.Release(old);
        }
    }
}

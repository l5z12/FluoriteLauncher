using Fluorite.App.Services;
using Fluorite.Core.Instances;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Fluorite.App.Views;

/// <summary>
/// What stands in for a missing instance icon: the initial on a tile of <see cref="Color"/> (<see cref="IconColors"/>),
/// or with none, Settings' default, which every tile follows as it changes. Its size and corners are the border it
/// sits in; <see cref="Control.FontSize"/> sizes the letter.
/// </summary>
public sealed partial class LetterTile : UserControl
{
    private readonly Border _tile = new();
    private readonly TextBlock _letter = new()
    {
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>What <see cref="Apply"/> last painted, so a repaint that changes nothing is skipped.</summary>
    private string? _shown;

    public LetterTile()
    {
        IsTabStop = false;
        _tile.Child = _letter;
        Content = _tile;
        Track(this);
        Apply();
        ActualThemeChanged += (_, _) => Apply(); // High contrast turned on or off.
    }

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(LetterTile),
        new PropertyMetadata("", (d, e) => ((LetterTile)d)._letter.Text = e.NewValue as string ?? ""));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(nameof(Color), typeof(string), typeof(LetterTile),
        new PropertyMetadata(null, (d, _) => ((LetterTile)d).Apply()));

    /// <summary>The instance's own colour (<see cref="InstanceManifest.IconColor"/>); null follows Settings.</summary>
    public string? Color
    {
        get => (string?)GetValue(ColorProperty);
        set => SetValue(ColorProperty, value);
    }

    private void Apply()
    {
        var color = IconColors.Effective(Color, DefaultColor);
        // High contrast keeps to its own colours: a custom one shows as the highlight, as Fluorite's green does.
        if (IconColors.TryParse(color) is not null && s_accessibility.HighContrast)
            color = IconColors.Brand;
        if (color == _shown)
            return;
        _shown = color;

        if (IconColors.TryParse(color) is { } rgb)
        {
            _tile.Style = null;
            _letter.Style = null;
            _tile.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, rgb.R, rgb.G, rgb.B));
            _letter.Foreground = new SolidColorBrush(IconColors.WantsDarkText(rgb) ? s_darkText : Microsoft.UI.Colors.White);
            return;
        }
        // The named colours are styles of ThemeResources, so they follow the theme (and the accent) as it changes.
        _tile.ClearValue(Border.BackgroundProperty);
        _letter.ClearValue(TextBlock.ForegroundProperty);
        var name = color switch { IconColors.Accent => "Accent", IconColors.Transparent => "Transparent", _ => "Brand" };
        _tile.Style = (Style)Application.Current.Resources[$"LetterTile{name}Style"];
        _letter.Style = (Style)Application.Current.Resources[$"LetterTile{name}TextStyle"];
    }

    private static readonly Windows.UI.Color s_darkText = Windows.UI.Color.FromArgb(255, 0x1C, 0x1C, 0x1C);
    private static readonly Windows.UI.ViewManagement.AccessibilitySettings s_accessibility = new();

    /// <summary>"Fluorite green", "Custom (#3A7BD5)"; null: "Default (Windows accent color)", naming what it is now.</summary>
    public static string Describe(string? color) => IconColors.Normalize(color) switch
    {
        null => Loc.Format("IconColor_Default", Describe(DefaultColor ?? IconColors.Brand)),
        IconColors.Accent => Loc.Get("IconColor_Accent"),
        IconColors.Transparent => Loc.Get("IconColor_Transparent"),
        IconColors.Brand => Loc.Get("IconColor_Brand"),
        var custom => Loc.Format("IconColor_Custom", custom),
    };

    // ── Settings' default ─────────────────────────────────────────────────
    // Tiles are held weakly: one in a page or list that's gone isn't kept alive for the next change of the default.

    private static readonly Lock s_lock = new();
    private static readonly List<WeakReference<LetterTile>> s_tiles = [];
    private static SettingsService? s_settings;
    private static string? s_default;

    /// <summary>Settings' default (Settings › Icon color), as last saved.</summary>
    public static string? DefaultColor
    {
        get
        {
            lock (s_lock)
                return s_default;
        }
    }

    private static void Track(LetterTile tile)
    {
        lock (s_lock)
        {
            if (s_settings is null)
            {
                s_settings = App.Get<SettingsService>();
                s_default = IconColors.Normalize(s_settings.Current.IconColor);
                s_settings.Saved += (_, _) => OnSettingsSaved();
            }
            if (s_tiles.Count >= 64 && (s_tiles.Count & (s_tiles.Count - 1)) == 0) // Now and then, as it doubles.
                s_tiles.RemoveAll(w => !w.TryGetTarget(out _));
            s_tiles.Add(new WeakReference<LetterTile>(tile));
        }
    }

    private static void OnSettingsSaved()
    {
        List<LetterTile> tiles;
        lock (s_lock)
        {
            var now = IconColors.Normalize(s_settings!.Current.IconColor);
            if (now == s_default)
                return;
            s_default = now;
            s_tiles.RemoveAll(w => !w.TryGetTarget(out _));
            tiles = [.. s_tiles.Select(w => w.TryGetTarget(out var t) ? t : null).OfType<LetterTile>()];
        }
        foreach (var tile in tiles)
        {
            if (tile.DispatcherQueue.HasThreadAccess)
                tile.Apply();
            else
                tile.DispatcherQueue.TryEnqueue(tile.Apply);
        }
    }
}

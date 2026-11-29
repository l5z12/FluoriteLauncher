using System.Globalization;

namespace Fluorite.Core.Instances;

/// <summary>
/// The colours a letter tile (an instance with no icon) can have, as <see cref="InstanceManifest.IconColor"/> and
/// <see cref="Settings.LauncherSettings.IconColor"/> store them: a name, or a custom <c>#RRGGBB</c>.
/// </summary>
public static class IconColors
{
    /// <summary>Fluorite's green: what tiles have unless something else is picked.</summary>
    public const string Brand = "brand";

    /// <summary>The Windows accent colour, following it when it's changed in Windows.</summary>
    public const string Accent = "accent";

    /// <summary>No tile: the initial alone.</summary>
    public const string Transparent = "transparent";

    /// <summary><paramref name="value"/> made a colour Fluorite knows, or null (unset, or nothing it can read).</summary>
    public static string? Normalize(string? value)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v))
            return null;
        if (v.Equals(Brand, StringComparison.OrdinalIgnoreCase))
            return Brand;
        if (v.Equals(Accent, StringComparison.OrdinalIgnoreCase))
            return Accent;
        if (v.Equals(Transparent, StringComparison.OrdinalIgnoreCase))
            return Transparent;
        return TryParse(v) is { } rgb ? ToHex(rgb) : null;
    }

    /// <summary>The colour a tile shows: the instance's own, else the default, else Fluorite's green.</summary>
    public static string Effective(string? own, string? fallback) => Normalize(own) ?? Normalize(fallback) ?? Brand;

    /// <summary>A custom colour's red, green and blue; null for the named ones and anything unreadable.</summary>
    public static (byte R, byte G, byte B)? TryParse(string? value)
    {
        var v = value?.Trim();
        if (v is not { Length: 7 } || v[0] != '#' || !uint.TryParse(v.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var n))
            return null;
        return ((byte)(n >> 16), (byte)(n >> 8), (byte)n);
    }

    public static string ToHex((byte R, byte G, byte B) c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>
    /// Whether the initial reads better in black than in white on <paramref name="c"/>: whichever has the higher
    /// contrast ratio (WCAG), so a light yellow gets dark letters and a navy white ones.
    /// </summary>
    public static bool WantsDarkText((byte R, byte G, byte B) c)
    {
        static double Linear(byte channel)
        {
            var s = channel / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        var luminance = 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        return (luminance + 0.05) / 0.05 > 1.05 / (luminance + 0.05);
    }
}

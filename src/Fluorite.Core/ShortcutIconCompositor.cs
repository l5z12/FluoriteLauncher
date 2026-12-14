using Fluorite.Core.Settings;

namespace Fluorite.Core;

/// <summary>Visual style parameters applied when building a shortcut icon.</summary>
public readonly record struct ShortcutIconStyle(
    ShortcutIconShape Shape,
    (byte R, byte G, byte B)? Background,
    int PaddingPercent,
    bool ShowBadge)
{
    public int ClampedPadding => Math.Clamp(PaddingPercent, 0, LauncherSettings.MaxShortcutIconPadding);

    /// <summary>True when no shape mask, background, padding, or badge is requested.</summary>
    public bool IsPlain => Shape == ShortcutIconShape.Original && Background is null && ClampedPadding == 0 && !ShowBadge;
}

/// <summary>
/// Pure-C# BGRA8 pixel compositor for shortcut icons: applies background tile fill, inset padding, anti-aliased shape
/// masks (rounded square / circle), and an optional bottom-right Fluorite Launcher badge medallion.
/// </summary>
public static class ShortcutIconCompositor
{
    /// <summary>Computes the centered aspect-fit rectangle inside a padded square canvas.</summary>
    public static (int X, int Y, int Width, int Height) ComputePaddedFitRect(int srcWidth, int srcHeight, int targetSize, int paddingPercent)
    {
        var pad = (int)Math.Round(targetSize * Math.Clamp(paddingPercent, 0, LauncherSettings.MaxShortcutIconPadding) / 100.0);
        var inner = Math.Max(1, targetSize - (pad * 2));
        var (x, y, w, h) = IcoEncoder.ComputeFitRect(srcWidth, srcHeight, inner);
        return (x + pad, y + pad, w, h);
    }

    /// <summary>Foreground pixel size of the Fluorite logo drawn inside the bottom-right corner badge.</summary>
    public static int BadgeIconSize(int targetSize) => Math.Max(6, (int)Math.Round(targetSize * 0.30));

    /// <summary>Converts premultiplied BGRA8 pixels to straight-alpha BGRA8 pixels.</summary>
    public static byte[] UnpremultiplyBgra(ReadOnlySpan<byte> pbgra)
    {
        var straight = new byte[pbgra.Length];
        for (var i = 0; i + 3 < pbgra.Length; i += 4)
        {
            var a = pbgra[i + 3];
            if (a == 0)
                continue;
            if (a == 255)
            {
                straight[i] = pbgra[i];
                straight[i + 1] = pbgra[i + 1];
                straight[i + 2] = pbgra[i + 2];
                straight[i + 3] = 255;
                continue;
            }
            straight[i] = (byte)Math.Min(255, ((pbgra[i] * 255) + (a / 2)) / a);
            straight[i + 1] = (byte)Math.Min(255, ((pbgra[i + 1] * 255) + (a / 2)) / a);
            straight[i + 2] = (byte)Math.Min(255, ((pbgra[i + 2] * 255) + (a / 2)) / a);
            straight[i + 3] = a;
        }
        return straight;
    }

    /// <summary>Converts straight-alpha BGRA8 pixels to premultiplied BGRA8 pixels (for WinUI <c>SoftwareBitmapSource</c>).</summary>
    public static byte[] PremultiplyBgra(ReadOnlySpan<byte> straightBgra)
    {
        var pbgra = new byte[straightBgra.Length];
        for (var i = 0; i + 3 < straightBgra.Length; i += 4)
        {
            var a = straightBgra[i + 3];
            if (a == 0)
                continue;
            if (a == 255)
            {
                pbgra[i] = straightBgra[i];
                pbgra[i + 1] = straightBgra[i + 1];
                pbgra[i + 2] = straightBgra[i + 2];
                pbgra[i + 3] = 255;
                continue;
            }
            pbgra[i] = (byte)(((straightBgra[i] * a) + 127) / 255);
            pbgra[i + 1] = (byte)(((straightBgra[i + 1] * a) + 127) / 255);
            pbgra[i + 2] = (byte)(((straightBgra[i + 2] * a) + 127) / 255);
            pbgra[i + 3] = a;
        }
        return pbgra;
    }

    /// <summary>
    /// Composes a <paramref name="size"/> × <paramref name="size"/> straight-alpha BGRA8 shortcut icon with background
    /// fill, foreground icon, shape mask, and optional corner badge.
    /// </summary>
    public static byte[] Compose(
        int size,
        ReadOnlySpan<byte> foregroundBgra,
        (int X, int Y, int Width, int Height) foregroundRect,
        ShortcutIconStyle style,
        ReadOnlySpan<byte> badgeBgra = default,
        int badgeSize = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        var canvas = new byte[size * size * 4];

        if (style.Background is { } bg)
        {
            for (var i = 0; i < canvas.Length; i += 4)
            {
                canvas[i] = bg.B;
                canvas[i + 1] = bg.G;
                canvas[i + 2] = bg.R;
                canvas[i + 3] = 255;
            }
        }

        if (!foregroundBgra.IsEmpty && foregroundRect.Width > 0 && foregroundRect.Height > 0)
            BlitOver(canvas, size, foregroundBgra, foregroundRect.Width, foregroundRect.Height, foregroundRect.X, foregroundRect.Y);

        if (style.Shape != ShortcutIconShape.Original)
            ApplyShapeMask(canvas, size, style.Shape);

        if (style.ShowBadge && !badgeBgra.IsEmpty && badgeSize > 0)
            DrawBadge(canvas, size, badgeBgra, badgeSize);

        return canvas;
    }

    private static void BlitOver(byte[] dst, int dstSize, ReadOnlySpan<byte> src, int srcW, int srcH, int offsetX, int offsetY)
    {
        var x0 = Math.Max(0, offsetX);
        var y0 = Math.Max(0, offsetY);
        var x1 = Math.Min(dstSize, offsetX + srcW);
        var y1 = Math.Min(dstSize, offsetY + srcH);

        for (var y = y0; y < y1; y++)
        {
            var sy = y - offsetY;
            for (var x = x0; x < x1; x++)
            {
                var sx = x - offsetX;
                var si = ((sy * srcW) + sx) * 4;
                var di = ((y * dstSize) + x) * 4;
                BlendPixelOver(dst, di, src[si], src[si + 1], src[si + 2], src[si + 3]);
            }
        }
    }

    private static void BlendPixelOver(byte[] dst, int di, byte sb, byte sg, byte sr, byte sa)
    {
        if (sa == 0)
            return;
        var da = dst[di + 3];
        if (sa == 255 || da == 0)
        {
            dst[di] = sb;
            dst[di + 1] = sg;
            dst[di + 2] = sr;
            dst[di + 3] = sa;
            return;
        }

        var saF = sa / 255f;
        var daF = da / 255f;
        var outA = saF + (daF * (1f - saF));
        var invOutA = 1f / outA;
        dst[di] = (byte)Math.Clamp(MathF.Round(((sb * saF) + (dst[di] * daF * (1f - saF))) * invOutA), 0, 255);
        dst[di + 1] = (byte)Math.Clamp(MathF.Round(((sg * saF) + (dst[di + 1] * daF * (1f - saF))) * invOutA), 0, 255);
        dst[di + 2] = (byte)Math.Clamp(MathF.Round(((sr * saF) + (dst[di + 2] * daF * (1f - saF))) * invOutA), 0, 255);
        dst[di + 3] = (byte)Math.Clamp(MathF.Round(outA * 255f), 0, 255);
    }

    private static void ApplyShapeMask(byte[] canvas, int size, ShortcutIconShape shape)
    {
        var center = size * 0.5f;
        var half = (size * 0.5f) - 0.5f;
        var cornerRadius = size * 0.22f;
        var innerHalf = MathF.Max(0f, half - cornerRadius);

        for (var y = 0; y < size; y++)
        {
            var py = (y + 0.5f) - center;
            for (var x = 0; x < size; x++)
            {
                var px = (x + 0.5f) - center;
                float sdf;
                if (shape == ShortcutIconShape.Circle)
                {
                    sdf = MathF.Sqrt((px * px) + (py * py)) - half;
                }
                else
                {
                    var qx = MathF.Abs(px) - innerHalf;
                    var qy = MathF.Abs(py) - innerHalf;
                    var ox = MathF.Max(qx, 0f);
                    var oy = MathF.Max(qy, 0f);
                    sdf = MathF.Sqrt((ox * ox) + (oy * oy)) + MathF.Min(MathF.Max(qx, qy), 0f) - cornerRadius;
                }

                var coverage = Math.Clamp(0.5f - sdf, 0f, 1f);
                if (coverage >= 1f)
                    continue;
                var di = ((y * size) + x) * 4;
                if (coverage <= 0f)
                {
                    canvas[di] = 0;
                    canvas[di + 1] = 0;
                    canvas[di + 2] = 0;
                    canvas[di + 3] = 0;
                }
                else
                {
                    canvas[di + 3] = (byte)MathF.Round(canvas[di + 3] * coverage);
                }
            }
        }
    }

    private static void DrawBadge(byte[] canvas, int size, ReadOnlySpan<byte> badgeBgra, int badgeSize)
    {
        var pillDiameter = Math.Clamp((int)Math.Round(size * 0.44), badgeSize + 2, size);
        var radius = pillDiameter * 0.5f;
        var margin = size >= 48 ? 1f : 0.5f;
        var cx = size - radius - margin;
        var cy = size - radius - margin;
        var rimWidth = size >= 64 ? MathF.Max(1.5f, size * 0.015f) : size >= 32 ? 1f : 0f;

        var minX = Math.Max(0, (int)MathF.Floor(cx - radius - 1f));
        var minY = Math.Max(0, (int)MathF.Floor(cy - radius - 1f));
        var maxX = Math.Min(size - 1, (int)MathF.Ceiling(cx + radius + 1f));
        var maxY = Math.Min(size - 1, (int)MathF.Ceiling(cy + radius + 1f));

        for (var y = minY; y <= maxY; y++)
        {
            var dy = (y + 0.5f) - cy;
            for (var x = minX; x <= maxX; x++)
            {
                var dx = (x + 0.5f) - cx;
                var dist = MathF.Sqrt((dx * dx) + (dy * dy));
                var outerCov = Math.Clamp(radius + 0.5f - dist, 0f, 1f);
                if (outerCov <= 0f)
                    continue;

                // Dark circular backing with a crisp subtle rim so the badge stands out on both light and dark icons.
                byte r = 0x20, g = 0x24, b = 0x22;
                if (rimWidth > 0f && dist > radius - rimWidth)
                {
                    var rimT = Math.Clamp(dist - (radius - rimWidth), 0f, 1f);
                    r = (byte)(r + ((0xE6 - r) * rimT));
                    g = (byte)(g + ((0xEC - g) * rimT));
                    b = (byte)(b + ((0xE9 - b) * rimT));
                }
                var alpha = (byte)MathF.Round(outerCov * 245f);
                BlendPixelOver(canvas, ((y * size) + x) * 4, b, g, r, alpha);
            }
        }

        var bx = (int)MathF.Round(cx - (badgeSize * 0.5f));
        var by = (int)MathF.Round(cy - (badgeSize * 0.5f));
        BlitOver(canvas, size, badgeBgra, badgeSize, badgeSize, bx, by);
    }
}

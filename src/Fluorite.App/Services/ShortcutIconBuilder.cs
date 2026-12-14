using System.Collections.Concurrent;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using Fluorite.Core;
using Fluorite.Core.Instances;
using Fluorite.Core.Settings;
using Fluorite.Platform.Windows.Shell;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI.ViewManagement;

namespace Fluorite.App.Services;

/// <summary>
/// Converts raster images (PNG, JPG, WebP, GIF, BMP, ICO), SVGs, and letter tiles into styled, content-hashed
/// multi-size <c>.ico</c> files under <c>&lt;DataRoot&gt;/icons/</c>, and renders live previews for Settings through
/// the exact same compositor.
/// </summary>
internal static class ShortcutIconBuilder
{
    private const byte CacheFormatVersion = 2;

    private static readonly (byte R, byte G, byte B) s_brandRgb = (0x1F, 0x7F, 0x62);
    private static readonly (byte R, byte G, byte B) s_darkTextRgb = (0x1C, 0x1C, 0x1C);
    private static readonly (byte R, byte G, byte B) s_whiteRgb = (0xFF, 0xFF, 0xFF);
    private static readonly ConcurrentDictionary<int, byte[]?> s_badgeCache = new();
    private static readonly UISettings s_uiSettings = new();

    private static string IconsDir => Path.Combine(AppPaths.DataRoot, "icons");

    public static string LauncherSvgPath => Path.Combine(AppContext.BaseDirectory, "Assets", "Logo.svg");

    public static string LauncherIcoPath => Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");

    /// <summary>Resolves a named or hex <see cref="IconColors"/> value to RGB, or <c>null</c> for transparent.</summary>
    public static (byte R, byte G, byte B)? ResolveColor(string? value) => IconColors.Normalize(value) switch
    {
        null or IconColors.Transparent => null,
        IconColors.Brand => s_brandRgb,
        IconColors.Accent => GetAccentRgb(),
        var hex => IconColors.TryParse(hex),
    };

    /// <summary>Builds a <see cref="ShortcutIconStyle"/> from the current settings.</summary>
    public static ShortcutIconStyle StyleFrom(LauncherSettings settings, bool allowBadge) => new(
        settings.ShortcutIconShape,
        ResolveColor(settings.ShortcutIconBackground),
        settings.ShortcutIconPadding,
        allowBadge && settings.ShortcutIconBadge);

    public static async Task<string?> BuildFromFileAsync(string filePath, ShortcutIconStyle style)
    {
        byte[] bytes;
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length is 0 or > InstanceIcons.MaxBytes)
                return null;
            bytes = await File.ReadAllBytesAsync(filePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
        return await BuildFromBytesAsync(bytes, style, isSvg: filePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase));
    }

    public static async Task<string?> BuildFromBytesAsync(byte[] bytes, ShortcutIconStyle style, bool isSvg = false)
    {
        if (bytes.Length == 0)
            return null;

        var hash = ComputeHash(bytes, isSvg, style);
        var target = Path.Combine(IconsDir, $"shortcut-{hash}.ico");
        if (File.Exists(target))
            return target;

        byte[]? ico;
        if (style.IsPlain && IcoEncoder.IsIco(bytes))
            ico = bytes;
        else if (isSvg)
            ico = await ConvertSvgAsync(bytes, style);
        else
            ico = await ConvertRasterAsync(bytes, style);

        return ico is null ? null : WriteCachedIco(target, ico);
    }

    /// <summary>Builds a multi-size <c>.ico</c> for an iconless instance's letter tile.</summary>
    public static async Task<string?> BuildLetterTileAsync(string initial, (byte R, byte G, byte B)? tileBackground, ShortcutIconStyle style)
    {
        if (string.IsNullOrWhiteSpace(initial))
            initial = "?";

        var effectiveBg = tileBackground ?? style.Background;
        var effectiveStyle = style with { Background = effectiveBg };
        var textColor = TextColorFor(effectiveBg);

        var keyBytes = Encoding.UTF8.GetBytes($"letter:{initial}:{textColor.R},{textColor.G},{textColor.B}");
        var hash = ComputeHash(keyBytes, isSvg: false, effectiveStyle);
        var target = Path.Combine(IconsDir, $"shortcut-{hash}.ico");
        if (File.Exists(target))
            return target;

        try
        {
            var sizes = IcoEncoder.StandardSizes.ToArray();
            var rendered = await Task.Run(() =>
            {
                var result = new List<(int Size, byte[] StraightBgra)>(sizes.Length);
                foreach (var size in sizes)
                {
                    if (ComposeLetterFrame(initial, size, effectiveStyle, textColor) is not { } frame)
                        return null;
                    result.Add((size, frame));
                }
                return result;
            });
            if (rendered is null)
                return null;

            var frames = new List<(int Size, byte[] PngBytes)>(rendered.Count);
            foreach (var (size, pixels) in rendered)
                frames.Add((size, await EncodePngAsync(pixels, size, BitmapAlphaMode.Straight)));
            return WriteCachedIco(target, IcoEncoder.PackPngFrames(frames));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Renders a live preview of <paramref name="filePath"/> with <paramref name="style"/> applied.</summary>
    public static async Task<ImageSource?> RenderFilePreviewAsync(string filePath, ShortcutIconStyle style, int size = 96)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length is 0 or > InstanceIcons.MaxBytes)
                return null;
            var bytes = await File.ReadAllBytesAsync(filePath);
            return await RenderBytesPreviewAsync(bytes, style, isSvg: filePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase), size);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Renders a live preview of raw image bytes (e.g. a server's PNG icon) with <paramref name="style"/> applied.</summary>
    public static async Task<ImageSource?> RenderBytesPreviewAsync(byte[] bytes, ShortcutIconStyle style, bool isSvg = false, int size = 96)
    {
        try
        {
            if (bytes.Length == 0)
                return null;

            byte[]? straight;
            if (isSvg)
            {
                straight = await Task.Run(() => ComposeSvgFrame(bytes, size, style));
            }
            else
            {
                using var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(bytes.AsBuffer());
                stream.Seek(0);
                var decoder = await BitmapDecoder.CreateAsync(stream);
                straight = await ComposeRasterFrameAsync(decoder, size, style);
            }
            return straight is null ? null : await ToPreviewSourceAsync(straight, size);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Renders a live preview of a letter tile with <paramref name="style"/> applied.</summary>
    public static async Task<ImageSource?> RenderLetterTilePreviewAsync(
        string initial,
        (byte R, byte G, byte B)? tileBackground,
        ShortcutIconStyle style,
        int size = 96)
    {
        try
        {
            var effectiveBg = tileBackground ?? style.Background;
            var effectiveStyle = style with { Background = effectiveBg };
            var textColor = TextColorFor(effectiveBg);
            var straight = await Task.Run(() => ComposeLetterFrame(initial, size, effectiveStyle, textColor));
            return straight is null ? null : await ToPreviewSourceAsync(straight, size);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static (byte R, byte G, byte B) TextColorFor((byte R, byte G, byte B)? background) =>
        background is { } bg
            ? (IconColors.WantsDarkText(bg) ? s_darkTextRgb : s_whiteRgb)
            : s_brandRgb;

    private static (byte R, byte G, byte B) GetAccentRgb()
    {
        try
        {
            var c = s_uiSettings.GetColorValue(UIColorType.Accent);
            return (c.R, c.G, c.B);
        }
        catch (Exception)
        {
            return s_brandRgb;
        }
    }

    private static string? WriteCachedIco(string target, byte[] ico)
    {
        try
        {
            Directory.CreateDirectory(IconsDir);
            AtomicFile.WriteAllBytes(target, ico);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string ComputeHash(byte[] bytes, bool isSvg, ShortcutIconStyle style)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var bg = style.Background;
        sha.AppendData([
            CacheFormatVersion,
            isSvg ? (byte)1 : (byte)0,
            (byte)style.Shape,
            bg.HasValue ? (byte)1 : (byte)0,
            bg?.R ?? 0,
            bg?.G ?? 0,
            bg?.B ?? 0,
            (byte)style.ClampedPadding,
            style.ShowBadge ? (byte)1 : (byte)0,
        ]);
        sha.AppendData(bytes);
        return Convert.ToHexStringLower(sha.GetHashAndReset())[..12];
    }

    private static byte[]? GetBadgeBgra(int targetSize, bool showBadge, out int badgeSize)
    {
        if (!showBadge)
        {
            badgeSize = 0;
            return null;
        }
        badgeSize = ShortcutIconCompositor.BadgeIconSize(targetSize);
        return s_badgeCache.GetOrAdd(badgeSize, static size =>
        {
            if (!File.Exists(LauncherSvgPath))
                return null;
            var svg = File.ReadAllBytes(LauncherSvgPath);
            return SvgRasterizer.RenderPremultipliedBgra(svg, size) is { } pbgra
                ? ShortcutIconCompositor.UnpremultiplyBgra(pbgra)
                : null;
        });
    }

    private static byte[]? ComposeSvgFrame(byte[] svgBytes, int size, ShortcutIconStyle style)
    {
        var rect = ShortcutIconCompositor.ComputePaddedFitRect(size, size, size, style.ClampedPadding);
        if (SvgRasterizer.RenderPremultipliedBgra(svgBytes, rect.Width) is not { } pbgra)
            return null;
        var fg = ShortcutIconCompositor.UnpremultiplyBgra(pbgra);
        var badge = GetBadgeBgra(size, style.ShowBadge, out var badgeSize);
        return ShortcutIconCompositor.Compose(size, fg, rect, style, badge, badgeSize);
    }

    private static byte[]? ComposeLetterFrame(string initial, int size, ShortcutIconStyle style, (byte R, byte G, byte B) textColor)
    {
        var rect = ShortcutIconCompositor.ComputePaddedFitRect(size, size, size, style.ClampedPadding);
        if (SvgRasterizer.RenderLetterTilePremultipliedBgra(initial, rect.Width, background: null, foreground: textColor) is not { } pbgra)
            return null;
        var fg = ShortcutIconCompositor.UnpremultiplyBgra(pbgra);
        var badge = GetBadgeBgra(size, style.ShowBadge, out var badgeSize);
        return ShortcutIconCompositor.Compose(size, fg, rect, style, badge, badgeSize);
    }

    private static async Task<byte[]?> ComposeRasterFrameAsync(BitmapDecoder decoder, int size, ShortcutIconStyle style)
    {
        var srcW = (int)decoder.OrientedPixelWidth;
        var srcH = (int)decoder.OrientedPixelHeight;
        if (srcW <= 0 || srcH <= 0)
            return null;

        var pixelArt = srcW <= 64 && srcH <= 64;
        var rect = ShortcutIconCompositor.ComputePaddedFitRect(srcW, srcH, size, style.ClampedPadding);
        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)rect.Width,
            ScaledHeight = (uint)rect.Height,
            InterpolationMode = pixelArt && rect.Width >= srcW && rect.Height >= srcH
                ? BitmapInterpolationMode.NearestNeighbor
                : BitmapInterpolationMode.Fant,
        };
        var provider = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        var fg = provider.DetachPixelData();
        var badge = GetBadgeBgra(size, style.ShowBadge, out var badgeSize);
        return ShortcutIconCompositor.Compose(size, fg, rect, style, badge, badgeSize);
    }

    private static async Task<byte[]?> ConvertSvgAsync(byte[] svgBytes, ShortcutIconStyle style)
    {
        try
        {
            var sizes = IcoEncoder.StandardSizes.ToArray();
            var rendered = await Task.Run(() =>
            {
                var result = new List<(int Size, byte[] StraightBgra)>(sizes.Length);
                foreach (var size in sizes)
                {
                    if (ComposeSvgFrame(svgBytes, size, style) is not { } frame)
                        return null;
                    result.Add((size, frame));
                }
                return result;
            });
            if (rendered is null)
                return null;

            var frames = new List<(int Size, byte[] PngBytes)>(rendered.Count);
            foreach (var (size, pixels) in rendered)
                frames.Add((size, await EncodePngAsync(pixels, size, BitmapAlphaMode.Straight)));
            return IcoEncoder.PackPngFrames(frames);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<byte[]?> ConvertRasterAsync(byte[] imageBytes, ShortcutIconStyle style)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(imageBytes.AsBuffer());
            stream.Seek(0);

            var decoder = await BitmapDecoder.CreateAsync(stream);
            var sizes = IcoEncoder.StandardSizes.ToArray();
            var frames = new List<(int Size, byte[] PngBytes)>(sizes.Length);
            foreach (var size in sizes)
            {
                if (await ComposeRasterFrameAsync(decoder, size, style) is not { } composed)
                    return null;
                frames.Add((size, await EncodePngAsync(composed, size, BitmapAlphaMode.Straight)));
            }
            return IcoEncoder.PackPngFrames(frames);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<ImageSource> ToPreviewSourceAsync(byte[] straightBgra, int size)
    {
        var pbgra = ShortcutIconCompositor.PremultiplyBgra(straightBgra);
        var bitmap = SoftwareBitmap.CreateCopyFromBuffer(pbgra.AsBuffer(), BitmapPixelFormat.Bgra8, size, size, BitmapAlphaMode.Premultiplied);
        return await ImageLoader.ToSourceAsync(bitmap);
    }

    private static async Task<byte[]> EncodePngAsync(byte[] bgraPixels, int size, BitmapAlphaMode alphaMode)
    {
        using var outStream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, outStream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, alphaMode, (uint)size, (uint)size, 96, 96, bgraPixels);
        await encoder.FlushAsync();

        var bytes = new byte[outStream.Size];
        outStream.Seek(0);
        await outStream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }
}

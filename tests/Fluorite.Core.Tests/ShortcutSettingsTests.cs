using System.Buffers.Binary;
using System.Text.Json;
using Fluorite.Core;
using Fluorite.Core.Json;
using Fluorite.Core.Settings;

namespace Fluorite.Core.Tests;

public sealed class ShortcutSettingsTests
{
    [Fact]
    public void LauncherSettings_ShortcutPreferences_HaveDefaultsAndRoundTrip()
    {
        var defaults = new LauncherSettings();
        Assert.Equal(ShortcutLocation.Desktop, defaults.ShortcutLocation);
        Assert.Null(defaults.ShortcutFolder);
        Assert.Equal(ShortcutIconKind.ItemIcon, defaults.ShortcutIcon);
        Assert.Null(defaults.ShortcutIconPath);
        Assert.Null(defaults.ShortcutIconKey);
        Assert.Equal(ShortcutIconFallback.LetterTile, defaults.ShortcutIconFallback);
        Assert.Equal(ShortcutIconShape.Original, defaults.ShortcutIconShape);
        Assert.Null(defaults.ShortcutIconBackground);
        Assert.Equal(0, defaults.ShortcutIconPadding);
        Assert.False(defaults.ShortcutIconBadge);

        var custom = new LauncherSettings
        {
            ShortcutLocation = ShortcutLocation.CustomFolder,
            ShortcutFolder = @"D:\Games\Shortcuts",
            ShortcutIcon = ShortcutIconKind.CustomIcon,
            ShortcutIconPath = @"D:\Icons\mc.ico",
            ShortcutIconKey = "grass",
            ShortcutIconFallback = ShortcutIconFallback.LauncherIcon,
            ShortcutIconShape = ShortcutIconShape.RoundedSquare,
            ShortcutIconBackground = "#1F7F62",
            ShortcutIconPadding = 12,
            ShortcutIconBadge = true,
        };
        var json = JsonSerializer.Serialize(custom, FluoriteJsonContext.Default.LauncherSettings);
        Assert.Contains("\"shortcutLocation\": \"CustomFolder\"", json, StringComparison.Ordinal);
        Assert.Contains("\"shortcutIcon\": \"CustomIcon\"", json, StringComparison.Ordinal);
        Assert.Contains("\"shortcutIconShape\": \"RoundedSquare\"", json, StringComparison.Ordinal);

        var back = JsonSerializer.Deserialize(json, FluoriteJsonContext.Default.LauncherSettings);
        Assert.NotNull(back);
        Assert.Equal(ShortcutLocation.CustomFolder, back!.ShortcutLocation);
        Assert.Equal(@"D:\Games\Shortcuts", back.ShortcutFolder);
        Assert.Equal(ShortcutIconKind.CustomIcon, back.ShortcutIcon);
        Assert.Equal(@"D:\Icons\mc.ico", back.ShortcutIconPath);
        Assert.Equal("grass", back.ShortcutIconKey);
        Assert.Equal(ShortcutIconFallback.LauncherIcon, back.ShortcutIconFallback);
        Assert.Equal(ShortcutIconShape.RoundedSquare, back.ShortcutIconShape);
        Assert.Equal("#1F7F62", back.ShortcutIconBackground);
        Assert.Equal(12, back.ShortcutIconPadding);
        Assert.True(back.ShortcutIconBadge);
    }

    [Theory]
    [InlineData(ShortcutLocation.Desktop)]
    [InlineData(ShortcutLocation.StartMenu)]
    [InlineData(ShortcutLocation.CustomFolder)]
    [InlineData(ShortcutLocation.AskEachTime)]
    public void LauncherSettings_ShortcutLocation_RoundTripsAllModes(ShortcutLocation location)
    {
        var settings = new LauncherSettings { ShortcutLocation = location };
        var json = JsonSerializer.Serialize(settings, FluoriteJsonContext.Default.LauncherSettings);
        var back = JsonSerializer.Deserialize(json, FluoriteJsonContext.Default.LauncherSettings);
        Assert.NotNull(back);
        Assert.Equal(location, back!.ShortcutLocation);
    }

    [Theory]
    [InlineData(ShortcutIconKind.ItemIcon)]
    [InlineData(ShortcutIconKind.LauncherIcon)]
    [InlineData(ShortcutIconKind.CustomIcon)]
    public void LauncherSettings_ShortcutIcon_RoundTripsAllModes(ShortcutIconKind iconKind)
    {
        var settings = new LauncherSettings { ShortcutIcon = iconKind };
        var json = JsonSerializer.Serialize(settings, FluoriteJsonContext.Default.LauncherSettings);
        var back = JsonSerializer.Deserialize(json, FluoriteJsonContext.Default.LauncherSettings);
        Assert.NotNull(back);
        Assert.Equal(iconKind, back!.ShortcutIcon);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   \t  ", null)]
    [InlineData(@"  D:\Shortcuts  ", @"D:\Shortcuts")]
    public void ShortcutPaths_NormalizeFolder_TrimsOrClears(string? input, string? expected) =>
        Assert.Equal(expected, ShortcutPaths.NormalizeFolder(input));

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(@"  D:\Icons\creeper.png  ", @"D:\Icons\creeper.png")]
    public void ShortcutPaths_NormalizeIconPath_TrimsOrClears(string? input, string? expected) =>
        Assert.Equal(expected, ShortcutPaths.NormalizeIconPath(input));

    [Fact]
    public void ShortcutPaths_ResolveFolder_HandlesEveryMode()
    {
        const string desktop = @"C:\Users\Steve\Desktop";
        const string programs = @"C:\Users\Steve\AppData\Roaming\Microsoft\Windows\Start Menu\Programs";
        const string custom = @"  D:\My Shortcuts  ";

        Assert.Equal(desktop, ShortcutPaths.ResolveFolder(ShortcutLocation.Desktop, custom, desktop, programs));
        Assert.Equal(
            Path.Combine(programs, ShortcutPaths.StartMenuFolderName),
            ShortcutPaths.ResolveFolder(ShortcutLocation.StartMenu, custom, desktop, programs));
        Assert.Equal(desktop, ShortcutPaths.ResolveFolder(ShortcutLocation.StartMenu, custom, desktop, ""));
        Assert.Equal(@"D:\My Shortcuts", ShortcutPaths.ResolveFolder(ShortcutLocation.CustomFolder, custom, desktop, programs));
        Assert.Null(ShortcutPaths.ResolveFolder(ShortcutLocation.CustomFolder, null, desktop, programs));
        Assert.Null(ShortcutPaths.ResolveFolder(ShortcutLocation.CustomFolder, "   ", desktop, programs));
        Assert.Null(ShortcutPaths.ResolveFolder(ShortcutLocation.AskEachTime, custom, desktop, programs));
        Assert.Equal(desktop, ShortcutPaths.ResolveFolder((ShortcutLocation)99, custom, desktop, programs));
    }

    [Theory]
    [InlineData(64, 64, 256, 0, 0, 256, 256)]
    [InlineData(200, 100, 64, 0, 16, 64, 32)]
    [InlineData(100, 200, 64, 16, 0, 32, 64)]
    [InlineData(1000, 1, 32, 0, 15, 32, 1)]
    public void IcoEncoder_ComputeFitRect_PreservesAspectAndCenters(
        int srcW, int srcH, int target, int expX, int expY, int expW, int expH) =>
        Assert.Equal((expX, expY, expW, expH), IcoEncoder.ComputeFitRect(srcW, srcH, target));

    [Fact]
    public void IcoEncoder_PackPngFrames_ProducesValidMultiSizeIco()
    {
        byte[] small = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
        byte[] large = [0x89, 0x50, 0x4E, 0x47, 4, 5, 6, 7, 8];

        var ico = IcoEncoder.PackPngFrames([(32, small), (256, large)]);

        Assert.True(IcoEncoder.IsIco(ico));
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(0)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(2)));
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(4)));

        // Entry 0 (32x32)
        Assert.Equal(32, ico[6]);
        Assert.Equal(32, ico[7]);
        Assert.Equal((uint)small.Length, BinaryPrimitives.ReadUInt32LittleEndian(ico.AsSpan(14)));
        var offset0 = (int)BinaryPrimitives.ReadUInt32LittleEndian(ico.AsSpan(18));
        Assert.Equal(6 + (16 * 2), offset0);
        Assert.Equal(small, ico[offset0..(offset0 + small.Length)]);

        // Entry 1 (256x256 encoded as 0x0)
        Assert.Equal(0, ico[22]);
        Assert.Equal(0, ico[23]);
        Assert.Equal((uint)large.Length, BinaryPrimitives.ReadUInt32LittleEndian(ico.AsSpan(30)));
        var offset1 = (int)BinaryPrimitives.ReadUInt32LittleEndian(ico.AsSpan(34));
        Assert.Equal(offset0 + small.Length, offset1);
        Assert.Equal(large, ico[offset1..(offset1 + large.Length)]);
    }

    [Fact]
    public void IcoEncoder_IsIco_RejectsNonIcoBuffers()
    {
        Assert.False(IcoEncoder.IsIco([]));
        Assert.False(IcoEncoder.IsIco([0x89, 0x50, 0x4E, 0x47])); // PNG magic
        Assert.False(IcoEncoder.IsIco(new byte[22])); // type == 0
    }

    [Fact]
    public void ShortcutIconCompositor_ComputePaddedFitRect_AppliesAndClampsPadding()
    {
        Assert.Equal((0, 0, 100, 100), ShortcutIconCompositor.ComputePaddedFitRect(64, 64, 100, 0));
        Assert.Equal((10, 10, 80, 80), ShortcutIconCompositor.ComputePaddedFitRect(64, 64, 100, 10));
        Assert.Equal((25, 25, 50, 50), ShortcutIconCompositor.ComputePaddedFitRect(64, 64, 100, 50)); // clamped to 25%
    }

    [Fact]
    public void ShortcutIconCompositor_ShapeMask_CropsCornersWhileKeepingCenterOpaque()
    {
        var bg = ((byte)0x1F, (byte)0x7F, (byte)0x62);
        var rounded = ShortcutIconCompositor.Compose(64, default, default, new(ShortcutIconShape.RoundedSquare, bg, 0, false));
        var circle = ShortcutIconCompositor.Compose(64, default, default, new(ShortcutIconShape.Circle, bg, 0, false));

        // Top-left corner (0, 0) is transparent in both RoundedSquare and Circle; center (32, 32) stays opaque.
        Assert.Equal(0, rounded[3]);
        Assert.Equal(255, rounded[(((32 * 64) + 32) * 4) + 3]);

        Assert.Equal(0, circle[3]);
        Assert.Equal(255, circle[(((32 * 64) + 32) * 4) + 3]);
    }

    [Fact]
    public void ShortcutIconCompositor_Badge_DrawsInBottomRightCornerEvenOnCircle()
    {
        var bg = ((byte)0x1F, (byte)0x7F, (byte)0x62);
        var badgeSize = ShortcutIconCompositor.BadgeIconSize(64);
        var badge = new byte[badgeSize * badgeSize * 4];
        for (var i = 0; i < badge.Length; i += 4)
        {
            badge[i] = 0x55;
            badge[i + 1] = 0xEE;
            badge[i + 2] = 0x33;
            badge[i + 3] = 255;
        }

        var withoutBadge = ShortcutIconCompositor.Compose(64, default, default, new(ShortcutIconShape.Circle, bg, 0, false));
        var withBadge = ShortcutIconCompositor.Compose(64, default, default, new(ShortcutIconShape.Circle, bg, 0, true), badge, badgeSize);

        // Near bottom-right (58, 58): outside the 64x64 circle mask when no badge, inside the badge when drawn.
        var idx = (((58 * 64) + 58) * 4) + 3;
        Assert.Equal(0, withoutBadge[idx]);
        Assert.True(withBadge[idx] > 200);
    }

    [Fact]
    public void ShortcutIconCompositor_PremultiplyAndUnpremultiply_RoundTrip()
    {
        byte[] straight = [100, 150, 200, 128, 255, 0, 64, 255, 10, 20, 30, 0];
        var pbgra = ShortcutIconCompositor.PremultiplyBgra(straight);
        var back = ShortcutIconCompositor.UnpremultiplyBgra(pbgra);

        Assert.InRange(back[0], 98, 102);
        Assert.InRange(back[1], 148, 152);
        Assert.InRange(back[2], 198, 202);
        Assert.Equal(128, back[3]);
        Assert.Equal([255, 0, 64, 255], back[4..8]);
        Assert.Equal([0, 0, 0, 0], back[8..12]);
    }
}

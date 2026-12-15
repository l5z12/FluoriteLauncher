using System.Buffers.Binary;
using System.Text.Json;
using Fluorite.Core;
using Fluorite.Core.Instances;
using Fluorite.Core.Json;
using Fluorite.Core.Launch;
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

    [Fact]
    public void ShortcutPaths_ResolveStartMenuFolder_ReturnsNullWhenUnavailable()
    {
        const string programs = @"C:\Users\Steve\AppData\Roaming\Microsoft\Windows\Start Menu\Programs";
        Assert.Equal(Path.Combine(programs, ShortcutPaths.StartMenuFolderName), ShortcutPaths.ResolveStartMenuFolder(programs));
        Assert.Null(ShortcutPaths.ResolveStartMenuFolder(""));
        Assert.Null(ShortcutPaths.ResolveStartMenuFolder("   "));
    }

    [Fact]
    public void UrlShortcutFile_Parse_ReadsStandardFieldsAndPreservesBackslashes()
    {
        const string text = "\uFEFF; comment\r\n[InternetShortcut]\r\nURL=fluorite://launch/550e8400-e29b-41d4-a716-446655440000?world=My%20World\r\nIconFile=C:\\Users\\Steve\\AppData\\Local\\Fluorite\\icons\\shortcut-abc.ico\r\nIconIndex=0\r\n[Other]\r\nURL=https://ignored.example\r\n";

        var data = UrlShortcutFile.Parse(text);

        Assert.Equal("fluorite://launch/550e8400-e29b-41d4-a716-446655440000?world=My%20World", data.Url);
        Assert.Equal(@"C:\Users\Steve\AppData\Local\Fluorite\icons\shortcut-abc.ico", data.IconFile);
        Assert.Equal(0, data.IconIndex);
    }

    [Fact]
    public void UrlShortcutFile_TryParseLaunchUrl_ParsesInstanceWorldAndServer()
    {
        Assert.True(UrlShortcutFile.TryParseLaunchUrl("fluorite://launch/550e8400-e29b-41d4-a716-446655440000", out var plain));
        Assert.Equal("550e8400-e29b-41d4-a716-446655440000", plain.InstanceTarget);
        Assert.Null(plain.QuickPlay);

        Assert.True(UrlShortcutFile.TryParseLaunchUrl("fluorite://launch/fabric-1.21?world=My%20Survival+World", out var world));
        Assert.Equal("fabric-1.21", world.InstanceTarget);
        Assert.Equal(new QuickPlay(QuickPlayKind.Singleplayer, "My Survival World"), world.QuickPlay);

        Assert.True(UrlShortcutFile.TryParseLaunchUrl("FLUORITE://launch/prism%3ASurvival?server=play.example.net%3A25565", out var server));
        Assert.Equal("prism:Survival", server.InstanceTarget);
        Assert.Equal(new QuickPlay(QuickPlayKind.Multiplayer, "play.example.net:25565"), server.QuickPlay);

        Assert.False(UrlShortcutFile.TryParseLaunchUrl("fluorite://page/library", out _));
        Assert.False(UrlShortcutFile.TryParseLaunchUrl("https://example.com/launch/test", out _));
        Assert.False(UrlShortcutFile.TryParseLaunchUrl("fluorite://launch/", out _));
        Assert.False(UrlShortcutFile.TryParseLaunchUrl(null, out _));
    }

    [Fact]
    public void UrlShortcutFile_ValidateRename_HandlesCollisionsCaseOnlyAndSanitization()
    {
        var current = Path.Combine(@"C:\StartMenu\Fluorite Launcher", "survival.url");
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            current,
            Path.Combine(@"C:\StartMenu\Fluorite Launcher", "Creative.url"),
        };

        Assert.Equal(ShortcutRenameValidation.Empty, UrlShortcutFile.ValidateRename(current, "   ", existing.Contains, out _));
        Assert.Equal(ShortcutRenameValidation.Unchanged, UrlShortcutFile.ValidateRename(current, "survival", existing.Contains, out _));
        Assert.Equal(ShortcutRenameValidation.AlreadyExists, UrlShortcutFile.ValidateRename(current, "creative", existing.Contains, out _));

        // Case-only rename is allowed even though a case-insensitive filesystem reports the path as existing.
        Assert.Equal(ShortcutRenameValidation.Ok, UrlShortcutFile.ValidateRename(current, "Survival", existing.Contains, out var caseRenamed));
        Assert.Equal(Path.Combine(@"C:\StartMenu\Fluorite Launcher", "Survival.url"), caseRenamed);

        // Invalid filename characters and reserved device names are sanitized.
        Assert.Equal(ShortcutRenameValidation.Ok, UrlShortcutFile.ValidateRename(current, "Sky:Block?", existing.Contains, out var sanitized));
        Assert.Equal(Path.Combine(@"C:\StartMenu\Fluorite Launcher", "Sky_Block_.url"), sanitized);
    }

    [Fact]
    public void UrlShortcutFile_ResolveUniquePath_AppendsCounterOnCollision()
    {
        const string folder = @"C:\StartMenu\Fluorite Launcher";
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(folder, "Minecraft Survival.url"),
            Path.Combine(folder, "Minecraft Survival (2).url"),
        };

        Assert.Equal(
            Path.Combine(folder, "Minecraft Creative.url"),
            UrlShortcutFile.ResolveUniquePath(folder, "Minecraft Creative", existing.Contains));
        Assert.Equal(
            Path.Combine(folder, "Minecraft Survival (3).url"),
            UrlShortcutFile.ResolveUniquePath(folder, "Minecraft Survival", existing.Contains));
        Assert.Equal(
            Path.Combine(folder, "_CON_.url"),
            UrlShortcutFile.ResolveUniquePath(folder, "CON", _ => false));
    }

    [Fact]
    public void UrlShortcutFile_ResolveUniquePath_PreservesSuffixForMaxLengthAndFallbackGuid()
    {
        const string folder = @"C:\StartMenu\Fluorite Launcher";
        var longName = new string('a', FileNames.DefaultMaxLength);
        var colliding = Path.Combine(folder, longName + ".url");

        var numbered = UrlShortcutFile.ResolveUniquePath(folder, longName, p => string.Equals(p, colliding, StringComparison.OrdinalIgnoreCase));
        var numberedStem = Path.GetFileNameWithoutExtension(numbered);
        Assert.EndsWith(" (2)", numberedStem, StringComparison.Ordinal);
        Assert.InRange(numberedStem.Length, 1, FileNames.DefaultMaxLength);

        var fallback = UrlShortcutFile.ResolveUniquePath(folder, longName, _ => true);
        var fallbackStem = Path.GetFileNameWithoutExtension(fallback);
        Assert.NotEqual(longName, fallbackStem);
        Assert.Equal(FileNames.DefaultMaxLength, fallbackStem.Length);
        Assert.Equal('-', fallbackStem[^9]);
    }

    [Fact]
    public void ShortcutNameTemplate_Render_SupportsDollarAndBareTokensAndDefaults()
    {
        var instContext = new ShortcutNameContext(
            DisplayName: "Survival",
            InstanceName: "Survival",
            MinecraftVersion: "1.21.4",
            Loader: "Fabric",
            LoaderVersion: "0.16.10",
            Group: "Modpacks");

        Assert.Equal("Minecraft Survival", ShortcutNameTemplate.Render("Minecraft {$display_name}", instContext));
        Assert.Equal("Launch MC Survival", ShortcutNameTemplate.Render("Launch MC {$display_name}", instContext));
        Assert.Equal("Survival (1.21.4 Fabric 0.16.10)", ShortcutNameTemplate.Render("{DISPLAY_NAME} ({$version} {$loader} {$loader_version})", instContext));
        Assert.Equal("[Modpacks] Survival - Fluorite Launcher", ShortcutNameTemplate.Render("[{$group}] {$instance} - {$launcher}", instContext));
        Assert.Equal("Survival {$unknown}", ShortcutNameTemplate.Render("{$display_name} {$unknown}", instContext));

        // Vanilla / ungrouped collapses redundant spaces and falls back if template renders empty.
        var vanilla = new ShortcutNameContext(DisplayName: "Vanilla", InstanceName: "Vanilla", MinecraftVersion: "1.21.4");
        Assert.Equal("Launch Vanilla", ShortcutNameTemplate.Render("Launch {$loader} {$display_name}", vanilla));
        Assert.Equal("Vanilla", ShortcutNameTemplate.Render("{$group}", vanilla));
        Assert.Equal("Vanilla", ShortcutNameTemplate.Render(null, vanilla));

        // World and server contexts use their respective tokens and defaults.
        var world = new ShortcutNameContext(DisplayName: "Overworld", InstanceName: "Survival", WorldName: "Overworld");
        Assert.Equal("Overworld - Survival", ShortcutNameTemplate.Render(null, world, ShortcutNameTemplate.DefaultWorld));
        Assert.Equal("Minecraft Overworld", ShortcutNameTemplate.Render("Minecraft {$world}", world, ShortcutNameTemplate.DefaultWorld));

        var server = new ShortcutNameContext(DisplayName: "Hypixel", InstanceName: "Survival", ServerName: "Hypixel", ServerAddress: "mc.hypixel.net");
        Assert.Equal("Hypixel - Survival", ShortcutNameTemplate.Render(null, server, ShortcutNameTemplate.DefaultServer));
        Assert.Equal("Join Hypixel (mc.hypixel.net)", ShortcutNameTemplate.Render("Join {$server} ({$address})", server, ShortcutNameTemplate.DefaultServer));
    }

    [Fact]
    public void ShortcutNameTemplate_NormalizeAndResolveLoader_WorkAsExpected()
    {
        Assert.Null(ShortcutNameTemplate.Normalize(null, ShortcutNameTemplate.DefaultInstance));
        Assert.Null(ShortcutNameTemplate.Normalize("   ", ShortcutNameTemplate.DefaultInstance));
        Assert.Null(ShortcutNameTemplate.Normalize("{$display_name}", ShortcutNameTemplate.DefaultInstance));
        Assert.Equal("Minecraft {$display_name}", ShortcutNameTemplate.Normalize("  Minecraft {$display_name}  ", ShortcutNameTemplate.DefaultInstance));

        var manifest = new InstanceManifest
        {
            Name = "Modded",
            Components =
            [
                new ComponentRef { Uid = ComponentUids.Minecraft, Version = "1.21.4" },
                new ComponentRef { Uid = ComponentUids.NeoForge, Version = "21.4.50" },
            ],
        };
        Assert.Equal(("NeoForge", "21.4.50"), ShortcutNameTemplate.ResolveLoader(manifest));

        // Forge takes precedence over OptiFine even if OptiFine appears earlier in Components.
        var forgeWithOptiFine = new InstanceManifest
        {
            Name = "ForgeOpti",
            Components =
            [
                new ComponentRef { Uid = ComponentUids.Minecraft, Version = "1.20.1" },
                new ComponentRef { Uid = ComponentUids.OptiFine, Version = "HD_U_I6" },
                new ComponentRef { Uid = ComponentUids.Forge, Version = "47.3.0" },
            ],
        };
        Assert.Equal(("Forge", "47.3.0"), ShortcutNameTemplate.ResolveLoader(forgeWithOptiFine));

        var optiFineOnly = new InstanceManifest
        {
            Name = "OptiOnly",
            Components =
            [
                new ComponentRef { Uid = ComponentUids.Minecraft, Version = "1.20.1" },
                new ComponentRef { Uid = ComponentUids.OptiFine, Version = "HD_U_I6" },
            ],
        };
        Assert.Equal(("OptiFine", "HD_U_I6"), ShortcutNameTemplate.ResolveLoader(optiFineOnly));
        Assert.Equal((null, null), ShortcutNameTemplate.ResolveLoader(new InstanceManifest { Name = "Vanilla" }));
    }

    [Fact]
    public void ShortcutNameContext_FromInstance_FallsBackToLaunchVersionAndQuickPlayTargets()
    {
        var rawInstance = new GameInstance
        {
            Id = "official:custom",
            Layout = LayoutKind.Official,
            Directory = @"C:\mc",
            GameDirectory = @"C:\mc",
            MetadataDirectory = @"C:\mc",
            Store = new GameDirectories(@"C:\mc"),
            LaunchVersionId = "1.21.4-custom",
            Manifest = new InstanceManifest { Name = "Custom Pack", Group = "  Favorites  " },
        };

        var plain = ShortcutNameContext.FromInstance(rawInstance);
        Assert.Equal("Custom Pack", plain.DisplayName);
        Assert.Equal("1.21.4-custom", plain.MinecraftVersion);
        Assert.Equal("Favorites", plain.Group);

        var world = ShortcutNameContext.FromInstance(rawInstance, new QuickPlay(QuickPlayKind.Singleplayer, "New_World"), itemDisplayName: "   ");
        Assert.Equal("New_World", world.DisplayName);
        Assert.Equal("New_World", world.WorldName);

        var server = ShortcutNameContext.FromInstance(rawInstance, new QuickPlay(QuickPlayKind.Multiplayer, "play.example.net"), itemDisplayName: "Example SMP");
        Assert.Equal("Example SMP", server.DisplayName);
        Assert.Equal("Example SMP", server.ServerName);
        Assert.Equal("play.example.net", server.ServerAddress);
    }

    [Fact]
    public void LauncherSettings_ShortcutAdvancedTemplates_RoundTrip()
    {
        var defaults = new LauncherSettings();
        Assert.Null(defaults.ShortcutInstanceNameTemplate);
        Assert.Null(defaults.ShortcutWorldNameTemplate);
        Assert.Null(defaults.ShortcutServerNameTemplate);
        Assert.False(defaults.ShortcutAvoidOverwrite);

        var custom = new LauncherSettings
        {
            ShortcutInstanceNameTemplate = "Minecraft {$display_name}",
            ShortcutWorldNameTemplate = "World {$display_name}",
            ShortcutServerNameTemplate = "Play {$server}",
            ShortcutAvoidOverwrite = true,
        };
        var json = JsonSerializer.Serialize(custom, FluoriteJsonContext.Default.LauncherSettings);
        var back = JsonSerializer.Deserialize(json, FluoriteJsonContext.Default.LauncherSettings);
        Assert.NotNull(back);
        Assert.Equal("Minecraft {$display_name}", back!.ShortcutInstanceNameTemplate);
        Assert.Equal("World {$display_name}", back.ShortcutWorldNameTemplate);
        Assert.Equal("Play {$server}", back.ShortcutServerNameTemplate);
        Assert.True(back.ShortcutAvoidOverwrite);
    }
}

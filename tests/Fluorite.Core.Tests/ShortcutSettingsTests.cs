using System.Text.Json;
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

        var custom = new LauncherSettings
        {
            ShortcutLocation = ShortcutLocation.CustomFolder,
            ShortcutFolder = @"D:\Games\Shortcuts",
        };
        var json = JsonSerializer.Serialize(custom, FluoriteJsonContext.Default.LauncherSettings);
        Assert.Contains("\"shortcutLocation\": \"CustomFolder\"", json, StringComparison.Ordinal);

        var back = JsonSerializer.Deserialize(json, FluoriteJsonContext.Default.LauncherSettings);
        Assert.NotNull(back);
        Assert.Equal(ShortcutLocation.CustomFolder, back!.ShortcutLocation);
        Assert.Equal(@"D:\Games\Shortcuts", back.ShortcutFolder);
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
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   \t  ", null)]
    [InlineData(@"  D:\Shortcuts  ", @"D:\Shortcuts")]
    public void ShortcutPaths_NormalizeFolder_TrimsOrClears(string? input, string? expected) =>
        Assert.Equal(expected, ShortcutPaths.NormalizeFolder(input));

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
}

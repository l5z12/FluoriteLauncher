using Fluorite.Core.Net;

namespace Fluorite.Core.Settings;

public enum GameStartBehavior
{
    KeepOpen,
    Minimize,
    HideToTray,
    Close,
}

/// <summary>What Home shows while what it gets from the internet (the latest versions, news) is still on its way.</summary>
public enum HomeLoadingStyle
{
    /// <summary>A small window, as Microsoft 365 apps show, until Home is ready; the main window then opens complete.</summary>
    LaunchWindow,

    /// <summary>The cards show a progress ring in place of what they're waiting for.</summary>
    Indicator,

    /// <summary>The cards appear only once they have something to show.</summary>
    Hide,
}

/// <summary>What clicking Home's Latest release or Latest snapshot card does. Its right-click menu always has all three.</summary>
public enum VersionCardAction
{
    /// <summary>The new-instance dialog, with the card's version picked.</summary>
    NewInstance,

    /// <summary>The version's patch notes; until the feed has them, the card's menu opens instead.</summary>
    PatchNotes,

    /// <summary>The version number, to the clipboard.</summary>
    CopyVersion,
}

/// <summary>
/// Where a game's log opens (Settings › Open a game's log): from Activity or a notification, and when the game launches
/// or crashes. Either can be asked for by hand too.
/// </summary>
public enum GameLogPlace
{
    /// <summary>In the launcher: on the instance's page, or on a page of its own for a copy launched alongside.</summary>
    Launcher,

    /// <summary>In a window of its own, beside the launcher.</summary>
    Window,
}

/// <summary>How the launcher's own window opens (Settings › Launcher window size). It can be resized either way.</summary>
public enum LauncherWindowMode
{
    /// <summary>As it was closed: its size, its place and whether it was maximized.</summary>
    Remember,

    /// <summary>At <see cref="LauncherSettings.LauncherWidth"/> × <see cref="LauncherSettings.LauncherHeight"/>, centred on the screen it was closed on.</summary>
    Custom,

    /// <summary>Maximized on the screen it was closed on.</summary>
    Maximized,
}

/// <summary>
/// What deleting an instance for good (Shift+Del, past the Recycle Bin) asks to be typed before it goes
/// (Settings › Deleting instances for good). Mods, worlds and screenshots have a few seconds of Undo instead.
/// </summary>
public enum PermanentDeleteConfirm
{
    /// <summary>Nothing: the question's button is enough.</summary>
    None,

    /// <summary>The instance's name. Deleting several at once has no one name, so the sentence is asked instead.</summary>
    TypeName,

    /// <summary>A set sentence ("I want to delete this permanently").</summary>
    TypeSentence,
}

/// <summary>Where shortcuts created for instances, worlds and servers are stored (Settings › Shortcut location).</summary>
public enum ShortcutLocation
{
    /// <summary>The user's Desktop folder.</summary>
    Desktop,

    /// <summary>A Fluorite Launcher folder in the user's Start Menu Programs folder.</summary>
    StartMenu,

    /// <summary>A folder chosen by the user (<see cref="LauncherSettings.ShortcutFolder"/>).</summary>
    CustomFolder,

    /// <summary>Ask where to save each time a shortcut is created.</summary>
    AskEachTime,
}

/// <summary>Which icon shortcuts created for instances, worlds and servers use (Settings › Shortcut icon).</summary>
public enum ShortcutIconKind
{
    /// <summary>The world, server or instance icon when available; otherwise Fluorite's icon.</summary>
    ItemIcon,

    /// <summary>Fluorite Launcher's own icon.</summary>
    LauncherIcon,

    /// <summary>A custom image or <c>.ico</c> file chosen by the user (<see cref="LauncherSettings.ShortcutIconPath"/>).</summary>
    CustomIcon,
}

/// <summary>What an item shortcut uses when neither the item nor its instance has an icon.</summary>
public enum ShortcutIconFallback
{
    /// <summary>Render the instance's letter tile (its initial and colour, as in the Library).</summary>
    LetterTile,

    /// <summary>Use Fluorite Launcher's icon.</summary>
    LauncherIcon,
}

/// <summary>Mask / frame shape applied to generated shortcut icons (Settings › Shortcut icon › Shape).</summary>
public enum ShortcutIconShape
{
    /// <summary>No clipping mask; the icon keeps its original outline.</summary>
    Original,

    /// <summary>Rounded square with smooth corners.</summary>
    RoundedSquare,

    /// <summary>Circular crop.</summary>
    Circle,
}

public static class ShortcutPaths
{
    public const string StartMenuFolderName = "Fluorite Launcher";

    /// <summary>Trims a user-configured shortcut folder path; blank becomes null.</summary>
    public static string? NormalizeFolder(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : path.Trim();

    /// <summary>Trims a user-configured custom shortcut icon path; blank becomes null.</summary>
    public static string? NormalizeIconPath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : path.Trim();

    /// <summary>Resolves Fluorite's Start menu shortcut folder, or <c>null</c> when the Programs folder is unavailable.</summary>
    public static string? ResolveStartMenuFolder(string startMenuProgramsFolder) =>
        string.IsNullOrWhiteSpace(startMenuProgramsFolder)
            ? null
            : Path.Combine(startMenuProgramsFolder, StartMenuFolderName);

    /// <summary>
    /// Resolves the target directory for <paramref name="location"/>, or <c>null</c> when the user should be asked
    /// (<see cref="ShortcutLocation.AskEachTime"/>, or <see cref="ShortcutLocation.CustomFolder"/> with no folder set).
    /// </summary>
    public static string? ResolveFolder(ShortcutLocation location, string? customFolder, string desktopFolder, string startMenuProgramsFolder) =>
        location switch
        {
            ShortcutLocation.Desktop => desktopFolder,
            ShortcutLocation.StartMenu => ResolveStartMenuFolder(startMenuProgramsFolder) ?? desktopFolder,
            ShortcutLocation.CustomFolder => NormalizeFolder(customFolder),
            ShortcutLocation.AskEachTime => null,
            _ => desktopFolder,
        };
}

public enum LibrarySort
{
    LastPlayed,
    Name,
    Created,
    MostPlayed,
}

/// <summary>Global settings stored as <c>settings.json</c> in the data root (portable with it).</summary>
public sealed class LauncherSettings
{
    public int FormatVersion { get; set; } = 1;
    public bool FirstRunCompleted { get; set; }

    public DownloadSourceKind DownloadSource { get; set; } = DownloadSourceKind.Official;
    public int MaxParallelDownloads { get; set; } = DefaultMaxParallelDownloads;

    public const int DefaultMaxParallelDownloads = 32;

    /// <summary>Show the file being downloaded, file counts, sizes and speed under downloads in progress.</summary>
    public bool ShowDownloadDetails { get; set; } = true;

    public const int DefaultMaxMemoryMb = 4096;

    public int MaxMemoryMb { get; set; } = DefaultMaxMemoryMb;
    public int? MinMemoryMb { get; set; }

    /// <summary>Size each instance's memory from the PC's RAM and its mod count, instead of <see cref="MaxMemoryMb"/>.</summary>
    public bool AutoMemory { get; set; } = true;

    public Launch.JvmPreset JvmPreset { get; set; } = Launch.JvmPreset.Balanced;

    /// <summary>Asked of Windows for the Java executable that runs the game (it's a per-program Windows setting).</summary>
    public Launch.GpuPreference GpuPreference { get; set; } = Launch.GpuPreference.HighPerformance;

    public Launch.GameProcessPriority ProcessPriority { get; set; } = Launch.GameProcessPriority.Normal;
    public string? JvmArguments { get; set; }
    public string? JavaPath { get; set; }
    public bool AutoInstallJava { get; set; } = true;

    /// <summary>Minecraft's own default window size.</summary>
    public const int DefaultWindowWidth = 854, DefaultWindowHeight = 480;

    public int WindowWidth { get; set; } = DefaultWindowWidth;
    public int WindowHeight { get; set; } = DefaultWindowHeight;
    public bool Fullscreen { get; set; }

    public GameStartBehavior OnGameStart { get; set; } = GameStartBehavior.KeepOpen;
    public HomeLoadingStyle HomeLoading { get; set; } = HomeLoadingStyle.Indicator;
    public VersionCardAction VersionCardClick { get; set; } = VersionCardAction.NewInstance;
    public bool CloseToTray { get; set; }
    public GameLogPlace OpenGameLogIn { get; set; } = GameLogPlace.Launcher;

    /// <summary>A launch opens its log (where <see cref="OpenGameLogIn"/> says), to follow it as it goes.</summary>
    public bool ShowLogOnLaunch { get; set; }

    public bool ShowLogOnCrash { get; set; } = true;

    /// <summary>A game's log window closes as the game does; not after a crash, which it explains.</summary>
    public bool CloseLogWindowOnExit { get; set; } = true;

    /// <summary>Remember running games and finished sessions when Fluorite closes or restarts.</summary>
    public bool RememberSessions { get; set; } = true;

    /// <summary>Reattach to games still running when Fluorite starts (live logs, play time, crash analysis, world backups).</summary>
    public bool ReattachRunningGames { get; set; } = true;

    /// <summary>Keep ended sessions and their logs in Activity and each instance's Sessions tab across restarts.</summary>
    public bool RememberFinishedSessions { get; set; } = true;

    public const int DefaultSessionHistoryLimit = 20;
    public const int MinSessionHistoryLimit = 1;
    public const int MaxSessionHistoryLimit = 200;

    /// <summary>Maximum number of finished sessions kept on disk; older ones are removed automatically.</summary>
    public int SessionHistoryLimit { get; set; } = DefaultSessionHistoryLimit;

    public const int DefaultSessionRetentionDays = 14;
    public const int MinSessionRetentionDays = 1;
    public const int MaxSessionRetentionDays = 365;

    /// <summary>Days finished sessions and their logs are kept, 1–365.</summary>
    public int SessionRetentionDays { get; set; } = DefaultSessionRetentionDays;

    /// <summary>Reopen session log windows and the session page that were open when Fluorite closed.</summary>
    public bool RestoreSessionWindows { get; set; } = true;

    /// <summary>A log window's size, in DIPs: as the last one was closed.</summary>
    public const int DefaultLogWindowWidth = 960, DefaultLogWindowHeight = 640;

    public int LogWindowWidth { get; set; } = DefaultLogWindowWidth;
    public int LogWindowHeight { get; set; } = DefaultLogWindowHeight;

    public bool NotifyOnGameExit { get; set; } = true;

    /// <summary>Show the instance being played on Discord (Rich Presence), in builds that have a Discord application. Off until the user turns it on.</summary>
    public bool ShowDiscordPresence { get; set; }

    public LibrarySort LibrarySort { get; set; } = LibrarySort.LastPlayed;

    /// <summary>The Library shows instances as rows instead of cards.</summary>
    public bool LibraryListView { get; set; }

    /// <summary>The export format picked last time (Modrinth, CurseForge, Prism, packwiz), offered first next time.</summary>
    public int LastExportFormat { get; set; }

    /// <summary>The author given to the last export, offered for instances exported for the first time.</summary>
    public string? LastExportAuthor { get; set; }

    /// <summary>
    /// Exported modpacks copy every file in instead of linking mods from Modrinth or CurseForge. Each export can
    /// change it (Advanced).
    /// </summary>
    public bool ExportLocalOnly { get; set; }

    /// <summary>Library groups the user collapsed; "" stands for the ungrouped instances.</summary>
    public List<string> CollapsedGroups { get; set; } = [];

    /// <summary>Groups made with "New group…": kept (as an empty section) until removed, even with no instance in them.</summary>
    public List<string> CreatedGroups { get; set; } = [];

    /// <summary>Groups hidden in the Library: every instance in one counts as hidden, wherever it's listed.</summary>
    public List<string> HiddenGroups { get; set; } = [];

    /// <summary>Hidden itself, or in a hidden group: out of the Library (unless shown), Home, the tray and the jump list.</summary>
    public bool IsHidden(Instances.InstanceManifest manifest) => manifest.Hidden || IsGroupHidden(manifest.Group);

    public bool IsGroupHidden(string? group) =>
        !string.IsNullOrWhiteSpace(group) && HiddenGroups.Contains(group.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>Scan mods for missing dependencies, wrong loader/version, duplicates… before every launch.</summary>
    public bool CheckModsBeforeLaunch { get; set; } = true;

    /// <summary>
    /// Offer Fix for mod problems (in the Mods tab, before launching, after a crash the mods caused): Fluorite looks
    /// for changes that fix them and shows them before making any. Off until turned on.
    /// </summary>
    public bool FixModProblems { get; set; }

    /// <summary>Snapshot an instance's mods, configs and loader setup before updating its mods or modpack.</summary>
    public bool SnapshotBeforeUpdates { get; set; } = true;

    /// <summary>Mark mod loaders that have no build for the chosen Minecraft version (checked online) in loader pickers.</summary>
    public bool ShowLoaderAvailability { get; set; } = true;

    /// <summary>Zip the worlds a play session saved into <c>backups/</c> when the game closes.</summary>
    public bool AutoBackupWorlds { get; set; }

    /// <summary>Automatic backups kept per world; older ones are deleted. Backups made by hand are never deleted.</summary>
    public int AutoBackupsToKeep { get; set; } = 5;

    /// <summary>What deleting an instance for good asks to be typed first.</summary>
    public PermanentDeleteConfirm ConfirmPermanentDelete { get; set; } = PermanentDeleteConfirm.None;

    /// <summary>Where shortcuts created for instances, worlds and servers are stored.</summary>
    public ShortcutLocation ShortcutLocation { get; set; } = ShortcutLocation.Desktop;

    /// <summary>Folder used when <see cref="ShortcutLocation"/> is <see cref="Settings.ShortcutLocation.CustomFolder"/>.</summary>
    public string? ShortcutFolder { get; set; }

    /// <summary>Which icon shortcuts created for instances, worlds and servers use.</summary>
    public ShortcutIconKind ShortcutIcon { get; set; } = ShortcutIconKind.ItemIcon;

    /// <summary>Image or <c>.ico</c> file used when <see cref="ShortcutIcon"/> is <see cref="ShortcutIconKind.CustomIcon"/>.</summary>
    public string? ShortcutIconPath { get; set; }

    /// <summary>Built-in icon key used when <see cref="ShortcutIcon"/> is <see cref="ShortcutIconKind.CustomIcon"/> and no file is chosen.</summary>
    public string? ShortcutIconKey { get; set; }

    /// <summary>What an item shortcut uses when neither the item nor its instance has an icon.</summary>
    public ShortcutIconFallback ShortcutIconFallback { get; set; } = ShortcutIconFallback.LetterTile;

    /// <summary>Mask / frame shape applied to generated shortcut icons.</summary>
    public ShortcutIconShape ShortcutIconShape { get; set; } = ShortcutIconShape.Original;

    /// <summary>Background tile colour behind the shortcut icon (see <see cref="Instances.IconColors"/>); null or transparent for none.</summary>
    public string? ShortcutIconBackground { get; set; }

    public const int MaxShortcutIconPadding = 25;

    /// <summary>Inset padding around the icon inside the tile, as a percentage of icon size (0–25).</summary>
    public int ShortcutIconPadding { get; set; }

    /// <summary>Draw a small Fluorite Launcher badge in the bottom-right corner of non-launcher shortcut icons.</summary>
    public bool ShortcutIconBadge { get; set; }

    /// <summary>Name template for instance shortcuts (e.g. <c>Minecraft {$display_name}</c>); null uses <see cref="ShortcutNameTemplate.DefaultInstance"/>.</summary>
    public string? ShortcutInstanceNameTemplate { get; set; }

    /// <summary>Name template for world shortcuts; null uses <see cref="ShortcutNameTemplate.DefaultWorld"/>.</summary>
    public string? ShortcutWorldNameTemplate { get; set; }

    /// <summary>Name template for server shortcuts; null uses <see cref="ShortcutNameTemplate.DefaultServer"/>.</summary>
    public string? ShortcutServerNameTemplate { get; set; }

    /// <summary>Append <c> (2)</c>, <c> (3)</c>… instead of overwriting when a shortcut with the same filename already exists.</summary>
    public bool ShortcutAvoidOverwrite { get; set; }

    public const int DefaultLogRetentionDays = 14;

    /// <summary>Days Fluorite's own logs (<c>logs/launcher-*.log</c>) are kept, 1–365. Applied when Fluorite starts.</summary>
    public int LogRetentionDays { get; set; } = DefaultLogRetentionDays;

    /// <summary>Platform the Browse page opens with: <c>Modrinth</c> or <c>CurseForge</c>.</summary>
    public string BrowsePlatform { get; set; } = "Modrinth";

    /// <summary>Extra layout roots (official .minecraft, HMCL/PCL, Prism/MultiMC) browsed in place.</summary>
    public List<ExternalRoot> ExternalRoots { get; set; } = [];

    /// <summary>BCP-47 tag (e.g. <c>zh-Hans</c>) or null to follow Windows.</summary>
    public string? Language { get; set; }

    public string Theme { get; set; } = "System";

    /// <summary>
    /// The letter tiles' colour (instances with no icon) unless an instance picks its own: see
    /// <see cref="Instances.IconColors"/>. Null: Fluorite's green.
    /// </summary>
    public string? IconColor { get; set; }

    /// <summary>Saved on every close, whatever <see cref="LauncherWindow"/> is: the other modes use the screen it was on.</summary>
    public WindowPlacement? MainWindow { get; set; }

    public LauncherWindowMode LauncherWindow { get; set; } = LauncherWindowMode.Remember;

    /// <summary>The launcher window's size on a first start, and with <see cref="LauncherWindowMode.Custom"/>; in DIPs (pixels at 100% scale).</summary>
    public const int DefaultLauncherWidth = 1280, DefaultLauncherHeight = 840;

    public const int MinLauncherWidth = 640, MinLauncherHeight = 480;

    public int LauncherWidth { get; set; } = DefaultLauncherWidth;
    public int LauncherHeight { get; set; } = DefaultLauncherHeight;

    /// <summary>Hidden developer-facing options unlocked from Settings › About or <c>--dev</c>.</summary>
    public DeveloperSettings Developer { get; set; } = new();
}

public sealed class WindowPlacement
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }
}

/// <summary>Another launcher's folder whose instances Fluorite shows and launches in place.</summary>
public sealed class ExternalRoot
{
    /// <summary>Short stable id (<c>prism</c>, <c>official</c>, <c>hmcl-2</c>…); prefixes the ids of its instances.</summary>
    public string Id { get; set; } = "";
    public string Path { get; set; } = "";
    public Instances.LayoutKind Kind { get; set; }
    public Instances.OtherLauncher Launcher { get; set; }

    /// <summary>Show its instances in the Library.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Let Fluorite write the launcher's own metadata (Prism/MultiMC <c>instance.cfg</c>/<c>mmc-pack.json</c>). Off by
    /// default: Fluorite's changes then go to a sidecar and the other launcher never sees them.
    /// </summary>
    public bool AllowWriteBack { get; set; }
}

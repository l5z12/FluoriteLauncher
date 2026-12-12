using Fluorite.Core.Nbt;

namespace Fluorite.Core.Worlds;

public enum GameMode
{
    Survival = 0,
    Creative = 1,
    Adventure = 2,
    Spectator = 3,
}

public enum WorldDifficulty
{
    Peaceful = 0,
    Easy = 1,
    Normal = 2,
    Hard = 3,
}

/// <summary>An integer block position in a world (e.g. world spawn).</summary>
public readonly record struct WorldPoint(int X, int Y, int Z);

/// <summary>One dimension stored inside a world folder (Overworld, Nether, The End) and its size on disk.</summary>
public sealed record WorldDimension(string Id, string FolderName, long Size);

/// <summary>Fields of <c>level.dat</c> to update; null properties keep their current value.</summary>
public sealed record WorldSettingsUpdate
{
    public string? Name { get; init; }
    public GameMode? GameMode { get; init; }
    public WorldDifficulty? Difficulty { get; init; }
    public bool? DifficultyLocked { get; init; }
    public bool? CheatsEnabled { get; init; }
    public bool? Hardcore { get; init; }
}

/// <summary>A singleplayer world: a folder under <c>saves/</c> with a <c>level.dat</c>.</summary>
public sealed record WorldInfo
{
    /// <summary>Folder name under <c>saves/</c>; what Quick Play and backups refer to.</summary>
    public required string FolderName { get; init; }

    public required string Path { get; init; }

    /// <summary>The name shown in game (<c>LevelName</c>); the folder name when level.dat has none.</summary>
    public required string Name { get; init; }

    public DateTimeOffset? LastPlayed { get; init; }
    public GameMode? GameMode { get; init; }
    public WorldDifficulty? Difficulty { get; init; }
    public bool DifficultyLocked { get; init; }
    public bool Hardcore { get; init; }
    public bool CheatsEnabled { get; init; }

    /// <summary>Total ticks the world has existed (<c>Data.Time</c>; 20 ticks per second).</summary>
    public long? WorldTicks { get; init; }

    /// <summary>In-game day time in ticks (<c>Data.DayTime</c>; 24,000 ticks per Minecraft day).</summary>
    public long? DayTime { get; init; }

    /// <summary>World spawn coordinates, when present in <c>level.dat</c>.</summary>
    public WorldPoint? Spawn { get; init; }

    /// <summary>Spawn dimension id (1.21.9+, e.g. <c>minecraft:overworld</c>), when present.</summary>
    public string? SpawnDimension { get; init; }

    /// <summary>World generator identifier (e.g. <c>overworld</c>, <c>flat</c>, <c>amplified</c>, <c>large_biomes</c>).</summary>
    public string? Generator { get; init; }

    /// <summary>Minecraft version that last saved it (1.9+), e.g. <c>1.21.4</c>.</summary>
    public string? VersionName { get; init; }

    public int? DataVersion { get; init; }
    public bool IsSnapshot { get; init; }
    public long? Seed { get; init; }

    /// <summary><c>icon.png</c>, when the world has one.</summary>
    public string? IconPath { get; init; }

    /// <summary>Whether <c>level.dat_old</c> exists alongside <c>level.dat</c>.</summary>
    public bool HasOldLevelDat { get; init; }

    /// <summary>Why level.dat couldn't be read; the world is still listed so it can be backed up or deleted.</summary>
    public string? Error { get; init; }

    /// <summary>Reads a world folder; never throws for a bad level.dat (see <see cref="Error"/>).</summary>
    public static WorldInfo Read(string directory)
    {
        var folder = System.IO.Path.GetFileName(directory.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
        var icon = System.IO.Path.Combine(directory, "icon.png");
        var iconPath = File.Exists(icon) ? icon : null;
        var levelDat = System.IO.Path.Combine(directory, "level.dat");
        var hasOldLevelDat = File.Exists(System.IO.Path.Combine(directory, "level.dat_old"));
        NbtCompound data;
        try
        {
            data = NbtFile.Read(levelDat).GetCompound("Data") ?? throw new InvalidDataException("level.dat has no Data compound.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new WorldInfo
            {
                FolderName = folder,
                Path = directory,
                Name = folder,
                IconPath = iconPath,
                HasOldLevelDat = hasOldLevelDat,
                LastPlayed = File.Exists(levelDat) ? File.GetLastWriteTimeUtc(levelDat) : null,
                Error = ex.Message,
            };
        }

        var version = data.GetCompound("Version");
        var lastPlayed = data.GetLong("LastPlayed");
        var (spawn, spawnDimension) = ReadSpawn(data);
        var (difficulty, difficultyLocked, hardcore) = ReadDifficultyAndHardcore(data);
        var externalWorldGen = data.GetCompound("WorldGenSettings") is null && data.GetLong("RandomSeed") is null
            ? TryReadDataCompound(System.IO.Path.Combine(directory, "data", "minecraft", "world_gen_settings.dat"))
            : null;
        var worldGen = data.GetCompound("WorldGenSettings") ?? externalWorldGen;
        var overworldClockTicks = data.GetLong("DayTime") is null || data.GetLong("Time") is null
            ? TryReadDataCompound(System.IO.Path.Combine(directory, "data", "minecraft", "world_clocks.dat"))
                ?.GetCompound("minecraft:overworld")
                ?.GetLong("total_ticks") is { } clockTicks and >= 0 ? clockTicks : (long?)null
            : null;
        var worldTicks = data.GetLong("Time") is { } wt and >= 0 ? wt : overworldClockTicks;
        var dayTime = data.GetLong("DayTime") is { } dt and >= 0 ? dt : overworldClockTicks;

        return new WorldInfo
        {
            FolderName = folder,
            Path = directory,
            Name = data.GetString("LevelName") is { Length: > 0 } name ? name : folder,
            LastPlayed = lastPlayed is > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(lastPlayed.Value) : File.GetLastWriteTimeUtc(levelDat),
            GameMode = data.GetInt("GameType") is { } gt and >= 0 and <= 3 ? (GameMode)gt : null,
            Difficulty = difficulty,
            DifficultyLocked = difficultyLocked,
            Hardcore = hardcore,
            CheatsEnabled = data.GetBool("allowCommands") == true,
            WorldTicks = worldTicks,
            DayTime = dayTime,
            Spawn = spawn,
            SpawnDimension = spawnDimension,
            Generator = ReadGenerator(data, worldGen),
            VersionName = version?.GetString("Name"),
            DataVersion = data.GetInt("DataVersion") ?? version?.GetInt("Id"),
            IsSnapshot = version?.GetBool("Snapshot") == true,
            // 26.x keeps the seed in data/minecraft/world_gen_settings.dat; 1.16–1.21 in WorldGenSettings; older in RandomSeed.
            Seed = worldGen?.GetLong("seed") ?? data.GetLong("RandomSeed"),
            IconPath = iconPath,
            HasOldLevelDat = hasOldLevelDat,
        };
    }

    private static (WorldDifficulty? Difficulty, bool Locked, bool Hardcore) ReadDifficultyAndHardcore(NbtCompound data)
    {
        // 26.x stores difficulty, locked, and hardcore under Data.difficulty_settings.
        if (data.GetCompound("difficulty_settings") is { } settings)
        {
            WorldDifficulty? diff = settings.GetString("difficulty")?.ToLowerInvariant() switch
            {
                "peaceful" => WorldDifficulty.Peaceful,
                "easy" => WorldDifficulty.Easy,
                "normal" => WorldDifficulty.Normal,
                "hard" => WorldDifficulty.Hard,
                _ => null,
            };
            return (diff, settings.GetBool("locked") == true, settings.GetBool("hardcore") == true);
        }
        return (
            data.GetInt("Difficulty") is { } d and >= 0 and <= 3 ? (WorldDifficulty)d : null,
            data.GetBool("DifficultyLocked") == true,
            data.GetBool("hardcore") == true);
    }

    private static NbtCompound? TryReadDataCompound(string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            return NbtFile.Read(path).GetCompound("data");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static (WorldPoint? Spawn, string? Dimension) ReadSpawn(NbtCompound data)
    {
        // 1.21.9+ stores spawn as Data.spawn { pos: [x, y, z], dimension: "minecraft:overworld" }.
        if (data.GetCompound("spawn") is { } modern
            && modern["pos"] is NbtIntArray { Value.Length: >= 3 } pos)
        {
            var span = pos.Value.Span;
            return (new WorldPoint(span[0], span[1], span[2]), modern.GetString("dimension"));
        }
        if (data.GetInt("SpawnX") is { } x && data.GetInt("SpawnY") is { } y && data.GetInt("SpawnZ") is { } z)
            return (new WorldPoint(x, y, z), null);
        return (null, null);
    }

    private static string? ReadGenerator(NbtCompound data, NbtCompound? worldGen)
    {
        var generator = worldGen
            ?.GetCompound("dimensions")
            ?.GetCompound("minecraft:overworld")
            ?.GetCompound("generator");
        if (generator is not null)
        {
            var type = StripMinecraftNamespace(generator.GetString("type"));
            if (type is "flat" or "debug")
                return type;
            if (StripMinecraftNamespace(generator.GetString("settings")) is { Length: > 0 } settings)
                return settings;
            if (type is { Length: > 0 })
                return type;
        }
        return data.GetString("generatorName") is { Length: > 0 } legacy ? legacy : null;
    }

    private static string? StripMinecraftNamespace(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        return value.StartsWith("minecraft:", StringComparison.OrdinalIgnoreCase) ? value["minecraft:".Length..] : value;
    }
}

/// <summary>A world backup zip in <c>backups/</c>, named like Minecraft's own "Make Backup": <c>yyyy-MM-dd_HH-mm-ss_&lt;folder&gt;.zip</c>.</summary>
public sealed record WorldBackup(string Path, string WorldFolder, DateTimeOffset Created, long Size)
{
    public string FileName => System.IO.Path.GetFileName(Path);

    /// <summary>Made after a play session (pruned to the configured count), not by the user.</summary>
    public bool IsAutomatic { get; init; }
}

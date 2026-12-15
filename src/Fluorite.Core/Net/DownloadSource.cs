namespace Fluorite.Core.Net;

public enum DownloadSourceKind
{
    /// <summary>Official upstream hosts first, BMCLAPI as fallback.</summary>
    Official,

    /// <summary>BMCLAPI mirror first, official as fallback.</summary>
    Bmclapi,

    /// <summary>Order decided by a speed test (see <see cref="MirrorTable.Prefer"/>).</summary>
    Auto,
}

/// <summary>
/// Rewrites upstream URLs to mirror URLs and yields candidate URLs in preference order.
/// Every download carries all candidates so a 404/hash mismatch on one source falls back to the next.
/// </summary>
public sealed class MirrorTable
{
    public const string DefaultBmclapiBase = "https://bmclapi2.bangbang93.com";
    public const string DefaultMcimBase = "https://mod.mcimirror.top";

    private static (string From, string To)[] BuildRules(string bmcl, string mcim) =>
    [
        ("https://piston-meta.mojang.com", bmcl),
        ("https://piston-data.mojang.com", bmcl),
        ("https://launchermeta.mojang.com", bmcl),
        ("https://launcher.mojang.com", bmcl),
        ("https://libraries.minecraft.net", bmcl + "/maven"),
        ("https://resources.download.minecraft.net", bmcl + "/assets"),
        ("https://files.minecraftforge.net/maven", bmcl + "/maven"),
        ("https://maven.minecraftforge.net", bmcl + "/maven"),
        ("https://maven.neoforged.net/releases", bmcl + "/maven"),
        ("https://maven.fabricmc.net", bmcl + "/maven"),
        ("https://meta.fabricmc.net", bmcl + "/fabric-meta"),
        ("https://maven.quiltmc.org/repository/release", bmcl + "/maven"),
        ("https://authlib-injector.yushi.moe", bmcl + "/mirrors/authlib-injector"),

        // Content platforms via MCIM (mod.mcimirror.top), the community mirror of Modrinth/CurseForge for users in China.
        ("https://api.modrinth.com", mcim + "/modrinth"),
        ("https://cdn.modrinth.com", mcim),
        ("https://api.curseforge.com", mcim + "/curseforge"),
        ("https://edge.forgecdn.net", mcim),
        ("https://mediafilez.forgecdn.net", mcim),
    ];

    private static readonly (string From, string To)[] s_defaultRules = BuildRules(DefaultBmclapiBase, DefaultMcimBase);
    private readonly (string From, string To)[] _rules;

    // Dead or moved upstream hosts that should always be rewritten, regardless of source.
    private static readonly (string From, string To)[] s_canonical =
    [
        ("http://files.minecraftforge.net/maven", "https://maven.minecraftforge.net"),
        ("https://files.minecraftforge.net/maven", "https://maven.minecraftforge.net"),
        ("http://", "https://"),
    ];

    public MirrorTable(DownloadSourceKind kind, string? bmclapiBase = null, string? mcimBase = null)
    {
        Kind = kind;
        BmclapiBase = Settings.DeveloperSettings.NormalizeHttpUrl(bmclapiBase) ?? DefaultBmclapiBase;
        McimBase = Settings.DeveloperSettings.NormalizeHttpUrl(mcimBase) ?? DefaultMcimBase;
        _rules = BmclapiBase == DefaultBmclapiBase && McimBase == DefaultMcimBase
            ? s_defaultRules
            : BuildRules(BmclapiBase, McimBase);
    }

    public DownloadSourceKind Kind { get; }
    public string BmclapiBase { get; }
    public string McimBase { get; }

    /// <summary>For <see cref="DownloadSourceKind.Auto"/>: whether the mirror won the speed test.</summary>
    public bool Prefer { get; set; }

    public static MirrorTable Official { get; } = new(DownloadSourceKind.Official);

    public IReadOnlyList<Uri> Candidates(string url)
    {
        var canonical = Canonicalize(url);
        var mirrored = RewriteMirror(canonical, _rules);
        var original = new Uri(canonical);
        if (mirrored is null)
            return [original];

        var mirrorFirst = Kind == DownloadSourceKind.Bmclapi || (Kind == DownloadSourceKind.Auto && Prefer);
        return mirrorFirst ? [mirrored, original] : [original, mirrored];
    }

    public static string Canonicalize(string url)
    {
        foreach (var (from, to) in s_canonical)
        {
            if (url.StartsWith(from, StringComparison.OrdinalIgnoreCase))
            {
                // Only upgrade http→https for hosts known to support it.
                if (from == "http://" && !IsKnownHttpsHost(url))
                    continue;
                return to + url[from.Length..];
            }
        }
        return url;
    }

    private static bool IsKnownHttpsHost(string url) =>
        url.Contains("minecraft.net", StringComparison.OrdinalIgnoreCase)
        || url.Contains("mojang.com", StringComparison.OrdinalIgnoreCase)
        || url.Contains("minecraftforge.net", StringComparison.OrdinalIgnoreCase)
        || url.Contains("fabricmc.net", StringComparison.OrdinalIgnoreCase);

    public static Uri? ToBmclapi(string url) => RewriteMirror(url, s_defaultRules);

    private static Uri? RewriteMirror(string url, (string From, string To)[] rules)
    {
        foreach (var (from, to) in rules)
        {
            if (url.StartsWith(from, StringComparison.OrdinalIgnoreCase))
                return new Uri(to + url[from.Length..]);
        }
        return null;
    }
}

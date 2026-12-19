using Fluorite.Core.Versions;

namespace Fluorite.Core.News;

/// <summary>Release channel filter for browsing patch notes.</summary>
public enum PatchNoteChannel
{
    All,
    Release,
    Snapshot,
    Old,
}

/// <summary>Where patch-notes content is fetched from.</summary>
public enum PatchNotesSource
{
    /// <summary>Best available source: Mojang Launcher, then feedback.minecraft.net, then Minecraft Wiki.</summary>
    Auto,
    /// <summary>Mojang's official launcher feed (<c>launchercontent.mojang.com</c>).</summary>
    MojangLauncher,
    /// <summary>Mojang's official Help Center changelogs (<c>feedback.minecraft.net</c>).</summary>
    MojangFeedback,
    /// <summary>Minecraft Wiki (<c>minecraft.wiki</c> / <c>zh.minecraft.wiki</c>).</summary>
    MinecraftWiki,
}

/// <summary>
/// A Minecraft version in the patch-notes catalog, pairing a manifest version with Mojang's official launcher patch
/// note entry when one exists (1.13 onward). Older or unindexed versions still appear with their metadata and links.
/// </summary>
public sealed class VersionPatchNote
{
    public required string VersionId { get; init; }
    public required string Title { get; init; }
    public required string Type { get; init; }
    public DateTimeOffset? Date { get; init; }
    public string? ShortText { get; init; }
    public PatchNoteEntry? Entry { get; init; }

    public bool HasOfficialNotes => Entry is { ContentPath.Length: > 0 };
    public bool IsHistorical => Type is VersionTypes.OldBeta or VersionTypes.OldAlpha;
}

/// <summary>Merges Minecraft's version manifest with Mojang's patch-notes feed and filters/searches across any version.</summary>
public static class PatchNoteCatalog
{
    public static IReadOnlyList<VersionPatchNote> Build(
        IReadOnlyList<VersionManifestEntry>? manifestVersions,
        IReadOnlyList<PatchNoteEntry>? patchNotes)
    {
        var notesByVersion = new Dictionary<string, PatchNoteEntry>(StringComparer.OrdinalIgnoreCase);
        var extraNotes = new List<PatchNoteEntry>();
        if (patchNotes is not null)
        {
            foreach (var note in patchNotes)
            {
                if (note is null)
                    continue;
                if (!string.IsNullOrWhiteSpace(note.Version))
                {
                    if (!notesByVersion.TryAdd(note.Version, note))
                        continue;
                }
                else if (!string.IsNullOrWhiteSpace(note.Id))
                {
                    extraNotes.Add(note);
                }
            }
        }

        var items = new List<VersionPatchNote>();
        var seenVersions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matchedNotes = new HashSet<PatchNoteEntry>(ReferenceEqualityComparer.Instance);

        if (manifestVersions is not null)
        {
            foreach (var v in manifestVersions)
            {
                if (v is null || string.IsNullOrWhiteSpace(v.Id) || !seenVersions.Add(v.Id))
                    continue;
                notesByVersion.TryGetValue(v.Id, out var note);
                if (note is not null)
                    matchedNotes.Add(note);
                items.Add(new VersionPatchNote
                {
                    VersionId = v.Id,
                    Title = !string.IsNullOrWhiteSpace(note?.Title) ? note.Title : $"Minecraft {v.Id}",
                    Type = NormalizeType(v.Type, note?.Type),
                    Date = note?.Date ?? v.ParsedReleaseTime,
                    ShortText = note?.ShortText,
                    Entry = note,
                });
            }
        }

        // Include any patch notes whose version wasn't in the manifest (e.g. manifest unavailable offline).
        if (patchNotes is not null)
        {
            foreach (var note in patchNotes)
            {
                if (note is null || matchedNotes.Contains(note))
                    continue;
                var version = !string.IsNullOrWhiteSpace(note.Version) ? note.Version : note.Id;
                if (string.IsNullOrWhiteSpace(version) || !seenVersions.Add(version))
                    continue;
                items.Add(new VersionPatchNote
                {
                    VersionId = version,
                    Title = !string.IsNullOrWhiteSpace(note.Title) ? note.Title : $"Minecraft {version}",
                    Type = NormalizeType(note.Type, null),
                    Date = note.Date,
                    ShortText = note.ShortText,
                    Entry = note,
                });
            }
        }

        foreach (var note in extraNotes)
        {
            if (!seenVersions.Add(note.Id))
                continue;
            items.Add(new VersionPatchNote
            {
                VersionId = note.Id,
                Title = !string.IsNullOrWhiteSpace(note.Title) ? note.Title : $"Minecraft {note.Id}",
                Type = NormalizeType(note.Type, null),
                Date = note.Date,
                ShortText = note.ShortText,
                Entry = note,
            });
        }

        return [.. items.OrderByDescending(i => i.Date ?? DateTimeOffset.MinValue)];
    }

    public static VersionPatchNote? Find(IReadOnlyList<VersionPatchNote> catalog, string? versionOrEntryId)
    {
        if (string.IsNullOrWhiteSpace(versionOrEntryId))
            return null;
        var key = versionOrEntryId.Trim();
        return catalog.FirstOrDefault(v => string.Equals(v.VersionId, key, StringComparison.OrdinalIgnoreCase))
            ?? catalog.FirstOrDefault(v => v.Entry is not null && string.Equals(v.Entry.Id, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Creates an ad-hoc entry for a version not present in either the manifest or patch-notes feed.</summary>
    public static VersionPatchNote ForUnknownVersion(string versionId)
    {
        var id = versionId.Trim();
        return new VersionPatchNote
        {
            VersionId = id,
            Title = $"Minecraft {id}",
            Type = InferType(id),
        };
    }

    public static IReadOnlyList<VersionPatchNote> Filter(
        IReadOnlyList<VersionPatchNote> catalog,
        PatchNoteChannel channel,
        bool officialOnly,
        string? query)
    {
        var trimmed = query?.Trim() ?? "";
        var tokens = trimmed.Length > 0
            ? trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];

        var matches = new List<VersionPatchNote>();
        VersionPatchNote? exact = null;

        foreach (var item in catalog)
        {
            if (officialOnly && !item.HasOfficialNotes)
                continue;
            if (!MatchesChannel(item, channel))
                continue;
            if (tokens.Length > 0 && !MatchesTokens(item, tokens))
                continue;

            if (trimmed.Length > 0 && exact is null && string.Equals(item.VersionId, trimmed, StringComparison.OrdinalIgnoreCase))
                exact = item;
            else
                matches.Add(item);
        }

        if (exact is not null)
            matches.Insert(0, exact);
        return matches;
    }

    /// <summary>
    /// Concrete patch-notes sources to try in order for a version, given the user's preferred
    /// <paramref name="source"/>. When an explicit source is chosen, only that source is tried.
    /// </summary>
    public static IReadOnlyList<PatchNotesSource> ResolveSourceOrder(
        PatchNotesSource source,
        bool hasOfficialLauncherNotes,
        bool skipFeedbackInAuto)
    {
        switch (source)
        {
            case PatchNotesSource.MojangLauncher:
                return hasOfficialLauncherNotes ? [PatchNotesSource.MojangLauncher] : [];
            case PatchNotesSource.MojangFeedback:
                return [PatchNotesSource.MojangFeedback];
            case PatchNotesSource.MinecraftWiki:
                return [PatchNotesSource.MinecraftWiki];
            default:
            {
                var order = new List<PatchNotesSource>(3);
                if (hasOfficialLauncherNotes)
                    order.Add(PatchNotesSource.MojangLauncher);
                if (!skipFeedbackInAuto)
                    order.Add(PatchNotesSource.MojangFeedback);
                order.Add(PatchNotesSource.MinecraftWiki);
                return order;
            }
        }
    }

    private static readonly string[] s_queryPrefixes =
    [
        "patch notes", "patch note", "patchnotes", "patchnote",
        "release notes", "release note",
        "changelogs", "changelog",
        "更新日志", "更新说明",
    ];

    private static readonly string[] s_fillerPrefixes =
    [
        "for ", "of ", "minecraft ", "mc ",
    ];

    /// <summary>
    /// Extracts the version or search target from an explicit patch-notes command palette query such as
    /// <c>"patch notes 1.21.11"</c>, <c>"changelog 24w33a"</c>, <c>"1.21.11 patch notes"</c>, or <c>"更新日志 1.21.11"</c>.
    /// </summary>
    public static bool TryParseQuery(string? query, out string target)
    {
        target = "";
        if (string.IsNullOrWhiteSpace(query))
            return false;

        var trimmed = query.Trim();
        string? remainder = null;

        foreach (var prefix in s_queryPrefixes)
        {
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var rest = trimmed[prefix.Length..];
                if (rest.Length == 0)
                    return false;
                // Require a separator after ASCII prefixes ("patch notes 1.21"), allow direct adjacency for CJK ("更新日志1.21").
                if (IsAscii(prefix[^1]) && !IsQuerySeparator(rest[0]))
                    continue;
                remainder = rest.TrimStart(' ', ':', '：', '-', '/');
                break;
            }
            if (trimmed.EndsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var head = trimmed[..^prefix.Length];
                if (head.Length == 0)
                    return false;
                if (IsAscii(prefix[0]) && !IsQuerySeparator(head[^1]))
                    continue;
                remainder = head.TrimEnd(' ', ':', '：', '-', '/');
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(remainder))
            return false;

        // Strip optional filler words like "patch notes for minecraft 1.21.11" -> "1.21.11".
        var cleaned = remainder.Trim();
        bool stripped;
        do
        {
            stripped = false;
            foreach (var filler in s_fillerPrefixes)
            {
                if (cleaned.StartsWith(filler, StringComparison.OrdinalIgnoreCase) && cleaned.Length > filler.Length)
                {
                    cleaned = cleaned[filler.Length..].TrimStart();
                    stripped = true;
                }
            }
        } while (stripped);

        if (cleaned.Length == 0)
            return false;

        target = cleaned;
        return true;
    }

    private static bool IsAscii(char c) => c < 128;

    private static bool IsQuerySeparator(char c) => c is ' ' or ':' or '：' or '-' or '/';

    private static bool MatchesChannel(VersionPatchNote item, PatchNoteChannel channel) => channel switch
    {
        PatchNoteChannel.Release => item.Type == VersionTypes.Release,
        PatchNoteChannel.Snapshot => item.Type == VersionTypes.Snapshot,
        PatchNoteChannel.Old => item.IsHistorical,
        _ => true,
    };

    private static bool MatchesTokens(VersionPatchNote item, string[] tokens)
    {
        foreach (var token in tokens)
        {
            if (item.VersionId.Contains(token, StringComparison.OrdinalIgnoreCase))
                continue;
            if (item.Title.Contains(token, StringComparison.OrdinalIgnoreCase))
                continue;
            if (item.ShortText is not null && item.ShortText.Contains(token, StringComparison.OrdinalIgnoreCase))
                continue;
            return false;
        }
        return true;
    }

    private static string NormalizeType(string? primary, string? fallback)
    {
        var value = !string.IsNullOrWhiteSpace(primary) ? primary : fallback;
        if (string.Equals(value, VersionTypes.Release, StringComparison.OrdinalIgnoreCase))
            return VersionTypes.Release;
        if (string.Equals(value, VersionTypes.Snapshot, StringComparison.OrdinalIgnoreCase))
            return VersionTypes.Snapshot;
        if (string.Equals(value, VersionTypes.OldBeta, StringComparison.OrdinalIgnoreCase))
            return VersionTypes.OldBeta;
        if (string.Equals(value, VersionTypes.OldAlpha, StringComparison.OrdinalIgnoreCase))
            return VersionTypes.OldAlpha;
        return VersionTypes.Release;
    }

    private static string InferType(string versionId)
    {
        if (versionId.StartsWith('b') && versionId.Length > 1 && char.IsDigit(versionId[1]))
            return VersionTypes.OldBeta;
        if ((versionId.StartsWith('a') && versionId.Length > 1 && char.IsDigit(versionId[1]))
            || (versionId.StartsWith('c') && versionId.Length > 1 && char.IsDigit(versionId[1]))
            || versionId.StartsWith("inf-", StringComparison.OrdinalIgnoreCase)
            || versionId.StartsWith("rd-", StringComparison.OrdinalIgnoreCase))
            return VersionTypes.OldAlpha;
        if (versionId.Contains('-', StringComparison.Ordinal) || versionId.Contains('w', StringComparison.OrdinalIgnoreCase))
            return VersionTypes.Snapshot;
        return VersionTypes.Release;
    }
}

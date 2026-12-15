using System.Text;
using Fluorite.Core.Launch;

namespace Fluorite.Core;

/// <summary>Parsed fields from the <c>[InternetShortcut]</c> section of a Windows <c>.url</c> file.</summary>
public sealed record UrlShortcutData(string? Url, string? IconFile, int? IconIndex);

/// <summary>Parsed target of a <c>fluorite://launch/&lt;uuid|id&gt;[?world=…|?server=…]</c> shortcut URL.</summary>
public sealed record FluoriteShortcutTarget(string InstanceTarget, QuickPlay? QuickPlay);

/// <summary>Validation outcome when renaming a <c>.url</c> shortcut file within its folder.</summary>
public enum ShortcutRenameValidation
{
    Ok,
    Empty,
    Unchanged,
    AlreadyExists,
}

/// <summary>Reads Windows <c>.url</c> Internet Shortcut files and validates safe in-folder renames.</summary>
public static class UrlShortcutFile
{
    public const string Scheme = "fluorite";
    public const string Extension = ".url";

    /// <summary>
    /// Parses the <c>[InternetShortcut]</c> section of a <c>.url</c> file, preserving literal Windows paths
    /// (including backslashes) in <c>IconFile</c> and <c>URL</c>.
    /// </summary>
    public static UrlShortcutData Parse(string content)
    {
        string? url = null;
        string? iconFile = null;
        int? iconIndex = null;

        var inSection = false;
        var span = content.AsSpan();
        if (span.Length > 0 && span[0] == '\uFEFF')
            span = span[1..];

        foreach (var rawLine in span.EnumerateLines())
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] is ';' or '#')
                continue;

            if (line[0] == '[' && line[^1] == ']')
            {
                inSection = line[1..^1].Trim().Equals("InternetShortcut", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inSection)
                continue;

            var eq = line.IndexOf('=');
            if (eq <= 0)
                continue;

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (key.Equals("URL", StringComparison.OrdinalIgnoreCase))
            {
                url = value.Length > 0 ? value.ToString() : null;
            }
            else if (key.Equals("IconFile", StringComparison.OrdinalIgnoreCase))
            {
                iconFile = value.Length > 0 ? value.ToString() : null;
            }
            else if (key.Equals("IconIndex", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsedIndex))
            {
                iconIndex = parsedIndex;
            }
        }

        return new UrlShortcutData(url, iconFile, iconIndex);
    }

    /// <summary>Reads and parses a <c>.url</c> file from disk, returning <c>false</c> if it cannot be read.</summary>
    public static bool TryRead(string filePath, out UrlShortcutData data)
    {
        try
        {
            data = Parse(File.ReadAllText(filePath, Encoding.UTF8));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            data = new UrlShortcutData(null, null, null);
            return false;
        }
    }

    /// <summary>Parses a <c>fluorite://launch/&lt;uuid|id&gt;[?world=…|?server=…]</c> URL.</summary>
    public static bool TryParseLaunchUrl(string? url, out FluoriteShortcutTarget target)
    {
        target = default!;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return false;
        if (!uri.Scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase)
            || !uri.Host.Equals("launch", StringComparison.OrdinalIgnoreCase))
            return false;

        var instanceTarget = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'));
        if (string.IsNullOrWhiteSpace(instanceTarget))
            return false;

        string? world = null;
        string? server = null;
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
                continue;
            var key = Uri.UnescapeDataString(part[..eq]);
            var val = Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
            if (key.Equals("world", StringComparison.OrdinalIgnoreCase))
                world = val;
            else if (key.Equals("server", StringComparison.OrdinalIgnoreCase))
                server = val;
        }

        QuickPlay? quickPlay = !string.IsNullOrWhiteSpace(world)
            ? new QuickPlay(QuickPlayKind.Singleplayer, world)
            : !string.IsNullOrWhiteSpace(server)
                ? new QuickPlay(QuickPlayKind.Multiplayer, server.Trim())
                : null;

        target = new FluoriteShortcutTarget(instanceTarget, quickPlay);
        return true;
    }

    /// <summary>Computes the sanitized target <c>.url</c> path for renaming <paramref name="currentPath"/> within its folder.</summary>
    public static string ResolveRenamePath(string currentPath, string newName)
    {
        var dir = Path.GetDirectoryName(currentPath) ?? "";
        var fileName = FileNames.Safe(newName, "Shortcut") + Extension;
        return Path.Combine(dir, fileName);
    }

    /// <summary>
    /// Computes a unique <c>.url</c> file path in <paramref name="folder"/> for <paramref name="displayName"/>,
    /// appending <c> (2)</c>, <c> (3)</c>, … when <paramref name="fileExists"/> reports a collision.
    /// </summary>
    public static string ResolveUniquePath(string folder, string displayName, Func<string, bool> fileExists)
    {
        var stem = FileNames.Safe(displayName, "Shortcut");
        var candidate = Path.Combine(folder, stem + Extension);
        if (!fileExists(candidate))
            return candidate;

        for (var i = 2; i < 10_000; i++)
        {
            candidate = Path.Combine(folder, AppendSuffix(stem, $" ({i})") + Extension);
            if (!fileExists(candidate))
                return candidate;
        }
        return Path.Combine(folder, AppendSuffix(stem, "-" + Guid.NewGuid().ToString("N")[..8]) + Extension);
    }

    private static string AppendSuffix(string stem, string suffix)
    {
        var maxStem = Math.Max(1, FileNames.DefaultMaxLength - suffix.Length);
        var trimmedStem = stem.Length > maxStem ? stem[..maxStem].TrimEnd('.', ' ') : stem;
        if (trimmedStem.Length == 0)
            trimmedStem = "Shortcut";
        return trimmedStem + suffix;
    }

    /// <summary>
    /// Validates renaming <paramref name="currentPath"/> to <paramref name="newName"/>. Case-only renames are allowed
    /// even though Windows filesystems treat both paths as existing.
    /// </summary>
    public static ShortcutRenameValidation ValidateRename(
        string currentPath,
        string? newName,
        Func<string, bool> fileExists,
        out string targetPath)
    {
        targetPath = "";
        if (string.IsNullOrWhiteSpace(newName))
            return ShortcutRenameValidation.Empty;

        targetPath = ResolveRenamePath(currentPath, newName);
        if (string.Equals(currentPath, targetPath, StringComparison.Ordinal))
            return ShortcutRenameValidation.Unchanged;

        var sameIgnoreCase = string.Equals(currentPath, targetPath, StringComparison.OrdinalIgnoreCase);
        if (!sameIgnoreCase && fileExists(targetPath))
            return ShortcutRenameValidation.AlreadyExists;

        return ShortcutRenameValidation.Ok;
    }
}

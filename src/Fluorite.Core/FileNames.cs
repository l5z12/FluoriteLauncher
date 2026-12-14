using System.Text;
using System.Text.RegularExpressions;

namespace Fluorite.Core;

/// <summary>Turns arbitrary display labels into valid Windows file or folder names.</summary>
public static partial class FileNames
{
    public const int DefaultMaxLength = 120;

    /// <summary>
    /// Replaces invalid filename characters, strips trailing dots/spaces, avoids Windows reserved device names
    /// (<c>CON</c>, <c>NUL</c>, <c>COM1</c>…), and substitutes <paramref name="fallback"/> if nothing remains.
    /// </summary>
    public static string Safe(string name, string fallback, int maxLength = DefaultMaxLength)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var trimmed = name.Trim();
        var sb = new StringBuilder(trimmed.Length);
        foreach (var c in trimmed)
            sb.Append(invalid.Contains(c) ? '_' : c);
        var safe = sb.ToString().TrimEnd('.', ' ');
        if (safe.Length == 0)
            safe = fallback;
        if (ReservedNameRegex().IsMatch(safe))
            safe = "_" + safe + "_";
        return safe.Length > maxLength ? safe[..maxLength] : safe;
    }

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\..*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex ReservedNameRegex();
}

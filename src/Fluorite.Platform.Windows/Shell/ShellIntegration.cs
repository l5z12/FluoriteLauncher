using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Fluorite.Core;
using Microsoft.Win32;

namespace Fluorite.Platform.Windows.Shell;

[SupportedOSPlatform("windows")]
public static partial class ShellIntegration
{
    public const string Scheme = "fluorite";
    public const string ConfigTemplateProgId = "FluoriteLauncher.ConfigTemplate";
    public const string ModpackProgId = "FluoriteLauncher.Modpack";
    public const string ModpackFileExtension = ".mrpack";

    private const uint SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNF_IDLIST = 0x0000;

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(uint wEventId, uint uFlags, nint dwItem1, nint dwItem2);

    /// <summary>
    /// Unpackaged builds register <c>fluorite://</c> per user (HKCU, no elevation). Packaged builds declare the protocol
    /// in the MSIX manifest instead, so this is a no-op there.
    /// </summary>
    public static void EnsureProtocolRegistered(string exePath)
    {
        if (PackageInfo.HasPackageIdentity)
            return;
        using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{Scheme}");
        key.SetValue("", "URL:Fluorite Launcher");
        key.SetValue("URL Protocol", "");
        using (var icon = key.CreateSubKey("DefaultIcon"))
            icon.SetValue("", $"\"{exePath}\",0");
        using var command = key.CreateSubKey(@"shell\open\command");
        command.SetValue("", $"\"{exePath}\" \"%1\"");
    }

    /// <summary>
    /// Unpackaged builds register <c>.flconfig</c> and <c>.mrpack</c> per user (HKCU, no elevation) so double-clicking
    /// opens Fluorite and Explorer shows their icons. Packaged builds declare the file associations in the MSIX
    /// manifest instead, so this is a no-op there.
    /// </summary>
    public static void EnsureFileAssociationsRegistered(string exePath)
    {
        if (PackageInfo.HasPackageIdentity || string.IsNullOrWhiteSpace(exePath))
            return;

        var changed = RegisterConfigTemplateAssociation(exePath);
        changed |= RegisterModpackAssociation(exePath);

        if (changed)
            SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, 0, 0);
    }

    private static bool RegisterConfigTemplateAssociation(string exePath)
    {
        var changed = false;
        using (var extKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{Core.Settings.ConfigTemplateEngine.FileExtension}"))
        {
            changed |= SetIfChanged(extKey, "", ConfigTemplateProgId);
            changed |= SetIfChanged(extKey, "Content Type", "application/json");
            changed |= SetIfChanged(extKey, "PerceivedType", "text");
            using var openWith = extKey.CreateSubKey("OpenWithProgids");
            changed |= SetIfChanged(openWith, ConfigTemplateProgId, "");
        }
        changed |= RegisterProgId(exePath, ConfigTemplateProgId, "Fluorite Config Template", "ConfigTemplateIcon.ico");
        return changed;
    }

    private static bool RegisterModpackAssociation(string exePath)
    {
        var changed = false;
        using (var extKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ModpackFileExtension}"))
        {
            // Only claim the default handler if none is set (or it is already ours), so we don't hijack another launcher.
            var existing = extKey.GetValue("") as string;
            if (string.IsNullOrEmpty(existing) || string.Equals(existing, ModpackProgId, StringComparison.Ordinal))
                changed |= SetIfChanged(extKey, "", ModpackProgId);
            if (extKey.GetValue("Content Type") is null)
                changed |= SetIfChanged(extKey, "Content Type", "application/x-modrinth-modpack+zip");
            if (extKey.GetValue("PerceivedType") is null)
                changed |= SetIfChanged(extKey, "PerceivedType", "compressed");
            using var openWith = extKey.CreateSubKey("OpenWithProgids");
            changed |= SetIfChanged(openWith, ModpackProgId, "");
        }
        changed |= RegisterProgId(exePath, ModpackProgId, "Modrinth Modpack", "ModpackIcon.ico");
        return changed;
    }

    private static bool RegisterProgId(string exePath, string progId, string displayName, string iconFileName)
    {
        var changed = false;
        using var progKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{progId}");
        changed |= SetIfChanged(progKey, "", displayName);
        var assetIco = Path.GetDirectoryName(exePath) is { Length: > 0 } dir
            ? Path.Combine(dir, "Assets", iconFileName)
            : null;
        var iconValue = assetIco is not null && File.Exists(assetIco) ? $"\"{assetIco}\",0" : $"\"{exePath}\",0";
        using (var icon = progKey.CreateSubKey("DefaultIcon"))
            changed |= SetIfChanged(icon, "", iconValue);
        using (var command = progKey.CreateSubKey(@"shell\open\command"))
            changed |= SetIfChanged(command, "", $"\"{exePath}\" \"%1\"");
        return changed;
    }

    private static bool SetIfChanged(RegistryKey key, string name, string value)
    {
        if (string.Equals(key.GetValue(name) as string, value, StringComparison.Ordinal))
            return false;
        key.SetValue(name, value);
        return true;
    }

    /// <summary>Turns a display label into a valid Windows shortcut file stem (without <c>.url</c>).</summary>
    public static string SafeShortcutFileName(string displayName) => FileNames.Safe(displayName, "Shortcut");

    /// <summary>Writes an Internet Shortcut (.url) into <paramref name="folder"/> — works for packaged apps, unlike .lnk files pointing into WindowsApps.</summary>
    /// <returns>The path of the created file.</returns>
    public static string CreateUrlShortcut(string folder, string displayName, Uri target, string? iconPath) =>
        CreateUrlShortcutAt(Path.Combine(folder, SafeShortcutFileName(displayName) + ".url"), target, iconPath);

    /// <summary>Writes an Internet Shortcut (.url) to <paramref name="filePath"/>, creating its folder if needed.</summary>
    /// <returns>The path of the created file.</returns>
    public static string CreateUrlShortcutAt(string filePath, Uri target, string? iconPath)
    {
        if (Path.GetDirectoryName(filePath) is { Length: > 0 } dir)
            Directory.CreateDirectory(dir);

        var sb = new StringBuilder();
        sb.AppendLine("[InternetShortcut]");
        sb.Append("URL=").AppendLine(target.AbsoluteUri);
        if (iconPath is not null)
        {
            sb.Append("IconFile=").AppendLine(iconPath);
            sb.AppendLine("IconIndex=0");
        }
        AtomicFile.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
        return filePath;
    }
}

using System.Runtime.Versioning;
using System.Text;
using Fluorite.Core;
using Microsoft.Win32;

namespace Fluorite.Platform.Windows.Shell;

[SupportedOSPlatform("windows")]
public static class ShellIntegration
{
    public const string Scheme = "fluorite";
    public const string ConfigTemplateProgId = "FluoriteLauncher.ConfigTemplate";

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
    /// Unpackaged builds register <c>.flconfig</c> per user (HKCU, no elevation) so double-clicking opens Fluorite.
    /// Packaged builds declare the file association in the MSIX manifest instead, so this is a no-op there.
    /// </summary>
    public static void EnsureConfigTemplateAssociationRegistered(string exePath)
    {
        if (PackageInfo.HasPackageIdentity || string.IsNullOrWhiteSpace(exePath))
            return;
        using (var extKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{Core.Settings.ConfigTemplateEngine.FileExtension}"))
        {
            extKey.SetValue("", ConfigTemplateProgId);
            extKey.SetValue("Content Type", "application/json");
            extKey.SetValue("PerceivedType", "text");
        }
        using var progKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ConfigTemplateProgId}");
        progKey.SetValue("", "Fluorite Config Template");
        var templateIco = Path.GetDirectoryName(exePath) is { Length: > 0 } dir
            ? Path.Combine(dir, "Assets", "ConfigTemplateIcon.ico")
            : null;
        using (var icon = progKey.CreateSubKey("DefaultIcon"))
            icon.SetValue("", templateIco is not null && File.Exists(templateIco) ? $"\"{templateIco}\",0" : $"\"{exePath}\",0");
        using var command = progKey.CreateSubKey(@"shell\open\command");
        command.SetValue("", $"\"{exePath}\" \"%1\"");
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

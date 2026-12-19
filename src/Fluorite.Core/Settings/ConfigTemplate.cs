using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Fluorite.Core.Instances;
using Fluorite.Core.Json;

namespace Fluorite.Core.Settings;

[Flags]
public enum ConfigOptionTraits
{
    None = 0,

    /// <summary>Changing this setting takes effect after restarting Fluorite.</summary>
    RequiresRestart = 1 << 0,

    /// <summary>Security/trust-sensitive setting when importing/applying (code execution, commands, proxies, auth/API overrides, external folders).</summary>
    Sensitive = 1 << 1,

    /// <summary>Sensitive on import only when turned on (<c>true</c>), e.g. enabling Developer options or JDWP.</summary>
    SensitiveWhenEnabled = 1 << 2,

    /// <summary>Runtime/UI state omitted when exporting non-default launcher settings as a shareable template.</summary>
    Ephemeral = 1 << 3,

    /// <summary>May hold personal credentials, API keys, or private environment data when exporting to share.</summary>
    MayContainSecrets = 1 << 4,
}

/// <summary>
/// Declarative metadata for config template diffing, export filtering, safety warnings, and localized UI labels.
/// Attached directly to properties on <see cref="LauncherSettings"/>, <see cref="DeveloperSettings"/>, and
/// <see cref="InstanceSettings"/> so metadata stays alongside each setting instead of in parallel key tables.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ConfigOptionAttribute : Attribute
{
    public ConfigOptionAttribute(string? labelKey = null) => LabelKey = labelKey;

    public ConfigOptionAttribute(ConfigOptionTraits flags, string? labelKey = null)
    {
        Flags = flags;
        LabelKey = labelKey;
    }

    public ConfigOptionTraits Flags { get; }
    public string? LabelKey { get; }
}

/// <summary>
/// A shareable Fluorite config template (<c>.flconfig</c>) that can patch any property of
/// <see cref="LauncherSettings"/> (including <see cref="DeveloperSettings"/>) and/or <see cref="InstanceSettings"/>.
/// Omitted keys are left untouched; explicit <c>null</c> clears nullable settings or resets non-nullable ones to default.
/// </summary>
public sealed class ConfigTemplateDocument
{
    public const int CurrentFormatVersion = 1;

    public int FormatVersion { get; set; } = CurrentFormatVersion;
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Author { get; set; }

    /// <summary>Partial JSON patch applied to <see cref="LauncherSettings"/> (deep-merged for <c>developer</c> and <c>mainWindow</c>).</summary>
    public JsonObject? Launcher { get; set; }

    /// <summary>Partial JSON patch applied to <see cref="InstanceSettings"/> (deep-merged for <c>environment</c>).</summary>
    public JsonObject? Instance { get; set; }
}

public enum ConfigDiffChangeKind
{
    Modified,
    Added,
    Removed,
    Reset,
}

public enum ConfigTargetKind
{
    Launcher,
    Instance,
}

/// <summary>One concrete setting entry included inside a <see cref="ConfigTemplateDocument"/> (used for export preview).</summary>
public sealed record ConfigExportEntry(
    string Section,
    string KeyPath,
    string? LabelKey,
    string? Value,
    bool MayContainSecrets)
{
    public string SelectionKey => $"{Section}:{KeyPath}";
}

/// <summary>One concrete field-level change produced when applying a template to a target config.</summary>
public sealed record ConfigDiffEntry(
    string Section,
    string KeyPath,
    string? LabelKey,
    string? BeforeValue,
    string? AfterValue,
    string BeforeRawJson,
    string AfterRawJson,
    ConfigDiffChangeKind Kind,
    bool RequiresRestart,
    bool IsSensitive);

/// <summary>Computed diff and merged result for either the launcher config or a single instance.</summary>
public sealed record ConfigTargetPlan(
    ConfigTargetKind TargetKind,
    string? TargetId,
    string TargetName,
    IReadOnlyList<ConfigDiffEntry> Changes,
    string UnifiedDiff,
    bool RequiresRestart,
    bool HasSensitiveChanges,
    bool HasDeveloperChanges,
    LauncherSettings? MergedLauncherSettings = null,
    InstanceSettings? MergedInstanceSettings = null)
{
    public bool HasChanges => Changes.Count > 0;
}

/// <summary>Full preview plan for applying a <see cref="ConfigTemplateDocument"/> across launcher and/or instance targets.</summary>
public sealed record ConfigTemplatePlan(
    ConfigTemplateDocument Template,
    string? SourcePath,
    IReadOnlyList<string> Warnings,
    ConfigTargetPlan? LauncherPlan,
    IReadOnlyList<ConfigTargetPlan> InstancePlans)
{
    public int TotalChangeCount =>
        (LauncherPlan?.Changes.Count ?? 0) + InstancePlans.Sum(p => p.Changes.Count);

    public bool HasChanges => TotalChangeCount > 0;

    public bool RequiresRestart =>
        (LauncherPlan?.RequiresRestart ?? false) || InstancePlans.Any(p => p.RequiresRestart);

    public bool HasSensitiveChanges =>
        (LauncherPlan?.HasSensitiveChanges ?? false) || InstancePlans.Any(p => p.HasSensitiveChanges);

    public bool HasDeveloperChanges =>
        (LauncherPlan?.HasDeveloperChanges ?? false) || InstancePlans.Any(p => p.HasDeveloperChanges);

    public string CombinedUnifiedDiff
    {
        get
        {
            var parts = new List<string>();
            if (LauncherPlan is { UnifiedDiff.Length: > 0 })
                parts.Add(LauncherPlan.UnifiedDiff);
            foreach (var inst in InstancePlans)
            {
                if (inst.UnifiedDiff.Length > 0)
                    parts.Add(inst.UnifiedDiff);
            }
            return string.Join("\n\n", parts);
        }
    }
}

/// <summary>Raised when a <c>.flconfig</c> file is malformed, unsupported, or contains invalid config values.</summary>
public sealed class ConfigTemplateException : Exception
{
    public ConfigTemplateException() { }
    public ConfigTemplateException(string message) : base(message) { }
    public ConfigTemplateException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// Parses, validates, diffs, applies, and exports Fluorite config templates (<c>.flconfig</c>).
/// Fully Native AOT compatible using source-generated <see cref="FluoriteJsonContext"/> metadata.
/// </summary>
public static class ConfigTemplateEngine
{
    public const string FileExtension = ".flconfig";

    /// <summary>Maximum allowed <c>.flconfig</c> payload size (1 MiB) to guard against oversized or malicious files.</summary>
    public const int MaxTemplateBytes = 1024 * 1024;

    private static readonly JsonDocumentOptions s_docOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 32,
    };

    private static readonly Lazy<HashSet<string>> s_rootKeys = new(() =>
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "$schema" };
        foreach (var prop in FluoriteJsonContext.Default.ConfigTemplateDocument.Properties)
            keys.Add(prop.Name);
        return keys;
    });

    private sealed record OptionMetadata(ConfigOptionTraits Flags, string? LabelKey);

    private static readonly Lazy<Dictionary<string, OptionMetadata>> s_launcherMeta = new(() => ReadOptionMetadata(typeof(LauncherSettings)));
    private static readonly Lazy<Dictionary<string, OptionMetadata>> s_developerMeta = new(() => ReadOptionMetadata(typeof(DeveloperSettings)));
    private static readonly Lazy<Dictionary<string, OptionMetadata>> s_instanceMeta = new(() => ReadOptionMetadata(typeof(InstanceSettings)));

    private static readonly Lazy<Dictionary<string, JsonPropertyInfo>> s_launcherProps = new(() => BuildPropMap(FluoriteJsonContext.Default.LauncherSettings));
    private static readonly Lazy<Dictionary<string, JsonPropertyInfo>> s_developerProps = new(() => BuildPropMap(FluoriteJsonContext.Default.DeveloperSettings));
    private static readonly Lazy<Dictionary<string, JsonPropertyInfo>> s_windowPlacementProps = new(() => BuildPropMap(FluoriteJsonContext.Default.WindowPlacement));
    private static readonly Lazy<Dictionary<string, JsonPropertyInfo>> s_instanceProps = new(() => BuildPropMap(FluoriteJsonContext.Default.InstanceSettings));

    private static Dictionary<string, OptionMetadata> ReadOptionMetadata(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type type)
    {
        var map = new Dictionary<string, OptionMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetCustomAttribute<ConfigOptionAttribute>() is { } attr)
            {
                var jsonName = prop.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                    ?? JsonNamingPolicy.CamelCase.ConvertName(prop.Name);
                map[jsonName] = new OptionMetadata(attr.Flags, attr.LabelKey);
            }
        }
        return map;
    }

    private static OptionMetadata? LookupMetadata(string section, string propertyName) => section switch
    {
        "developer" => s_developerMeta.Value.GetValueOrDefault(propertyName),
        "instance" => s_instanceMeta.Value.GetValueOrDefault(propertyName),
        "mainWindow" => null,
        _ => s_launcherMeta.Value.GetValueOrDefault(propertyName),
    };

    private static Dictionary<string, JsonPropertyInfo> BuildPropMap(JsonTypeInfo typeInfo)
    {
        var map = new Dictionary<string, JsonPropertyInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in typeInfo.Properties)
        {
            if (prop.Set is not null)
                map[prop.Name] = prop;
        }
        return map;
    }

    public static bool HasExtension(string? path) =>
        !string.IsNullOrWhiteSpace(path) && path.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads and validates a config template from disk.</summary>
    public static (ConfigTemplateDocument Document, IReadOnlyList<string> Warnings) LoadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var info = new FileInfo(path);
        if (info.Exists && info.Length > MaxTemplateBytes)
            throw new ConfigTemplateException($"Config template file exceeds the maximum allowed size of {MaxTemplateBytes / 1024} KB.");

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        var total = 0;
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            total += read;
            if (total > MaxTemplateBytes)
                throw new ConfigTemplateException($"Config template file exceeds the maximum allowed size of {MaxTemplateBytes / 1024} KB.");
            buffer.Write(chunk, 0, read);
        }

        var text = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        if (text.Length > 0 && text[0] == '\uFEFF')
            text = text[1..];
        return Parse(text);
    }

    /// <summary>Parses and validates a config template JSON string.</summary>
    public static (ConfigTemplateDocument Document, IReadOnlyList<string> Warnings) Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (Encoding.UTF8.GetByteCount(json) > MaxTemplateBytes)
            throw new ConfigTemplateException($"Config template exceeds the maximum allowed size of {MaxTemplateBytes / 1024} KB.");

        JsonNode? parsed;
        try
        {
            using (var jsonDoc = JsonDocument.Parse(json, s_docOptions))
                ValidateNoDuplicateKeys(jsonDoc.RootElement);

            parsed = JsonNode.Parse(json, nodeOptions: null, s_docOptions);
        }
        catch (JsonException ex)
        {
            throw new ConfigTemplateException($"Invalid JSON in config template: {ex.Message}", ex);
        }
        catch (ArgumentException ex)
        {
            throw new ConfigTemplateException($"Duplicate or conflicting JSON keys in config template: {ex.Message}", ex);
        }

        if (parsed is not JsonObject root)
            throw new ConfigTemplateException("Config template root must be a JSON object.");

        var warnings = new List<string>();
        foreach (var kv in root)
        {
            if (!s_rootKeys.Value.Contains(kv.Key))
                warnings.Add(kv.Key);
        }

        var formatVersion = ConfigTemplateDocument.CurrentFormatVersion;
        if (TryGetCaseInsensitive(root, "formatVersion", out var fvNode) && fvNode is not null)
        {
            if (fvNode is not JsonValue fvVal || !TryReadInt(fvVal, out formatVersion))
                throw new ConfigTemplateException("formatVersion must be an integer.");
            if (formatVersion != ConfigTemplateDocument.CurrentFormatVersion)
                throw new ConfigTemplateException($"Unsupported config template formatVersion {formatVersion} (expected {ConfigTemplateDocument.CurrentFormatVersion}).");
        }

        var name = ReadOptionalString(root, "name");
        var description = ReadOptionalString(root, "description");
        var author = ReadOptionalString(root, "author");

        JsonObject? launcherPatch = null;
        if (TryGetCaseInsensitive(root, "launcher", out var launcherNode) && launcherNode is not null)
        {
            if (launcherNode is not JsonObject lo)
                throw new ConfigTemplateException("'launcher' must be a JSON object.");
            launcherPatch = (JsonObject)lo.DeepClone();
        }

        JsonObject? instancePatch = null;
        if (TryGetCaseInsensitive(root, "instance", out var instanceNode) && instanceNode is not null)
        {
            if (instanceNode is not JsonObject io)
                throw new ConfigTemplateException("'instance' must be a JSON object.");
            instancePatch = (JsonObject)io.DeepClone();
        }

        if (launcherPatch is null && instancePatch is null)
            throw new ConfigTemplateException("Config template must contain a 'launcher' and/or 'instance' section.");

        var doc = new ConfigTemplateDocument
        {
            FormatVersion = formatVersion,
            Name = name,
            Description = description,
            Author = author,
            Launcher = launcherPatch,
            Instance = instancePatch,
        };

        // Validate value types immediately against fresh defaults so broken templates fail on open.
        if (doc.Launcher is not null)
            _ = PlanLauncher(doc.Launcher, new LauncherSettings(), warnings);
        if (doc.Instance is not null)
            _ = PlanInstance(doc.Instance, new InstanceSettings(), targetId: null, targetName: "Instance", warnings);

        return (doc, warnings.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>Builds a full diff plan against the current launcher settings and the selected instance targets.</summary>
    public static ConfigTemplatePlan BuildPlan(
        ConfigTemplateDocument template,
        LauncherSettings currentLauncher,
        IReadOnlyList<(string Id, string Name, InstanceSettings Settings)> targetInstances,
        string? sourcePath = null,
        IReadOnlyList<string>? initialWarnings = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(currentLauncher);
        ArgumentNullException.ThrowIfNull(targetInstances);

        var warnings = initialWarnings is null ? new List<string>() : new List<string>(initialWarnings);

        ConfigTargetPlan? launcherPlan = null;
        if (template.Launcher is not null)
            launcherPlan = PlanLauncher(template.Launcher, currentLauncher, warnings);

        var instancePlans = new List<ConfigTargetPlan>();
        if (template.Instance is not null)
        {
            foreach (var (id, name, settings) in targetInstances)
                instancePlans.Add(PlanInstance(template.Instance, settings, id, name, warnings));
        }

        return new ConfigTemplatePlan(
            template,
            sourcePath,
            warnings.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            launcherPlan,
            instancePlans);
    }

    /// <summary>Computes a clean diff and merged <see cref="LauncherSettings"/> without mutating <paramref name="current"/>.</summary>
    public static ConfigTargetPlan PlanLauncher(JsonObject patch, LauncherSettings current, List<string>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(patch);
        ArgumentNullException.ThrowIfNull(current);

        var defaults = new LauncherSettings();
        var defaultNode = ToJsonObject(defaults, FluoriteJsonContext.Default.LauncherSettings);
        var beforeNode = ToWritableJsonObject(current, FluoriteJsonContext.Default.LauncherSettings);
        var mergedNode = (JsonObject)beforeNode.DeepClone();
        var resetPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ApplyLauncherPatch(patch, mergedNode, defaultNode, resetPaths, warnings);

        LauncherSettings merged;
        try
        {
            merged = mergedNode.Deserialize(FluoriteJsonContext.Default.LauncherSettings)
                ?? throw new ConfigTemplateException("Failed to deserialize merged launcher settings.");
        }
        catch (JsonException ex)
        {
            throw new ConfigTemplateException($"Invalid launcher setting value: {ex.Message}", ex);
        }

        merged.Developer ??= new DeveloperSettings();
        merged.FormatVersion = current.FormatVersion;
        ValidateLauncherSettings(merged);

        var afterNode = ToWritableJsonObject(merged, FluoriteJsonContext.Default.LauncherSettings);
        var changes = new List<ConfigDiffEntry>();
        CollectLauncherDiff(beforeNode, afterNode, resetPaths, changes);

        var unifiedDiff = changes.Count > 0
            ? UnifiedDiffBuilder.Build(
                "current/settings.json",
                "template/settings.json",
                FormatCanonicalJson(beforeNode),
                FormatCanonicalJson(afterNode))
            : "";

        return new ConfigTargetPlan(
            ConfigTargetKind.Launcher,
            TargetId: null,
            TargetName: "Launcher",
            changes,
            unifiedDiff,
            RequiresRestart: changes.Any(c => c.RequiresRestart),
            HasSensitiveChanges: changes.Any(c => c.IsSensitive),
            HasDeveloperChanges: changes.Any(c => c.Section == "developer"),
            MergedLauncherSettings: merged);
    }

    /// <summary>Computes a clean diff and merged <see cref="InstanceSettings"/> without mutating <paramref name="current"/>.</summary>
    public static ConfigTargetPlan PlanInstance(
        JsonObject patch,
        InstanceSettings current,
        string? targetId,
        string targetName,
        List<string>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(patch);
        ArgumentNullException.ThrowIfNull(current);

        var defaults = new InstanceSettings();
        var defaultNode = ToWritableJsonObject(defaults, FluoriteJsonContext.Default.InstanceSettings);
        var beforeNode = ToWritableJsonObject(current, FluoriteJsonContext.Default.InstanceSettings);
        var mergedNode = (JsonObject)beforeNode.DeepClone();
        var resetPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ApplyInstancePatch(patch, mergedNode, defaultNode, resetPaths, warnings);

        InstanceSettings merged;
        try
        {
            merged = mergedNode.Deserialize(FluoriteJsonContext.Default.InstanceSettings)
                ?? throw new ConfigTemplateException("Failed to deserialize merged instance settings.");
        }
        catch (JsonException ex)
        {
            throw new ConfigTemplateException($"Invalid instance setting value: {ex.Message}", ex);
        }

        if (merged.Environment is { Count: 0 })
            merged.Environment = null;
        ValidateInstanceSettings(merged);

        var afterNode = ToWritableJsonObject(merged, FluoriteJsonContext.Default.InstanceSettings);
        var changes = new List<ConfigDiffEntry>();
        CollectInstanceDiff(beforeNode, afterNode, resetPaths, changes);

        var fileLabel = string.IsNullOrWhiteSpace(targetName) ? "instance.json" : $"{targetName}/instance.json";
        var unifiedDiff = changes.Count > 0
            ? UnifiedDiffBuilder.Build(
                $"current/{fileLabel}",
                $"template/{fileLabel}",
                FormatCanonicalJson(beforeNode),
                FormatCanonicalJson(afterNode))
            : "";

        return new ConfigTargetPlan(
            ConfigTargetKind.Instance,
            TargetId: targetId,
            TargetName: targetName,
            changes,
            unifiedDiff,
            RequiresRestart: false,
            HasSensitiveChanges: changes.Any(c => c.IsSensitive),
            HasDeveloperChanges: false,
            MergedInstanceSettings: merged);
    }

    /// <summary>Copies all properties from <paramref name="source"/> onto <paramref name="target"/> in-place (AOT-safe).</summary>
    public static void CopyInPlace(LauncherSettings source, LauncherSettings target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);

        foreach (var prop in FluoriteJsonContext.Default.LauncherSettings.Properties)
        {
            if (prop.Name.Equals("formatVersion", StringComparison.OrdinalIgnoreCase))
                continue;
            if (prop.Name.Equals("developer", StringComparison.OrdinalIgnoreCase))
            {
                target.Developer ??= new DeveloperSettings();
                CopyInPlace(source.Developer ?? new DeveloperSettings(), target.Developer);
                continue;
            }
            if (prop.Get is not null && prop.Set is not null)
                prop.Set(target, prop.Get(source));
        }
    }

    /// <summary>Copies all properties from <paramref name="source"/> onto <paramref name="target"/> in-place (AOT-safe).</summary>
    public static void CopyInPlace(DeveloperSettings source, DeveloperSettings target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);

        foreach (var prop in FluoriteJsonContext.Default.DeveloperSettings.Properties)
        {
            if (prop.Get is not null && prop.Set is not null)
                prop.Set(target, prop.Get(source));
        }
    }

    /// <summary>Copies all properties from <paramref name="source"/> onto <paramref name="target"/> in-place (AOT-safe).</summary>
    public static void CopyInPlace(InstanceSettings source, InstanceSettings target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);

        foreach (var prop in FluoriteJsonContext.Default.InstanceSettings.Properties)
        {
            if (prop.Get is not null && prop.Set is not null)
                prop.Set(target, prop.Get(source));
        }
    }

    /// <summary>Creates a shareable template from current launcher, developer, and/or instance settings.</summary>
    public static ConfigTemplateDocument CreateTemplate(
        LauncherSettings? launcher = null,
        InstanceSettings? instance = null,
        bool onlyNonDefaultLauncher = true,
        bool includeDeveloper = false,
        string? name = null,
        string? description = null,
        string? author = null,
        bool includeLauncherSettings = true)
    {
        JsonObject? launcherObj = null;
        if (launcher is not null && (includeLauncherSettings || includeDeveloper))
        {
            var currentNode = ToJsonObject(launcher, FluoriteJsonContext.Default.LauncherSettings);
            var defaultNode = ToJsonObject(new LauncherSettings(), FluoriteJsonContext.Default.LauncherSettings);
            launcherObj = new JsonObject();

            foreach (var prop in FluoriteJsonContext.Default.LauncherSettings.Properties)
            {
                if (prop.Set is null)
                    continue;
                var key = prop.Name;
                if (key.Equals("formatVersion", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (key.Equals("developer", StringComparison.OrdinalIgnoreCase))
                {
                    if (!includeDeveloper)
                        continue;
                    var curDev = currentNode["developer"] as JsonObject ?? new JsonObject();
                    var defDev = defaultNode["developer"] as JsonObject ?? new JsonObject();
                    var exportedDev = ExportObject(curDev, defDev, FluoriteJsonContext.Default.DeveloperSettings, onlyNonDefaultLauncher);
                    if (exportedDev.Count > 0)
                        launcherObj["developer"] = exportedDev;
                    continue;
                }

                if (!includeLauncherSettings)
                    continue;
                if (LookupMetadata("launcher", key)?.Flags.HasFlag(ConfigOptionTraits.Ephemeral) ?? false)
                    continue;

                currentNode.TryGetPropertyValue(key, out var curVal);
                defaultNode.TryGetPropertyValue(key, out var defVal);
                if (onlyNonDefaultLauncher && JsonNode.DeepEquals(curVal, defVal))
                    continue;
                if (curVal is not null)
                    launcherObj[key] = curVal.DeepClone();
            }

            if (launcherObj.Count == 0)
                launcherObj = null;
        }

        JsonObject? instanceObj = null;
        if (instance is not null)
        {
            var currentNode = ToJsonObject(instance, FluoriteJsonContext.Default.InstanceSettings);
            var defaultNode = ToJsonObject(new InstanceSettings(), FluoriteJsonContext.Default.InstanceSettings);
            instanceObj = ExportObject(currentNode, defaultNode, FluoriteJsonContext.Default.InstanceSettings, onlyNonDefault: true);
            if (instanceObj.Count == 0)
                instanceObj = null;
        }

        return new ConfigTemplateDocument
        {
            FormatVersion = ConfigTemplateDocument.CurrentFormatVersion,
            Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim(),
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            Author = string.IsNullOrWhiteSpace(author) ? null : author.Trim(),
            Launcher = launcherObj,
            Instance = instanceObj,
        };
    }

    /// <summary>Serializes a <see cref="ConfigTemplateDocument"/> as clean indented JSON.</summary>
    public static string Serialize(ConfigTemplateDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return JsonSerializer.Serialize(document, FluoriteJsonContext.Default.ConfigTemplateDocument);
    }

    /// <summary>Lists every setting entry contained in <paramref name="document"/> using declarative <see cref="ConfigOptionAttribute"/> metadata.</summary>
    public static IReadOnlyList<ConfigExportEntry> InspectEntries(ConfigTemplateDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var entries = new List<ConfigExportEntry>();

        if (document.Launcher is not null)
        {
            foreach (var (key, value) in document.Launcher)
            {
                if (key.Equals("developer", StringComparison.OrdinalIgnoreCase) && value is JsonObject devObj)
                {
                    foreach (var (devKey, devVal) in devObj)
                        entries.Add(BuildExportEntry("developer", $"developer.{devKey}", devKey, devVal));
                    continue;
                }
                if (key.Equals("mainWindow", StringComparison.OrdinalIgnoreCase) && value is JsonObject mwObj)
                {
                    foreach (var (mwKey, mwVal) in mwObj)
                        entries.Add(BuildExportEntry("launcher", $"mainWindow.{mwKey}", mwKey, mwVal, metaSection: "mainWindow"));
                    continue;
                }
                entries.Add(BuildExportEntry("launcher", key, key, value));
            }
        }

        if (document.Instance is not null)
        {
            foreach (var (key, value) in document.Instance)
            {
                if (key.Equals("environment", StringComparison.OrdinalIgnoreCase) && value is JsonObject envObj)
                {
                    foreach (var (envKey, envVal) in envObj)
                        entries.Add(BuildExportEntry("instance", $"environment.{envKey}", "environment", envVal));
                    continue;
                }
                entries.Add(BuildExportEntry("instance", key, key, value));
            }
        }

        return entries;
    }

    /// <summary>
    /// Returns a copy of <paramref name="document"/> keeping only entries whose <see cref="ConfigExportEntry.SelectionKey"/>
    /// is not in <paramref name="excludedKeys"/>. Empty sections and sub-objects are omitted.
    /// </summary>
    public static ConfigTemplateDocument FilterTemplate(ConfigTemplateDocument document, IReadOnlySet<string> excludedKeys)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(excludedKeys);

        JsonObject? launcher = null;
        if (document.Launcher is not null)
        {
            var filtered = new JsonObject();
            foreach (var (key, value) in document.Launcher)
            {
                if (key.Equals("developer", StringComparison.OrdinalIgnoreCase) && value is JsonObject devObj)
                {
                    var filteredDev = new JsonObject();
                    foreach (var (devKey, devVal) in devObj)
                    {
                        if (!excludedKeys.Contains($"developer:developer.{devKey}"))
                            filteredDev[devKey] = devVal?.DeepClone();
                    }
                    if (filteredDev.Count > 0)
                        filtered["developer"] = filteredDev;
                    continue;
                }
                if (key.Equals("mainWindow", StringComparison.OrdinalIgnoreCase) && value is JsonObject mwObj)
                {
                    var filteredMw = new JsonObject();
                    foreach (var (mwKey, mwVal) in mwObj)
                    {
                        if (!excludedKeys.Contains($"launcher:mainWindow.{mwKey}"))
                            filteredMw[mwKey] = mwVal?.DeepClone();
                    }
                    if (filteredMw.Count > 0)
                        filtered["mainWindow"] = filteredMw;
                    continue;
                }
                if (!excludedKeys.Contains($"launcher:{key}"))
                    filtered[key] = value?.DeepClone();
            }
            if (filtered.Count > 0)
                launcher = filtered;
        }

        JsonObject? instance = null;
        if (document.Instance is not null)
        {
            var filtered = new JsonObject();
            foreach (var (key, value) in document.Instance)
            {
                if (key.Equals("environment", StringComparison.OrdinalIgnoreCase) && value is JsonObject envObj)
                {
                    var filteredEnv = new JsonObject();
                    foreach (var (envKey, envVal) in envObj)
                    {
                        if (!excludedKeys.Contains($"instance:environment.{envKey}"))
                            filteredEnv[envKey] = envVal?.DeepClone();
                    }
                    if (filteredEnv.Count > 0)
                        filtered["environment"] = filteredEnv;
                    continue;
                }
                if (!excludedKeys.Contains($"instance:{key}"))
                    filtered[key] = value?.DeepClone();
            }
            if (filtered.Count > 0)
                instance = filtered;
        }

        return new ConfigTemplateDocument
        {
            FormatVersion = document.FormatVersion,
            Name = document.Name,
            Description = document.Description,
            Author = document.Author,
            Launcher = launcher,
            Instance = instance,
        };
    }

    private static ConfigExportEntry BuildExportEntry(string section, string keyPath, string propertyName, JsonNode? value, string? metaSection = null)
    {
        var meta = LookupMetadata(metaSection ?? section, propertyName);
        var flags = meta?.Flags ?? ConfigOptionTraits.None;
        return new ConfigExportEntry(
            section,
            keyPath,
            meta?.LabelKey,
            FormatDisplayValue(value),
            MayContainSecrets: flags.HasFlag(ConfigOptionTraits.MayContainSecrets));
    }

    // ── Patch merging ────────────────────────────────────────────────────

    private static void ApplyLauncherPatch(
        JsonObject patch,
        JsonObject target,
        JsonObject defaults,
        HashSet<string> resetPaths,
        List<string>? warnings)
    {
        var props = s_launcherProps.Value;
        foreach (var (rawKey, rawValue) in patch)
        {
            if (!props.TryGetValue(rawKey, out var prop))
            {
                warnings?.Add($"launcher.{rawKey}");
                continue;
            }
            var key = prop.Name;
            if (key.Equals("formatVersion", StringComparison.OrdinalIgnoreCase))
            {
                warnings?.Add("launcher.formatVersion");
                continue;
            }

            if (key.Equals("developer", StringComparison.OrdinalIgnoreCase))
            {
                var defDev = defaults["developer"] as JsonObject ?? new JsonObject();
                if (rawValue is null)
                {
                    target["developer"] = defDev.DeepClone();
                    foreach (var dp in s_developerProps.Value.Values)
                        resetPaths.Add($"developer.{dp.Name}");
                }
                else if (rawValue is JsonObject devPatch)
                {
                    var targetDev = target["developer"] as JsonObject ?? (JsonObject)defDev.DeepClone();
                    target["developer"] = targetDev;
                    ApplyFlatObjectPatch(devPatch, targetDev, defDev, s_developerProps.Value, "developer", resetPaths, warnings);
                }
                else
                {
                    throw new ConfigTemplateException("'launcher.developer' must be a JSON object or null.");
                }
                continue;
            }

            if (key.Equals("mainWindow", StringComparison.OrdinalIgnoreCase))
            {
                if (rawValue is null)
                {
                    target.Remove("mainWindow");
                }
                else if (rawValue is JsonObject mwPatch)
                {
                    var defMw = ToJsonObject(new WindowPlacement(), FluoriteJsonContext.Default.WindowPlacement);
                    var targetMw = target["mainWindow"] as JsonObject ?? (JsonObject)defMw.DeepClone();
                    target["mainWindow"] = targetMw;
                    ApplyFlatObjectPatch(mwPatch, targetMw, defMw, s_windowPlacementProps.Value, "mainWindow", resetPaths, warnings);
                }
                else
                {
                    throw new ConfigTemplateException("'launcher.mainWindow' must be a JSON object or null.");
                }
                continue;
            }

            ApplyScalarOrReplace(key, rawValue, target, defaults, key, resetPaths);
        }
    }

    private static void ApplyInstancePatch(
        JsonObject patch,
        JsonObject target,
        JsonObject defaults,
        HashSet<string> resetPaths,
        List<string>? warnings)
    {
        var props = s_instanceProps.Value;
        foreach (var (rawKey, rawValue) in patch)
        {
            if (!props.TryGetValue(rawKey, out var prop))
            {
                warnings?.Add($"instance.{rawKey}");
                continue;
            }
            var key = prop.Name;

            if (key.Equals("environment", StringComparison.OrdinalIgnoreCase))
            {
                if (rawValue is null)
                {
                    target.Remove("environment");
                }
                else if (rawValue is JsonObject envPatch)
                {
                    var targetEnv = target["environment"] as JsonObject ?? new JsonObject();
                    foreach (var (envKey, envVal) in envPatch)
                    {
                        var trimmedKey = envKey.Trim();
                        if (trimmedKey.Length == 0)
                            continue;
                        // Remove any existing entry differing only by case so we don't produce duplicates.
                        RemoveCaseInsensitive(targetEnv, trimmedKey);
                        if (envVal is null)
                            continue;
                        if (envVal is JsonValue jv && jv.TryGetValue<string>(out var s))
                            targetEnv[trimmedKey] = s;
                        else
                            throw new ConfigTemplateException($"'instance.environment.{trimmedKey}' must be a string or null.");
                    }
                    if (targetEnv.Count == 0)
                        target.Remove("environment");
                    else
                        target["environment"] = targetEnv;
                }
                else
                {
                    throw new ConfigTemplateException("'instance.environment' must be a JSON object or null.");
                }
                continue;
            }

            ApplyScalarOrReplace(key, rawValue, target, defaults, key, resetPaths);
        }
    }

    private static void ApplyFlatObjectPatch(
        JsonObject patch,
        JsonObject target,
        JsonObject defaults,
        Dictionary<string, JsonPropertyInfo> props,
        string prefix,
        HashSet<string> resetPaths,
        List<string>? warnings)
    {
        foreach (var (rawKey, rawValue) in patch)
        {
            if (!props.TryGetValue(rawKey, out var prop))
            {
                warnings?.Add($"{prefix}.{rawKey}");
                continue;
            }
            ApplyScalarOrReplace(prop.Name, rawValue, target, defaults, $"{prefix}.{prop.Name}", resetPaths);
        }
    }

    private static void ApplyScalarOrReplace(
        string canonicalKey,
        JsonNode? patchValue,
        JsonObject target,
        JsonObject defaults,
        string fullPath,
        HashSet<string> resetPaths)
    {
        if (patchValue is null)
        {
            if (defaults.TryGetPropertyValue(canonicalKey, out var defVal) && defVal is not null)
            {
                target[canonicalKey] = defVal.DeepClone();
                resetPaths.Add(fullPath);
            }
            else
            {
                target.Remove(canonicalKey);
            }
        }
        else
        {
            target[canonicalKey] = patchValue.DeepClone();
        }
    }

    // ── Diff collection ──────────────────────────────────────────────────

    private static void CollectLauncherDiff(
        JsonObject before,
        JsonObject after,
        HashSet<string> resetPaths,
        List<ConfigDiffEntry> entries)
    {
        foreach (var prop in FluoriteJsonContext.Default.LauncherSettings.Properties)
        {
            if (prop.Set is null)
                continue;
            var key = prop.Name;
            if (key.Equals("formatVersion", StringComparison.OrdinalIgnoreCase))
                continue;

            before.TryGetPropertyValue(key, out var bVal);
            after.TryGetPropertyValue(key, out var aVal);

            if (key.Equals("developer", StringComparison.OrdinalIgnoreCase))
            {
                var bDev = bVal as JsonObject ?? new JsonObject();
                var aDev = aVal as JsonObject ?? new JsonObject();
                foreach (var dp in FluoriteJsonContext.Default.DeveloperSettings.Properties)
                {
                    if (dp.Set is null)
                        continue;
                    bDev.TryGetPropertyValue(dp.Name, out var bd);
                    aDev.TryGetPropertyValue(dp.Name, out var ad);
                    AddEntryIfChanged("developer", $"developer.{dp.Name}", dp.Name, bd, ad, resetPaths, entries);
                }
                continue;
            }

            if (key.Equals("mainWindow", StringComparison.OrdinalIgnoreCase) && bVal is JsonObject bMw && aVal is JsonObject aMw)
            {
                foreach (var mp in FluoriteJsonContext.Default.WindowPlacement.Properties)
                {
                    if (mp.Set is null)
                        continue;
                    bMw.TryGetPropertyValue(mp.Name, out var bm);
                    aMw.TryGetPropertyValue(mp.Name, out var am);
                    AddEntryIfChanged("launcher", $"mainWindow.{mp.Name}", mp.Name, bm, am, resetPaths, entries, metaSection: "mainWindow");
                }
                continue;
            }

            AddEntryIfChanged("launcher", key, key, bVal, aVal, resetPaths, entries);
        }
    }

    private static void CollectInstanceDiff(
        JsonObject before,
        JsonObject after,
        HashSet<string> resetPaths,
        List<ConfigDiffEntry> entries)
    {
        foreach (var prop in FluoriteJsonContext.Default.InstanceSettings.Properties)
        {
            if (prop.Set is null)
                continue;
            var key = prop.Name;
            before.TryGetPropertyValue(key, out var bVal);
            after.TryGetPropertyValue(key, out var aVal);

            if (key.Equals("environment", StringComparison.OrdinalIgnoreCase))
            {
                var bEnv = bVal as JsonObject;
                var aEnv = aVal as JsonObject;
                var allKeys = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                if (bEnv is not null)
                {
                    foreach (var kv in bEnv)
                        allKeys.Add(kv.Key);
                }
                if (aEnv is not null)
                {
                    foreach (var kv in aEnv)
                        allKeys.Add(kv.Key);
                }
                foreach (var envKey in allKeys)
                {
                    TryGetCaseInsensitive(bEnv, envKey, out var be);
                    TryGetCaseInsensitive(aEnv, envKey, out var ae);
                    AddEntryIfChanged("instance", $"environment.{envKey}", "environment", be, ae, resetPaths, entries);
                }
                continue;
            }

            AddEntryIfChanged("instance", key, key, bVal, aVal, resetPaths, entries);
        }
    }

    private static void AddEntryIfChanged(
        string section,
        string keyPath,
        string propertyName,
        JsonNode? beforeVal,
        JsonNode? afterVal,
        HashSet<string> resetPaths,
        List<ConfigDiffEntry> entries,
        string? metaSection = null)
    {
        if (JsonNode.DeepEquals(beforeVal, afterVal))
            return;

        var kind = (beforeVal, afterVal) switch
        {
            (null, not null) => ConfigDiffChangeKind.Added,
            (not null, null) => ConfigDiffChangeKind.Removed,
            _ when resetPaths.Contains(keyPath) => ConfigDiffChangeKind.Reset,
            _ => ConfigDiffChangeKind.Modified,
        };

        var meta = LookupMetadata(metaSection ?? section, propertyName);
        var flags = meta?.Flags ?? ConfigOptionTraits.None;
        var isSensitive = flags.HasFlag(ConfigOptionTraits.Sensitive)
            || (flags.HasFlag(ConfigOptionTraits.SensitiveWhenEnabled)
                && afterVal is JsonValue jv && jv.TryGetValue<bool>(out var enabled) && enabled);

        entries.Add(new ConfigDiffEntry(
            Section: section,
            KeyPath: keyPath,
            LabelKey: meta?.LabelKey,
            BeforeValue: FormatDisplayValue(beforeVal),
            AfterValue: FormatDisplayValue(afterVal),
            BeforeRawJson: FormatCompactJson(beforeVal),
            AfterRawJson: FormatCompactJson(afterVal),
            Kind: kind,
            RequiresRestart: flags.HasFlag(ConfigOptionTraits.RequiresRestart),
            IsSensitive: isSensitive));
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    private static JsonObject ExportObject(JsonObject current, JsonObject defaults, JsonTypeInfo typeInfo, bool onlyNonDefault)
    {
        var result = new JsonObject();
        foreach (var prop in typeInfo.Properties)
        {
            if (prop.Set is null)
                continue;
            var key = prop.Name;
            current.TryGetPropertyValue(key, out var curVal);
            defaults.TryGetPropertyValue(key, out var defVal);
            if (onlyNonDefault && JsonNode.DeepEquals(curVal, defVal))
                continue;
            if (curVal is not null)
                result[key] = curVal.DeepClone();
        }
        return result;
    }

    private static JsonObject ToJsonObject<T>(T value, JsonTypeInfo<T> typeInfo) =>
        JsonSerializer.SerializeToNode(value, typeInfo) as JsonObject ?? new JsonObject();

    private static JsonObject ToWritableJsonObject(LauncherSettings value, JsonTypeInfo<LauncherSettings> typeInfo)
    {
        var obj = ToJsonObject(value, typeInfo);
        StripReadOnlyProperties(obj, typeInfo);
        if (obj["developer"] is JsonObject dev)
            StripReadOnlyProperties(dev, FluoriteJsonContext.Default.DeveloperSettings);
        if (obj["mainWindow"] is JsonObject mw)
            StripReadOnlyProperties(mw, FluoriteJsonContext.Default.WindowPlacement);
        return obj;
    }

    private static JsonObject ToWritableJsonObject(InstanceSettings value, JsonTypeInfo<InstanceSettings> typeInfo)
    {
        var obj = ToJsonObject(value, typeInfo);
        StripReadOnlyProperties(obj, typeInfo);
        if (obj["environment"] is JsonObject env && env.Count > 1)
        {
            var sorted = new JsonObject();
            foreach (var kv in env.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                sorted[kv.Key] = kv.Value?.DeepClone();
            obj["environment"] = sorted;
        }
        return obj;
    }

    private static void ValidateNoDuplicateKeys(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in element.EnumerateObject())
                {
                    if (!seen.Add(prop.Name))
                        throw new ConfigTemplateException($"Duplicate JSON key '{prop.Name}' in config template.");
                    ValidateNoDuplicateKeys(prop.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    ValidateNoDuplicateKeys(item);
                break;
        }
    }

    private static void ValidateLauncherSettings(LauncherSettings settings)
    {
        RequireDefinedEnum(settings.DownloadSource, "launcher.downloadSource");
        RequireDefinedEnum(settings.JvmPreset, "launcher.jvmPreset");
        RequireDefinedEnum(settings.GpuPreference, "launcher.gpuPreference");
        RequireDefinedEnum(settings.ProcessPriority, "launcher.processPriority");
        RequireDefinedEnum(settings.OnGameStart, "launcher.onGameStart");
        RequireDefinedEnum(settings.HomeLoading, "launcher.homeLoading");
        RequireDefinedEnum(settings.VersionCardClick, "launcher.versionCardClick");
        RequireDefinedEnum(settings.PatchNotesSource, "launcher.patchNotesSource");
        RequireDefinedEnum(settings.OpenGameLogIn, "launcher.openGameLogIn");
        RequireDefinedEnum(settings.LibrarySort, "launcher.librarySort");
        RequireDefinedEnum(settings.ConfirmPermanentDelete, "launcher.confirmPermanentDelete");
        RequireDefinedEnum(settings.ShortcutLocation, "launcher.shortcutLocation");
        RequireDefinedEnum(settings.ShortcutIcon, "launcher.shortcutIcon");
        RequireDefinedEnum(settings.ShortcutIconFallback, "launcher.shortcutIconFallback");
        RequireDefinedEnum(settings.ShortcutIconShape, "launcher.shortcutIconShape");
        RequireDefinedEnum(settings.LauncherWindow, "launcher.launcherWindow");
        RequireDefinedEnum(settings.Developer.ArgFileMode, "launcher.developer.argFileMode");

        RequireRange(settings.MaxParallelDownloads, 1, 128, "launcher.maxParallelDownloads");
        RequireRange(settings.MaxMemoryMb, 256, 1_048_576, "launcher.maxMemoryMb");
        if (settings.MinMemoryMb is { } minMem)
            RequireRange(minMem, 64, 1_048_576, "launcher.minMemoryMb");
        RequireRange(settings.WindowWidth, 1, 16_384, "launcher.windowWidth");
        RequireRange(settings.WindowHeight, 1, 16_384, "launcher.windowHeight");
        RequireRange(settings.SessionHistoryLimit, LauncherSettings.MinSessionHistoryLimit, LauncherSettings.MaxSessionHistoryLimit, "launcher.sessionHistoryLimit");
        RequireRange(settings.SessionRetentionDays, LauncherSettings.MinSessionRetentionDays, LauncherSettings.MaxSessionRetentionDays, "launcher.sessionRetentionDays");
        RequireRange(settings.LogWindowWidth, 1, 16_384, "launcher.logWindowWidth");
        RequireRange(settings.LogWindowHeight, 1, 16_384, "launcher.logWindowHeight");
        RequireRange(settings.AutoBackupsToKeep, 1, 100, "launcher.autoBackupsToKeep");
        RequireRange(settings.ShortcutIconPadding, 0, LauncherSettings.MaxShortcutIconPadding, "launcher.shortcutIconPadding");
        RequireRange(settings.LogRetentionDays, 1, 365, "launcher.logRetentionDays");
        RequireRange(settings.LauncherWidth, LauncherSettings.MinLauncherWidth, 16_384, "launcher.launcherWidth");
        RequireRange(settings.LauncherHeight, LauncherSettings.MinLauncherHeight, 16_384, "launcher.launcherHeight");
        RequireRange(settings.Developer.JdwpPort, DeveloperSettings.MinJdwpPort, DeveloperSettings.MaxJdwpPort, "launcher.developer.jdwpPort");
        RequireRange(settings.Developer.DownloadRetryAttempts, DeveloperSettings.MinDownloadRetryAttempts, DeveloperSettings.MaxDownloadRetryAttempts, "launcher.developer.downloadRetryAttempts");

        settings.CollapsedGroups ??= [];
        settings.CreatedGroups ??= [];
        settings.HiddenGroups ??= [];
        settings.ExternalRoots ??= [];

        RequireNoNullStrings(settings.CollapsedGroups, "launcher.collapsedGroups");
        RequireNoNullStrings(settings.CreatedGroups, "launcher.createdGroups");
        RequireNoNullStrings(settings.HiddenGroups, "launcher.hiddenGroups");

        for (var i = 0; i < settings.ExternalRoots.Count; i++)
        {
            var root = settings.ExternalRoots[i]
                ?? throw new ConfigTemplateException($"'launcher.externalRoots[{i}]' must not be null.");
            if (string.IsNullOrWhiteSpace(root.Id))
                throw new ConfigTemplateException($"'launcher.externalRoots[{i}].id' must not be empty.");
            if (string.IsNullOrWhiteSpace(root.Path))
                throw new ConfigTemplateException($"'launcher.externalRoots[{i}].path' must not be empty.");
            RequireDefinedEnum(root.Kind, $"launcher.externalRoots[{i}].kind");
            RequireDefinedEnum(root.Launcher, $"launcher.externalRoots[{i}].launcher");
        }
    }

    private static void ValidateInstanceSettings(InstanceSettings settings)
    {
        if (settings.Arm64Mode is { } arm64)
            RequireDefinedEnum(arm64, "instance.arm64Mode");
        if (settings.MaxMemoryMb is { } maxMem)
            RequireRange(maxMem, 256, 1_048_576, "instance.maxMemoryMb");
        if (settings.MinMemoryMb is { } minMem)
            RequireRange(minMem, 64, 1_048_576, "instance.minMemoryMb");
        if (settings.WindowWidth is { } width)
            RequireRange(width, 1, 16_384, "instance.windowWidth");
        if (settings.WindowHeight is { } height)
            RequireRange(height, 1, 16_384, "instance.windowHeight");
    }

    private static void RequireDefinedEnum<TEnum>(TEnum value, string keyPath) where TEnum : struct, Enum
    {
        if (!Enum.IsDefined(value))
            throw new ConfigTemplateException($"'{keyPath}' has an unrecognized value '{value}'.");
    }

    private static void RequireRange(int value, int min, int max, string keyPath)
    {
        if (value < min || value > max)
            throw new ConfigTemplateException($"'{keyPath}' must be between {min} and {max} (got {value}).");
    }

    private static void RequireNoNullStrings(List<string> items, string keyPath)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is null)
                throw new ConfigTemplateException($"'{keyPath}[{i}]' must not be null.");
        }
    }

    private static void StripReadOnlyProperties(JsonObject obj, JsonTypeInfo typeInfo)
    {
        foreach (var prop in typeInfo.Properties)
        {
            if (prop.Set is null)
                obj.Remove(prop.Name);
        }
    }

    private static string? FormatDisplayValue(JsonNode? node)
    {
        if (node is null)
            return null;
        if (node is JsonValue jv)
        {
            if (jv.TryGetValue<string>(out var s))
                return s;
            if (jv.TryGetValue<bool>(out var b))
                return b ? "true" : "false";
            if (jv.TryGetValue<long>(out var l))
                return l.ToString(CultureInfo.InvariantCulture);
            if (jv.TryGetValue<double>(out var d))
                return d.ToString(CultureInfo.InvariantCulture);
        }
        return FormatCompactJson(node);
    }

    private static string FormatCompactJson(JsonNode? node)
    {
        if (node is null)
            return "null";
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms))
            node.WriteTo(writer);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string FormatCanonicalJson(JsonObject obj)
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            obj.WriteTo(writer);
        return Encoding.UTF8.GetString(ms.ToArray()).Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static bool TryGetCaseInsensitive(JsonObject? obj, string key, out JsonNode? value)
    {
        if (obj is not null)
        {
            foreach (var kv in obj)
            {
                if (kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    value = kv.Value;
                    return true;
                }
            }
        }
        value = null;
        return false;
    }

    private static void RemoveCaseInsensitive(JsonObject obj, string key)
    {
        List<string>? matches = null;
        foreach (var kv in obj)
        {
            if (kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                matches ??= [];
                matches.Add(kv.Key);
            }
        }
        if (matches is not null)
        {
            foreach (var existing in matches)
                obj.Remove(existing);
        }
    }

    private static string? ReadOptionalString(JsonObject obj, string key)
    {
        if (!TryGetCaseInsensitive(obj, key, out var node) || node is null)
            return null;
        if (node is JsonValue jv && jv.TryGetValue<string>(out var s))
            return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        throw new ConfigTemplateException($"'{key}' must be a string.");
    }

    private static bool TryReadInt(JsonValue val, out int result)
    {
        if (val.TryGetValue<int>(out result))
            return true;
        if (val.TryGetValue<string>(out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
            return true;
        result = 0;
        return false;
    }
}

/// <summary>Produces a minimal git-style unified diff between two multiline strings.</summary>
public static class UnifiedDiffBuilder
{
    private enum Op { Equal, Delete, Insert }

    public static string Build(string oldLabel, string newLabel, string oldText, string newText, int contextLines = 3)
    {
        var oldLines = SplitLines(oldText);
        var newLines = SplitLines(newText);

        var edits = ComputeDiff(oldLines, newLines);
        if (!edits.Any(e => e.Op != Op.Equal))
            return "";

        var sb = new StringBuilder();
        sb.Append("--- ").Append(oldLabel).Append('\n');
        sb.Append("+++ ").Append(newLabel).Append('\n');

        // Identify edit spans and merge those within 2 * contextLines of each other into single hunks.
        var changeIndices = new List<int>();
        for (var i = 0; i < edits.Count; i++)
        {
            if (edits[i].Op != Op.Equal)
                changeIndices.Add(i);
        }

        var idx = 0;
        while (idx < changeIndices.Count)
        {
            var start = Math.Max(0, changeIndices[idx] - contextLines);
            var end = Math.Min(edits.Count - 1, changeIndices[idx] + contextLines);
            while (idx + 1 < changeIndices.Count && changeIndices[idx + 1] - contextLines <= end + 1)
            {
                idx++;
                end = Math.Min(edits.Count - 1, changeIndices[idx] + contextLines);
            }
            idx++;

            var oldStart = edits[start].OldLine;
            var newStart = edits[start].NewLine;
            var oldCount = 0;
            var newCount = 0;
            for (var j = start; j <= end; j++)
            {
                if (edits[j].Op is Op.Equal or Op.Delete) oldCount++;
                if (edits[j].Op is Op.Equal or Op.Insert) newCount++;
            }

            sb.Append(CultureInfo.InvariantCulture, $"@@ -{oldStart},{oldCount} +{newStart},{newCount} @@\n");
            for (var j = start; j <= end; j++)
            {
                var prefix = edits[j].Op switch
                {
                    Op.Delete => '-',
                    Op.Insert => '+',
                    _ => ' ',
                };
                sb.Append(prefix).Append(edits[j].Line).Append('\n');
            }
        }

        return sb.ToString().TrimEnd('\n');
    }

    private static string[] SplitLines(string text)
    {
        if (string.IsNullOrEmpty(text))
            return [];
        return text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
    }

    private sealed record EditStep(Op Op, string Line, int OldLine, int NewLine);

    private const long MaxLcsCells = 250_000;

    private static List<EditStep> ComputeDiff(string[] a, string[] b)
    {
        // Trim common prefix and suffix to keep the LCS table tiny.
        var prefix = 0;
        while (prefix < a.Length && prefix < b.Length && a[prefix] == b[prefix])
            prefix++;

        var suffix = 0;
        while (suffix < a.Length - prefix && suffix < b.Length - prefix && a[a.Length - 1 - suffix] == b[b.Length - 1 - suffix])
            suffix++;

        var m = a.Length - prefix - suffix;
        var n = b.Length - prefix - suffix;

        var result = new List<EditStep>(a.Length + b.Length);
        var oldLine = 1;
        var newLine = 1;

        for (var k = 0; k < prefix; k++)
            result.Add(new EditStep(Op.Equal, a[k], oldLine++, newLine++));

        // Guard against quadratic memory/CPU blowups on very large diffs: fall back to a coarse single hunk.
        if ((long)m * n > MaxLcsCells)
        {
            for (var i = 0; i < m; i++)
                result.Add(new EditStep(Op.Delete, a[prefix + i], oldLine++, newLine));
            for (var j = 0; j < n; j++)
                result.Add(new EditStep(Op.Insert, b[prefix + j], oldLine, newLine++));
        }
        else
        {
            var dp = new int[m + 1, n + 1];
            for (var i = m - 1; i >= 0; i--)
            {
                for (var j = n - 1; j >= 0; j--)
                {
                    dp[i, j] = a[prefix + i] == b[prefix + j]
                        ? dp[i + 1, j + 1] + 1
                        : Math.Max(dp[i + 1, j], dp[i, j + 1]);
                }
            }

            var ai = 0;
            var bi = 0;
            while (ai < m && bi < n)
            {
                if (a[prefix + ai] == b[prefix + bi])
                {
                    result.Add(new EditStep(Op.Equal, a[prefix + ai], oldLine++, newLine++));
                    ai++;
                    bi++;
                }
                else if (dp[ai + 1, bi] >= dp[ai, bi + 1])
                {
                    result.Add(new EditStep(Op.Delete, a[prefix + ai], oldLine++, newLine));
                    ai++;
                }
                else
                {
                    result.Add(new EditStep(Op.Insert, b[prefix + bi], oldLine, newLine++));
                    bi++;
                }
            }
            while (ai < m)
                result.Add(new EditStep(Op.Delete, a[prefix + ai++], oldLine++, newLine));
            while (bi < n)
                result.Add(new EditStep(Op.Insert, b[prefix + bi++], oldLine, newLine++));
        }

        for (var k = 0; k < suffix; k++)
            result.Add(new EditStep(Op.Equal, a[a.Length - suffix + k], oldLine++, newLine++));

        return result;
    }
}

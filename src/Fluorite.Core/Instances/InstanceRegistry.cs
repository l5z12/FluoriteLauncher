using Fluorite.Core.Settings;

namespace Fluorite.Core.Instances;

/// <summary>
/// Every instance Fluorite can launch: its own (<see cref="FluoriteLayout"/>) plus those of other launchers' folders
/// registered as <see cref="ExternalRoot"/>s, used in place. Routes saves to the right layout.
/// </summary>
public sealed class InstanceRegistry(FluoriteLayout fluorite, Func<IReadOnlyList<ExternalRoot>> roots)
{
    private readonly Dictionary<string, (ExternalRoot Config, ExternalLayout Layout)> _layouts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();

    public FluoriteLayout Fluorite { get; } = fluorite;

    /// <summary>Roots that couldn't be read on the last listing, with the reason.</summary>
    public IReadOnlyDictionary<string, string> RootErrors => _errors;
    private Dictionary<string, string> _errors = [];

    public string SidecarRoot(string rootId) => Path.Combine(Fluorite.Root, "external", rootId);

    public ExternalLayout? LayoutFor(string rootId)
    {
        var config = roots().FirstOrDefault(r => string.Equals(r.Id, rootId, StringComparison.OrdinalIgnoreCase));
        if (config is null)
            return null;
        lock (_lock)
        {
            if (_layouts.TryGetValue(rootId, out var cached) && Same(cached.Config, config))
                return cached.Layout;
            var context = new ExternalLayoutContext(config.Id, config.Launcher, SidecarRoot(config.Id), Fluorite.Store, config.AllowWriteBack);
            var layout = CreateLayout(config.Kind, config.Path, context);
            _layouts[rootId] = (Clone(config), layout);
            return layout;
        }
    }

    /// <summary>
    /// A read-only view of a launcher folder that isn't (or needn't be) a root, e.g. to pick instances to copy from.
    /// Its sidecar is a throwaway folder in the cache, so nothing is written next to the real roots' overrides.
    /// </summary>
    public ExternalLayout Browse(LayoutKind kind, OtherLauncher launcher, string path) =>
        CreateLayout(kind, path, new ExternalLayoutContext("browse", launcher, Path.Combine(Fluorite.Root, "cache", "browse-" + kind.ToString().ToLowerInvariant()), Fluorite.Store, AllowWriteBack: false));

    private static ExternalLayout CreateLayout(LayoutKind kind, string path, ExternalLayoutContext context) => kind switch
    {
        LayoutKind.MultiMC => new MultiMCLayout(path, context),
        LayoutKind.Official => new OfficialLayout(path, context),
        LayoutKind.Isolated => new IsolatedLayout(path, context),
        _ => throw new NotSupportedException($"Layout {kind} can't be used as an external root."),
    };

    public async Task<IReadOnlyList<GameInstance>> GetInstancesAsync(CancellationToken ct = default)
    {
        var all = new List<GameInstance>(await Fluorite.GetInstancesAsync(ct).ConfigureAwait(false));
        var errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots().Where(r => r.Enabled))
        {
            try
            {
                if (!Directory.Exists(root.Path))
                {
                    errors[root.Id] = $"{root.Path} doesn't exist.";
                    continue;
                }
                if (LayoutFor(root.Id) is { } layout)
                    all.AddRange(await layout.GetInstancesAsync(ct).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                errors[root.Id] = ex.Message;
            }
        }
        _errors = errors;
        return all;
    }

    /// <summary>Parses a hyphenated (<c>D</c>) or unhyphenated (<c>N</c>) non-empty instance UUID.</summary>
    public static bool TryParseUuid(string? value, out Guid result)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            result = default;
            return false;
        }
        var span = value.AsSpan().Trim();
        return (Guid.TryParseExact(span, "D", out result) || Guid.TryParseExact(span, "N", out result))
            && result != Guid.Empty;
    }

    /// <summary>Canonical lowercase hyphenated RFC 4122 UUID, or null when unset or invalid.</summary>
    public static string? NormalizeUuid(string? value) =>
        TryParseUuid(value, out var guid) ? guid.ToString("D") : null;

    internal static bool UuidEquals(string? value, Guid target) =>
        TryParseUuid(value, out var guid) && guid == target;

    /// <summary>
    /// Resolves an instance by its per-instance UUID, or by storage id (<c>&lt;folder&gt;</c> for Fluorite instances,
    /// <c>&lt;rootId&gt;:&lt;localId&gt;</c> for external ones).
    /// </summary>
    public async Task<GameInstance?> GetAsync(string id, CancellationToken ct = default)
    {
        var colon = id.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0 && LayoutFor(id[..colon]) is { } layout)
            return await layout.GetAsync(id[(colon + 1)..], ct).ConfigureAwait(false);

        if (TryParseUuid(id, out var target))
        {
            var fluoriteInstances = await Fluorite.GetInstancesAsync(ct).ConfigureAwait(false);
            if (fluoriteInstances.FirstOrDefault(i => UuidEquals(i.Uuid, target)) is { } nativeMatch)
                return nativeMatch;

            foreach (var root in roots().Where(r => r.Enabled))
            {
                if (!Directory.Exists(root.Path) || LayoutFor(root.Id) is not { } extLayout)
                    continue;
                try
                {
                    var extInstances = await extLayout.GetInstancesAsync(ct).ConfigureAwait(false);
                    if (extInstances.FirstOrDefault(i => UuidEquals(i.Uuid, target)) is { } extMatch)
                        return extMatch;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                }
            }

            return fluoriteInstances.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        return await Fluorite.GetAsync(id, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Returns the instance's stable UUID, assigning and persisting one (in <c>instance.json</c> for Fluorite
    /// instances, or <c>sidecar.json</c> for external ones without writing back to other launchers) if unset.
    /// </summary>
    public async Task<string> EnsureUuidAsync(GameInstance instance, CancellationToken ct = default)
    {
        if (NormalizeUuid(instance.Manifest.Uuid) is { } existing)
            return existing;

        var updateGate = Gate(_updating, instance.Id);
        await updateGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (instance.RootId is { } rootId)
            {
                var saveGate = Gate(_saving, instance.Id);
                await saveGate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    var layout = LayoutFor(rootId)
                        ?? throw new InvalidOperationException($"'{instance.Name}' belongs to a folder that was removed from Fluorite.");
                    var uuid = await layout.EnsureSidecarUuidAsync(instance.LocalId, ct).ConfigureAwait(false);
                    instance.Manifest.Uuid = uuid;
                    return uuid;
                }
                finally
                {
                    saveGate.Release();
                }
            }

            var current = await Fluorite.GetByIdAsync(instance.Id, ct).ConfigureAwait(false) ?? instance;
            if (NormalizeUuid(current.Manifest.Uuid) is { } persisted)
            {
                instance.Manifest.Uuid = persisted;
                return persisted;
            }
            current.Manifest.Uuid = Guid.NewGuid().ToString("D");
            await SaveAsync(current, ct).ConfigureAwait(false);
            var assigned = NormalizeUuid(current.Manifest.Uuid) ?? current.Manifest.Uuid!;
            instance.Manifest.Uuid = assigned;
            return assigned;
        }
        finally
        {
            updateGate.Release();
        }
    }

    /// <summary>
    /// Saves one instance at a time: overlapping saves of it (the Library hiding it as its game exits, say) take turns,
    /// so the last one asked for is the one on disk.
    /// </summary>
    public async Task SaveAsync(GameInstance instance, CancellationToken ct = default)
    {
        var gate = Gate(_saving, instance.Id);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await (instance.RootId is { } rootId
                ? (LayoutFor(rootId) ?? throw new InvalidOperationException($"'{instance.Name}' belongs to a folder that was removed from Fluorite.")).SaveAsync(instance, ct)
                : Fluorite.SaveAsync(instance, ct)).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private readonly Dictionary<string, SemaphoreSlim> _saving = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Changes the instance as it is on disk, not as <paramref name="instance"/> was read: copies of it are held by
    /// several places (a page, the palette, each game launched), and saving one would undo what another saved since
    /// (a session's play time, notes). One change of an instance at a time, each on top of the last. Returns what was
    /// saved: <paramref name="instance"/> itself when it couldn't be read again.
    /// </summary>
    public async Task<GameInstance> UpdateAsync(GameInstance instance, Action<InstanceManifest> change, CancellationToken ct = default)
    {
        var gate = Gate(_updating, instance.Id);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var saved = instance;
            try
            {
                saved = await GetByStorageIdAsync(instance, ct).ConfigureAwait(false) ?? instance;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                // Unreadable (a broken file is mended by saving): the copy given.
            }
            change(saved.Manifest);
            await SaveAsync(saved, ct).ConfigureAwait(false);
            if (NormalizeUuid(instance.Manifest.Uuid) is null && NormalizeUuid(saved.Manifest.Uuid) is { } uuid)
                instance.Manifest.Uuid = uuid;
            return saved;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Reloads an instance strictly by its storage identity (never via UUID matching).</summary>
    private async Task<GameInstance?> GetByStorageIdAsync(GameInstance instance, CancellationToken ct) =>
        instance.RootId is { } rootId
            ? LayoutFor(rootId) is { } layout ? await layout.GetAsync(instance.LocalId, ct).ConfigureAwait(false) : null
            : await Fluorite.GetByIdAsync(instance.Id, ct).ConfigureAwait(false);

    /// <summary>Apart from <see cref="_saving"/>: an update saves while it holds its turn.</summary>
    private readonly Dictionary<string, SemaphoreSlim> _updating = new(StringComparer.OrdinalIgnoreCase);

    private SemaphoreSlim Gate(Dictionary<string, SemaphoreSlim> map, string id)
    {
        lock (_lock)
        {
            if (!map.TryGetValue(id, out var gate))
                map[id] = gate = new SemaphoreSlim(1, 1);
            return gate;
        }
    }

    /// <summary>Whether a change to <paramref name="instance"/> also reaches its own launcher (always, for Fluorite's).</summary>
    public bool WritesBack(GameInstance instance) => instance.RootId is not { } rootId || LayoutFor(rootId) is { WritesBack: true };

    /// <summary>
    /// Gives the instance an icon: a copy of <paramref name="imagePath"/>, or the built-in <paramref name="builtInKey"/>,
    /// or (both null) none, which shows its letter tile. Another launcher's instance keeps the copy in Fluorite's notes
    /// beside it, and with write-back Prism gets it too. The icon it replaces is deleted if Fluorite made it.
    /// </summary>
    public Task SetIconAsync(GameInstance instance, string? imagePath, string? builtInKey, CancellationToken ct = default) =>
        SetIconAsync(instance, imagePath, builtInKey, instance.Manifest.IconColor, ct);

    /// <summary>As above, also giving the letter tile <paramref name="iconColor"/> (<see cref="IconColors"/>; null: the default).</summary>
    public async Task SetIconAsync(GameInstance instance, string? imagePath, string? builtInKey, string? iconColor, CancellationToken ct = default)
    {
        var dir = instance.IsExternal ? instance.MetadataDirectory : instance.Directory;
        var old = instance.Manifest.Icon;
        instance.Manifest.IconColor = IconColors.Normalize(iconColor);
        string? copy = null;
        if (imagePath is not null)
        {
            copy = await Task.Run(() => InstanceIcons.Import(imagePath, dir), ct).ConfigureAwait(false);
            (instance.Manifest.Icon, instance.Manifest.IconKey) = (copy, null);
        }
        else
        {
            (instance.Manifest.Icon, instance.Manifest.IconKey) = (null, builtInKey);
        }
        await SaveAsync(instance, ct).ConfigureAwait(false);
        foreach (var unused in new[] { old, copy }.Where(p => p is not null && !string.Equals(p, instance.Manifest.Icon, StringComparison.OrdinalIgnoreCase)))
            InstanceIcons.DeleteUnused(unused, dir, includeIconFiles: !instance.IsExternal);
    }

    private static bool Same(ExternalRoot a, ExternalRoot b) =>
        a.Path == b.Path && a.Kind == b.Kind && a.AllowWriteBack == b.AllowWriteBack && a.Launcher == b.Launcher;

    private static ExternalRoot Clone(ExternalRoot r) => new() { Id = r.Id, Path = r.Path, Kind = r.Kind, Launcher = r.Launcher, Enabled = r.Enabled, AllowWriteBack = r.AllowWriteBack };

    // ── Adding roots ──────────────────────────────────────────────────────

    /// <summary>
    /// Works out what kind of launcher folder <paramref name="path"/> is: a Prism/MultiMC data folder (or its
    /// <c>instances</c> folder), an official <c>.minecraft</c>, or an HMCL/PCL <c>.minecraft</c> with isolated versions.
    /// Also accepts a folder that contains <c>.minecraft</c>. Returns the normalised path.
    /// </summary>
    public static (LayoutKind Kind, OtherLauncher Launcher, string Path)? Detect(string path)
    {
        path = System.IO.Path.GetFullPath(path);
        if (!Directory.Exists(path))
            return null;

        if (File.Exists(System.IO.Path.Combine(path, "prismlauncher.cfg")) || File.Exists(System.IO.Path.Combine(path, "polymc.cfg")))
            return (LayoutKind.MultiMC, OtherLauncher.PrismLauncher, path);
        if (File.Exists(System.IO.Path.Combine(path, "multimc.cfg")))
            return (LayoutKind.MultiMC, OtherLauncher.MultiMC, path);
        if (HasInstanceFolders(System.IO.Path.Combine(path, "instances")))
            return (LayoutKind.MultiMC, OtherLauncher.PrismLauncher, path);
        if (HasInstanceFolders(path))
        {
            // The instances folder itself; prefer its parent when that's the data folder.
            var parent = System.IO.Path.GetDirectoryName(path);
            return parent is not null && (File.Exists(System.IO.Path.Combine(parent, "prismlauncher.cfg")) || File.Exists(System.IO.Path.Combine(parent, "multimc.cfg")))
                ? Detect(parent)
                : (LayoutKind.MultiMC, OtherLauncher.PrismLauncher, path);
        }

        var dotMinecraft = System.IO.Path.Combine(path, ".minecraft");
        if (!Directory.Exists(System.IO.Path.Combine(path, "versions")) && Directory.Exists(dotMinecraft))
            return Detect(dotMinecraft) is { } inner ? inner with { Launcher = LooksLikePcl(path) ? OtherLauncher.Pcl : inner.Launcher } : null;

        var versions = System.IO.Path.Combine(path, "versions");
        if (!Directory.Exists(versions) && !File.Exists(System.IO.Path.Combine(path, "launcher_profiles.json")))
            return null;

        if (IsIsolated(path))
            return (LayoutKind.Isolated, LooksLikePcl(path) || LooksLikePcl(System.IO.Path.GetDirectoryName(path)) ? OtherLauncher.Pcl : OtherLauncher.Hmcl, path);
        return File.Exists(System.IO.Path.Combine(path, "launcher_profiles.json")) || File.Exists(System.IO.Path.Combine(path, "launcher_profiles_microsoft_store.json"))
            ? (LayoutKind.Official, OtherLauncher.Official, path)
            : (LayoutKind.Isolated, OtherLauncher.Hmcl, path);
    }

    /// <summary>A <c>.minecraft</c> where some version keeps its own game data (HMCL/PCL "version isolation").</summary>
    public static bool IsIsolated(string dotMinecraft)
    {
        var versions = System.IO.Path.Combine(dotMinecraft, "versions");
        try
        {
            return Directory.Exists(versions) && Directory.EnumerateDirectories(versions).Any(d =>
                File.Exists(System.IO.Path.Combine(d, "hmclversion.cfg"))
                || Directory.Exists(System.IO.Path.Combine(d, ".hmcl"))
                || Directory.Exists(System.IO.Path.Combine(d, "PCL"))
                || Directory.Exists(System.IO.Path.Combine(d, "saves"))
                || Directory.Exists(System.IO.Path.Combine(d, "mods")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool LooksLikePcl(string? dir)
    {
        if (dir is null || !Directory.Exists(dir))
            return false;
        try
        {
            return Directory.Exists(System.IO.Path.Combine(dir, "PCL"))
                || Directory.EnumerateFiles(dir, "Plain Craft Launcher*.exe").Any()
                || (Directory.Exists(System.IO.Path.Combine(dir, "versions"))
                    && Directory.EnumerateDirectories(System.IO.Path.Combine(dir, "versions")).Any(d => Directory.Exists(System.IO.Path.Combine(d, "PCL"))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool HasInstanceFolders(string dir)
    {
        try
        {
            return Directory.Exists(dir) && Directory.EnumerateDirectories(dir).Any(d => File.Exists(System.IO.Path.Combine(d, "instance.cfg")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>A short id for a new root: <c>prism</c>, <c>official</c>, <c>hmcl-2</c>…</summary>
    public static string ProposeId(OtherLauncher launcher, IEnumerable<string> taken)
    {
        var baseId = launcher switch
        {
            OtherLauncher.PrismLauncher => "prism",
            OtherLauncher.MultiMC => "multimc",
            OtherLauncher.Official => "official",
            OtherLauncher.Hmcl => "hmcl",
            OtherLauncher.Pcl => "pcl",
            _ => launcher.ToString().ToLowerInvariant(),
        };
        var used = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var id = baseId;
        for (var i = 2; used.Contains(id); i++)
            id = $"{baseId}-{i}";
        return id;
    }
}

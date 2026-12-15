using Fluorite.App.ViewModels;
using Fluorite.App.Views;
using Fluorite.Core;
using Fluorite.Core.Instances;
using Fluorite.Core.Launch;
using Fluorite.Core.Servers;
using Fluorite.Core.Settings;
using Fluorite.Core.Worlds;
using Fluorite.Platform.Windows.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;

namespace Fluorite.App.Services;

/// <summary>Result of creating a shortcut: where it was written, which mode placed it there, and its label.</summary>
public readonly record struct ShortcutResult(string Path, ShortcutLocation Location, string Label);

/// <summary>A shortcut discovered in Fluorite's Start menu Programs folder.</summary>
public sealed record StartMenuShortcutEntry(
    string FilePath,
    string Name,
    string? Url,
    string? IconPath,
    FluoriteShortcutTarget? LaunchTarget,
    GameInstance? Instance,
    string? WorldDisplayName,
    bool IsWorldMissing,
    bool IsIconMissing,
    bool UsesLegacyInstanceId)
{
    public bool IsInstanceMissing => LaunchTarget is not null && Instance is null;
    public bool IsBroken => IsInstanceMissing || IsWorldMissing;
    public bool CanManageTarget => Instance is not null && !IsWorldMissing;
    public bool HasExistingIcon => !string.IsNullOrWhiteSpace(IconPath) && !IsIconMissing;
}

/// <summary>Result of scanning Fluorite's Start menu shortcut folder off the UI thread.</summary>
public sealed record StartMenuShortcutSnapshot(bool FolderExists, IReadOnlyList<StartMenuShortcutEntry> Entries);

/// <summary>An item-specific icon (world <c>icon.png</c> or server base64 PNG) passed to <see cref="ShortcutService"/>.</summary>
public readonly record struct ShortcutIconSource(string? FilePath, byte[]? Bytes)
{
    public static ShortcutIconSource? FromFile(string? path) =>
        !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? new(path, null) : null;

    public static ShortcutIconSource? FromBase64(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
            return null;
        try
        {
            return new(null, Convert.FromBase64String(base64));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

/// <summary>Full per-shortcut configuration (initialized from <see cref="LauncherSettings"/> or customized in the Advanced dialog).</summary>
public sealed record ShortcutCreationOptions
{
    public required string Label { get; init; }
    public ShortcutLocation Location { get; init; }
    public string? CustomFolder { get; init; }
    public ShortcutIconKind IconKind { get; init; }
    public string? CustomIconPath { get; init; }
    public string? CustomIconKey { get; init; }
    public ShortcutIconFallback IconFallback { get; init; }
    public ShortcutIconShape IconShape { get; init; }
    public string? IconBackground { get; init; }
    public int IconPadding { get; init; }
    public bool IconBadge { get; init; }

    public ShortcutIconStyle ToStyle(bool allowBadge) => new(
        IconShape,
        ShortcutIconBuilder.ResolveColor(IconBackground),
        IconPadding,
        allowBadge && IconBadge);

    public static ShortcutCreationOptions FromSettings(LauncherSettings settings, string label, ShortcutLocation? locationOverride = null) => new()
    {
        Label = label,
        Location = locationOverride ?? settings.ShortcutLocation,
        CustomFolder = ShortcutPaths.NormalizeFolder(settings.ShortcutFolder),
        IconKind = settings.ShortcutIcon,
        CustomIconPath = ShortcutPaths.NormalizeIconPath(settings.ShortcutIconPath),
        CustomIconKey = string.IsNullOrWhiteSpace(settings.ShortcutIconKey) ? null : settings.ShortcutIconKey.Trim(),
        IconFallback = settings.ShortcutIconFallback,
        IconShape = settings.ShortcutIconShape,
        IconBackground = IconColors.Normalize(settings.ShortcutIconBackground),
        IconPadding = Math.Clamp(settings.ShortcutIconPadding, 0, LauncherSettings.MaxShortcutIconPadding),
        IconBadge = settings.ShortcutIconBadge,
    };

    public void ApplyTo(LauncherSettings settings, bool includeLocation = true)
    {
        if (includeLocation)
        {
            settings.ShortcutLocation = Location;
            settings.ShortcutFolder = ShortcutPaths.NormalizeFolder(CustomFolder);
        }
        settings.ShortcutIcon = IconKind;
        settings.ShortcutIconPath = ShortcutPaths.NormalizeIconPath(CustomIconPath);
        settings.ShortcutIconKey = string.IsNullOrWhiteSpace(CustomIconKey) ? null : CustomIconKey.Trim();
        settings.ShortcutIconFallback = IconFallback;
        settings.ShortcutIconShape = IconShape;
        settings.ShortcutIconBackground = IconColors.Normalize(IconBackground);
        settings.ShortcutIconPadding = Math.Clamp(IconPadding, 0, LauncherSettings.MaxShortcutIconPadding);
        settings.ShortcutIconBadge = IconBadge;
    }
}

/// <summary>Shortcuts that launch an instance via <c>fluorite://launch/&lt;uuid&gt;</c>, optionally into a world or server.</summary>
public sealed class ShortcutService(SettingsService settings, InstanceRegistry registry)
{
    public static string DesktopFolder => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    public static string StartMenuProgramsFolder => Environment.GetFolderPath(Environment.SpecialFolder.Programs);

    public static string? StartMenuFolder => ShortcutPaths.ResolveStartMenuFolder(StartMenuProgramsFolder);

    /// <summary>Raised when shortcuts in Fluorite's Start menu folder are created, edited, renamed, refreshed or removed.</summary>
    public event EventHandler? StartMenuShortcutsChanged;

    public static string? ResolveFolder(ShortcutLocation location, string? customFolder) =>
        ShortcutPaths.ResolveFolder(location, customFolder, DesktopFolder, StartMenuProgramsFolder);

    /// <summary>Formats the default shortcut label for <paramref name="instance"/> (and optional world/server) using configured name templates.</summary>
    public string FormatShortcutName(GameInstance instance, QuickPlay? quickPlay = null, string? itemDisplayName = null)
    {
        var s = settings.Current;
        var (template, defaultTemplate) = quickPlay?.Kind switch
        {
            QuickPlayKind.Singleplayer => (s.ShortcutWorldNameTemplate, ShortcutNameTemplate.DefaultWorld),
            QuickPlayKind.Multiplayer => (s.ShortcutServerNameTemplate, ShortcutNameTemplate.DefaultServer),
            _ => (s.ShortcutInstanceNameTemplate, ShortcutNameTemplate.DefaultInstance),
        };
        var context = ShortcutNameContext.FromInstance(instance, quickPlay, itemDisplayName);
        return ShortcutNameTemplate.Render(template, context, defaultTemplate);
    }

    /// <summary>
    /// Creates a shortcut at <paramref name="locationOverride"/>, or at the configured location when null (Desktop, Start
    /// Menu, custom folder, or via a Save dialog). Returns <c>null</c> if the user cancels the Save dialog.
    /// </summary>
    /// <param name="label">Shortcut name; rendered from the configured name template when null.</param>
    public Task<ShortcutResult?> CreateShortcutAsync(
        GameInstance instance,
        QuickPlay? quickPlay = null,
        string? label = null,
        ShortcutLocation? locationOverride = null,
        ShortcutIconSource? itemIcon = null)
    {
        var options = ShortcutCreationOptions.FromSettings(settings.Current, label ?? FormatShortcutName(instance, quickPlay), locationOverride);
        return CreateShortcutAsync(instance, quickPlay, options, itemIcon);
    }

    /// <summary>
    /// Opens the Advanced shortcut dialog prefilled with current defaults, then creates the shortcut with the chosen
    /// options (and optionally saves them as defaults). Returns <c>null</c> if cancelled.
    /// </summary>
    public async Task<ShortcutResult?> CreateShortcutInteractiveAsync(
        GameInstance instance,
        QuickPlay? quickPlay = null,
        string? label = null,
        ShortcutIconSource? itemIcon = null)
    {
        var initial = ShortcutCreationOptions.FromSettings(settings.Current, label ?? FormatShortcutName(instance, quickPlay));
        if (await ShortcutDialog.ShowAsync(this, instance, initial, itemIcon) is not { } choice)
            return null;
        if (choice.SaveAsDefaults)
        {
            choice.Options.ApplyTo(settings.Current);
            settings.Save();
        }
        return await CreateShortcutAsync(instance, quickPlay, choice.Options, itemIcon);
    }

    /// <summary>Creates a shortcut using explicit <paramref name="options"/>.</summary>
    public async Task<ShortcutResult?> CreateShortcutAsync(
        GameInstance instance,
        QuickPlay? quickPlay,
        ShortcutCreationOptions options,
        ShortcutIconSource? itemIcon = null)
    {
        var name = string.IsNullOrWhiteSpace(options.Label) ? instance.Name : options.Label.Trim();
        var folder = ResolveFolder(options.Location, options.CustomFolder);

        if (folder is null)
        {
            var picked = await PickSavePathAsync(name);
            if (picked is null)
                return null;
            EnsureProtocolRegistered();
            var pickedUri = ActivationRequest.LaunchUri(await registry.EnsureUuidAsync(instance), quickPlay);
            var iconPath = await ResolveIconPathAsync(instance, options, itemIcon);
            var saved = ShellIntegration.CreateUrlShortcutAt(picked, pickedUri, iconPath);
            NotifyIfInStartMenu(saved);
            return new ShortcutResult(saved, ShortcutLocation.AskEachTime, name);
        }

        EnsureProtocolRegistered();
        var uri = ActivationRequest.LaunchUri(await registry.EnsureUuidAsync(instance), quickPlay);
        var resolvedIcon = await ResolveIconPathAsync(instance, options, itemIcon);
        var path = settings.Current.ShortcutAvoidOverwrite
            ? ShellIntegration.CreateUrlShortcutAt(UrlShortcutFile.ResolveUniquePath(folder, name, File.Exists), uri, resolvedIcon)
            : ShellIntegration.CreateUrlShortcut(folder, name, uri, resolvedIcon);
        NotifyIfInStartMenu(path);
        var expectedStem = ShellIntegration.SafeShortcutFileName(name);
        var actualStem = Path.GetFileNameWithoutExtension(path);
        var actualLabel = string.Equals(actualStem, expectedStem, StringComparison.OrdinalIgnoreCase) ? name : actualStem;
        return new ShortcutResult(path, options.Location, actualLabel);
    }

    // ── Start menu shortcut manager ──────────────────────────────────────

    /// <summary>Lists all <c>.url</c> shortcuts in Fluorite's Start menu folder and resolves their target instances/worlds off the UI thread.</summary>
    public Task<StartMenuShortcutSnapshot> ListStartMenuShortcutsAsync(CancellationToken ct = default)
    {
        var folder = StartMenuFolder;
        if (folder is null)
            return Task.FromResult(new StartMenuShortcutSnapshot(false, []));

        return Task.Run(async () =>
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(folder))
                return new StartMenuShortcutSnapshot(false, []);

            string[] files;
            try
            {
                files = Directory.GetFiles(folder, "*" + UrlShortcutFile.Extension, SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new StartMenuShortcutSnapshot(true, []);
            }

            if (files.Length == 0)
                return new StartMenuShortcutSnapshot(true, []);

            IReadOnlyList<GameInstance> instances;
            try
            {
                instances = await registry.GetInstancesAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                instances = [];
            }

            var byUuid = new Dictionary<Guid, GameInstance>();
            var byId = new Dictionary<string, GameInstance>(StringComparer.OrdinalIgnoreCase);
            foreach (var inst in instances)
            {
                byId.TryAdd(inst.Id, inst);
                if (InstanceRegistry.TryParseUuid(inst.Uuid, out var guid))
                    byUuid.TryAdd(guid, inst);
            }

            Array.Sort(files, (a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(
                Path.GetFileNameWithoutExtension(a),
                Path.GetFileNameWithoutExtension(b)));

            var entries = new List<StartMenuShortcutEntry>(files.Length);
            foreach (var filePath in files)
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileNameWithoutExtension(filePath);
                if (!UrlShortcutFile.TryRead(filePath, out var data))
                    continue;

                var isLaunch = UrlShortcutFile.TryParseLaunchUrl(data.Url, out var target);
                GameInstance? resolved = null;
                var usesLegacyId = false;
                if (isLaunch)
                {
                    if (InstanceRegistry.TryParseUuid(target.InstanceTarget, out var guid))
                    {
                        if (!byUuid.TryGetValue(guid, out resolved))
                            byId.TryGetValue(target.InstanceTarget, out resolved);
                    }
                    else if (byId.TryGetValue(target.InstanceTarget, out resolved))
                    {
                        usesLegacyId = true;
                    }
                }

                string? worldName = null;
                var worldMissing = false;
                if (resolved is not null && target?.QuickPlay is { Kind: QuickPlayKind.Singleplayer } sp)
                {
                    var world = new WorldStore(resolved.GameDirectory).Find(sp.Target);
                    if (world is not null)
                        worldName = world.Name;
                    else
                        worldMissing = true;
                }

                var iconMissing = !string.IsNullOrWhiteSpace(data.IconFile) && !File.Exists(data.IconFile);
                entries.Add(new StartMenuShortcutEntry(
                    filePath,
                    name,
                    data.Url,
                    data.IconFile,
                    isLaunch ? target : null,
                    resolved,
                    worldName,
                    worldMissing,
                    iconMissing,
                    usesLegacyId));
            }
            return new StartMenuShortcutSnapshot(true, entries);
        }, ct);
    }

    /// <summary>Opens a compact picker to add an instance shortcut directly to Fluorite's Start menu folder.</summary>
    public async Task<ShortcutResult?> AddStartMenuShortcutInteractiveAsync()
    {
        IReadOnlyList<GameInstance> instances;
        try
        {
            instances = await Task.Run(() => registry.GetInstancesAsync());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("StartMenu_AddTitle"), ex.Message);
            return null;
        }

        var visible = instances
            .Where(i => !settings.Current.IsHidden(i.Manifest))
            .OrderByDescending(i => i.Manifest.Stats.LastPlayed ?? i.Manifest.Created)
            .ToList();
        var choices = visible.Count > 0
            ? visible
            : instances.OrderByDescending(i => i.Manifest.Stats.LastPlayed ?? i.Manifest.Created).ToList();

        if (choices.Count == 0)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("StartMenu_AddTitle"), Loc.Get("StartMenu_NoInstances"));
            return null;
        }

        var instanceCombo = new ComboBox
        {
            Header = Loc.Get("StartMenu_AddInstance"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        foreach (var inst in choices)
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = inst.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            stack.Children.Add(new TextBlock
            {
                Text = InstanceItem.DescribeVersion(inst.Manifest),
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            instanceCombo.Items.Add(new ComboBoxItem { Content = stack, Tag = inst });
        }
        instanceCombo.SelectedIndex = 0;

        var initialLabel = FormatShortcutName(choices[0]);
        var nameBox = new TextBox
        {
            Header = Loc.Get("ShortcutDialog_Name"),
            Text = initialLabel,
            MaxLength = 120,
        };
        var fileHint = new TextBlock
        {
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var panel = new StackPanel
        {
            Spacing = 12,
            MinWidth = 380,
            Children =
            {
                instanceCombo,
                new StackPanel { Spacing = 4, Children = { nameBox, fileHint } },
            },
        };

        var dialog = Dialogs.Create(
            Loc.Get("StartMenu_AddTitle"),
            panel,
            primary: Loc.Get("StartMenu_AddAction"),
            secondary: Loc.Get("StartMenu_CustomizeAction"));

        var lastAutoName = initialLabel;
        void UpdateState()
        {
            var trimmed = nameBox.Text.Trim();
            var valid = trimmed.Length > 0 && instanceCombo.SelectedIndex >= 0;
            dialog.IsPrimaryButtonEnabled = valid;
            dialog.IsSecondaryButtonEnabled = valid;
            fileHint.Text = trimmed.Length > 0 ? ShellIntegration.SafeShortcutFileName(trimmed) + UrlShortcutFile.Extension : "";
        }

        instanceCombo.SelectionChanged += (_, _) =>
        {
            if (instanceCombo.SelectedIndex is >= 0 and var idx && idx < choices.Count)
            {
                var nextName = FormatShortcutName(choices[idx]);
                if (string.IsNullOrWhiteSpace(nameBox.Text)
                    || string.Equals(nameBox.Text.Trim(), lastAutoName, StringComparison.Ordinal))
                {
                    nameBox.Text = nextName;
                }
                lastAutoName = nextName;
                UpdateState();
            }
        };
        nameBox.TextChanged += (_, _) => UpdateState();
        UpdateState();

        var result = await Dialogs.ShowAsync(dialog);
        if (result == ContentDialogResult.None || instanceCombo.SelectedIndex < 0 || instanceCombo.SelectedIndex >= choices.Count)
            return null;

        var selected = choices[instanceCombo.SelectedIndex];
        var label = nameBox.Text.Trim();
        var initial = ShortcutCreationOptions.FromSettings(settings.Current, label, ShortcutLocation.StartMenu);

        if (result == ContentDialogResult.Secondary)
        {
            if (await ShortcutDialog.ShowAsync(
                    this,
                    selected,
                    initial,
                    title: Loc.Get("StartMenu_AddTitle"),
                    primaryButtonText: Loc.Get("StartMenu_AddAction"),
                    lockLocation: true) is not { } choice)
                return null;

            if (choice.SaveAsDefaults)
            {
                choice.Options.ApplyTo(settings.Current, includeLocation: false);
                settings.Save();
            }
            var finalOptions = choice.Options with { Location = ShortcutLocation.StartMenu };
            return await CreateShortcutAsync(selected, quickPlay: null, finalOptions);
        }

        return await CreateShortcutAsync(selected, quickPlay: null, initial);
    }

    /// <summary>Creates Start menu shortcuts for all visible instances that do not yet have one.</summary>
    public async Task<int> AddAllMissingStartMenuShortcutsAsync(
        IReadOnlyList<StartMenuShortcutEntry> existingEntries,
        Action? onWriteStarted = null)
    {
        if (StartMenuFolder is not { } folder)
            return 0;

        IReadOnlyList<GameInstance> instances;
        try
        {
            instances = await Task.Run(() => registry.GetInstancesAsync());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("StartMenu_AddAllTitle"), ex.Message);
            return 0;
        }

        var visible = instances
            .Where(i => !settings.Current.IsHidden(i.Manifest))
            .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        if (visible.Count == 0)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("StartMenu_AddAllTitle"), Loc.Get("StartMenu_NoInstances"));
            return 0;
        }

        var existingInstanceIds = new HashSet<string>(
            existingEntries
                .Where(e => e.Instance is not null && e.LaunchTarget?.QuickPlay is null)
                .Select(e => e.Instance!.Id),
            StringComparer.OrdinalIgnoreCase);

        var missing = visible.Where(i => !existingInstanceIds.Contains(i.Id)).ToList();
        if (missing.Count == 0)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("StartMenu_AddAllTitle"), Loc.Get("StartMenu_AddAllAlreadyPresent"));
            return 0;
        }

        var message = missing.Count == 1
            ? Loc.Get("StartMenu_AddAllConfirmOne")
            : Loc.Format("StartMenu_AddAllConfirmMany", missing.Count);
        if (await Dialogs.ShowAsync(Loc.Get("StartMenu_AddAllTitle"), Dialogs.Text(message), Loc.Get("StartMenu_AddAction"))
            != ContentDialogResult.Primary)
            return 0;

        onWriteStarted?.Invoke();
        var avoidOverwrite = settings.Current.ShortcutAvoidOverwrite;
        var batch = missing
            .Select(instance =>
            {
                var label = FormatShortcutName(instance);
                return (Instance: instance, Label: label, Options: ShortcutCreationOptions.FromSettings(settings.Current, label, ShortcutLocation.StartMenu));
            })
            .ToList();

        var added = 0;
        try
        {
            await Task.Run(async () =>
            {
                EnsureProtocolRegistered();
                var batchPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (instance, label, options) in batch)
                {
                    var uri = ActivationRequest.LaunchUri(await registry.EnsureUuidAsync(instance).ConfigureAwait(false));
                    var iconPath = await ResolveIconPathAsync(instance, options, itemIcon: null).ConfigureAwait(false);
                    var targetPath = UrlShortcutFile.ResolveUniquePath(
                        folder,
                        label,
                        p => batchPaths.Contains(p) || (avoidOverwrite && File.Exists(p)));
                    ShellIntegration.CreateUrlShortcutAt(targetPath, uri, iconPath);
                    batchPaths.Add(targetPath);
                    added++;
                }
            });
        }
        finally
        {
            if (added > 0)
                StartMenuShortcutsChanged?.Invoke(this, EventArgs.Empty);
        }
        return added;
    }

    /// <summary>Edits a Start menu shortcut's name and icon style, replacing the <c>.url</c> file cleanly.</summary>
    public async Task<ShortcutResult?> EditStartMenuShortcutAsync(StartMenuShortcutEntry entry)
    {
        if (entry.Instance is not { } instance)
            return null;

        var quickPlay = entry.LaunchTarget?.QuickPlay;
        var itemIcon = await ResolveItemIconAsync(instance, quickPlay);
        var initial = ShortcutCreationOptions.FromSettings(settings.Current, entry.Name, ShortcutLocation.StartMenu);
        if (await ShortcutDialog.ShowAsync(
                this,
                instance,
                initial,
                itemIcon,
                title: Loc.Get("StartMenu_EditTitle"),
                primaryButtonText: Loc.Get("Common_Save/Content"),
                lockLocation: true) is not { } choice)
            return null;

        if (choice.SaveAsDefaults)
        {
            choice.Options.ApplyTo(settings.Current, includeLocation: false);
            settings.Save();
        }

        var options = choice.Options with { Location = ShortcutLocation.StartMenu };
        var newName = string.IsNullOrWhiteSpace(options.Label) ? entry.Name : options.Label.Trim();
        var renameCheck = UrlShortcutFile.ValidateRename(entry.FilePath, newName, File.Exists, out var targetPath);
        if (renameCheck == ShortcutRenameValidation.AlreadyExists)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("StartMenu_EditTitle"), Loc.Get("StartMenu_RenameExists"));
            return null;
        }
        if (string.IsNullOrEmpty(targetPath))
            targetPath = entry.FilePath;

        // Handle case-only rename first so NTFS updates the filename casing before rewriting content.
        if (string.Equals(entry.FilePath, targetPath, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(entry.FilePath, targetPath, StringComparison.Ordinal)
            && File.Exists(entry.FilePath))
        {
            MoveCaseOnly(entry.FilePath, targetPath);
        }

        var saved = await Task.Run(async () =>
        {
            EnsureProtocolRegistered();
            var uri = ActivationRequest.LaunchUri(await registry.EnsureUuidAsync(instance).ConfigureAwait(false), quickPlay);
            var resolvedIcon = await ResolveIconPathAsync(instance, options, itemIcon).ConfigureAwait(false);
            var written = ShellIntegration.CreateUrlShortcutAt(targetPath, uri, resolvedIcon);

            if (!string.Equals(entry.FilePath, written, StringComparison.OrdinalIgnoreCase) && File.Exists(entry.FilePath))
                File.Delete(entry.FilePath);
            return written;
        });

        StartMenuShortcutsChanged?.Invoke(this, EventArgs.Empty);
        return new ShortcutResult(saved, ShortcutLocation.StartMenu, newName);
    }

    /// <summary>
    /// Rewrites a Start menu shortcut in place using the current default shortcut icon settings and the instance's UUID.
    /// </summary>
    public async Task<bool> RefreshStartMenuShortcutAsync(StartMenuShortcutEntry entry)
    {
        var options = ShortcutCreationOptions.FromSettings(settings.Current, entry.Name, ShortcutLocation.StartMenu);
        var updated = await Task.Run(async () =>
        {
            EnsureProtocolRegistered();
            return await RefreshStartMenuShortcutCoreAsync(entry, options).ConfigureAwait(false);
        });
        if (!updated)
            return false;
        StartMenuShortcutsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Refreshes all valid Fluorite launch shortcuts in the Start menu folder with current icon defaults and UUIDs.</summary>
    public async Task<int> RefreshAllStartMenuShortcutsAsync(IReadOnlyList<StartMenuShortcutEntry> entries)
    {
        var snapshot = entries
            .Select(e => (Entry: e, Options: ShortcutCreationOptions.FromSettings(settings.Current, e.Name, ShortcutLocation.StartMenu)))
            .ToList();

        var updated = 0;
        try
        {
            await Task.Run(async () =>
            {
                EnsureProtocolRegistered();
                foreach (var (entry, options) in snapshot)
                {
                    if (await RefreshStartMenuShortcutCoreAsync(entry, options).ConfigureAwait(false))
                        updated++;
                }
            });
        }
        finally
        {
            if (updated > 0)
                StartMenuShortcutsChanged?.Invoke(this, EventArgs.Empty);
        }
        return updated;
    }

    /// <summary>Renames a Start menu <c>.url</c> file within Fluorite's Start menu folder.</summary>
    public string RenameStartMenuShortcut(string filePath, string newName)
    {
        var validation = UrlShortcutFile.ValidateRename(filePath, newName, File.Exists, out var targetPath);
        if (validation == ShortcutRenameValidation.Unchanged)
            return filePath;
        if (validation == ShortcutRenameValidation.Empty)
            throw new ArgumentException("Shortcut name cannot be empty.", nameof(newName));
        if (validation == ShortcutRenameValidation.AlreadyExists)
            throw new IOException($"A shortcut named \"{Path.GetFileNameWithoutExtension(targetPath)}\" already exists.");

        if (string.Equals(filePath, targetPath, StringComparison.OrdinalIgnoreCase))
            MoveCaseOnly(filePath, targetPath);
        else
            File.Move(filePath, targetPath);

        StartMenuShortcutsChanged?.Invoke(this, EventArgs.Empty);
        return targetPath;
    }

    /// <summary>Sends a Start menu shortcut to the Recycle Bin.</summary>
    public void DeleteStartMenuShortcut(string filePath)
    {
        if (File.Exists(filePath))
            RecycleBin.Send(filePath);
        StartMenuShortcutsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Sends multiple Start menu shortcuts to the Recycle Bin.</summary>
    public int DeleteStartMenuShortcuts(IEnumerable<string> filePaths)
    {
        var deleted = 0;
        try
        {
            foreach (var path in filePaths)
            {
                if (!File.Exists(path))
                    continue;
                RecycleBin.Send(path);
                deleted++;
            }
        }
        finally
        {
            if (deleted > 0)
                StartMenuShortcutsChanged?.Invoke(this, EventArgs.Empty);
        }
        return deleted;
    }

    private async Task<bool> RefreshStartMenuShortcutCoreAsync(StartMenuShortcutEntry entry, ShortcutCreationOptions options)
    {
        if (entry.Instance is not { } instance || entry.IsWorldMissing || !File.Exists(entry.FilePath))
            return false;

        var quickPlay = entry.LaunchTarget?.QuickPlay;
        var itemIcon = await ResolveItemIconAsync(instance, quickPlay).ConfigureAwait(false);
        var uri = ActivationRequest.LaunchUri(await registry.EnsureUuidAsync(instance).ConfigureAwait(false), quickPlay);
        var resolvedIcon = await ResolveIconPathAsync(instance, options, itemIcon).ConfigureAwait(false);
        ShellIntegration.CreateUrlShortcutAt(entry.FilePath, uri, resolvedIcon);
        return true;
    }

    private static async Task<ShortcutIconSource?> ResolveItemIconAsync(GameInstance instance, QuickPlay? quickPlay)
    {
        if (quickPlay is { Kind: QuickPlayKind.Singleplayer } sp)
        {
            var iconPath = await Task.Run(() => new WorldStore(instance.GameDirectory).Find(sp.Target)?.IconPath);
            return ShortcutIconSource.FromFile(iconPath);
        }
        if (quickPlay is { Kind: QuickPlayKind.Multiplayer } mp)
        {
            var iconBase64 = await Task.Run(() =>
            {
                try
                {
                    return ServerList.Load(instance.GameDirectory).Servers
                        .FirstOrDefault(s => string.Equals(s.Address.Trim(), mp.Target.Trim(), StringComparison.OrdinalIgnoreCase))
                        ?.IconBase64;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    return null;
                }
            });
            return ShortcutIconSource.FromBase64(iconBase64);
        }
        return null;
    }

    private void NotifyIfInStartMenu(string filePath)
    {
        if (StartMenuFolder is not { } startMenu)
            return;
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (dir is not null && string.Equals(
            Path.TrimEndingDirectorySeparator(dir),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(startMenu)),
            StringComparison.OrdinalIgnoreCase))
        {
            StartMenuShortcutsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static void MoveCaseOnly(string sourcePath, string targetPath)
    {
        var dir = Path.GetDirectoryName(sourcePath)!;
        var tempPath = Path.Combine(dir, $".rename-{Guid.NewGuid():N}{UrlShortcutFile.Extension}");
        File.Move(sourcePath, tempPath);
        try
        {
            File.Move(tempPath, targetPath);
        }
        catch
        {
            if (File.Exists(tempPath) && !File.Exists(sourcePath))
                File.Move(tempPath, sourcePath);
            throw;
        }
    }

    /// <summary>Renders a live preview of how a shortcut for <paramref name="instance"/> will look under <paramref name="options"/>.</summary>
    public Task<ImageSource?> RenderPreviewAsync(
        GameInstance instance,
        ShortcutCreationOptions options,
        ShortcutIconSource? itemIcon = null,
        int size = 96) =>
        ResolveIconAsync(
            instance,
            options,
            itemIcon,
            fromFile: (path, style) => ShortcutIconBuilder.RenderFilePreviewAsync(path, style, size),
            fromBytes: (bytes, style) => ShortcutIconBuilder.RenderBytesPreviewAsync(bytes, style, size: size),
            fromLetterTile: (initial, bg, style) => ShortcutIconBuilder.RenderLetterTilePreviewAsync(initial, bg, style, size),
            fromLauncher: style => ShortcutIconBuilder.RenderFilePreviewAsync(ShortcutIconBuilder.LauncherSvgPath, style, size));

    private async Task<string> ResolveIconPathAsync(GameInstance instance, ShortcutCreationOptions options, ShortcutIconSource? itemIcon) =>
        await ResolveIconAsync<string>(
            instance,
            options,
            itemIcon,
            fromFile: ShortcutIconBuilder.BuildFromFileAsync,
            fromBytes: (bytes, style) => ShortcutIconBuilder.BuildFromBytesAsync(bytes, style),
            fromLetterTile: ShortcutIconBuilder.BuildLetterTileAsync,
            fromLauncher: async style => await ResolveLauncherIconAsync(style))
        ?? StableLauncherIconPath();

    /// <summary>Single icon-resolution chain shared by both live previews and <c>.ico</c> generation so they never drift.</summary>
    private async Task<T?> ResolveIconAsync<T>(
        GameInstance instance,
        ShortcutCreationOptions options,
        ShortcutIconSource? itemIcon,
        Func<string, ShortcutIconStyle, Task<T?>> fromFile,
        Func<byte[], ShortcutIconStyle, Task<T?>> fromBytes,
        Func<string, (byte R, byte G, byte B)?, ShortcutIconStyle, Task<T?>> fromLetterTile,
        Func<ShortcutIconStyle, Task<T?>> fromLauncher) where T : class
    {
        var itemStyle = options.ToStyle(allowBadge: true);
        var launcherStyle = options.ToStyle(allowBadge: false);

        switch (options.IconKind)
        {
            case ShortcutIconKind.LauncherIcon:
                return await fromLauncher(launcherStyle);

            case ShortcutIconKind.CustomIcon:
                if (ShortcutPaths.NormalizeIconPath(options.CustomIconPath) is { } custom
                    && await fromFile(custom, itemStyle) is { } customResult)
                    return customResult;
                if (InstanceItem.BuiltInIconPath(options.CustomIconKey) is { } customBuiltIn
                    && await fromFile(customBuiltIn, itemStyle) is { } builtInResult)
                    return builtInResult;
                return await fromLauncher(launcherStyle);

            case ShortcutIconKind.ItemIcon:
            default:
                if (itemIcon is { } src)
                {
                    var itemResult = src.FilePath is { } fp
                        ? await fromFile(fp, itemStyle)
                        : src.Bytes is { } b ? await fromBytes(b, itemStyle) : null;
                    if (itemResult is not null)
                        return itemResult;
                }
                if (instance.Manifest.Icon is { } instanceIcon
                    && await fromFile(instanceIcon, itemStyle) is { } instanceResult)
                    return instanceResult;
                if (InstanceItem.BuiltInIconPath(instance.Manifest.IconKey) is { } builtIn
                    && await fromFile(builtIn, itemStyle) is { } biResult)
                    return biResult;
                if (options.IconFallback == ShortcutIconFallback.LetterTile)
                {
                    var initial = string.IsNullOrEmpty(instance.Name) ? "?" : instance.Name[..1].ToUpperInvariant();
                    var colorName = IconColors.Effective(instance.Manifest.IconColor, settings.Current.IconColor);
                    var tileBg = ShortcutIconBuilder.ResolveColor(colorName);
                    if (await fromLetterTile(initial, tileBg, itemStyle) is { } tileResult)
                        return tileResult;
                }
                return await fromLauncher(launcherStyle);
        }
    }

    private static async Task<string> ResolveLauncherIconAsync(ShortcutIconStyle style)
    {
        if (!style.IsPlain
            && File.Exists(ShortcutIconBuilder.LauncherSvgPath)
            && await ShortcutIconBuilder.BuildFromFileAsync(ShortcutIconBuilder.LauncherSvgPath, style) is { } styled)
            return styled;
        return StableLauncherIconPath();
    }

    /// <summary>Human-readable summary of a custom shortcut icon selection (file path, built-in icon name, or unset hint).</summary>
    public static string FormatCustomIconDisplay(string? iconPath, string? iconKey) =>
        !string.IsNullOrEmpty(iconPath) ? iconPath
        : !string.IsNullOrEmpty(iconKey) ? Loc.Format("Settings_ShortcutIconBuiltInNamed", iconKey.Replace('_', ' '))
        : Loc.Get("Settings_ShortcutIconNotSet");

    /// <summary>Human-readable summary of a shortcut destination folder for Settings and the Advanced dialog.</summary>
    public static string FormatFolderDisplay(ShortcutLocation location, string? customFolder) => location switch
    {
        ShortcutLocation.AskEachTime => Loc.Get("Settings_ShortcutFolderAskHint"),
        ShortcutLocation.CustomFolder when string.IsNullOrEmpty(customFolder) => Loc.Get("Settings_ShortcutFolderNotSet"),
        _ => ResolveFolder(location, customFolder) ?? "",
    };

    /// <summary>Formats the confirmation message shown after a shortcut is created.</summary>
    public static string FormatCreated(string subject, ShortcutResult result) => result.Location switch
    {
        ShortcutLocation.Desktop => Loc.Format("Shortcut_CreatedDesktop", subject),
        ShortcutLocation.StartMenu => Loc.Format("Shortcut_CreatedStartMenu", subject),
        _ => Loc.Format("Shortcut_CreatedIn", subject, Path.GetDirectoryName(result.Path) ?? result.Path),
    };

    /// <summary>Exceptions that can occur when writing a shortcut (e.g. unwritable folder, missing drive, or removed external root).</summary>
    public static bool IsWriteError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException;

    private static void EnsureProtocolRegistered()
    {
        // Packaged: the protocol comes from the manifest. Unpackaged: register it per-user on first use.
        if (Environment.ProcessPath is { } exe)
            ShellIntegration.EnsureProtocolRegistered(exe);
    }

    private static async Task<string?> PickSavePathAsync(string displayName)
    {
        if ((Dialogs.Owner ?? App.Window) is not { } window)
            return null;
        var picker = new FileSavePicker(window.AppWindow.Id)
        {
            SuggestedStartLocation = PickerLocationId.Desktop,
            SuggestedFileName = ShellIntegration.SafeShortcutFileName(displayName),
            DefaultFileExtension = ".url",
        };
        picker.FileTypeChoices.Add(Loc.Get("Shortcut_UrlFileType"), new List<string> { ".url" });
        return (await picker.PickSaveFileAsync())?.Path;
    }

    /// <summary>The MSIX install folder changes on every update, so shortcuts point at a copy in the data root.</summary>
    private static string StableLauncherIconPath()
    {
        var target = Path.Combine(AppPaths.DataRoot, "icons", "fluorite.ico");
        var source = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (!File.Exists(target) || new FileInfo(target).Length != new FileInfo(source).Length)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, overwrite: true);
        }
        return target;
    }
}

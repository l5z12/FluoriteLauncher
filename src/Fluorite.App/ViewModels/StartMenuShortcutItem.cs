using CommunityToolkit.Mvvm.ComponentModel;
using Fluorite.App.Services;
using Fluorite.Core.Launch;
using Microsoft.UI.Xaml.Media;

namespace Fluorite.App.ViewModels;

/// <summary>One shortcut row in Settings › Start menu shortcuts.</summary>
public sealed partial class StartMenuShortcutItem : ObservableObject, IDisposable
{
    private bool _disposed;

    public StartMenuShortcutItem(StartMenuShortcutEntry entry)
    {
        Entry = entry;
        Subtitle = FormatSubtitle(entry);
    }

    public StartMenuShortcutEntry Entry { get; }
    public string Name => Entry.Name;
    public string FilePath => Entry.FilePath;
    public string Subtitle { get; }
    public bool IsBroken => Entry.IsBroken;
    public bool CanLaunch => Entry.CanManageTarget || (Entry.LaunchTarget is null && !string.IsNullOrWhiteSpace(Entry.Url));
    public bool CanEdit => Entry.CanManageTarget;

    [ObservableProperty] public partial bool AreActionsEnabled { get; set; } = true;
    [ObservableProperty] public partial ImageSource? Icon { get; set; }

    public async Task LoadIconAsync(CancellationToken ct = default)
    {
        if (_disposed || !Entry.HasExistingIcon || Entry.IconPath is not { } iconPath)
            return;
        var loaded = await ImageLoader.LoadAsync(iconPath, decodeWidth: 28);
        if (_disposed || ct.IsCancellationRequested)
        {
            ImageLoader.Release(loaded);
            return;
        }
        var old = Icon;
        Icon = loaded;
        ImageLoader.Release(old);
    }

    public void Dispose()
    {
        _disposed = true;
        var old = Icon;
        Icon = null;
        ImageLoader.Release(old);
    }

    private static string FormatSubtitle(StartMenuShortcutEntry entry)
    {
        if (entry.IsInstanceMissing)
            return Loc.Get("StartMenu_MissingInstance");
        if (entry.IsWorldMissing && entry.Instance is { } worldInst && entry.LaunchTarget?.QuickPlay is { } missingQp)
            return Loc.Format("StartMenu_MissingWorld", missingQp.Target, worldInst.Name);
        if (entry.Instance is { } inst)
        {
            return entry.LaunchTarget?.QuickPlay switch
            {
                { Kind: QuickPlayKind.Singleplayer } sp =>
                    Loc.Format("StartMenu_TargetWorld", entry.WorldDisplayName ?? sp.Target, inst.Name),
                { Kind: QuickPlayKind.Multiplayer } mp =>
                    Loc.Format("StartMenu_TargetServer", mp.Target, inst.Name),
                _ => Loc.Format("StartMenu_TargetInstance", inst.Name, InstanceItem.DescribeVersion(inst.Manifest)),
            };
        }
        return entry.Url ?? "";
    }
}

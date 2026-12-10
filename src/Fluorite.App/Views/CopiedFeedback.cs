using System.Runtime.CompilerServices;
using CommunityToolkit.WinUI.Controls;
using Fluorite.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Fluorite.App.Views;

/// <summary>
/// Confirms a copy without a flyout or toast: announces "Copied" to Narrator and, when the control has a copy icon,
/// swaps it to a checkmark briefly.
/// </summary>
public static class CopiedFeedback
{
    internal const string CopyGlyph = "\uE8C8";
    internal const string SuccessGlyph = "\uE73E";
    internal static readonly TimeSpan Duration = TimeSpan.FromSeconds(1.5);

    private sealed class ActiveActionIcon(
        IconElement original,
        DispatcherQueueTimer timer,
        TypedEventHandler<DispatcherQueueTimer, object> onTick,
        RoutedEventHandler onUnloaded)
    {
        public IconElement Original { get; } = original;
        public DispatcherQueueTimer Timer { get; } = timer;
        public TypedEventHandler<DispatcherQueueTimer, object> OnTick { get; } = onTick;
        public RoutedEventHandler OnUnloaded { get; } = onUnloaded;
    }

    private static readonly ConditionalWeakTable<SettingsCard, ActiveActionIcon> s_cards = new();

    /// <summary>Announces "Copied" to Narrator, with no visual change (for copy actions without a copy icon).</summary>
    public static void Announce(FrameworkElement? anchor)
    {
        if (anchor is not { XamlRoot: not null })
            return;
        var text = Loc.Get("Common_Copied");
        (FrameworkElementAutomationPeer.FromElement(anchor) ?? FrameworkElementAutomationPeer.CreatePeerForElement(anchor))?.RaiseNotificationEvent(
            AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent, text, "Copied");
    }

    /// <summary>Announces "Copied" and flashes <paramref name="icon"/> to a checkmark if it shows the copy glyph.</summary>
    public static void Show(FrameworkElement? anchor, CopyIcon icon)
    {
        Announce(anchor);
        if (anchor is { XamlRoot: not null })
            icon.Flash();
    }

    /// <summary>Announces "Copied" and briefly swaps <paramref name="card"/>'s copy <see cref="SettingsCard.ActionIcon"/> to a checkmark.</summary>
    public static void Show(SettingsCard? card)
    {
        Announce(card);
        if (card is not { XamlRoot: not null })
            return;
        if (s_cards.TryGetValue(card, out var active))
        {
            active.Timer.Stop();
            active.Timer.Start();
            return;
        }
        if (card.ActionIcon is not FontIcon { Glyph: CopyGlyph } original)
            return;

        var checkmark = new FontIcon
        {
            Glyph = SuccessGlyph,
            Style = (Style)Application.Current.Resources["CopySuccessIconStyle"],
        };
        if (original.ReadLocalValue(FontIcon.FontSizeProperty) is double size)
            checkmark.FontSize = size;

        var timer = card.DispatcherQueue.CreateTimer();
        timer.Interval = Duration;
        timer.IsRepeating = false;
        TypedEventHandler<DispatcherQueueTimer, object> onTick = (_, _) => Restore(card);
        RoutedEventHandler onUnloaded = (_, _) => Restore(card);
        timer.Tick += onTick;
        card.Unloaded += onUnloaded;

        s_cards.Add(card, new ActiveActionIcon(original, timer, onTick, onUnloaded));
        card.ActionIcon = checkmark;
        timer.Start();
    }

    private static void Restore(SettingsCard card)
    {
        if (!s_cards.TryGetValue(card, out var active))
            return;
        s_cards.Remove(card);
        active.Timer.Stop();
        active.Timer.Tick -= active.OnTick;
        card.Unloaded -= active.OnUnloaded;
        card.ActionIcon = active.Original;
    }
}

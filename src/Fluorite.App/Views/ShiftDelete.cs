using System.Runtime.CompilerServices;
using Fluorite.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Fluorite.App.Views;

/// <summary>
/// <c>local:ShiftDelete.IsEnabled="True"</c> on a menu's Delete item: while Shift is held it reads "Delete
/// permanently", Shift+Del, as in Explorer, and a click on it then deletes for good. It follows Shift for as long as
/// the menu is open, so one opened with Shift+F10 turns back into plain Delete once Shift is let go.
/// </summary>
public static class ShiftDelete
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(ShiftDelete), new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly ConditionalWeakTable<MenuFlyoutItem, State> s_states = new();

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    /// <summary>
    /// Whether a Delete click deletes for good: with Shift held, and on a menu item only when it said "Delete
    /// permanently" too. The label follows Shift a moment late, and a click in that moment does the gentler thing
    /// (the Recycle Bin), never the opposite of what the label said.
    /// </summary>
    public static bool ForGood(object sender) =>
        ItemKeys.IsShiftDown && (sender is not MenuFlyoutItem item || !s_states.TryGetValue(item, out var state) || state.Text is null || state.ForGood);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not MenuFlyoutItem item || e.NewValue is not true)
            return;
        // A menu's items are in the window only while it's open: Shift is watched just then.
        item.Loaded += (_, _) =>
        {
            var state = s_states.GetValue(item, _ => new State());
            state.Text ??= item.Text; // What x:Uid gave it: "Delete".
            Update(item, state, force: true);
            if (state.Timer is null)
            {
                state.Timer = item.DispatcherQueue.CreateTimer();
                state.Timer.Interval = TimeSpan.FromMilliseconds(50);
                state.Tick = (_, _) => Update(item, state, force: false);
                state.Timer.Tick += state.Tick;
            }
            state.Timer.Start();
        };
        item.Unloaded += (_, _) =>
        {
            // Let go of while the menu is closed: the timer (outside .NET) holds the item through its handler, and the
            // item's state holds the timer, a loop the GC can't see through, which would keep the menu (and the
            // control it belongs to) for good.
            if (s_states.TryGetValue(item, out var state) && state is { Timer: { } timer, Tick: { } tick })
            {
                timer.Stop();
                timer.Tick -= tick;
                (state.Timer, state.Tick) = (null, null);
            }
        };
    }

    private static void Update(MenuFlyoutItem item, State state, bool force)
    {
        var forGood = ItemKeys.IsShiftDown;
        if (forGood == state.ForGood && !force)
            return;
        state.ForGood = forGood;
        item.Text = forGood ? Loc.Get("Delete_Permanently") : state.Text;
        item.KeyboardAcceleratorTextOverride = forGood ? ItemKeys.DeletePermanently : ItemKeys.Delete;
    }

    private sealed class State
    {
        public string? Text;
        public bool ForGood;
        public DispatcherQueueTimer? Timer;
        public Windows.Foundation.TypedEventHandler<DispatcherQueueTimer, object>? Tick;
    }
}

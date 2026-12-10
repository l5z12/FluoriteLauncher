using Fluorite.App.Services;
using Fluorite.App.ViewModels;
using Fluorite.Core.Settings;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

namespace Fluorite.App.Views;

/// <summary>
/// A session in a list (Activity, its instance's Sessions tab): its number and player, its state, the launch's
/// progress. Clicked, it opens where Settings says (its page, or its window); Ctrl+click, middle-click, its button and
/// its menu open it in the other place; it stops, or comes off the list once it's over.
/// </summary>
public sealed partial class SessionCard : UserControl
{
    public static readonly DependencyProperty GameProperty = DependencyProperty.Register(
        nameof(Game), typeof(RunningGame), typeof(SessionCard),
        new PropertyMetadata(null, (d, _) => ((SessionCard)d).Refresh()));

    public SessionCard()
    {
        InitializeComponent();
        // The button takes the left button's press: the middle one's still comes, handled or not.
        Card.AddHandler(PointerPressedEvent, new PointerEventHandler(Card_PointerPressed), handledEventsToo: true);
        Card.AddHandler(PointerReleasedEvent, new PointerEventHandler(Card_PointerReleased), handledEventsToo: true);
        Card.PointerCaptureLost += (_, _) => _middlePressed = false;
        // The games outlive the lists that show them: a card follows its game only while it's on screen.
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) => Bindings.StopTracking();
    }

    public RunningGame? Game
    {
        get => (RunningGame?)GetValue(GameProperty);
        set => SetValue(GameProperty, value);
    }

    /// <summary>Names the instance too (Activity lists every instance's sessions).</summary>
    public bool ShowInstance { get; set; }

    /// <summary>"Survival " before the number, in Activity.</summary>
    public string InstancePart => ShowInstance && Game is { } game ? game.Name + " " : "";

    /// <summary>Settings opens sessions in windows: the card does that, and its button offers the launcher instead.</summary>
    public bool OpensInWindow { get; private set; }

    private static bool InWindowBySettings => App.Get<SettingsService>().Current.OpenGameLogIn == GameLogPlace.Window;

    private void Refresh()
    {
        if (!IsLoaded)
            return;
        // Read again each time it's shown: Settings is another page, so the card is reloaded after a change there.
        OpensInWindow = InWindowBySettings;
        Bindings.Update();
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (Game is not { } game)
            return;
        // Ctrl+click (or Ctrl+Enter), as a link to a new tab: the other place than Settings'. Not from the menu, which names both.
        if (ReferenceEquals(sender, Card) && InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down))
            OpenElsewhere(game);
        else
            App.Window?.OpenSession(game);
    }

    private static void OpenElsewhere(RunningGame game) => App.Window?.OpenSession(game, inWindow: !InWindowBySettings);

    private bool _middlePressed;

    /// <summary>A middle-click (a press and its release on the card) opens it in the other place too.</summary>
    private void Card_PointerPressed(object sender, PointerRoutedEventArgs e) =>
        _middlePressed = e.GetCurrentPoint(Card).Properties.IsMiddleButtonPressed;

    private void Card_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_middlePressed || e.GetCurrentPoint(Card).Properties.PointerUpdateKind != PointerUpdateKind.MiddleButtonReleased)
            return;
        _middlePressed = false;
        e.Handled = true;
        if (Game is { } game)
            OpenElsewhere(game);
    }

    private void OpenWindow_Click(object sender, RoutedEventArgs e)
    {
        if (Game is { } game)
            App.Window?.OpenSession(game, inWindow: true);
    }

    private void OpenLauncher_Click(object sender, RoutedEventArgs e)
    {
        if (Game is { } game)
            App.Window?.OpenSession(game, inWindow: false);
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => Game?.Stop();

    /// <summary>Clear finished, for just this one.</summary>
    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Game is { IsActive: false } game)
            App.Get<GameRunner>().Remove(game);
    }

    private void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        if (Game is not { } game)
            return;
        game.EnsureUiLogLoaded();
        var dp = new DataPackage();
        dp.SetText(SessionViewModel.FormatLog(game.Log));
        Clipboard.SetContent(dp);
        CopiedFeedback.Announce(Card); // No copy icon on the card (the menu has closed): Narrator-only.
    }

    private void Menu_Opening(object? sender, object e)
    {
        OpenWindowItem.Visibility = OpensInWindow ? Visibility.Collapsed : Visibility.Visible;
        OpenLauncherItem.Visibility = OpensInWindow ? Visibility.Visible : Visibility.Collapsed;
        CopyLogItem.Visibility = Game is { HasAnyLog: true } ? Visibility.Visible : Visibility.Collapsed;
        StopItem.Visibility = Game?.IsActive == true ? Visibility.Visible : Visibility.Collapsed;
        RemoveItem.Visibility = Game is { IsActive: false } ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Del takes an ended session off the list, as its ✕ does.</summary>
    private void Card_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Delete && Game is { IsActive: false })
        {
            e.Handled = true;
            Remove_Click(sender, e);
        }
    }
}

using Fluorite.App.Services;
using Fluorite.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Fluorite.App.Views;

/// <summary>
/// One session, whole: its state and who plays, Stop, how the launch goes or why it crashed, and its log. A session's
/// page in the launcher, or its window.
/// </summary>
public sealed partial class SessionView : UserControl
{
    public SessionView()
    {
        InitializeComponent();
    }

    public SessionViewModel ViewModel { get; } = new();

    /// <summary>Its instance (the icon, the name).</summary>
    public InstanceItem? Item { get; private set; }

    /// <summary>In a window of its own: the title bar names it, and it goes back into the launcher instead of out.</summary>
    public bool InWindow { get; private set; }

    public string OpenInstanceText => Item is null ? "" : Loc.Format("Session_OpenInstance", Item.Name);

    /// <summary>"Open in window" took it out of the launcher: the page it was on goes.</summary>
    public event EventHandler? MovedToWindow;

    /// <summary>"Show in launcher" took it back: its window goes.</summary>
    public event EventHandler? MovedToLauncher;

    public void Show(RunningGame game, bool inWindow)
    {
        InWindow = inWindow;
        Item = new InstanceItem(game.Instance);
        ViewModel.Game = game;
        Bindings.Update();
    }

    public RunningGame? Game => ViewModel.Game;

    /// <summary>Ctrl+F: opens and focuses the log's search bar; false while there is no log yet.</summary>
    public bool FocusSearch() => Log.OpenSearch();

    private void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs e) => Log.HandlePreviewKeyDown(e);

    /// <summary>The page or window is gone: the game outlives it, and its updates mustn't reach controls no longer shown.</summary>
    public void Release()
    {
        Bindings.StopTracking();
        Status.Release();
        Log.Release();
        ViewModel.Detach();
    }

    private void OpenInstance_Click(object sender, RoutedEventArgs e)
    {
        if (Game is { } game)
            App.Window?.NavigateToInstance(new InstanceItem(game.Instance) { IsRunning = App.Get<GameRunner>().Find(game.Instance) is not null });
    }

    private void OpenWindow_Click(object sender, RoutedEventArgs e)
    {
        if (Game is not { } game)
            return;
        App.Window?.OpenSession(game, inWindow: true);
        MovedToWindow?.Invoke(this, EventArgs.Empty);
    }

    private void ShowInLauncher_Click(object sender, RoutedEventArgs e)
    {
        if (Game is not { } game)
            return;
        App.Window?.OpenSession(game, inWindow: false);
        MovedToLauncher?.Invoke(this, EventArgs.Empty);
    }
}

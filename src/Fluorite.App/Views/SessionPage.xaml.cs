using Fluorite.App.Services;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Fluorite.App.Views;

/// <summary>A session in the launcher (any of an instance's: #1, #2…, alike); its window shows the same.</summary>
public sealed partial class SessionPage : Page
{
    public SessionPage()
    {
        InitializeComponent();
        View.MovedToWindow += (_, _) => App.Window?.LeaveSessionPage(this);
    }

    public RunningGame? Game => View.Game;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is RunningGame game)
            View.Show(game, inWindow: false);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => View.Release();
}

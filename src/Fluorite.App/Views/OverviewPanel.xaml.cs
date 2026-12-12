using Fluorite.App.Services;
using Fluorite.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;

namespace Fluorite.App.Views;

/// <summary>An instance at a glance: the first tab of its page.</summary>
public sealed partial class OverviewPanel : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(OverviewViewModel), typeof(OverviewPanel),
        new PropertyMetadata(null, (d, _) => ((OverviewPanel)d).Bindings?.Update()));

    public OverviewPanel()
    {
        InitializeComponent();
    }

    public OverviewViewModel? ViewModel
    {
        get => (OverviewViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    /// <summary>Set by the page: switches to its tab with this tag (a tile, "All worlds").</summary>
    public Action<string>? ShowTab { get; set; }

    /// <summary>The page is going: the cards let go of their games.</summary>
    public void Release() => SessionsList.ItemsSource = null;

    /// <summary>Typed and not saved yet: <see cref="SaveNotesAsync"/> before the app closes.</summary>
    public bool HasUnsavedNotes => ViewModel?.HasUnsavedNotes == true;

    public Task SaveNotesAsync() => ViewModel?.SaveNotesAsync() ?? Task.CompletedTask;

    /// <summary>"Play New World", for Narrator.</summary>
    public static string PlayWorldName(string name) => Loc.Format("Palette_Play", name);

    private void ShowTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tab })
            ShowTab?.Invoke(tab);
    }

    private void OpenWorld_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.Instance is { } instance && Bind.ItemOf<WorldItemViewModel>(sender) is { } world)
            App.Window?.NavigateToWorld(new WorldNavigation(instance, world.Info.FolderName));
    }

    private void PlayWorld_Click(object sender, RoutedEventArgs e)
    {
        if (Bind.ItemOf<WorldItemViewModel>(sender) is { } world)
            ViewModel?.Play(world);
    }

    private void ShowWorldInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Bind.ItemOf<WorldItemViewModel>(sender) is { } world)
            WorldsViewModel.ShowInFolder(world);
    }

    private void WorldCard_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not UIElement card || !ItemKeys.HasFocus(card) || Bind.ItemOf<WorldItemViewModel>(sender) is not { } world)
            return;
        switch (ItemKeys.Chord(e))
        {
            case ItemKeys.Play when world.CanPlay:
                ViewModel?.Play(world);
                break;
            case ItemKeys.ShowInFolder:
                WorldsViewModel.ShowInFolder(world);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Screenshot_Click(object sender, RoutedEventArgs e)
    {
        if (Bind.ItemOf<ScreenshotItemViewModel>(sender) is { } shot)
            ScreenshotsViewModel.Open(shot);
    }

    private void ScreenshotInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Bind.ItemOf<ScreenshotItemViewModel>(sender) is { } shot)
            ScreenshotsViewModel.ShowInFolder(shot);
    }

    private async void Notes_LostFocus(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
            await vm.SaveNotesAsync();
    }

    private void CopyFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.Folder is not { Length: > 0 } folder)
            return;
        var dp = new DataPackage();
        dp.SetText(folder);
        Clipboard.SetContent(dp);
        CopiedFeedback.Show(sender as FrameworkElement, CopyFolderIcon);
    }
}

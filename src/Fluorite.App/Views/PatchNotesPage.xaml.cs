using Fluorite.App.Services;
using Fluorite.App.ViewModels;
using Fluorite.Core.News;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;

namespace Fluorite.App.Views;

/// <summary>
/// Browses Minecraft Java Edition versions and renders patch notes from Mojang Launcher, feedback.minecraft.net,
/// or Minecraft Wiki with the app's theme.
/// </summary>
public sealed partial class PatchNotesPage : Page
{
    private bool _closed;
    private bool _syncingSelection;

    public PatchNotesPage()
    {
        InitializeComponent();
        ItemKeys.AddRefreshKey(this, () => ViewModel.RefreshCommand);
        ActualThemeChanged += Page_ActualThemeChanged;
    }

    public PatchNotesViewModel ViewModel { get; } = App.Get<PatchNotesViewModel>();

    /// <summary>Ctrl+F: focus the version search box.</summary>
    public void FocusSearch() => SearchBox.Focus(FocusState.Programmatic);

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel.ContentReady += ViewModel_ContentReady;
        ViewModel.SelectionRequested += ViewModel_SelectionRequested;
        await ViewModel.InitializeAsync(e.Parameter);
    }

    /// <summary>
    /// Its WebView2 (and the browser process behind it) closed now, not when the GC finalizes a page made per visit;
    /// notes still downloading then aren't shown in it.
    /// </summary>
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _closed = true;
        ActualThemeChanged -= Page_ActualThemeChanged;
        ViewModel.ContentReady -= ViewModel_ContentReady;
        ViewModel.SelectionRequested -= ViewModel_SelectionRequested;
        Bindings.StopTracking();
        ViewModel.Detach();
        Viewer.Close();
    }

    private async void ViewModel_ContentReady(object? sender, string html)
    {
        if (!_closed)
            await HtmlContent.ShowAsync(Viewer, html, () => !_closed && ReferenceEquals(ViewModel.ContentHtml, html));
    }

    private void ViewModel_SelectionRequested(object? sender, PatchNoteVersionItem item)
    {
        if (_closed)
            return;
        _syncingSelection = true;
        try
        {
            VersionList.SelectedItem = item;
            VersionList.ScrollIntoView(item);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_closed && ReferenceEquals(VersionList.SelectedItem, item))
                    VersionList.ScrollIntoView(item);
            });
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    private async void Page_ActualThemeChanged(FrameworkElement sender, object args)
    {
        if (!_closed && ViewModel.ContentHtml is { } html)
            await HtmlContent.ShowAsync(Viewer, html, () => !_closed && ReferenceEquals(ViewModel.ContentHtml, html));
    }

    private async void VersionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || _closed)
            return;
        if (VersionList.SelectedItem is PatchNoteVersionItem item)
            await ViewModel.SelectAsync(item);
    }

    private async void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) =>
        await ViewModel.SubmitSearchAsync();

    private void NewInstance_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.DisplayedVersion is { } v)
            App.Window?.StartNewInstance(v.VersionId);
    }

    private void SourceMenu_Opening(object sender, object e)
    {
        var current = ViewModel.SelectedSource;
        SourceAutoItem.IsChecked = current == PatchNotesSource.Auto;
        SourceLauncherItem.IsChecked = current == PatchNotesSource.MojangLauncher;
        SourceFeedbackItem.IsChecked = current == PatchNotesSource.MojangFeedback;
        SourceWikiItem.IsChecked = current == PatchNotesSource.MinecraftWiki;
        SourceLauncherItem.IsEnabled = current == PatchNotesSource.MojangLauncher || ViewModel.DisplayedVersion is { HasOfficialNotes: true };
    }

    private async void Source_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string tag && Enum.TryParse<PatchNotesSource>(tag, out var source))
            await ViewModel.SetSourceAsync(source);
    }

    private void MoreMenu_Opening(object sender, object e) => ViewModel.LookUpArticles();

    private async void OpenCurrentSource_Click(object sender, RoutedEventArgs e)
    {
        if (await ViewModel.GetCurrentSourceUriAsync() is { } uri)
            HtmlContent.OpenExternal(uri.AbsoluteUri);
    }

    private async void OpenArticle_Click(object sender, RoutedEventArgs e)
    {
        if (await ViewModel.GetDisplayedArticleUriAsync() is { } uri)
            HtmlContent.OpenExternal(uri.AbsoluteUri);
    }

    private void OpenFeedback_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.GetDisplayedFeedbackUri() is { } uri)
            HtmlContent.OpenExternal(uri.AbsoluteUri);
    }

    private void OpenWiki_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.GetDisplayedWikiUri() is { } uri)
            HtmlContent.OpenExternal(uri.AbsoluteUri);
    }

    private void CopyVersion_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.DisplayedVersion is not { } v)
            return;
        TryCopy(dp => dp.SetText(v.VersionId));
    }

    private async void CopyCurrentSourceLink_Click(object sender, RoutedEventArgs e)
    {
        if (await ViewModel.GetCurrentSourceUriAsync() is { } uri)
            TryCopy(dp =>
            {
                dp.SetText(uri.AbsoluteUri);
                dp.SetWebLink(uri);
            });
    }

    private void TryCopy(Action<DataPackage> populate)
    {
        try
        {
            var dp = new DataPackage();
            populate(dp);
            Clipboard.SetContent(dp);
            CopiedFeedback.Announce(MoreButton);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            // Clipboard temporarily locked by another process.
        }
    }
}

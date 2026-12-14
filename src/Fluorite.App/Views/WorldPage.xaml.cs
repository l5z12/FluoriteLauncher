using Fluorite.App.Services;
using Fluorite.App.ViewModels;
using Fluorite.Core.Worlds;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;

namespace Fluorite.App.Views;

/// <summary>A singleplayer world's page: information, backups, data packs, editable settings, and operations.</summary>
public sealed partial class WorldPage : Page
{
    public WorldPage()
    {
        InitializeComponent();
        BackupList.AddHandler(KeyDownEvent, new KeyEventHandler(BackupList_KeyDown), handledEventsToo: true);
        ItemKeys.AddRefreshKey(this, () => ViewModel.RefreshCommand);
    }

    public WorldViewModel ViewModel { get; } = App.Get<WorldViewModel>();

    public static bool CanSave(bool canEdit, bool hasChanges) => canEdit && hasChanges;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is WorldNavigation nav)
            await ViewModel.InitializeAsync(nav);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Bindings.StopTracking();
        ViewModel.Detach();
        DataPackPanel.ViewModel?.Release();
        DataPackPanel.ViewModel = null;
    }

    /// <summary>Ctrl+F: the Data packs filter box when that tab is on screen.</summary>
    public bool FocusSearch() => DataPackPanel.Visibility == Visibility.Visible && DataPackPanel.FocusFilter();

    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var tag = sender.SelectedItem?.Tag as string ?? "Overview";
        OverviewPanel.Visibility = tag == "Overview" ? Visibility.Visible : Visibility.Collapsed;
        BackupsPanel.Visibility = tag == "Backups" ? Visibility.Visible : Visibility.Collapsed;
        DataPackPanel.Visibility = tag == "DataPacks" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = tag == "Settings" ? Visibility.Visible : Visibility.Collapsed;

        if (tag == "DataPacks" && DataPackPanel.ViewModel is null && ViewModel.Instance is { } instance && ViewModel.WorldFolder.Length > 0)
        {
            var vm = App.Get<ContentListViewModel>();
            vm.InitializeForWorld(instance, ViewModel.WorldFolder);
            DataPackPanel.ViewModel = vm;
            _ = vm.RefreshAsync();
        }
    }

    private void ShowBackups_Click(object sender, RoutedEventArgs e)
    {
        if (Tabs.Items.FirstOrDefault(i => (string)i.Tag == "Backups") is { } item)
            Tabs.SelectedItem = item;
    }

    private void CopySeed_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.HasSeed)
            return;
        CopyToClipboard(ViewModel.SeedText);
        CopiedFeedback.Show(sender as FrameworkElement, CopySeedIcon);
    }

    private void CopySpawn_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.HasSpawn)
            return;
        CopyToClipboard(ViewModel.SpawnText);
        CopiedFeedback.Show(sender as FrameworkElement, CopySpawnIcon);
    }

    private void CopyFolder_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ViewModel.FolderPath))
            return;
        CopyToClipboard(ViewModel.FolderPath);
        CopiedFeedback.Show(sender as FrameworkElement, CopyFolderIcon);
    }

    private static void CopyToClipboard(string text)
    {
        var dp = new DataPackage();
        dp.SetText(text);
        Clipboard.SetContent(dp);
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanAct || App.Window is not { } window)
            return;
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(window.AppWindow.Id)
        {
            SuggestedStartLocation = Microsoft.Windows.Storage.Pickers.PickerLocationId.Downloads,
            SuggestedFileName = WorldStore.SafeFileName(ViewModel.Name),
            DefaultFileExtension = ".zip",
        };
        picker.FileTypeChoices.Add(Loc.Get("Diag_ZipFiles"), new List<string> { ".zip" });
        if ((await picker.PickSaveFileAsync())?.Path is { } path)
            await ViewModel.ExportAsync(path);
    }

    private async void DeleteWorld_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.DeleteWorldAsync(permanent: ShiftDelete.ForGood(sender));

    private void BackupList_ContextRequested(UIElement sender, ContextRequestedEventArgs args) =>
        ItemKeys.ShowRowMenu((ListViewBase)sender, args);

    private void BackupList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (ItemKeys.FocusedRow(BackupList) is not { } row)
            return;
        switch (ItemKeys.Chord(e))
        {
            case ItemKeys.ShowInFolder:
                BackupShowInFolder_Click(row, e);
                break;
            case ItemKeys.Delete or ItemKeys.DeletePermanently:
                BackupDelete_Click(row, e);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (Bind.ItemOf<WorldBackupItem>(sender) is { } backup)
            await ViewModel.RestoreBackupAsync(backup);
    }

    private void BackupShowInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Bind.ItemOf<WorldBackupItem>(sender) is { } backup)
            WorldsViewModel.ShowBackupInFolder(backup);
    }

    private void MoreMenu_Opening(object sender, object e) =>
        ShortcutMenu.Fill(
            ShortcutMenuItem.Items,
            location => ViewModel.CreateShortcutAtAsync(location),
            () => ViewModel.CreateShortcutAdvancedAsync());

    private void ShortcutFlyout_Opening(object sender, object e)
    {
        if (sender is MenuFlyout menu)
            ShortcutMenu.Fill(
                menu.Items,
                location => ViewModel.CreateShortcutAtAsync(location),
                () => ViewModel.CreateShortcutAdvancedAsync());
    }

    private async void BackupDelete_Click(object sender, RoutedEventArgs e)
    {
        if (Bind.ItemOf<WorldBackupItem>(sender) is { } backup)
            await ViewModel.DeleteBackupAsync(backup, permanent: ShiftDelete.ForGood(sender));
    }
}

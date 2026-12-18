using System.Runtime.InteropServices;
using Fluorite.App.Services;
using Fluorite.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Fluorite.App.Views;

/// <summary>An instance's worlds with their backups; accepts dropped world zips and folders.</summary>
public sealed partial class WorldsPanel : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(WorldsViewModel), typeof(WorldsPanel),
        new PropertyMetadata(null, (d, _) => ((WorldsPanel)d).Bindings?.Update()));

    public WorldsPanel()
    {
        InitializeComponent();
        // Also keys a row handled for itself; these act only on a focused row, not on a button inside it.
        List.AddHandler(KeyDownEvent, new KeyEventHandler(List_KeyDown), handledEventsToo: true);
        BackupList.AddHandler(KeyDownEvent, new KeyEventHandler(BackupList_KeyDown), handledEventsToo: true);
        ItemKeys.AddRefreshKey(this, () => ViewModel?.RefreshCommand);
    }

    /// <summary>Ctrl+F on the instance page.</summary>
    public bool FocusFilter() => FilterBox.Focus(Microsoft.UI.Xaml.FocusState.Keyboard);

    /// <summary>Right-click or the menu key on a row opens its "…" menu; on no world, the list's own menu.</summary>
    private void Rows_ContextRequested(UIElement sender, ContextRequestedEventArgs args) => ItemKeys.ShowRowMenu((ListViewBase)sender, args);

    /// <summary>The keys shown in a world's menu, plus Enter to open, Ctrl+Enter to play and Ctrl+B to back up.</summary>
    private void List_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (ItemKeys.FocusedRow(List) is not { } row || Bind.ItemOf<WorldItemViewModel>(row) is not { } world)
            return;
        switch (ItemKeys.Chord(e))
        {
            case ItemKeys.Open:
                OpenWorld(world);
                break;
            case ItemKeys.Play when world.CanPlay:
                Play_Click(row, e);
                break;
            case ItemKeys.Backup when !world.IsBusy:
                Backup_Click(row, e);
                break;
            case ItemKeys.Rename when !world.HasError:
                Rename_Click(row, e);
                break;
            case ItemKeys.Duplicate when !world.HasError:
                Copy_Click(row, e);
                break;
            case ItemKeys.ShowInFolder:
                ShowInFolder_Click(row, e);
                break;
            case ItemKeys.Delete or ItemKeys.DeletePermanently:
                Delete_Click(row, e);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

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

    public WorldsViewModel? ViewModel
    {
        get => (WorldsViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    public static bool ShowNoQuickPlay(bool canOpenWorlds, bool isEmpty) => !canOpenWorlds && !isEmpty;

    private void List_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is WorldItemViewModel item)
            _ = item.LoadIconAsync();
    }

    private void List_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is WorldItemViewModel world)
            OpenWorld(world);
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (Bind.ItemOf<WorldItemViewModel>(sender) is { } world)
            OpenWorld(world);
    }

    private void OpenWorld(WorldItemViewModel world)
    {
        if (ViewModel?.Instance is { } instance)
            App.Window?.NavigateToWorld(new WorldNavigation(instance, world.Info.FolderName));
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && Bind.ItemOf<WorldItemViewModel>(sender) is { } world)
            vm.Play(world);
    }

    private async void Backup_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && Bind.ItemOf<WorldItemViewModel>(sender) is { } world)
            await vm.BackupAsync(world);
    }

    private async void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && Bind.ItemOf<WorldItemViewModel>(sender) is { } world)
            await vm.RenameAsync(world);
    }

    private async void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && Bind.ItemOf<WorldItemViewModel>(sender) is { } world)
            await vm.CopyAsync(world);
    }

    private void DataPacks_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && Bind.ItemOf<WorldItemViewModel>(sender) is { } world)
            vm.ShowDataPacks?.Invoke(world.Info.FolderName);
    }

    private void CopySeed_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && Bind.ItemOf<WorldItemViewModel>(sender) is { } world)
            vm.CopySeed(world);
    }

    private void RowMenu_Opening(object sender, object e)
    {
        if (ViewModel is { } vm)
            ShortcutMenu.FillRowMenu<WorldItemViewModel>(sender, vm.CreateShortcutAsync, vm.CreateShortcutAdvancedAsync);
    }

    private void ShowInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Bind.ItemOf<WorldItemViewModel>(sender) is { } world)
            WorldsViewModel.ShowInFolder(world);
    }

    /// <summary>With Shift (Shift+Del, or Shift held while clicking): deleted for good.</summary>
    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && Bind.ItemOf<WorldItemViewModel>(sender) is { } world)
            await vm.DeleteAsync(world, permanent: ShiftDelete.ForGood(sender));
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && Bind.ItemOf<WorldBackupItem>(sender) is { } backup)
            await vm.RestoreAsync(backup);
    }

    private void BackupShowInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Bind.ItemOf<WorldBackupItem>(sender) is { } backup)
            WorldsViewModel.ShowBackupInFolder(backup);
    }

    private async void BackupDelete_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && Bind.ItemOf<WorldBackupItem>(sender) is { } backup)
            await vm.DeleteBackupAsync(backup, permanent: ShiftDelete.ForGood(sender));
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || App.Window is not { } window)
            return;
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(window.AppWindow.Id)
        {
            SuggestedStartLocation = Microsoft.Windows.Storage.Pickers.PickerLocationId.Downloads,
        };
        picker.FileTypeFilter.Add(".zip");
        var files = await picker.PickMultipleFilesAsync();
        if (files is { Count: > 0 })
            await vm.ImportAsync(files.Select(f => f.Path));
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.Handled = true; // Not the window's modpack drop too.
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = Loc.Get("Worlds_DropCaption");
        }
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        if (ViewModel is not { } vm || !e.DataView.Contains(StandardDataFormats.StorageItems))
            return;
        e.Handled = true;
        var deferral = e.GetDeferral();
        IReadOnlyList<IStorageItem> items;
        try
        {
            items = await e.DataView.GetStorageItemsAsync();
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException)
        {
            return;
        }
        finally
        {
            deferral.Complete();
        }
        var dropped = items.OfType<StorageFile>().Select(f => f.Path).ToList();
        var template = dropped.FirstOrDefault(ConfigTemplateService.HasTemplateExtension);
        var remaining = dropped.Where(p => !ConfigTemplateService.HasTemplateExtension(p)).ToList();
        // A modpack is never a world: it installs as its own instance, as anywhere else in the window.
        var (packs, files) = await ModpackInstallService.SplitModpacksAsync(remaining);
        var worlds = items.OfType<StorageFolder>().Select(f => f.Path)
            .Concat(files.Where(p => p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (worlds.Count > 0)
            await vm.ImportAsync(worlds);
        if (template is not null)
            await App.Get<ConfigTemplateService>().OpenFileAsync(template, vm.Instance);
        if (packs.Count > 0 && App.Window is { } window)
            await window.InstallModpackAsync(packs[0]); // One at a time; each install asks for confirmation.
    }
}

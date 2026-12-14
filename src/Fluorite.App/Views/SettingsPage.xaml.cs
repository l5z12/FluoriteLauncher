using CommunityToolkit.WinUI.Controls;
using Fluorite.App.Services;
using Fluorite.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage.Pickers;

namespace Fluorite.App.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
    }

    private void OnTrayRelevantChanged(object? sender, EventArgs e) => _ = App.Window?.UpdateTrayAsync();

    public SettingsViewModel ViewModel { get; } = App.Get<SettingsViewModel>();

    /// <summary>Upper bound for the memory slider: total physical memory minus 1 GB for Windows.</summary>
    public static double MemoryMax => Math.Max(1024, Math.Floor((SettingsViewModel.SystemMemoryMb - 1024) / 256) * 256);

    /// <summary>Other launchers' folders used in place.</summary>
    public System.Collections.ObjectModel.ObservableCollection<ExternalRootItem> Roots { get; } = [];

    private static Services.OtherLaunchersService Launchers => App.Get<Services.OtherLaunchersService>();

    private void LoadRoots()
    {
        Roots.Clear();
        foreach (var r in Launchers.Roots)
            Roots.Add(new ExternalRootItem(r, Launchers));
    }

    private void OnRootsChanged(object? sender, EventArgs e)
    {
        if (Launchers.Roots.Count != Roots.Count)
            LoadRoots();
    }

    /// <summary>The page is cached (one instance), so it subscribes on every visit and unsubscribes on leaving.</summary>
    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel.ThemeChanged += OnThemeChanged;
        ViewModel.TrayRelevantChanged += OnTrayRelevantChanged;
        ViewModel.LauncherSizeChanged += OnLauncherSizeChanged;
        ViewModel.PropertyChanged += OnViewModelChanged;
        if (App.Window is { } window)
            window.AppWindow.Changed += OnWindowChanged;
        ToolTipService.SetToolTip(ResetSizeButton, Loc.Format("Settings_ResetSizeTip",
            Core.Settings.LauncherSettings.DefaultLauncherWidth, Core.Settings.LauncherSettings.DefaultLauncherHeight));
        ShowCurrentSize();
        LoadRoots();
        Launchers.RootsChanged += OnRootsChanged;
        if (e.Parameter is string setting && setting.StartsWith("Setting:", StringComparison.Ordinal))
        {
            Reveal(setting["Setting:".Length..]);
        }
        if (ViewModel.JavaChoices.Count == 0)
            await ViewModel.ScanJavaAsync();
        ViewModel.SyncShortcutSettingsFromCurrent();
        await ViewModel.RefreshShortcutIconPreviewAsync();
    }

    /// <summary>
    /// From the command palette: scrolls to one setting (named by its x:Uid, found by its header), opens it if it
    /// expands, and puts keyboard focus on it so it's easy to spot.
    /// </summary>
    private void Reveal(string uid)
    {
        var header = Loc.Get(uid + "/Header");
        void Show()
        {
            if (Find(this, header) is not { } target)
                return;
            if (target is CommunityToolkit.WinUI.Controls.SettingsExpander expander)
                expander.IsExpanded = true;
            target.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.1, AnimationDesired = true });
            if (FocusManager.FindFirstFocusableElement(target) is Control control)
                control.Focus(FocusState.Keyboard);
        }
        if (IsLoaded)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Show);
            return;
        }
        void OnLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnLoaded;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Show);
        }
        Loaded += OnLoaded;
    }

    private static FrameworkElement? Find(DependencyObject root, string header)
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            // An expander is met before the card inside its template, which shows the same header.
            if (child is CommunityToolkit.WinUI.Controls.SettingsExpander { Header: string h1 } expander && h1 == header)
                return expander;
            if (child is CommunityToolkit.WinUI.Controls.SettingsCard { Header: string h2 } card && h2 == header)
                return card;
            if (Find(child, header) is { } found)
                return found;
        }
        return null;
    }

    private async void RestartNow_Click(object sender, RoutedEventArgs e)
    {
        // Warn only when restarting would interrupt a launch in progress or lose tracking of a non-reattachable game.
        if (App.Get<GameRunner>().HasUnreattachableActiveGames
            && await Dialogs.ShowAsync(Loc.Get("Settings_RestartGameTitle"), Dialogs.Text(Loc.Get("Settings_RestartGameRunning")), Loc.Get("Settings_RestartAnyway")) != ContentDialogResult.Primary)
            return;
        if (App.Window is { } window)
            await window.RestartApplicationAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.ThemeChanged -= OnThemeChanged;
        ViewModel.TrayRelevantChanged -= OnTrayRelevantChanged;
        ViewModel.LauncherSizeChanged -= OnLauncherSizeChanged;
        ViewModel.PropertyChanged -= OnViewModelChanged;
        if (App.Window is { } window)
            window.AppWindow.Changed -= OnWindowChanged;
        Launchers.RootsChanged -= OnRootsChanged;
    }

    // ── Launcher window size ─────────────────────────────────────────────

    private void OnLauncherSizeChanged(object? sender, (int Width, int Height) size) => App.Window?.ApplyLauncherSize(size.Width, size.Height);

    private void OnWindowChanged(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowChangedEventArgs args)
    {
        if (args.DidSizeChange)
            ShowCurrentSize();
    }

    /// <summary>
    /// "Use current size (1280 × 840)": the size it would take, kept up to date while the window is resized. Reset
    /// size is greyed out once there's nothing to reset.
    /// </summary>
    private void ShowCurrentSize()
    {
        if (App.Window is not { } window)
            return;
        var (w, h) = window.SizeInDips;
        UseCurrentSizeButton.Content = Loc.Format("Settings_UseCurrentSize", w, h);
        ResetSizeButton.IsEnabled = !window.IsAtDefaultSize || (ViewModel.CustomLauncherSize && !ViewModel.IsDefaultLauncherSize);
    }

    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.LauncherWidth) or nameof(SettingsViewModel.LauncherHeight) or nameof(SettingsViewModel.CustomLauncherSize))
            ShowCurrentSize();
    }

    private void ResetSize_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ClearLauncherSize();
        App.Window?.ResetLauncherSize();
        ShowCurrentSize();
    }

    private void UseCurrentSize_Click(object sender, RoutedEventArgs e)
    {
        if (App.Window is { } window)
        {
            var (w, h) = window.SizeInDips;
            ViewModel.TakeLauncherSize(w, h);
        }
    }

    private async void FindLaunchers_Click(object sender, RoutedEventArgs e) => await Launchers.ShowImportDialogAsync();

    private async void AddLauncherFolder_Click(object sender, RoutedEventArgs e) => await Launchers.AddFolderAsync();

    private void RemoveLauncherFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Bind.ItemOf<ExternalRootItem>(sender) is { } item)
            Launchers.Remove(item.Root.Id);
    }

    private void OnThemeChanged(object? sender, int index) =>
        App.Window?.ApplyTheme(index switch { 1 => "Light", 2 => "Dark", _ => "System" });

    // The custom icon color: the swatches follow the picker as it moves; it's saved once the picker closes.
    private bool _iconColorOpening;

    private void IconColorFlyout_Opening(object? sender, object e)
    {
        _iconColorOpening = true;
        IconColorPicker.Color = IconPicker.ToColor(ViewModel.IconCustomColor);
        _iconColorOpening = false;
    }

    private void IconColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (!_iconColorOpening)
            ViewModel.IconCustomColor = Core.Instances.IconColors.ToHex((args.NewColor.R, args.NewColor.G, args.NewColor.B));
    }

    private void IconColorFlyout_Closed(object? sender, object e) => ViewModel.SaveIconColor();

    private async void ChangeDataRoot_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Window!));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
            ViewModel.ChangeDataRoot(folder.Path);
    }

    private async void ChangeShortcutFolder_Click(object sender, RoutedEventArgs e)
    {
        if (App.Window is not { } window)
            return;
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(window.AppWindow.Id)
        {
            SuggestedStartLocation = Microsoft.Windows.Storage.Pickers.PickerLocationId.Desktop,
        };
        if ((await picker.PickSingleFolderAsync())?.Path is { } path)
            ViewModel.SetShortcutFolder(path);
    }

    private async void ChangeShortcutIcon_Click(object sender, RoutedEventArgs e)
    {
        if (App.Window is not { } window)
            return;
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(window.AppWindow.Id)
        {
            SuggestedStartLocation = Microsoft.Windows.Storage.Pickers.PickerLocationId.PicturesLibrary,
        };
        foreach (var ext in Core.Instances.InstanceIcons.Extensions)
            picker.FileTypeFilter.Add(ext);
        if ((await picker.PickSingleFileAsync())?.Path is { } path)
            ViewModel.SetShortcutIcon(path);
    }

    private void BuiltInIconFlyout_Opening(object? sender, object e)
    {
        if (BuiltInIconGrid.Items.Count > 0)
            return;
        foreach (var key in InstanceItem.BuiltInIcons)
        {
            var name = key.Replace('_', ' ');
            var cell = new GridViewItem
            {
                Tag = key,
                Content = new Image { Width = 40, Height = 40, Source = InstanceItem.LoadIcon(InstanceItem.BuiltInIcon(key)!) },
            };
            ToolTipService.SetToolTip(cell, name);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell, name);
            BuiltInIconGrid.Items.Add(cell);
        }
    }

    private void BuiltInIconGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        var key = (e.ClickedItem as GridViewItem)?.Tag as string
            ?? ((e.ClickedItem as FrameworkElement)?.Parent as GridViewItem)?.Tag as string;
        if (key is null)
            return;
        ViewModel.SetShortcutIconKey(key);
        BuiltInIconFlyout.Hide();
    }

    private bool _shortcutBgOpening;

    private void ShortcutBgFlyout_Opening(object? sender, object e)
    {
        _shortcutBgOpening = true;
        ShortcutBgColorPicker.Color = IconPicker.ToColor(ViewModel.ShortcutIconCustomBackground);
        _shortcutBgOpening = false;
    }

    private void ShortcutBgColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (!_shortcutBgOpening)
            ViewModel.ShortcutIconCustomBackground = Core.Instances.IconColors.ToHex((args.NewColor.R, args.NewColor.G, args.NewColor.B));
    }

    private void ShortcutBgFlyout_Closed(object? sender, object e) => ViewModel.SaveShortcutIconBackground();

    private async void CloneRepo_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetText(SettingsViewModel.CloneCommand);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            CopiedFeedback.Show(sender as SettingsCard);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("Settings_AboutCopyFailedTitle"), ex.Message);
        }
    }

    private async void ReportIssue_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!await Windows.System.Launcher.LaunchUriAsync(SettingsViewModel.IssuesUri))
                await Dialogs.ShowMessageAsync(Loc.Get("Settings_AboutOpenLinkFailedTitle"),
                    Loc.Format("Settings_AboutOpenLinkFailed", SettingsViewModel.IssuesUri.AbsoluteUri));
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("Settings_AboutOpenLinkFailedTitle"), ex.Message);
        }
    }
}

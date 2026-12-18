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
    private static Services.ShortcutService Shortcuts => App.Get<Services.ShortcutService>();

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
        Shortcuts.StartMenuShortcutsChanged += OnStartMenuShortcutsChanged;
        ViewModel.RefreshDeveloperState();
        if (e.Parameter is string setting && setting.StartsWith("Setting:", StringComparison.Ordinal))
        {
            Reveal(setting["Setting:".Length..]);
        }
        // Start menu scanning runs off the UI thread; don't block it behind Java discovery.
        var startMenuTask = ViewModel.RefreshStartMenuShortcutsAsync();
        if (ViewModel.JavaChoices.Count == 0)
            await ViewModel.ScanJavaAsync();
        ViewModel.SyncShortcutSettingsFromCurrent();
        await ViewModel.RefreshShortcutIconPreviewAsync();
        await startMenuTask;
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
        Shortcuts.StartMenuShortcutsChanged -= OnStartMenuShortcutsChanged;
        ViewModel.SaveShortcutTemplates();
        ViewModel.CancelStartMenuShortcutsLoad();
        DevUnlockBar.IsOpen = false;
        _versionTaps = 0;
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
        if (await ShortcutMenu.PickFolderAsync() is { } path)
            ViewModel.SetShortcutFolder(path);
    }

    private async void ChangeShortcutIcon_Click(object sender, RoutedEventArgs e)
    {
        if (await ShortcutMenu.PickIconFileAsync() is { } path)
            ViewModel.SetShortcutIcon(path);
    }

    private void BuiltInIconFlyout_Opening(object? sender, object e) => ShortcutMenu.PopulateBuiltInIcons(BuiltInIconGrid);

    private void BuiltInIconGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (ShortcutMenu.ClickedBuiltInIconKey(e) is not { } key)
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

    // ── Advanced shortcut templates ──────────────────────────────────────

    private TextBox? _activeShortcutTemplateBox;

    private void ShortcutTemplateBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box)
            _activeShortcutTemplateBox = box;
    }

    private void ShortcutTemplateBox_LostFocus(object sender, RoutedEventArgs e) =>
        ViewModel.SaveShortcutTemplates();

    private void ApplyShortcutPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string spec })
            return;
        var sep = spec.IndexOf(':', StringComparison.Ordinal);
        if (sep <= 0)
            return;
        var target = spec[..sep];
        var value = spec[(sep + 1)..];
        TextBox? box = null;
        switch (target)
        {
            case "instance":
                ViewModel.ShortcutInstanceNameTemplate = value == Core.ShortcutNameTemplate.DefaultInstance ? "" : value;
                box = InstanceTemplateBox;
                break;
            case "world":
                ViewModel.ShortcutWorldNameTemplate = value == Core.ShortcutNameTemplate.DefaultWorld ? "" : value;
                box = WorldTemplateBox;
                break;
            case "server":
                ViewModel.ShortcutServerNameTemplate = value == Core.ShortcutNameTemplate.DefaultServer ? "" : value;
                box = ServerTemplateBox;
                break;
        }
        if (box is not null)
        {
            _activeShortcutTemplateBox = box;
            box.SelectionStart = (box.Text ?? "").Length;
            box.SelectionLength = 0;
            ViewModel.SaveShortcutTemplates();
        }
    }

    private void InsertShortcutToken_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string token })
            return;
        var hadFocusTarget = _activeShortcutTemplateBox is not null;
        var box = _activeShortcutTemplateBox ?? InstanceTemplateBox;
        var text = box.Text ?? "";
        var start = hadFocusTarget ? Math.Clamp(box.SelectionStart, 0, text.Length) : text.Length;
        var length = hadFocusTarget ? Math.Clamp(box.SelectionLength, 0, text.Length - start) : 0;
        var updated = text[..start] + token + text[(start + length)..];
        if (updated.Length > box.MaxLength)
            return;
        _activeShortcutTemplateBox = box;
        box.Text = updated;
        box.SelectionStart = start + token.Length;
        box.SelectionLength = 0;
        box.Focus(FocusState.Programmatic);
        ViewModel.SaveShortcutTemplates();
    }

    // ── Start menu shortcuts ─────────────────────────────────────────────

    private void OnStartMenuShortcutsChanged(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(() => _ = ViewModel.RefreshStartMenuShortcutsAsync());

    private async void AddStartMenuShortcut_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.AddStartMenuShortcutAsync();

    private async void AddAllStartMenuShortcuts_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.AddAllStartMenuShortcutsAsync();

    private async void RefreshStartMenuShortcuts_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.RefreshStartMenuShortcutsAsync();

    private async void RefreshAllStartMenuShortcuts_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.RefreshAllStartMenuShortcutsAsync();

    private async void RemoveBrokenStartMenuShortcuts_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.RemoveBrokenStartMenuShortcutsAsync();

    private async void RemoveAllStartMenuShortcuts_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.RemoveAllStartMenuShortcutsAsync();

    private async void LaunchStartMenuShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (Bind.ItemOf<StartMenuShortcutItem>(sender) is { } item)
            await ViewModel.LaunchStartMenuShortcutAsync(item);
    }

    private async void RenameStartMenuShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (Bind.ItemOf<StartMenuShortcutItem>(sender) is { } item)
            await ViewModel.RenameStartMenuShortcutAsync(item);
    }

    private async void EditStartMenuShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (Bind.ItemOf<StartMenuShortcutItem>(sender) is { } item)
            await ViewModel.EditStartMenuShortcutAsync(item);
    }

    private async void RefreshOneStartMenuShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (Bind.ItemOf<StartMenuShortcutItem>(sender) is { } item)
            await ViewModel.RefreshStartMenuShortcutAsync(item);
    }

    private void RevealStartMenuShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (Bind.ItemOf<StartMenuShortcutItem>(sender) is { } item)
            SettingsViewModel.RevealStartMenuShortcut(item);
    }

    private async void RemoveStartMenuShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (Bind.ItemOf<StartMenuShortcutItem>(sender) is { } item)
            await ViewModel.RemoveStartMenuShortcutAsync(item);
    }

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

    // ── Android-style 7-click Developer options unlock ───────────────────

    private const int DeveloperUnlockTaps = 7;
    private int _versionTaps;
    private DateTime _lastVersionTap;

    private void VersionTap_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.DeveloperOptionsUnlocked)
        {
            DevUnlockBar.Severity = InfoBarSeverity.Informational;
            DevUnlockBar.Message = Loc.Get("Dev_AlreadyDeveloper");
            OpenDevFromBarButton.Visibility = Visibility.Visible;
            DevUnlockBar.IsOpen = true;
            return;
        }

        var now = DateTime.UtcNow;
        if (now - _lastVersionTap > TimeSpan.FromSeconds(3))
            _versionTaps = 0;
        _lastVersionTap = now;
        _versionTaps++;

        var remaining = DeveloperUnlockTaps - _versionTaps;
        if (remaining <= 0)
        {
            _versionTaps = 0;
            ViewModel.UnlockDeveloperOptions();
            DevUnlockBar.Severity = InfoBarSeverity.Success;
            DevUnlockBar.Message = Loc.Get("Dev_NowDeveloper");
            OpenDevFromBarButton.Visibility = Visibility.Visible;
            DevUnlockBar.IsOpen = true;
        }
        else if (_versionTaps >= 3)
        {
            DevUnlockBar.Severity = InfoBarSeverity.Informational;
            DevUnlockBar.Message = remaining == 1 ? Loc.Get("Dev_UnlockOneStep") : Loc.Format("Dev_UnlockSteps", remaining);
            OpenDevFromBarButton.Visibility = Visibility.Collapsed;
            DevUnlockBar.IsOpen = true;
        }
    }

    private async void OpenConfigTemplate_Click(object sender, RoutedEventArgs e) =>
        await App.Get<ConfigTemplateService>().PickAndOpenAsync();

    private async void ExportConfigTemplate_Click(object sender, RoutedEventArgs e) =>
        await App.Get<ConfigTemplateService>().ExportAsync();

    private void OpenDeveloperOptions_Click(object sender, RoutedEventArgs e)
    {
        DevUnlockBar.IsOpen = false;
        App.Window?.NavigateToDeveloperOptions();
    }
}

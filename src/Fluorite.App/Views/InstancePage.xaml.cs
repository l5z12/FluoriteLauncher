using Fluorite.App.Services;
using Fluorite.App.ViewModels;
using Fluorite.Modding.Content;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Fluorite.App.Views;

public sealed partial class InstancePage : Page
{
    public InstancePage()
    {
        InitializeComponent();
    }

    public InstanceViewModel ViewModel { get; } = App.Get<InstanceViewModel>();

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        App.Get<ContentInstallService>().ComponentsChanged += Installer_ComponentsChanged;
        App.Get<ConfigTemplateService>().Applied += Templates_Applied;
        ViewModel.Launched += ViewModel_Launched;
        if (e.Parameter is InstanceItem item)
        {
            var initializing = ViewModel.InitializeAsync(item); // Knows the instance at once; the tabs need it.
            // Back (or Forward) to this instance: on the tab it was left on, not the first one. Or on the tab asked for.
            var start = e.NavigationMode is NavigationMode.Back or NavigationMode.Forward ? item.ReturnTab : item.StartTab;
            item.StartTab = null;
            if (start is { } tab and not "Overview")
            {
                _openingTab = tab;
                ShowTab(tab);
            }
            else
            {
                // The first tab, selected before the instance was known.
                _shownTag = "Overview";
                ShowGameData(_shownTag);
            }
            await initializing;
        }
    }

    /// <summary>An update moved the loader to the version the new mods need: the Version tab and card show it.</summary>
    private async void Installer_ComponentsChanged(object? sender, Fluorite.Core.Instances.GameInstance instance)
    {
        if (ViewModel.Instance is not { } shown || !string.Equals(shown.GameDirectory, instance.GameDirectory, StringComparison.OrdinalIgnoreCase))
            return;
        ViewModel.Item?.Refresh();
        _ = OverviewTab.ViewModel?.RefreshAsync();
        await ViewModel.ReloadVersionAsync();
    }

    /// <summary>Typed on the Overview and not saved yet: <see cref="SaveNotesAsync"/> before the app closes.</summary>
    public bool HasUnsavedNotes => OverviewTab.HasUnsavedNotes;

    public Task SaveNotesAsync() => OverviewTab.SaveNotesAsync();

    /// <summary>
    /// A page is made per visit, but the running game (and its log) outlives it. Let go of the shared log so a page
    /// that's gone never receives its updates (updating a stale page's list fails with E_FAIL and ends the app).
    /// </summary>
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        if (ViewModel.Item is { } shown)
            shown.ReturnTab = Tabs.SelectedItem?.Tag as string;
        App.Get<ContentInstallService>().ComponentsChanged -= Installer_ComponentsChanged;
        App.Get<ConfigTemplateService>().Applied -= Templates_Applied;
        ViewModel.Launched -= ViewModel_Launched;
        Bindings.StopTracking();
        ViewModel.Detach();
        SessionsList.ItemsSource = null; // The cards let go of their games.
        OverviewTab.Release();
        if (OverviewTab.ViewModel is { } overview)
        {
            overview.Detach();
            overview.Launch = null;
        }
        OverviewTab.ViewModel = null;
        // Drop the tabs' lists and images now: the page's controls otherwise stay alive until the GC finalizes them.
        foreach (var panel in ContentPanels)
        {
            panel.ViewModel?.Release();
            panel.ViewModel = null;
        }
        // And their ways back to this page: an Undo still offered (a world just deleted) keeps its tab's view model
        // for a few seconds more, and through these it would keep the whole page.
        if (WorldsTab.ViewModel is { } worlds)
        {
            worlds.Detach();
            (worlds.Launch, worlds.ShowDataPacks) = (null, null);
        }
        WorldsTab.ViewModel = null;
        if (ServersTab.ViewModel is { } servers)
        {
            servers.Detach();
            servers.Launch = null;
        }
        ServersTab.ViewModel = null;
        ScreenshotsTab.ViewModel?.ReleaseThumbnails();
        ScreenshotsTab.ViewModel = null;
        if (SnapshotsTab.ViewModel is { } snapshots)
        {
            snapshots.Detach();
            snapshots.Restored -= Snapshots_Restored;
        }
        SnapshotsTab.ViewModel = null;
    }

    /// <summary>Ctrl+F: the filter box of the content or worlds tab on screen; false when this tab has none.</summary>
    public bool FocusSearch() =>
        ContentPanels.FirstOrDefault(p => p.Visibility == Visibility.Visible) is { } panel ? panel.FocusFilter()
        : WorldsTab.Visibility == Visibility.Visible && WorldsTab.FocusFilter();

    /// <summary>
    /// The overview, worlds, servers, screenshots and snapshots get their view model (and first scan) when first shown.
    /// </summary>
    private void ShowGameData(string? tag)
    {
        OverviewTab.Visibility = tag == "Overview" ? Visibility.Visible : Visibility.Collapsed;
        WorldsTab.Visibility = tag == "Worlds" ? Visibility.Visible : Visibility.Collapsed;
        ServersTab.Visibility = tag == "Servers" ? Visibility.Visible : Visibility.Collapsed;
        ScreenshotsTab.Visibility = tag == "Screenshots" ? Visibility.Visible : Visibility.Collapsed;
        SnapshotsTab.Visibility = tag == "Snapshots" ? Visibility.Visible : Visibility.Collapsed;
        if (ViewModel.Instance is not { } instance)
            return;
        switch (tag)
        {
            case "Overview" when OverviewTab.ViewModel is null:
            {
                var vm = App.Get<OverviewViewModel>();
                vm.Launch = ViewModel.Launch;
                OverviewTab.ShowTab = ShowTab;
                OverviewTab.ViewModel = vm;
                _ = vm.InitializeAsync(instance);
                break;
            }
            case "Overview":
                _ = OverviewTab.ViewModel.RefreshAsync(); // Mods added, worlds made since.
                break;
            case "Worlds" when WorldsTab.ViewModel is null:
            {
                var vm = App.Get<WorldsViewModel>();
                vm.Launch = ViewModel.Launch;
                vm.ShowDataPacks = ShowDataPacksFor;
                WorldsTab.ViewModel = vm;
                _ = vm.InitializeAsync(instance);
                break;
            }
            case "Servers" when ServersTab.ViewModel is null:
            {
                var vm = App.Get<ServersViewModel>();
                vm.Launch = ViewModel.Launch;
                ServersTab.ViewModel = vm;
                _ = vm.InitializeAsync(instance);
                break;
            }
            case "Screenshots" when ScreenshotsTab.ViewModel is null:
            {
                var vm = App.Get<ScreenshotsViewModel>();
                ScreenshotsTab.ViewModel = vm;
                _ = vm.InitializeAsync(instance);
                break;
            }
            case "Screenshots":
                _ = ScreenshotsTab.ViewModel.RefreshAsync(); // New ones appear after every session.
                break;
            case "Snapshots" when SnapshotsTab.ViewModel is null:
            {
                var vm = App.Get<SnapshotsViewModel>();
                vm.Restored += Snapshots_Restored;
                vm.Initialize(instance);
                SnapshotsTab.ViewModel = vm;
                break;
            }
            case "Snapshots":
                SnapshotsTab.ViewModel.Refresh(); // Updates take them too.
                break;
        }
    }

    /// <summary>A snapshot is back: the page shows its loader setup, and every list rescans.</summary>
    private async void Snapshots_Restored(object? sender, EventArgs e)
    {
        ViewModel.Item?.Refresh();
        ViewModel.RefreshPackInfo();
        await ViewModel.ReloadVersionAsync();
        foreach (var panel in ContentPanels)
            _ = panel.ViewModel?.RefreshAsync();
        _ = OverviewTab.ViewModel?.RefreshAsync();
    }

    /// <summary>Switches to the tab with this tag ("Overview", "Sessions", "Mod", "Worlds"…), if there is one.</summary>
    public void ShowTab(string tag)
    {
        if (!Tabs.IsLoaded)
        {
            // A page just navigated to: once its tabs are there.
            void OnLoaded(object sender, RoutedEventArgs e)
            {
                Tabs.Loaded -= OnLoaded;
                ShowTab(tag);
            }
            Tabs.Loaded += OnLoaded;
            return;
        }
        _openingTab = null; // The tab shown now is the one it opens on.
        if (Tabs.Items.FirstOrDefault(i => (string)i.Tag == tag) is { } item && !ReferenceEquals(Tabs.SelectedItem, item))
            Tabs.SelectedItem = item;
        else
            ShowSelectedTab(); // Selected already, or no such tab (no Snapshots, say): the one selected, if not shown yet.
    }

    /// <summary>"Data packs" on a world: switch to that tab with the world picked.</summary>
    private void ShowDataPacksFor(string worldFolder)
    {
        Tabs.SelectedItem = Tabs.Items.First(i => (string)i.Tag == nameof(ContentKind.DataPack));
        if (DataPackPanel.ViewModel is { } vm && vm.Worlds.Contains(worldFolder))
            vm.SelectedWorld = worldFolder;
    }

    private IEnumerable<ContentPanel> ContentPanels => [ModPanel, ResourcePackPanel, ShaderPackPanel, DataPackPanel];

    private ContentPanel? PanelFor(string? tag) => tag switch
    {
        nameof(ContentKind.Mod) => ModPanel,
        nameof(ContentKind.ResourcePack) => ResourcePackPanel,
        nameof(ContentKind.ShaderPack) => ShaderPackPanel,
        nameof(ContentKind.DataPack) => DataPackPanel,
        _ => null,
    };

    /// <summary>Content tabs get their view model (and first scan) when first shown.</summary>
    private void ShowContent(string? tag)
    {
        foreach (var p in ContentPanels)
            p.Visibility = Visibility.Collapsed;
        if (PanelFor(tag) is not { } panel || ViewModel.Instance is not { } instance)
            return;
        panel.Visibility = Visibility.Visible;
        if (panel.ViewModel is null)
        {
            var vm = App.Get<ContentListViewModel>();
            vm.Initialize(instance, Enum.Parse<ContentKind>(tag!));
            panel.ViewModel = vm;
            _ = vm.RefreshAsync();
        }
    }

    /// <summary>The tab last shown: one selected again (the first one, as the page loads) isn't shown twice.</summary>
    private string? _shownTag;

    /// <summary>The tab the page opens on, until it's shown: the first tab, selected as the bar loads, isn't shown first.</summary>
    private string? _openingTab;

    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_openingTab is null)
            ShowSelectedTab();
    }

    private void ShowSelectedTab()
    {
        var tag = Tabs.SelectedItem?.Tag as string;
        if (tag == _shownTag && ViewModel.Instance is not null)
            return;
        _shownTag = tag;
        SessionsPanel.Visibility = tag == "Sessions" ? Visibility.Visible : Visibility.Collapsed;
        VersionPanel.Visibility = tag == "Version" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = tag == "Settings" ? Visibility.Visible : Visibility.Collapsed;
        ShowContent(tag);
        ShowGameData(tag);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Instance is { } i)
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(i.GameDirectory) { UseShellExecute = true });
    }

    private async void UpdatePack_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Instance is not { } instance)
            return;
        if (!ViewModel.CanPlay)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("Modpack_UpdateTitle"), Loc.Get("Version_StopFirst"));
            return;
        }
        if (await App.Get<ModpackInstallService>().UpdateAsync(instance))
        {
            ViewModel.RefreshPackInfo();
            ViewModel.InstanceMinecraftVersion = instance.Manifest.MinecraftVersion;
            ViewModel.Item?.Refresh();
            foreach (var panel in ContentPanels)
                _ = panel.ViewModel?.RefreshAsync();
            _ = OverviewTab.ViewModel?.RefreshAsync(); // Its counts, on screen while it updated.
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Instance is { } instance)
            await App.Get<ModpackInstallService>().ExportAsync(instance);
    }

    private async void ChangeIcon_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Item is { } item)
            await IconPicker.ChangeAsync(item); // The Library reloads when it's shown again.
    }

    private async void LaunchAs_Opening(object sender, object e)
    {
        if (sender is MenuFlyout menu && ViewModel.Instance is { } instance)
            await LaunchAsMenu.FillAsync(menu.Items, instance, ViewModel.LaunchAs);
    }

    /// <summary>
    /// The ▾ by Stop: another session (as the usual account or another one), and with sessions side by side, stopping
    /// just one of them.
    /// </summary>
    private async void RunningMenu_Opening(object sender, object e)
    {
        if (sender is not MenuFlyout menu || ViewModel.Instance is not { } instance)
            return;
        menu.Items.Clear();
        var another = new MenuFlyoutItem { Text = Loc.Get("Instance_LaunchAnother"), Icon = new FontIcon { Glyph = "" } };
        another.Click += (_, _) => ViewModel.LaunchAnother();
        menu.Items.Add(another);
        var anotherAs = new MenuFlyoutSubItem { Text = Loc.Get("Menu_LaunchAnotherAs"), Icon = new FontIcon { Glyph = "" } };
        anotherAs.Items.Add(new MenuFlyoutItem { Text = "…", IsEnabled = false });
        menu.Items.Add(anotherAs);
        var active = ViewModel.ActiveSessions;
        if (active.Count > 1)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            foreach (var game in active)
            {
                var stop = new MenuFlyoutItem { Text = Loc.Format("Instance_StopSession", game.Label), Icon = new FontIcon { Glyph = "" } };
                stop.Click += (_, _) => game.Stop();
                menu.Items.Add(stop);
            }
        }
        await LaunchAsMenu.FillAsync(anotherAs.Items, instance, id => ViewModel.LaunchAnother(id), LaunchAsMenu.PlayingAs(active));
    }

    private void ViewModel_Launched(object? sender, EventArgs e) => FollowLaunch();

    /// <summary>
    /// Launched (from the header, the palette, the tray, a shortcut): on the Sessions tab, where its card shows how the
    /// launch goes; the Overview shows the cards too, so it stays there.
    /// </summary>
    public void FollowLaunch()
    {
        if ((_openingTab ?? Tabs.SelectedItem?.Tag as string ?? _shownTag) != "Overview")
            ShowTab("Sessions");
    }

    private void ShortcutFlyout_Opening(object sender, object e)
    {
        if (sender is MenuFlyout menu)
            ShortcutMenu.Fill(
                menu.Items,
                location => ViewModel.CreateShortcutAtAsync(location),
                () => ViewModel.CreateShortcutAdvancedAsync());
    }

    private void RunningBadge_Click(object sender, RoutedEventArgs e) => ShowTab("Sessions");

    private async void Templates_Applied(object? sender, ConfigTemplateAppliedEventArgs e)
    {
        if (ViewModel.Instance is not { } shown)
            return;
        if (e.LauncherChanged || e.UpdatedInstanceIds.Contains(shown.Id, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                await ViewModel.ReloadSettingsFromInstanceAsync();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private async void ApplyConfigTemplate_Click(object sender, RoutedEventArgs e) =>
        await App.Get<ConfigTemplateService>().PickAndOpenAsync(ViewModel.Instance);

    private async void ExportConfigTemplate_Click(object sender, RoutedEventArgs e) =>
        await App.Get<ConfigTemplateService>().ExportAsync(ViewModel.Instance);

    private void ViewInstancePatchNotes_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.InstanceMinecraftVersion is { Length: > 0 } version)
            App.Window?.NavigateToPatchNotes(version);
    }

    private void ViewSelectedVersionPatchNotes_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedMinecraftVersion is { Length: > 0 } version)
            App.Window?.NavigateToPatchNotes(version);
    }

    private async void PreviewLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Instance is null)
            return;
        await ViewModel.SaveSettingsCommand.ExecuteAsync(null);
        (Core.Launch.PreparedLaunch Prepared, string RedactedCommand) result;
        try
        {
            result = await Dialogs.BusyAsync(
                Loc.Get("Dev_DryRunTitle"),
                Loc.Get("Dev_DryRunPreparing"),
                ct => ViewModel.PrepareDryRunAsync(ct));
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("Dev_DryRunTitle"), ex.Message);
            return;
        }

        var mono = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas");
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(inv, $"Version:     {result.Prepared.Version.Id}");
        sb.AppendLine(inv, $"Java:        {result.Prepared.Java}");
        sb.AppendLine(inv, $"WorkingDir:  {result.Prepared.Command.WorkingDirectory}");
        sb.AppendLine(inv, $"Executable:  {result.Prepared.Command.Executable}");
        if (result.Prepared.ArgumentFile is { } argFile)
            sb.AppendLine(inv, $"@argfile:    {argFile}");
        if (result.Prepared.Command.Environment.Count > 0)
            sb.AppendLine(inv, $"Environment: {string.Join(", ", result.Prepared.Command.Environment.Keys)}");
        if (result.Prepared.Warnings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Warnings:");
            foreach (var w in result.Prepared.Warnings)
                sb.AppendLine(inv, $"  - {w}");
        }
        sb.AppendLine();
        sb.AppendLine("Command:");
        sb.AppendLine(result.RedactedCommand);

        var box = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = mono,
            FontSize = 12,
            Height = 360,
            Width = 700,
            Text = sb.ToString(),
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);

        var copyIcon = new CopyIcon { FontSize = 12 };
        var copyContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        copyContent.Children.Add(copyIcon);
        copyContent.Children.Add(new TextBlock { Text = Loc.Get("Dev_CopyCommand") });
        var copyBtn = new Button { Content = copyContent };
        copyBtn.Click += (_, _) =>
        {
            try
            {
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                dp.SetText(result.RedactedCommand);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
                CopiedFeedback.Show(copyBtn, copyIcon);
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
            {
            }
        };

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(copyBtn);
        panel.Children.Add(box);
        await Dialogs.ShowAsync(Dialogs.Create(Loc.Get("Dev_DryRunTitle"), panel, close: Loc.Get("Common_Close")));
    }
}

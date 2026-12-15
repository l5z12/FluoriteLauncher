using CommunityToolkit.WinUI.Controls;
using Fluorite.App.Services;
using Fluorite.App.ViewModels;
using Fluorite.Core.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;

namespace Fluorite.App.Views;

public sealed partial class DeveloperOptionsPage : Page
{
    public DeveloperOptionsPage()
    {
        InitializeComponent();
    }

    public DeveloperOptionsViewModel ViewModel { get; } = App.Get<DeveloperOptionsViewModel>();

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel.SyncFromSettings();
        await ViewModel.RefreshCachesAsync();
    }

    private async void RestartNow_Click(object sender, RoutedEventArgs e)
    {
        if (App.Get<GameRunner>().HasUnreattachableActiveGames
            && await Dialogs.ShowAsync(Loc.Get("Settings_RestartGameTitle"), Dialogs.Text(Loc.Get("Settings_RestartGameRunning")), Loc.Get("Settings_RestartAnyway")) != ContentDialogResult.Primary)
            return;
        if (App.Window is { } window)
            await window.RestartApplicationAsync();
    }

    private async void OpenLogViewer_Click(object sender, RoutedEventArgs e) => await ShowLauncherLogViewerAsync();

    private async void ShowFlags_Click(object sender, RoutedEventArgs e)
    {
        if (App.Window is { } window)
            await window.ShowFlagsAsync();
    }

    private async void ShowWelcome_Click(object sender, RoutedEventArgs e)
    {
        if (App.Window is { } window)
            await window.ShowWelcomeIfFirstRunAsync(force: true);
    }

    private async void CopyEnvReport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var report = await ViewModel.BuildEnvironmentReportAsync();
            var dp = new DataPackage();
            dp.SetText(report);
            Clipboard.SetContent(dp);
            CopiedFeedback.Show(sender as SettingsCard);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            await Dialogs.ShowMessageAsync(Loc.Get("Settings_AboutCopyFailedTitle"), ex.Message);
        }
    }

    private async void TestCrashAnalyzer_Click(object sender, RoutedEventArgs e) => await ShowCrashAnalyzerTesterAsync();

    /// <summary>Live viewer for <c>logs/launcher-*.log</c> and <c>logs/exceptions.log</c>.</summary>
    public static async Task ShowLauncherLogViewerAsync()
    {
        var mono = new FontFamily("Cascadia Mono, Consolas");
        var sourcePicker = new ComboBox { MinWidth = 240 };
        sourcePicker.Items.Add(Loc.Get("Dev_LogViewerLauncher"));
        sourcePicker.Items.Add(Loc.Get("Dev_LogViewerExceptions"));
        sourcePicker.SelectedIndex = 0;

        var pathLabel = new TextBlock
        {
            FontFamily = mono,
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };

        var logBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = mono,
            FontSize = 12,
            Height = 380,
            Width = 700,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(logBox, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(logBox, ScrollBarVisibility.Auto);

        var refreshBtn = new Button { Content = Loc.Get("Dev_Refresh/Content") };
        var copyIcon = new CopyIcon { FontSize = 12 };
        var copyBtnContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        copyBtnContent.Children.Add(copyIcon);
        copyBtnContent.Children.Add(new TextBlock { Text = Loc.Get("Dev_CopyAll") });
        var copyBtn = new Button { Content = copyBtnContent };
        var openFileBtn = new Button { Content = Loc.Get("Dev_OpenFile") };
        var clearExBtn = new Button { Content = Loc.Get("Dev_ClearExceptions"), Visibility = Visibility.Collapsed };

        string? CurrentPath() => sourcePicker.SelectedIndex == 0
            ? DeveloperService.GetLatestLauncherLogPath()
            : DeveloperService.ExceptionsLogPath;

        async Task LoadAsync()
        {
            var path = CurrentPath();
            pathLabel.Text = path ?? Loc.Get("Dev_LogViewerNone");
            clearExBtn.Visibility = sourcePicker.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            openFileBtn.IsEnabled = path is not null && File.Exists(path);
            var (text, error) = await Task.Run(() => DeveloperService.TryReadLogTail(path, maxLines: 500));
            logBox.Text = error is not null
                ? error
                : string.IsNullOrEmpty(text) ? Loc.Get("Dev_LogViewerEmpty") : text;
        }

        sourcePicker.SelectionChanged += (_, _) => _ = LoadAsync();
        refreshBtn.Click += (_, _) => _ = LoadAsync();
        copyBtn.Click += (_, _) =>
        {
            try
            {
                var dp = new DataPackage();
                dp.SetText(logBox.Text);
                Clipboard.SetContent(dp);
                CopiedFeedback.Show(copyBtn, copyIcon);
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
            {
            }
        };
        openFileBtn.Click += (_, _) =>
        {
            if (CurrentPath() is { } p)
                DeveloperService.OpenPath(p);
        };
        clearExBtn.Click += (_, _) =>
        {
            DeveloperService.ClearExceptionsLog();
            _ = LoadAsync();
        };

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        toolbar.Children.Add(sourcePicker);
        toolbar.Children.Add(refreshBtn);
        toolbar.Children.Add(copyBtn);
        toolbar.Children.Add(openFileBtn);
        toolbar.Children.Add(clearExBtn);

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(toolbar);
        panel.Children.Add(pathLabel);
        panel.Children.Add(logBox);

        await LoadAsync();
        await Dialogs.ShowAsync(Dialogs.Create(Loc.Get("Dev_LogViewerTitle"), panel, close: Loc.Get("Common_Close")));
    }

    /// <summary>Interactive sandbox to run <see cref="CrashAnalyzer.Analyze"/> on pasted text or any local log file.</summary>
    public static async Task ShowCrashAnalyzerTesterAsync()
    {
        var mono = new FontFamily("Cascadia Mono, Consolas");
        var input = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = mono,
            FontSize = 12,
            Height = 200,
            Width = 700,
            PlaceholderText = Loc.Get("Dev_CrashTestPlaceholder"),
            IsSpellCheckEnabled = false,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(input, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(input, ScrollBarVisibility.Auto);

        var output = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = mono,
            FontSize = 12,
            Height = 180,
            Width = 700,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(output, ScrollBarVisibility.Auto);

        var loadFileBtn = new Button { Content = Loc.Get("Dev_CrashTestLoadFile") };
        var analyzeBtn = new Button { Content = Loc.Get("Dev_CrashTestRun"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };

        async Task RunAnalysisAsync()
        {
            // WinUI multiline TextBox stores line breaks as standalone '\r'; normalize to '\n' for CrashAnalyzer regexes and evidence slicing.
            var text = (input.Text ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            if (string.IsNullOrWhiteSpace(text))
            {
                output.Text = Loc.Get("Dev_CrashTestNoInput");
                return;
            }
            analyzeBtn.IsEnabled = false;
            try
            {
                var analysis = await Task.Run(() => CrashAnalyzer.Analyze(new CrashContext
                {
                    Log = text,
                    ExitCode = -1,
                    GameDirectory = null,
                }));
                if (analysis.Findings.Count == 0)
                {
                    output.Text = Loc.Get("Dev_CrashTestNoFindings");
                    return;
                }
                var lines = new List<string>();
                foreach (var f in analysis.Findings)
                {
                    var item = CrashFindingItem.From(f);
                    lines.Add($"[{f.Confidence}] {f.Id} — {item.Title}");
                    if (f.Args.Count > 0)
                        lines.Add($"  Args: {string.Join(" | ", f.Args)}");
                    lines.Add($"  Advice: {item.Advice}");
                    if (!string.IsNullOrEmpty(f.Details))
                        lines.Add($"  Details: {f.Details}");
                    lines.Add("");
                }
                output.Text = string.Join(Environment.NewLine, lines);
            }
            finally
            {
                analyzeBtn.IsEnabled = true;
            }
        }

        analyzeBtn.Click += async (_, _) => await RunAnalysisAsync();
        loadFileBtn.Click += async (_, _) =>
        {
            if (App.Window is null)
                return;
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".log");
            picker.FileTypeFilter.Add(".txt");
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Window));
            if (await picker.PickSingleFileAsync() is { Path: { Length: > 0 } path })
            {
                var (text, error) = await Task.Run(() => DeveloperService.TryReadLogTail(path, maxLines: 2000));
                if (error is not null)
                {
                    output.Text = error;
                    return;
                }
                input.Text = text;
                await RunAnalysisAsync();
            }
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(analyzeBtn);
        buttons.Children.Add(loadFileBtn);

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(input);
        panel.Children.Add(buttons);
        panel.Children.Add(output);

        await Dialogs.ShowAsync(Dialogs.Create(Loc.Get("Dev_CrashAnalyzerTitle"), panel, close: Loc.Get("Common_Close")));
    }
}

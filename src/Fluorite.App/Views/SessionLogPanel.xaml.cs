using Fluorite.App.Services;
using Fluorite.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;

namespace Fluorite.App.Views;

/// <summary>
/// A session's log: lines selected like text (drag, Shift/Ctrl+click, Ctrl+A) and copied, uploaded, or followed as
/// they come. On the session's page, or in its window.
/// </summary>
public sealed partial class SessionLogPanel : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(SessionViewModel), typeof(SessionLogPanel),
        new PropertyMetadata(null, (d, e) => ((SessionLogPanel)d).OnViewModelChanged((SessionViewModel?)e.OldValue, (SessionViewModel?)e.NewValue)));

    public SessionLogPanel()
    {
        InitializeComponent();
    }

    public SessionViewModel? ViewModel
    {
        get => (SessionViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    private bool _released;

    private void OnViewModelChanged(SessionViewModel? oldValue, SessionViewModel? newValue)
    {
        if (oldValue is not null)
            oldValue.PropertyChanged -= ViewModel_PropertyChanged;
        if (newValue is not null && !_released)
            newValue.PropertyChanged += ViewModel_PropertyChanged;
        Bindings?.Update();
    }

    /// <summary>
    /// The page or window is gone, but the game (and its log) outlives it. Let go of the shared log so a list that's
    /// gone never receives its updates (updating a stale list fails with E_FAIL and ends the app).
    /// </summary>
    public void Release()
    {
        _released = true;
        if (ViewModel is { } vm)
            vm.PropertyChanged -= ViewModel_PropertyChanged;
        Bindings.StopTracking();
        LogList.ItemsSource = null;
    }

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // Another session's log: at its newest line, once the list has it (the bindings update after this).
        if (e.PropertyName == nameof(SessionViewModel.Game))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_released)
                    ApplyAutoScroll();
            });
        }
    }

    private void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;
        var dp = new DataPackage();
        dp.SetText(vm.LogAsText());
        Clipboard.SetContent(dp);
        CopiedFeedback.Show(CopyLogButton, CopyLogIcon);
    }

    private void LogList_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyAutoScroll();
        if (_dragHandlersAdded)
            return;
        // The pressed row captures the pointer and handles its events, so listen to handled ones too.
        LogList.AddHandler(PointerPressedEvent, new PointerEventHandler(LogList_PointerPressed), handledEventsToo: true);
        LogList.AddHandler(PointerMovedEvent, new PointerEventHandler(LogList_PointerMoved), handledEventsToo: true);
        LogList.AddHandler(PointerReleasedEvent, new PointerEventHandler(LogList_PointerEnded), handledEventsToo: true);
        LogList.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(LogList_PointerEnded), handledEventsToo: true);
        _dragHandlersAdded = true;
    }

    // ── Selection: drag across lines like text, copy as text ────────────

    private bool _dragHandlersAdded;
    private int _dragAnchor = -1;
    private int _dragEnd = -1;

    private void LogList_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(LogList);
        var modifiers = e.KeyModifiers & (Windows.System.VirtualKeyModifiers.Shift | Windows.System.VirtualKeyModifiers.Control);
        // Shift/Ctrl+click keep the list's own range and toggle selection.
        _dragAnchor = point.Properties.IsLeftButtonPressed && modifiers == 0 ? IndexAt(point.Position) : -1;
        _dragEnd = _dragAnchor;
    }

    private void LogList_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragAnchor < 0)
            return;
        var point = e.GetCurrentPoint(LogList);
        if (!point.Properties.IsLeftButtonPressed)
        {
            _dragAnchor = -1;
            return;
        }
        var y = point.Position.Y;
        // Past the top or bottom edge: scroll that way, faster the further out.
        if (FindScrollViewer(LogList) is { } scroller && (y < 0 || y > LogList.ActualHeight))
        {
            var step = y < 0 ? y : y - LogList.ActualHeight;
            scroller.ChangeView(null, scroller.VerticalOffset + Math.Clamp(step, -60, 60), null, disableAnimation: true);
        }
        var index = IndexAt(new Windows.Foundation.Point(Math.Clamp(point.Position.X, 4, Math.Max(4, LogList.ActualWidth - 4)), Math.Clamp(y, 4, Math.Max(4, LogList.ActualHeight - 4))));
        if (index < 0 || index == _dragEnd)
            return;
        _dragEnd = index;
        var first = Math.Min(_dragAnchor, index);
        LogList.SelectedItems.Clear();
        LogList.SelectRange(new Microsoft.UI.Xaml.Data.ItemIndexRange(first, (uint)(Math.Abs(index - _dragAnchor) + 1)));
    }

    private void LogList_PointerEnded(object sender, PointerRoutedEventArgs e) => _dragAnchor = -1;

    /// <summary>Index of the log line under a point in the list's coordinates; -1 when there's none.</summary>
    private int IndexAt(Windows.Foundation.Point point)
    {
        var inWindow = LogList.TransformToVisual(null).TransformPoint(point);
        foreach (var element in Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(inWindow, LogList))
        {
            if (element is ListViewItem item)
                return LogList.IndexFromContainer(item);
        }
        return -1;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if ((child as ScrollViewer ?? FindScrollViewer(child)) is { } found)
                return found;
        }
        return null;
    }

    /// <summary>Selecting lines pauses auto-scroll, so new output doesn't move them away mid-selection.</summary>
    private void LogList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LogList.SelectedRanges.Count > 0 && AutoScroll.IsChecked == true)
        {
            AutoScroll.IsChecked = false;
            ApplyAutoScroll();
        }
    }

    /// <summary>Right-clicking a line outside the selection selects just it, as in a file list.</summary>
    private void LogList_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if ((args.OriginalSource as FrameworkElement)?.DataContext is Core.Logging.GameLogEntry entry && !LogList.SelectedItems.Contains(entry))
            LogList.SelectedItem = entry;
        CopySelectedItem.IsEnabled = LogList.SelectedRanges.Count > 0;
    }

    private void CopySelected_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        CopySelected();
    }

    private void CopySelected_Click(object sender, RoutedEventArgs e) => CopySelected();

    private void SelectAll_Click(object sender, RoutedEventArgs e) => LogList.SelectAll();

    /// <summary>Copies the selected lines, in log order.</summary>
    private void CopySelected()
    {
        if (ViewModel?.Game?.Log is not { } log || LogList.SelectedRanges.Count == 0)
            return;
        var lines = LogList.SelectedRanges
            .OrderBy(r => r.FirstIndex)
            .SelectMany(r => Enumerable.Range(r.FirstIndex, (int)r.Length))
            .Where(i => i < log.Count)
            .Select(i => log[i]);
        var dp = new DataPackage();
        dp.SetText(SessionViewModel.FormatLog(lines));
        Clipboard.SetContent(dp);
        CopiedFeedback.Announce(LogList);
    }

    private void AutoScroll_Click(object sender, RoutedEventArgs e)
    {
        if (AutoScroll.IsChecked == true)
            LogList.SelectedItems.Clear(); // Following the output again: the old selection would just scroll away.
        ApplyAutoScroll();
    }

    /// <summary>
    /// On: the list's panel keeps the newest line in view as lines arrive (no scrolling per line, which made the
    /// view jump). Off: what's on screen stays put, even while old lines are trimmed from the top.
    /// </summary>
    public void ApplyAutoScroll()
    {
        var on = AutoScroll.IsChecked == true;
        if (LogList.ItemsPanelRoot is ItemsStackPanel panel)
            panel.ItemsUpdatingScrollMode = on ? ItemsUpdatingScrollMode.KeepLastItemInView : ItemsUpdatingScrollMode.KeepItemsInView;
        if (on && ViewModel?.Game is { Log.Count: > 0 } game)
            LogList.ScrollIntoView(game.Log[^1]);
    }
}

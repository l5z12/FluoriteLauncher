using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Fluorite.App.Services;
using Fluorite.App.ViewModels;
using Fluorite.Core.Logging;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

namespace Fluorite.App.Views;

/// <summary>
/// A session's log: lines selected like text (drag, Shift/Ctrl+click, Ctrl+A) and copied, uploaded, searched (Ctrl+F),
/// or followed as they come. On the session's page, or in its window.
/// </summary>
public sealed partial class SessionLogPanel : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(SessionViewModel), typeof(SessionLogPanel),
        new PropertyMetadata(null, (d, e) => ((SessionLogPanel)d).OnViewModelChanged((SessionViewModel?)e.OldValue, (SessionViewModel?)e.NewValue)));

    public SessionLogPanel()
    {
        InitializeComponent();
        ActualThemeChanged += OnActualThemeChanged;
        _searchDebounceTimer = DispatcherQueue.CreateTimer();
        _searchDebounceTimer.Interval = TimeSpan.FromMilliseconds(120);
        _searchDebounceTimer.IsRepeating = false;
        _searchDebounceTimer.Tick += SearchDebounceTimer_Tick;
    }

    public SessionViewModel? ViewModel
    {
        get => (SessionViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    public bool IsSearchOpen => _searchOpen;

    private bool _released;

    private void OnViewModelChanged(SessionViewModel? oldValue, SessionViewModel? newValue)
    {
        if (oldValue is not null)
            oldValue.PropertyChanged -= ViewModel_PropertyChanged;
        if (newValue is not null && !_released)
            newValue.PropertyChanged += ViewModel_PropertyChanged;
        AttachLog(_released ? null : newValue?.Game?.Log);
        CloseSearch(restoreFocus: false, clearQuery: true);
        Bindings?.Update();
    }

    /// <summary>
    /// The page or window is gone, but the game (and its log) outlives it. Let go of the shared log so a list that's
    /// gone never receives its updates (updating a stale list fails with E_FAIL and ends the app).
    /// </summary>
    public void Release()
    {
        _released = true;
        CancelPendingSearch();
        _searchDebounceTimer.Tick -= SearchDebounceTimer_Tick;
        _scrollRequestSeq++;
        ActualThemeChanged -= OnActualThemeChanged;
        if (_logScrollViewer is not null)
        {
            _logScrollViewer.ViewChanged -= LogScrollViewer_ViewChanged;
            _logScrollViewer = null;
        }
        AttachLog(null);
        ClearAllHighlights();
        _search.Reset();
        _activeEntry = null;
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
            AttachLog(ViewModel?.Game?.Log);
            CloseSearch(restoreFocus: false, clearQuery: true);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_released)
                    ApplyAutoScroll();
            });
        }
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (_released || !_searchOpen)
            return;
        _highlightVersion++;
        UpdateSearchUi(announce: false);
        RefreshVisibleHighlights();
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

    private async void LaunchCommand_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.Game is not { RedactedLaunchCommand: { Length: > 0 } cmd } game)
            return;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(inv, $"Session:     {game.Id} ({game.Label})");
        if (game.VersionId is not null)
            sb.AppendLine(inv, $"Version:     {game.VersionId}");
        if (game.JavaDescription is not null)
            sb.AppendLine(inv, $"Java:        {game.JavaDescription}");
        if (game.Process is { Id: > 0 } proc)
            sb.AppendLine(inv, $"PID:         {proc.Id}");
        if (game.ExitCode is { } code)
            sb.AppendLine(inv, $"Exit code:   {code}");
        if (game.ArgumentFile is { } argFile)
            sb.AppendLine(inv, $"@argfile:    {argFile}");
        sb.AppendLine();
        sb.AppendLine("Command:");
        sb.AppendLine(cmd);

        var box = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            Height = 320,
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
                var dp = new DataPackage();
                dp.SetText(cmd);
                Clipboard.SetContent(dp);
                CopiedFeedback.Show(copyBtn, copyIcon);
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
            {
            }
        };

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(copyBtn);
        panel.Children.Add(box);
        await Dialogs.ShowAsync(Dialogs.Create(Loc.Get("Dev_SessionCommandTitle"), panel, close: Loc.Get("Common_Close")));
    }

    private void LogList_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyAutoScroll();
        AttachScrollViewer();
        if (_dragHandlersAdded)
            return;
        // The pressed row captures the pointer and handles its events, so listen to handled ones too.
        LogList.AddHandler(PointerPressedEvent, new PointerEventHandler(LogList_PointerPressed), handledEventsToo: true);
        LogList.AddHandler(PointerMovedEvent, new PointerEventHandler(LogList_PointerMoved), handledEventsToo: true);
        LogList.AddHandler(PointerReleasedEvent, new PointerEventHandler(LogList_PointerEnded), handledEventsToo: true);
        LogList.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(LogList_PointerEnded), handledEventsToo: true);
        _dragHandlersAdded = true;
    }

    // ── Search (Ctrl+F, F3 / Shift+F3, Esc) ──────────────────────────────

    private readonly GameLogSearch _search = new();
    private readonly Dictionary<ListViewItem, (int Version, int EntryIndex)> _highlightedContainers = [];
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _searchDebounceTimer;
    private ScrollViewer? _logScrollViewer;
    private ObservableCollection<GameLogEntry>? _observedLog;
    private CancellationTokenSource? _searchCts;
    private GameLogEntry? _activeEntry;
    private bool _searchOpen;
    private int _searchAnchor;
    private int _searchRunSeq;
    private int _scrollRequestSeq;
    private int _highlightVersion;
    private int _logResetGeneration;
    private bool _logUpdateQueued;
    private bool _logResetNeeded;
    private bool _suppressSearchTextChanged;

    /// <summary>Ctrl+F: shows and focuses the search bar (or re-selects the query when already open); false while there's no log.</summary>
    public bool OpenSearch()
    {
        if (_released || ViewModel?.HasLog != true)
            return false;
        if (!_searchOpen)
        {
            _searchOpen = true;
            AttachScrollViewer();
            SearchBar.Visibility = Visibility.Visible;
            FindButton.IsChecked = true;
            _searchAnchor = CurrentViewportStartIndex();
            if (!string.IsNullOrEmpty(SearchBox.Text))
                _ = StartSearchAsync(scrollToMatch: true, announce: true);
            else
                UpdateSearchUi(announce: false);
        }
        FocusSearchBox();
        return true;
    }

    /// <summary>Closes the search bar and clears highlights; optionally clears the query or returns focus to the log.</summary>
    public void CloseSearch(bool restoreFocus = true, bool clearQuery = false)
    {
        if (clearQuery)
        {
            _suppressSearchTextChanged = true;
            SearchBox.Text = "";
            _suppressSearchTextChanged = false;
        }
        CancelPendingSearch();
        if (!_searchOpen)
            return;
        _searchOpen = false;
        _scrollRequestSeq++;
        _activeEntry = null;
        _logResetNeeded = false;
        _search.Reset();
        ClearAllHighlights();
        SearchBar.Visibility = Visibility.Collapsed;
        FindButton.IsChecked = false;
        UpdateSearchUi(announce: false);
        if (restoreFocus && !_released)
            LogList.Focus(FocusState.Programmatic);
    }

    /// <summary>F3 / Shift+F3, Esc, Alt+C while the search bar is open (called from SessionView.PreviewKeyDown so focus anywhere in the session works).</summary>
    public void HandlePreviewKeyDown(KeyRoutedEventArgs e)
    {
        if (!_searchOpen)
            return;
        switch (e.Key)
        {
            case VirtualKey.F3:
                e.Handled = true;
                NavigateMatch(forward: !ItemKeys.IsShiftDown);
                break;
            case VirtualKey.Escape:
                e.Handled = true;
                CloseSearch(restoreFocus: true);
                break;
            case VirtualKey.C when IsAltDown(e) && !ItemKeys.IsCtrlDown:
                e.Handled = true;
                ToggleMatchCase();
                break;
        }
    }

    private void FocusSearchBox()
    {
        if (SearchBox.Focus(FocusState.Programmatic))
        {
            SearchBox.SelectAll();
            return;
        }
        // Just made visible: focus once the bar enters layout.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_released && _searchOpen)
            {
                SearchBox.Focus(FocusState.Programmatic);
                SearchBox.SelectAll();
            }
        });
    }

    private void FindButton_Click(object sender, RoutedEventArgs e)
    {
        if (FindButton.IsChecked == true)
            OpenSearch();
        else
            CloseSearch(restoreFocus: true);
    }

    private void FindMenu_Click(object sender, RoutedEventArgs e) => OpenSearch();

    private void CloseSearch_Click(object sender, RoutedEventArgs e) => CloseSearch(restoreFocus: true);

    private void PreviousMatch_Click(object sender, RoutedEventArgs e) => NavigateMatch(forward: false);

    private void NextMatch_Click(object sender, RoutedEventArgs e) => NavigateMatch(forward: true);

    private void MatchCase_Click(object sender, RoutedEventArgs e) =>
        _ = StartSearchAsync(scrollToMatch: true, announce: true, anchorOverride: _search.ActiveMatch?.EntryIndex);

    private void ToggleMatchCase()
    {
        MatchCaseButton.IsChecked = MatchCaseButton.IsChecked != true;
        _ = StartSearchAsync(scrollToMatch: true, announce: true, anchorOverride: _search.ActiveMatch?.EntryIndex);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSearchTextChanged || !_searchOpen)
            return;
        CancelPendingSearch();
        _scrollRequestSeq++;
        if (string.IsNullOrEmpty(SearchBox.Text))
        {
            _searchAnchor = CurrentViewportStartIndex();
            _activeEntry = null;
            _search.Reset();
            ClearAllHighlights();
            UpdateSearchUi(announce: false);
            return;
        }
        // Debounce while typing so rapid keystrokes over long/repetitive logs never stall the UI thread.
        _searchDebounceTimer.Start();
    }

    private void SearchDebounceTimer_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (_released || !_searchOpen || string.IsNullOrEmpty(SearchBox.Text))
            return;
        _ = StartSearchAsync(scrollToMatch: true, announce: true);
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            NavigateMatch(forward: !ItemKeys.IsShiftDown);
        }
    }

    private static bool IsAltDown(KeyRoutedEventArgs e) =>
        e.KeyStatus.IsMenuKeyDown || InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down);

    private void CancelPendingSearch()
    {
        _searchDebounceTimer.Stop();
        _searchRunSeq++;
        if (_searchCts is { } cts)
        {
            _searchCts = null;
            cts.Cancel();
        }
    }

    /// <summary>
    /// Scans a snapshot of the log off the UI thread (capped at <see cref="GameLogSearch.DefaultMaxMatches"/>) and
    /// applies the results back on the UI thread, reconciling any lines appended or trimmed while the scan ran.
    /// </summary>
    private async Task StartSearchAsync(
        bool scrollToMatch, bool announce, int? anchorOverride = null,
        bool isResync = false, GameLogEntry? preserveEntry = null, GameLogMatch? preserveMatch = null)
    {
        CancelPendingSearch();
        _scrollRequestSeq++;
        if (_released || !_searchOpen || ViewModel?.Game?.Log is not { } log)
            return;

        var query = isResync ? _search.Query : SearchBox.Text;
        if (string.IsNullOrEmpty(query))
            return;

        var matchCase = isResync ? _search.MatchCase : MatchCaseButton.IsChecked == true;
        var anchor = anchorOverride ?? _searchAnchor;
        var snapshot = log.ToArray();
        var startResetGen = _logResetGeneration;
        var seq = _searchRunSeq;
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var ct = cts.Token;

        GameLogSearchResult result;
        try
        {
            result = await Task.Run(() => isResync
                ? GameLogSearch.ComputeResync(snapshot, query, matchCase, preserveEntry, preserveMatch, GameLogSearch.DefaultMaxMatches, ct)
                : GameLogSearch.Compute(snapshot, query, matchCase, anchor, GameLogSearch.DefaultMaxMatches, ct), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(_searchCts, cts))
                _searchCts = null;
            cts.Dispose();
        }

        if (_released || !_searchOpen || seq != _searchRunSeq || !ReferenceEquals(ViewModel?.Game?.Log, log))
            return;

        // If the log was trimmed or reset while the background scan ran, re-run against the updated collection.
        if (_logResetGeneration != startResetGen)
        {
            _ = StartSearchAsync(scrollToMatch, announce, anchorOverride, isResync, preserveEntry, preserveMatch);
            return;
        }

        _search.Apply(result);
        if (log.Count > snapshot.Length)
            _search.AppendEntries(log);

        _highlightVersion++;
        SyncActiveEntry(log);
        UpdateSearchUi(announce);
        if (scrollToMatch && _search.ActiveMatch is not null)
            ScrollToActiveMatch();
        else
            RefreshVisibleHighlights();
    }

    private void NavigateMatch(bool forward)
    {
        if (!_searchOpen || ViewModel?.Game?.Log is not { } log)
            return;
        if (_searchDebounceTimer.IsRunning)
        {
            _ = StartSearchAsync(scrollToMatch: true, announce: true);
            return;
        }
        if (_searchCts is not null && SearchBox.Text != _search.Query)
            return;
        if (!_search.HasQuery || _search.Count == 0)
            return;
        var match = forward ? _search.Next() : _search.Previous();
        if (match is null)
            return;
        _highlightVersion++;
        SyncActiveEntry(log);
        UpdateSearchUi(announce: true);
        ScrollToActiveMatch();
    }

    private void SyncActiveEntry(ObservableCollection<GameLogEntry> log) =>
        _activeEntry = _search.ActiveMatch is { } m && m.EntryIndex < log.Count ? log[m.EntryIndex] : null;

    private int CurrentViewportStartIndex() =>
        LogList.ItemsPanelRoot is ItemsStackPanel { FirstVisibleIndex: >= 0 } panel ? panel.FirstVisibleIndex : 0;

    private void ScrollToActiveMatch()
    {
        if (_search.ActiveMatch is not { } match || ViewModel?.Game?.Log is not { } log || match.EntryIndex >= log.Count)
            return;
        // Jumping to a match pauses auto-scroll so new output doesn't pull the viewport away from it.
        if (AutoScroll.IsChecked == true)
        {
            AutoScroll.IsChecked = false;
            ApplyAutoScroll();
        }
        var seq = ++_scrollRequestSeq;
        RefreshVisibleHighlights();

        if (LogList.ContainerFromIndex(match.EntryIndex) is ListViewItem realized)
        {
            // Pinned containers (index 0, focused or selected rows) can be realized outside FirstCacheIndex..LastCacheIndex.
            ApplyHighlightsToContainer(realized, match.EntryIndex);
            if (BringMatchIntoView(realized, match))
                return;
        }

        ScrollEntryIntoView(log, match.EntryIndex);
        ScheduleBringMatchIntoView(match, seq, attemptsLeft: 4);
    }

    /// <summary>
    /// Scrolls <see cref="LogList"/> so <paramref name="entryIndex"/> is realized, working even when the entry is
    /// value-equal to an earlier <see cref="GameLogEntry"/> (which would otherwise make <c>ScrollIntoView(item)</c>
    /// resolve to the first duplicate's index).
    /// </summary>
    private void ScrollEntryIntoView(ObservableCollection<GameLogEntry> log, int entryIndex)
    {
        var entry = log[entryIndex];
        if (log.IndexOf(entry) == entryIndex)
        {
            LogList.ScrollIntoView(entry, ScrollIntoViewAlignment.Default);
            return;
        }
        // Duplicate record value: jump to a nearby unique entry so virtualization realizes entryIndex too.
        for (var delta = 1; delta <= 20; delta++)
        {
            if (entryIndex - delta >= 0 && log.IndexOf(log[entryIndex - delta]) == entryIndex - delta)
            {
                LogList.ScrollIntoView(log[entryIndex - delta], ScrollIntoViewAlignment.Default);
                return;
            }
            if (entryIndex + delta < log.Count && log.IndexOf(log[entryIndex + delta]) == entryIndex + delta)
            {
                LogList.ScrollIntoView(log[entryIndex + delta], ScrollIntoViewAlignment.Default);
                return;
            }
        }
        if (FindScrollViewer(LogList) is { ScrollableHeight: > 0 } scroller && log.Count > 1)
        {
            var approx = scroller.ScrollableHeight * entryIndex / (log.Count - 1);
            scroller.ChangeView(null, approx, null, disableAnimation: true);
        }
    }

    private void ScheduleBringMatchIntoView(GameLogMatch match, int seq, int attemptsLeft)
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_released || !_searchOpen || seq != _scrollRequestSeq)
                return;
            if (LogList.ContainerFromIndex(match.EntryIndex) is ListViewItem container)
            {
                ApplyHighlightsToContainer(container, match.EntryIndex);
                if (BringMatchIntoView(container, match))
                {
                    RefreshVisibleHighlights();
                    return;
                }
            }
            if (attemptsLeft > 1)
            {
                ScheduleBringMatchIntoView(match, seq, attemptsLeft - 1);
            }
            else if (LogList.ContainerFromIndex(match.EntryIndex) is FrameworkElement fallback)
            {
                fallback.StartBringIntoView();
                RefreshVisibleHighlights();
            }
        });
    }

    /// <summary>
    /// Scrolls to the exact character rectangle of <paramref name="match"/> inside <paramref name="container"/>, so
    /// matches inside tall multi-line or wrapped log entries land in view instead of stopping at the row's top edge.
    /// Returns false when the container's text hasn't been laid out yet.
    /// </summary>
    private bool BringMatchIntoView(ListViewItem container, GameLogMatch match)
    {
        if (container.ContentTemplateRoot is not StackPanel panel || panel.Children.Count < 2)
            return false;
        if ((match.Field == GameLogMatchField.Line ? panel.Children[0] : panel.Children[1]) is not TextBlock target
            || !target.IsLoaded || target.ActualHeight <= 0)
            return false;

        var rect = TryGetMatchRect(target, match.StartIndex);
        if (rect is not { Height: > 0 } r)
            return false;

        if (IsRectVisibleInList(target, r))
            return true;

        // Center the matched line in the viewport with a small vertical margin; X=0, Width=1 avoids horizontal drift.
        var top = Math.Max(0, r.Y - 24);
        var height = Math.Min(Math.Max(1, target.ActualHeight - top), r.Height + 48);
        target.StartBringIntoView(new BringIntoViewOptions
        {
            TargetRect = new Windows.Foundation.Rect(0, top, 1, height),
            VerticalAlignmentRatio = 0.5,
            AnimationDesired = false,
        });
        return true;
    }

    private bool IsRectVisibleInList(TextBlock target, Windows.Foundation.Rect rectInTarget)
    {
        if (LogList.ActualHeight <= 0)
            return false;
        var topLeft = target.TransformToVisual(LogList).TransformPoint(new Windows.Foundation.Point(0, rectInTarget.Y));
        var bottomY = topLeft.Y + rectInTarget.Height;
        var margin = Math.Min(20, Math.Max(0, (LogList.ActualHeight - rectInTarget.Height) / 4));
        return topLeft.Y >= margin && bottomY <= LogList.ActualHeight - margin;
    }

    /// <summary>
    /// Resolves the bounding rectangle of character <paramref name="startIndex"/> inside <paramref name="block"/> by
    /// locating its owning <see cref="Run"/> so inline boundaries never skew <see cref="TextPointer"/> offsets.
    /// </summary>
    private static Windows.Foundation.Rect? TryGetMatchRect(TextBlock block, int startIndex)
    {
        TextPointer? ptr = null;
        if (block.Inlines.Count > 0)
        {
            var remaining = startIndex;
            foreach (var inline in block.Inlines)
            {
                if (inline is not Run run)
                    continue;
                var len = run.Text?.Length ?? 0;
                if (remaining < len)
                {
                    ptr = run.ContentStart.GetPositionAtOffset(remaining, LogicalDirection.Forward);
                    break;
                }
                remaining -= len;
            }
        }
        else
        {
            ptr = block.ContentStart.GetPositionAtOffset(startIndex, LogicalDirection.Forward);
        }

        if (ptr is null)
            return null;
        var rect = ptr.GetCharacterRect(LogicalDirection.Forward);
        if (rect.Height <= 0 && startIndex > 0)
            rect = ptr.GetCharacterRect(LogicalDirection.Backward);
        return rect.Height > 0 ? rect : null;
    }

    private void UpdateSearchUi(bool announce)
    {
        if (!_searchOpen || !_search.HasQuery)
        {
            MatchCountText.Visibility = Visibility.Collapsed;
            MatchCountText.Text = "";
            PreviousMatchButton.IsEnabled = false;
            NextMatchButton.IsEnabled = false;
            return;
        }
        MatchCountText.Visibility = Visibility.Visible;
        var hasMatches = _search.Count > 0;
        PreviousMatchButton.IsEnabled = hasMatches;
        NextMatchButton.IsEnabled = hasMatches;
        string text;
        if (hasMatches)
        {
            var key = _search.IsTruncated ? "Instance_LogSearchCountCapped" : "Instance_LogSearchCount";
            text = Loc.Format(key, _search.ActiveIndex + 1, _search.Count);
            MatchCountText.Foreground = Bind.ThemeBrush("TextFillColorSecondaryBrush", ActualTheme);
        }
        else
        {
            text = Loc.Get("Instance_LogSearchNoResults");
            MatchCountText.Foreground = Bind.ThemeBrush("SystemFillColorCriticalBrush", ActualTheme);
        }
        MatchCountText.Text = text;
        if (announce)
            AnnounceSearchStatus(text);
    }

    private void AnnounceSearchStatus(string text)
    {
        if (XamlRoot is null)
            return;
        var peer = FrameworkElementAutomationPeer.FromElement(SearchBox) ?? FrameworkElementAutomationPeer.CreatePeerForElement(SearchBox);
        peer?.RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.ImportantMostRecent, text, "LogSearch");
    }

    private void AttachLog(ObservableCollection<GameLogEntry>? log)
    {
        if (ReferenceEquals(_observedLog, log))
            return;
        if (_observedLog is not null)
            _observedLog.CollectionChanged -= ObservedLog_CollectionChanged;
        _observedLog = log;
        if (_observedLog is not null)
            _observedLog.CollectionChanged += ObservedLog_CollectionChanged;
    }

    private void ObservedLog_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_released || !_searchOpen)
            return;
        // Pure appends at the end can be scanned incrementally; trims/resets resync after the whole batch finishes.
        if (e.Action != NotifyCollectionChangedAction.Add || e.NewStartingIndex < _search.ScannedCount)
        {
            _logResetGeneration++;
            if (_search.HasQuery)
                _logResetNeeded = true;
        }
        if (!_search.HasQuery)
            return;
        if (_logUpdateQueued)
            return;
        _logUpdateQueued = true;
        DispatcherQueue.TryEnqueue(ProcessPendingLogUpdate);
    }

    private void ProcessPendingLogUpdate()
    {
        _logUpdateQueued = false;
        var needsReset = _logResetNeeded;
        _logResetNeeded = false;
        if (_released || !_searchOpen || !_search.HasQuery || ViewModel?.Game?.Log is not { } log)
            return;

        if (needsReset)
        {
            _scrollRequestSeq++;
            if (!_searchDebounceTimer.IsRunning && _searchCts is null)
                _ = StartSearchAsync(scrollToMatch: false, announce: false, isResync: true, preserveEntry: _activeEntry, preserveMatch: _search.ActiveMatch);
        }
        else if (!_searchDebounceTimer.IsRunning && _searchCts is null && _search.AppendEntries(log))
        {
            _highlightVersion++;
            SyncActiveEntry(log);
            UpdateSearchUi(announce: false);
            RefreshVisibleHighlights();
        }
    }

    private void AttachScrollViewer()
    {
        if (_logScrollViewer is not null || FindScrollViewer(LogList) is not { } scroller)
            return;
        _logScrollViewer = scroller;
        scroller.ViewChanged += LogScrollViewer_ViewChanged;
    }

    /// <summary>
    /// Refreshes highlights as the list scrolls so pinned containers (item 0, focused or selected rows that never
    /// recycle through <see cref="LogList_ContainerContentChanging"/>) receive current highlights when scrolled into view.
    /// </summary>
    private void LogScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!_released && _searchOpen && _search.HasQuery)
            RefreshVisibleHighlights();
    }

    private void LogList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer is not ListViewItem container)
            return;
        if (args.InRecycleQueue)
        {
            ClearContainerHighlights(container);
            return;
        }
        ApplyHighlightsToContainer(container, args.ItemIndex, force: true);
    }

    private void RefreshVisibleHighlights()
    {
        if (ViewModel?.Game?.Log is not { Count: > 0 } log)
        {
            ClearAllHighlights();
            return;
        }
        if (LogList.ItemsPanelRoot is not ItemsStackPanel panel || panel.FirstCacheIndex < 0 || panel.LastCacheIndex < panel.FirstCacheIndex)
        {
            ClearAllHighlights();
            return;
        }
        var first = Math.Max(0, panel.FirstCacheIndex);
        var last = Math.Min(log.Count - 1, panel.LastCacheIndex);
        var activeEntryIndex = _search.ActiveMatch?.EntryIndex ?? -1;

        // Clear any previously highlighted containers now outside the realized range (e.g. a pinned focused item).
        if (_highlightedContainers.Count > 0)
        {
            foreach (var container in _highlightedContainers.Keys.ToArray())
            {
                var idx = LogList.IndexFromContainer(container);
                if (idx != activeEntryIndex && (idx < first || idx > last))
                    ClearContainerHighlights(container);
            }
        }

        for (var i = first; i <= last; i++)
        {
            if (LogList.ContainerFromIndex(i) is ListViewItem container)
                ApplyHighlightsToContainer(container, i);
        }

        if (activeEntryIndex >= 0 && (activeEntryIndex < first || activeEntryIndex > last)
            && LogList.ContainerFromIndex(activeEntryIndex) is ListViewItem activeContainer)
        {
            ApplyHighlightsToContainer(activeContainer, activeEntryIndex);
        }
    }

    private void ClearAllHighlights()
    {
        _highlightVersion++;
        if (_highlightedContainers.Count == 0)
            return;
        foreach (var container in _highlightedContainers.Keys.ToArray())
            ClearContainerHighlights(container);
    }

    private void ClearContainerHighlights(ListViewItem container)
    {
        _highlightedContainers.Remove(container);
        if (container.ContentTemplateRoot is not StackPanel panel || panel.Children.Count < 2)
            return;
        if (panel.Children[0] is TextBlock { TextHighlighters.Count: > 0 } lineBlock)
            lineBlock.TextHighlighters.Clear();
        if (panel.Children[1] is TextBlock { TextHighlighters.Count: > 0 } throwableBlock)
            throwableBlock.TextHighlighters.Clear();
    }

    private void ApplyHighlightsToContainer(ListViewItem container, int entryIndex, bool force = false)
    {
        if (container.ContentTemplateRoot is not StackPanel panel || panel.Children.Count < 2)
            return;
        if (panel.Children[0] is not TextBlock lineBlock || panel.Children[1] is not TextBlock throwableBlock)
            return;

        if (!_searchOpen || !_search.HasQuery)
        {
            ClearContainerHighlights(container);
            return;
        }

        if (!force && _highlightedContainers.TryGetValue(container, out var applied)
            && applied.Version == _highlightVersion && applied.EntryIndex == entryIndex)
        {
            return;
        }

        var (firstMatch, count) = _search.MatchesForEntry(entryIndex);
        if (count == 0)
        {
            ClearContainerHighlights(container);
            return;
        }

        var anyLine = ApplyFieldHighlights(lineBlock, GameLogMatchField.Line, firstMatch, count);
        var anyThrowable = ApplyFieldHighlights(throwableBlock, GameLogMatchField.Throwable, firstMatch, count);
        if (anyLine || anyThrowable)
            _highlightedContainers[container] = (_highlightVersion, entryIndex);
        else
            _highlightedContainers.Remove(container);
    }

    private bool ApplyFieldHighlights(TextBlock block, GameLogMatchField field, int firstMatch, int count)
    {
        if (block.TextHighlighters.Count > 0)
            block.TextHighlighters.Clear();

        TextHighlighter? other = null;
        TextHighlighter? current = null;
        var matches = _search.Matches;
        var active = _search.ActiveIndex;

        for (var i = firstMatch; i < firstMatch + count; i++)
        {
            var m = matches[i];
            if (m.Field != field)
                continue;
            var range = new TextRange(m.StartIndex, m.Length);
            if (i == active)
                (current ??= CreateHighlighter(isCurrent: true)).Ranges.Add(range);
            else
                (other ??= CreateHighlighter(isCurrent: false)).Ranges.Add(range);
        }

        if (other is not null)
            block.TextHighlighters.Add(other);
        if (current is not null)
            block.TextHighlighters.Add(current);
        return other is not null || current is not null;
    }

    private TextHighlighter CreateHighlighter(bool isCurrent)
    {
        var theme = ActualTheme;
        return new TextHighlighter
        {
            Background = Bind.ThemeBrush(isCurrent ? "LogSearchCurrentBackgroundBrush" : "LogSearchMatchBackgroundBrush", theme),
            Foreground = Bind.ThemeBrush(isCurrent ? "LogSearchCurrentForegroundBrush" : "LogSearchMatchForegroundBrush", theme),
        };
    }

    // ── Selection: drag across lines like text, copy as text ────────────

    private bool _dragHandlersAdded;
    private int _dragAnchor = -1;
    private int _dragEnd = -1;

    private void LogList_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(LogList);
        var modifiers = e.KeyModifiers & (VirtualKeyModifiers.Shift | VirtualKeyModifiers.Control);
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
        if ((args.OriginalSource as FrameworkElement)?.DataContext is GameLogEntry entry && !LogList.SelectedItems.Contains(entry))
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

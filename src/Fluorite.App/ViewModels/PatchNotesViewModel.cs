using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fluorite.App.Services;
using Fluorite.Core.News;
using Fluorite.Core.Versions;
using Microsoft.Extensions.Logging;

namespace Fluorite.App.ViewModels;

/// <summary>One version row in the Patch Notes list.</summary>
public sealed class PatchNoteVersionItem
{
    public PatchNoteVersionItem(VersionPatchNote model)
    {
        Model = model;
        ChannelBadge = model.Type switch
        {
            VersionTypes.Release => Loc.Get("News_Release"),
            VersionTypes.Snapshot => Loc.Get("News_Snapshot"),
            VersionTypes.OldBeta => Loc.Get("PatchNotes_ChannelBeta"),
            VersionTypes.OldAlpha => Loc.Get("PatchNotes_ChannelAlpha"),
            _ => Loc.Get("News_Release"),
        };
        DateText = model.Date is { } d ? d.LocalDateTime.ToString("d", CultureInfo.CurrentCulture) : "";
        FullDateText = model.Date is { } full ? full.LocalDateTime.ToString("D", CultureInfo.CurrentCulture) : "";
        AutomationName = string.IsNullOrEmpty(DateText)
            ? $"{model.VersionId}, {ChannelBadge}"
            : $"{model.VersionId}, {ChannelBadge}, {DateText}";
    }

    public VersionPatchNote Model { get; }
    public string VersionId => Model.VersionId;
    public string Title => Model.Title;
    public string ChannelBadge { get; }
    public string DateText { get; }
    public string FullDateText { get; }
    public bool HasOfficialNotes => Model.HasOfficialNotes;
    public string AutomationName { get; }
}

public sealed partial class PatchNotesViewModel(
    PatchNotesService patchNotes,
    SettingsService settings,
    ILogger<PatchNotesViewModel> logger) : ObservableObject
{
    private IReadOnlyList<VersionPatchNote> _all = [];
    private Dictionary<VersionPatchNote, PatchNoteVersionItem> _itemCache = new(ReferenceEqualityComparer.Instance);
    private CancellationTokenSource? _catalogCts;
    private CancellationTokenSource? _contentCts;
    private string? _loadedVersionId;
    private string? _userSelectedDuringCatalogLoad;
    private Uri? _feedbackUri;
    private Uri? _resolvedWikiUri;
    private bool _disposed;

    public static bool IsChinese => CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    public ObservableCollection<PatchNoteVersionItem> FilteredVersions { get; } = [];

    [ObservableProperty] public partial string SearchText { get; set; } = "";
    [ObservableProperty] public partial int ChannelIndex { get; set; }
    [ObservableProperty] public partial bool OfficialNotesOnly { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoSelection), nameof(IsEmptySearch))]
    public partial bool IsLoadingCatalog { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowWebView), nameof(ShowNoOfficialNotes), nameof(ShowContentError))]
    public partial bool IsLoadingContent { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(HasDisplayedVersion),
        nameof(DisplayedTitle),
        nameof(DisplayedVersionId),
        nameof(DisplayedChannelBadge),
        nameof(DisplayedDate),
        nameof(HasArticleLink),
        nameof(HasWikiLink),
        nameof(HasCurrentSourceLink),
        nameof(OpenCurrentSourceTooltip),
        nameof(ShowOpenWikiFallback),
        nameof(ShowOpenArticleFallback),
        nameof(NoOfficialNotesMessage),
        nameof(ShowWebView),
        nameof(ShowNoOfficialNotes),
        nameof(ShowContentError),
        nameof(ShowNoSelection))]
    public partial PatchNoteVersionItem? DisplayedVersion { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowWebView), nameof(ShowNoOfficialNotes), nameof(ShowContentError))]
    public partial string? ContentHtml { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowWebView), nameof(ShowNoOfficialNotes), nameof(ShowContentError))]
    public partial string? ContentError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsCustomSourceSelected),
        nameof(ShowTryWikiAction),
        nameof(ShowOpenWikiFallback),
        nameof(ShowOpenArticleFallback),
        nameof(ActiveSourceLabel),
        nameof(ActiveSourceGlyph),
        nameof(ActiveSourceTooltip),
        nameof(OpenCurrentSourceTooltip),
        nameof(NoOfficialNotesMessage))]
    public partial PatchNotesSource SelectedSource { get; set; } =
        Enum.IsDefined(settings.Current.PatchNotesSource) ? settings.Current.PatchNotesSource : PatchNotesSource.Auto;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(ActiveSourceLabel),
        nameof(ActiveSourceGlyph),
        nameof(ActiveSourceTooltip),
        nameof(OpenCurrentSourceTooltip),
        nameof(HasFeedbackLink),
        nameof(HasCurrentSourceLink))]
    public partial PatchNotesSource? ResolvedSource { get; set; }

    [ObservableProperty] public partial string CountSummary { get; set; } = "";

    public bool HasDisplayedVersion => DisplayedVersion is not null;
    public string DisplayedTitle => DisplayedVersion?.Title ?? "";
    public string DisplayedVersionId => DisplayedVersion?.VersionId ?? "";
    public string DisplayedChannelBadge => DisplayedVersion?.ChannelBadge ?? "";
    public string DisplayedDate => DisplayedVersion?.FullDateText ?? "";
    public bool HasArticleLink => DisplayedVersion is { } v && MojangNewsClient.ArticleUri(v.VersionId) is not null;
    public bool HasFeedbackLink => _feedbackUri is not null;
    public bool HasWikiLink => DisplayedVersion is { } v && MojangNewsClient.WikiUri(v.VersionId, IsChinese) is not null;
    public bool HasCurrentSourceLink => HasArticleLink || HasFeedbackLink || HasWikiLink;

    public string OpenCurrentSourceTooltip => (ResolvedSource ?? SelectedSource) switch
    {
        PatchNotesSource.MojangFeedback when HasFeedbackLink => Loc.Get("PatchNotes_OpenFeedback/Text"),
        PatchNotesSource.MinecraftWiki => Loc.Get("PatchNotes_OpenWikiAction/Text"),
        PatchNotesSource.MojangLauncher when HasArticleLink => Loc.Get("PatchNotes_OpenArticleAction/Text"),
        _ => Loc.Get("Home_NewsOpen/Text"),
    };

    public bool IsCustomSourceSelected => SelectedSource != PatchNotesSource.Auto;
    public bool ShowTryWikiAction => IsCustomSourceSelected && SelectedSource != PatchNotesSource.MinecraftWiki;
    public bool ShowOpenWikiFallback => !IsCustomSourceSelected && HasWikiLink;
    public bool ShowOpenArticleFallback => !IsCustomSourceSelected && HasArticleLink;

    public string ActiveSourceLabel => SourceDisplayName(ResolvedSource ?? SelectedSource);

    public string ActiveSourceGlyph => (ResolvedSource ?? SelectedSource) switch
    {
        PatchNotesSource.MojangLauncher => "\uE8A5",
        PatchNotesSource.MojangFeedback => "\uE774",
        PatchNotesSource.MinecraftWiki => "\uE82D",
        _ => "\uE945",
    };

    public string ActiveSourceTooltip => SelectedSource == PatchNotesSource.Auto && ResolvedSource is { } resolved
        ? Loc.Format("PatchNotes_SourceTooltipAuto", SourceDisplayName(resolved))
        : Loc.Format("PatchNotes_SourceTooltip", SourceDisplayName(SelectedSource));

    public string NoOfficialNotesMessage => DisplayedVersion is not { } v
        ? ""
        : SelectedSource == PatchNotesSource.Auto
            ? Loc.Format("PatchNotes_NoOfficialBody", v.VersionId)
            : Loc.Format("PatchNotes_SourceUnavailableBody", v.VersionId, SourceDisplayName(SelectedSource));

    public static string SourceDisplayName(PatchNotesSource source) => source switch
    {
        PatchNotesSource.MojangLauncher => Loc.Get("PatchNotes_SourceLauncher/Text"),
        PatchNotesSource.MojangFeedback => Loc.Get("PatchNotes_SourceFeedback/Text"),
        PatchNotesSource.MinecraftWiki => Loc.Get("PatchNotes_SourceWikiItem/Text"),
        _ => Loc.Get("PatchNotes_SourceAuto/Text"),
    };

    public bool ShowWebView => DisplayedVersion is not null && ContentError is null && !IsLoadingContent && ContentHtml is not null;
    public bool ShowNoOfficialNotes => DisplayedVersion is not null && ContentError is null && !IsLoadingContent && ContentHtml is null;
    public bool ShowContentError => DisplayedVersion is not null && ContentError is not null && !IsLoadingContent;
    public bool ShowNoSelection => DisplayedVersion is null && !IsLoadingCatalog;
    public bool IsEmptySearch => !IsLoadingCatalog && FilteredVersions.Count == 0;

    /// <summary>Raised when the HTML content for <see cref="DisplayedVersion"/> is ready to render in WebView2.</summary>
    public event EventHandler<string>? ContentReady;

    /// <summary>Raised when the list should synchronize selection and scroll to a version (e.g. initial open or Enter in search).</summary>
    public event EventHandler<PatchNoteVersionItem>? SelectionRequested;

    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnChannelIndexChanged(int value) => ApplyFilter();
    partial void OnOfficialNotesOnlyChanged(bool value) => ApplyFilter();

    public async Task InitializeAsync(object? parameter)
    {
        if (_disposed)
            return;

        string? targetVersion = parameter switch
        {
            PatchNoteEntry entry => !string.IsNullOrWhiteSpace(entry.Version) ? entry.Version : entry.Id,
            string version when !string.IsNullOrWhiteSpace(version) => version.Trim(),
            _ => null,
        };

        // Opened from a Home patch-note card: render its notes immediately while the full catalog loads.
        Task? initialContentTask = null;
        if (parameter is PatchNoteEntry directEntry)
        {
            var initial = new PatchNoteVersionItem(new VersionPatchNote
            {
                VersionId = !string.IsNullOrWhiteSpace(directEntry.Version) ? directEntry.Version : directEntry.Id,
                Title = !string.IsNullOrWhiteSpace(directEntry.Title) ? directEntry.Title : $"Minecraft {directEntry.Version ?? directEntry.Id}",
                Type = string.Equals(directEntry.Type, VersionTypes.Snapshot, StringComparison.OrdinalIgnoreCase) ? VersionTypes.Snapshot : VersionTypes.Release,
                Date = directEntry.Date,
                ShortText = directEntry.ShortText,
                Entry = directEntry,
            });
            DisplayedVersion = initial;
            initialContentTask = LoadContentAsync(initial, refresh: false);
        }

        await LoadCatalogAsync(refresh: false, targetVersion, alreadyLoadingTarget: initialContentTask is not null);
        if (initialContentTask is not null)
            await initialContentTask;
    }

    [RelayCommand]
    private Task RefreshAsync()
    {
        if (_disposed)
            return Task.CompletedTask;
        return LoadCatalogAsync(refresh: true, DisplayedVersion?.VersionId, alreadyLoadingTarget: false);
    }

    [RelayCommand]
    private Task RetryContentAsync() =>
        !_disposed && DisplayedVersion is { } item ? LoadContentAsync(item, refresh: true) : Task.CompletedTask;

    [RelayCommand]
    private void ClearFilters()
    {
        SearchText = "";
        ChannelIndex = 0;
        OfficialNotesOnly = false;
    }

    public Task SetSourceAsync(PatchNotesSource source)
    {
        if (_disposed || !Enum.IsDefined(source) || SelectedSource == source)
            return Task.CompletedTask;
        SelectedSource = source;
        settings.Current.PatchNotesSource = source;
        settings.Save();
        return DisplayedVersion is { } item ? LoadContentAsync(item, refresh: false) : Task.CompletedTask;
    }

    [RelayCommand]
    private Task SwitchToAutoAsync() => SetSourceAsync(PatchNotesSource.Auto);

    [RelayCommand]
    private Task SwitchToWikiAsync() => SetSourceAsync(PatchNotesSource.MinecraftWiki);

    public async Task SelectAsync(PatchNoteVersionItem? item)
    {
        if (item is null || _disposed)
            return;
        if (IsLoadingCatalog)
            _userSelectedDuringCatalogLoad = item.VersionId;
        if (DisplayedVersion is { } current && string.Equals(current.VersionId, item.VersionId, StringComparison.OrdinalIgnoreCase)
            && ContentHtml is not null && ContentError is null && !IsLoadingContent)
        {
            DisplayedVersion = item;
            return;
        }
        DisplayedVersion = item;
        await LoadContentAsync(item, refresh: false);
    }

    /// <summary>Enter in the search box: jump to the top matching version (exact match first).</summary>
    public async Task SubmitSearchAsync()
    {
        if (_disposed || FilteredVersions.Count == 0)
            return;
        var target = FilteredVersions[0];
        SelectionRequested?.Invoke(this, target);
        await SelectAsync(target);
    }

    public void LookUpArticles() => _ = patchNotes.LookUpArticles();

    public Task<Uri?> GetDisplayedArticleUriAsync() =>
        DisplayedVersion is { } v
            ? patchNotes.GetArticleUriAsync(v.VersionId, v.Model.Entry)
            : Task.FromResult<Uri?>(null);

    public Uri? GetDisplayedWikiUri() =>
        _resolvedWikiUri ?? (DisplayedVersion is { } v ? MojangNewsClient.WikiUri(v.VersionId, IsChinese) : null);

    public Uri? GetDisplayedFeedbackUri() => _feedbackUri;

    /// <summary>The web URL of the source currently displayed (for the Open in browser button and Copy link).</summary>
    public async Task<Uri?> GetCurrentSourceUriAsync() => (ResolvedSource ?? SelectedSource) switch
    {
        PatchNotesSource.MojangFeedback when _feedbackUri is { } fb => fb,
        PatchNotesSource.MinecraftWiki => GetDisplayedWikiUri(),
        PatchNotesSource.MojangLauncher => await GetDisplayedArticleUriAsync() ?? GetDisplayedWikiUri(),
        _ => _feedbackUri ?? await GetDisplayedArticleUriAsync() ?? GetDisplayedWikiUri(),
    };

    public void Detach()
    {
        _disposed = true;
        _catalogCts?.Cancel();
        _catalogCts?.Dispose();
        _catalogCts = null;
        _contentCts?.Cancel();
        _contentCts?.Dispose();
        _contentCts = null;
    }

    private async Task LoadCatalogAsync(bool refresh, string? targetVersion, bool alreadyLoadingTarget)
    {
        if (_disposed)
            return;

        _catalogCts?.Cancel();
        _catalogCts?.Dispose();
        var cts = new CancellationTokenSource();
        _catalogCts = cts;
        var ct = cts.Token;

        _userSelectedDuringCatalogLoad = null;
        IsLoadingCatalog = true;
        try
        {
            var loaded = await patchNotes.GetCatalogAsync(refresh, ct);
            if (ct.IsCancellationRequested || _disposed)
                return;
            _all = loaded;
            _itemCache = new Dictionary<VersionPatchNote, PatchNoteVersionItem>(loaded.Count, ReferenceEqualityComparer.Instance);
            foreach (var v in loaded)
                _itemCache[v] = new PatchNoteVersionItem(v);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Loading the patch-notes catalog failed");
        }
        finally
        {
            if (ReferenceEquals(_catalogCts, cts) && !_disposed)
                IsLoadingCatalog = false;
        }

        if (ct.IsCancellationRequested || _disposed)
            return;

        ApplyFilter();

        // If the user clicked a different version while refresh was in flight, keep their choice instead of snapping back.
        var effectiveTarget = _userSelectedDuringCatalogLoad ?? targetVersion;
        _userSelectedDuringCatalogLoad = null;

        PatchNoteVersionItem? target = null;
        if (!string.IsNullOrWhiteSpace(effectiveTarget))
        {
            target = FilteredVersions.FirstOrDefault(v => string.Equals(v.VersionId, effectiveTarget, StringComparison.OrdinalIgnoreCase))
                ?? FilteredVersions.FirstOrDefault(v => v.Model.Entry is not null && string.Equals(v.Model.Entry.Id, effectiveTarget, StringComparison.OrdinalIgnoreCase));

            if (target is null && PatchNoteCatalog.Find(_all, effectiveTarget) is { } inFullCatalog)
            {
                // Target was hidden by active filters: show it in the reader anyway.
                target = GetOrCreateItem(inFullCatalog);
            }
            else if (target is null && !MojangNewsClient.LooksLikeVersionId(effectiveTarget))
            {
                // Keyword query (e.g. "patch notes tricky trials" before catalog was warmed): search instead of fabricating a version.
                SearchText = effectiveTarget;
                if (FilteredVersions.Count > 0)
                    target = FilteredVersions[0];
            }
            else if (target is null)
            {
                target = new PatchNoteVersionItem(PatchNoteCatalog.ForUnknownVersion(effectiveTarget));
            }
        }
        else if (FilteredVersions.Count > 0)
        {
            target = FilteredVersions[0];
        }

        if (target is null)
            return;

        if (FilteredVersions.Contains(target))
            SelectionRequested?.Invoke(this, target);

        if (alreadyLoadingTarget && DisplayedVersion is { } current
            && string.Equals(current.VersionId, target.VersionId, StringComparison.OrdinalIgnoreCase))
        {
            DisplayedVersion = target;
            return;
        }

        DisplayedVersion = target;
        await LoadContentAsync(target, refresh);
    }

    private PatchNoteVersionItem GetOrCreateItem(VersionPatchNote model)
    {
        if (!_itemCache.TryGetValue(model, out var item))
        {
            item = new PatchNoteVersionItem(model);
            _itemCache[model] = item;
        }
        return item;
    }

    private void ApplyFilter()
    {
        var channel = (PatchNoteChannel)Math.Clamp(ChannelIndex, 0, 3);
        var filtered = PatchNoteCatalog.Filter(_all, channel, OfficialNotesOnly, SearchText);

        FilteredVersions.Clear();
        foreach (var item in filtered)
            FilteredVersions.Add(GetOrCreateItem(item));

        CountSummary = FilteredVersions.Count == 1
            ? Loc.Get("PatchNotes_VersionCountOne")
            : Loc.Format("PatchNotes_VersionCount", FilteredVersions.Count);
        OnPropertyChanged(nameof(IsEmptySearch));

        if (DisplayedVersion is { } current
            && FilteredVersions.FirstOrDefault(v => string.Equals(v.VersionId, current.VersionId, StringComparison.OrdinalIgnoreCase)) is { } match)
        {
            SelectionRequested?.Invoke(this, match);
        }
    }

    private async Task LoadContentAsync(PatchNoteVersionItem item, bool refresh)
    {
        if (_disposed)
            return;

        _contentCts?.Cancel();
        _contentCts?.Dispose();
        var cts = new CancellationTokenSource();
        _contentCts = cts;
        var ct = cts.Token;

        var sameVersion = string.Equals(_loadedVersionId, item.VersionId, StringComparison.OrdinalIgnoreCase);
        _loadedVersionId = item.VersionId;
        if (!sameVersion || refresh)
            SetFeedbackUri(null, clearWiki: true);

        ContentError = null;
        ContentHtml = null;
        ResolvedSource = null;
        IsLoadingContent = true;
        try
        {
            string? html = null;
            PatchNotesSource? usedSource = null;
            Exception? lastNetworkError = null;

            var skipFeedbackInAuto = item.Model.IsHistorical || item.Model.Date is { Year: < 2018 };
            var order = PatchNoteCatalog.ResolveSourceOrder(SelectedSource, item.HasOfficialNotes, skipFeedbackInAuto);

            foreach (var source in order)
            {
                try
                {
                    switch (source)
                    {
                        case PatchNotesSource.MojangLauncher when item.Model.Entry is { } entry:
                            html = await LoadFromLauncherAsync(entry, item.Model.ShortText, refresh, ct);
                            break;
                        case PatchNotesSource.MojangFeedback:
                        {
                            var fb = await patchNotes.GetFeedbackPatchNoteAsync(item.VersionId, IsChinese, refresh, throwOnNetworkError: true, ct);
                            if (ct.IsCancellationRequested || _disposed)
                                return;
                            if (FeedbackPatchNotes.TryParseTrustedFeedbackUri(fb?.SourceUrl) is { } fbUri)
                                SetFeedbackUri(fbUri, clearWiki: false);
                            html = fb?.Body;
                            break;
                        }
                        case PatchNotesSource.MinecraftWiki:
                        {
                            var wiki = await patchNotes.GetWikiPatchNoteAsync(item.VersionId, IsChinese, refresh, throwOnNetworkError: true, ct);
                            if (ct.IsCancellationRequested || _disposed)
                                return;
                            if (WikiPatchNotes.TryParseTrustedWikiUri(wiki?.SourceUrl) is { } wikiUri)
                                _resolvedWikiUri = wikiUri;
                            html = wiki?.Body;
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    if (ct.IsCancellationRequested || _disposed)
                        return;
                    logger.LogWarning(ex, "Loading patch notes for {Version} from {Source} failed", item.VersionId, source);
                    lastNetworkError = ex;
                    html = null;
                }

                if (ct.IsCancellationRequested || _disposed)
                    return;
                if (!string.IsNullOrWhiteSpace(html))
                {
                    usedSource = source;
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(html))
            {
                if (lastNetworkError is not null)
                    ContentError = Loc.Get("PatchNotes_LoadFailed");
                return;
            }

            ResolvedSource = usedSource;
            ContentHtml = html;
            IsLoadingContent = false;
            ContentReady?.Invoke(this, html);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Switched to another version or left the page.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (ct.IsCancellationRequested || _disposed)
                return;
            logger.LogWarning(ex, "Loading patch notes for {Version} failed", item.VersionId);
            ContentError = Loc.Get("PatchNotes_LoadFailed");
        }
        finally
        {
            if (ReferenceEquals(_contentCts, cts) && !_disposed)
                IsLoadingContent = false;
        }
    }

    private void SetFeedbackUri(Uri? uri, bool clearWiki)
    {
        _feedbackUri = uri;
        if (clearWiki)
            _resolvedWikiUri = null;
        OnPropertyChanged(nameof(HasFeedbackLink));
        OnPropertyChanged(nameof(HasCurrentSourceLink));
        OnPropertyChanged(nameof(OpenCurrentSourceTooltip));
    }

    private async Task<string?> LoadFromLauncherAsync(PatchNoteEntry entry, string? fallbackShortText, bool refresh, CancellationToken ct)
    {
        var content = await patchNotes.GetPatchNoteAsync(entry, refresh, throwOnNetworkError: true, ct);
        return !string.IsNullOrWhiteSpace(content?.Body) ? content.Body : fallbackShortText;
    }
}

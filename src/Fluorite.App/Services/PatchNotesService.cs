using System.Collections.Concurrent;
using Fluorite.Core.News;
using Fluorite.Core.Versions;
using Microsoft.Extensions.Logging;

namespace Fluorite.App.Services;

/// <summary>
/// Caches the combined Minecraft version + Mojang patch-notes catalog, downloaded patch note bodies, and
/// minecraft.net article search results across pages for the lifetime of the session.
/// </summary>
public sealed class PatchNotesService(
    VersionRepository versions,
    MojangNewsClient news,
    ILogger<PatchNotesService> logger) : IDisposable
{
    private static readonly TimeSpan CatalogTimeout = TimeSpan.FromSeconds(20);

    private readonly SemaphoreSlim _catalogLock = new(1, 1);
    private readonly ConcurrentDictionary<string, PatchNoteContent> _contentCache = new(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<VersionPatchNote>? _catalog;
    private IReadOnlyList<PatchNoteEntry>? _seededNotes;
    private Task<IReadOnlyList<ArticleListing>>? _articles;

    public void Dispose() => _catalogLock.Dispose();

    /// <summary>Catalog already loaded in this session, if any (for synchronous lookups such as the command palette).</summary>
    public IReadOnlyList<VersionPatchNote>? CachedCatalog => Volatile.Read(ref _catalog);

    /// <summary>Shares the patch-notes feed Home already fetched so opening Patch Notes doesn't re-fetch it.</summary>
    public void SeedPatchNotes(IReadOnlyList<PatchNoteEntry> notes)
    {
        if (notes.Count == 0)
            return;
        var previous = Volatile.Read(ref _seededNotes);
        IReadOnlyList<PatchNoteEntry> copy = [.. notes];
        Volatile.Write(ref _seededNotes, copy);

        var currentCatalog = Volatile.Read(ref _catalog);
        if (currentCatalog is not null
            && (!currentCatalog.Any(v => v.HasOfficialNotes)
                || previous is null
                || previous.Count != copy.Count
                || !string.Equals(previous[0].Id, copy[0].Id, StringComparison.Ordinal)))
        {
            Volatile.Write(ref _catalog, null);
        }
    }

    public async Task<IReadOnlyList<VersionPatchNote>> GetCatalogAsync(bool refresh = false, CancellationToken ct = default)
    {
        if (!refresh && Volatile.Read(ref _catalog) is { Count: > 0 } cached)
            return cached;

        await _catalogLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = Volatile.Read(ref _catalog);
            if (!refresh && current is { Count: > 0 })
                return current;

            if (refresh)
            {
                _contentCache.Clear();
                Volatile.Write(ref _articles, null);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(CatalogTimeout);
            var fetchCt = timeout.Token;

            var manifestTask = TryGetManifestVersionsAsync(refresh, fetchCt);
            var notesTask = TryGetPatchNotesAsync(refresh, fetchCt);
            await Task.WhenAll(manifestTask, notesTask).ConfigureAwait(false);

            var manifestVersions = await manifestTask.ConfigureAwait(false);
            var notes = await notesTask.ConfigureAwait(false);
            var built = PatchNoteCatalog.Build(manifestVersions, notes);

            // Never replace a populated catalog with an empty one, or drop official notes when a refresh failed.
            var hadOfficial = current is not null && current.Any(v => v.HasOfficialNotes);
            var builtHasOfficial = built.Any(v => v.HasOfficialNotes);
            if (current is null || (built.Count > 0 && (!hadOfficial || builtHasOfficial)))
            {
                Volatile.Write(ref _catalog, built);
                return built;
            }
            return current;
        }
        finally
        {
            _catalogLock.Release();
        }
    }

    public async Task<PatchNoteContent?> GetPatchNoteAsync(PatchNoteEntry entry, bool refresh = false, bool throwOnNetworkError = false, CancellationToken ct = default)
    {
        var key = !string.IsNullOrEmpty(entry.Id) ? entry.Id : entry.ContentPath ?? "";
        if (!refresh && key.Length > 0 && _contentCache.TryGetValue(key, out var cached))
            return cached;

        var content = await news.GetPatchNoteAsync(entry, throwOnNetworkError, ct).ConfigureAwait(false);
        if (content is not null && key.Length > 0)
            _contentCache[key] = content;
        return content;
    }

    public async Task<PatchNoteContent?> GetFeedbackPatchNoteAsync(string version, bool chinese, bool refresh = false, bool throwOnNetworkError = false, CancellationToken ct = default)
    {
        var key = $"feedback:{(chinese ? "zh" : "en")}:{version.Trim()}";
        if (!refresh && _contentCache.TryGetValue(key, out var cached))
            return cached;

        var content = await news.GetFeedbackPatchNoteAsync(version, chinese, refresh, throwOnNetworkError, ct).ConfigureAwait(false);
        if (content is not null)
            _contentCache[key] = content;
        return content;
    }

    public async Task<PatchNoteContent?> GetWikiPatchNoteAsync(string version, bool chinese, bool refresh = false, bool throwOnNetworkError = false, CancellationToken ct = default)
    {
        var key = $"wiki:{(chinese ? "zh" : "en")}:{version.Trim()}";
        if (!refresh && _contentCache.TryGetValue(key, out var cached))
            return cached;

        var content = await news.GetWikiPatchNoteAsync(version, chinese, refresh, throwOnNetworkError, ct).ConfigureAwait(false);
        if (content is not null)
            _contentCache[key] = content;
        return content;
    }

    public Task<IReadOnlyList<ArticleListing>> LookUpArticles()
    {
        var task = Volatile.Read(ref _articles);
        if (task is null || (task.IsCompletedSuccessfully && task.Result.Count == 0))
        {
            task = FetchArticlesAsync();
            Volatile.Write(ref _articles, task);
        }
        return task;
    }

    public async Task<Uri?> GetArticleUriAsync(string version, PatchNoteEntry? entry)
    {
        if (entry is null)
            return MojangNewsClient.ArticleUri(version);

        var articlesTask = LookUpArticles();
        try
        {
            return MojangNewsClient.ArticleUri(entry, await articlesTask.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false));
        }
        catch (TimeoutException)
        {
            return MojangNewsClient.ArticleUri(entry);
        }
    }

    private async Task<IReadOnlyList<VersionManifestEntry>> TryGetManifestVersionsAsync(bool refresh, CancellationToken ct)
    {
        try
        {
            var manifest = await versions.GetManifestAsync(refresh, ct).ConfigureAwait(false);
            return manifest.Versions;
        }
        catch (Exception ex) when (VersionRepository.IsManifestUnavailable(ex) && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Loading the version manifest for Patch Notes failed");
            return [];
        }
        catch (OperationCanceledException)
        {
            return [];
        }
    }

    private async Task<IReadOnlyList<PatchNoteEntry>> TryGetPatchNotesAsync(bool refresh, CancellationToken ct)
    {
        if (!refresh && Volatile.Read(ref _seededNotes) is { Count: > 0 } seeded)
            return seeded;

        try
        {
            var notes = await news.GetPatchNotesAsync(ct).ConfigureAwait(false);
            if (notes.Count > 0)
            {
                Volatile.Write(ref _seededNotes, [.. notes]);
                return notes;
            }
            return Volatile.Read(ref _seededNotes) ?? [];
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Loading the patch-notes feed failed");
            return Volatile.Read(ref _seededNotes) ?? [];
        }
    }

    private async Task<IReadOnlyList<ArticleListing>> FetchArticlesAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            return await news.GetJavaArticlesAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Looking up minecraft.net's articles failed");
            return [];
        }
    }
}

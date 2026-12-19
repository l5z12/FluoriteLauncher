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
    public void Dispose() => _catalogLock.Dispose();
    private readonly SemaphoreSlim _catalogLock = new(1, 1);
    private readonly ConcurrentDictionary<string, PatchNoteContent> _contentCache = new(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<VersionPatchNote>? _catalog;
    private IReadOnlyList<PatchNoteEntry>? _seededNotes;
    private Task<IReadOnlyList<ArticleListing>>? _articles;

    /// <summary>Catalog already loaded in this session, if any (for synchronous lookups such as the command palette).</summary>
    public IReadOnlyList<VersionPatchNote>? CachedCatalog => Volatile.Read(ref _catalog);

    /// <summary>Shares the patch-notes feed Home already fetched so opening Patch Notes doesn't re-fetch it.</summary>
    public void SeedPatchNotes(IReadOnlyList<PatchNoteEntry> notes)
    {
        if (notes.Count == 0)
            return;
        Volatile.Write(ref _seededNotes, [.. notes]);
        // Rebuild on next catalog read if a catalog was already built without these notes.
        if (_catalog is not null && !_catalog.Any(v => v.HasOfficialNotes))
            Volatile.Write(ref _catalog, null);
    }

    public async Task<IReadOnlyList<VersionPatchNote>> GetCatalogAsync(bool refresh = false, CancellationToken ct = default)
    {
        if (!refresh && Volatile.Read(ref _catalog) is { Count: > 0 } cached)
            return cached;

        await _catalogLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!refresh && _catalog is { Count: > 0 } current)
                return current;

            if (refresh)
            {
                _contentCache.Clear();
                _seededNotes = null;
                _articles = null;
            }

            var manifestTask = TryGetManifestVersionsAsync(refresh, ct);
            var notesTask = TryGetPatchNotesAsync(refresh, ct);
            await Task.WhenAll(manifestTask, notesTask).ConfigureAwait(false);

            var built = PatchNoteCatalog.Build(await manifestTask.ConfigureAwait(false), await notesTask.ConfigureAwait(false));
            if (built.Count > 0 || _catalog is null)
                _catalog = built;
            return _catalog;
        }
        finally
        {
            _catalogLock.Release();
        }
    }

    public async Task<PatchNoteContent?> GetPatchNoteAsync(PatchNoteEntry entry, bool refresh = false, CancellationToken ct = default)
    {
        var key = !string.IsNullOrEmpty(entry.Id) ? entry.Id : entry.ContentPath ?? "";
        if (!refresh && key.Length > 0 && _contentCache.TryGetValue(key, out var cached))
            return cached;

        var content = await news.GetPatchNoteAsync(entry, ct).ConfigureAwait(false);
        if (content is not null && key.Length > 0)
            _contentCache[key] = content;
        return content;
    }

    public async Task<PatchNoteContent?> GetFeedbackPatchNoteAsync(string version, bool refresh = false, CancellationToken ct = default)
    {
        var key = $"feedback:{version.Trim()}";
        if (!refresh && _contentCache.TryGetValue(key, out var cached))
            return cached;

        var content = await news.GetFeedbackPatchNoteAsync(version, refresh, ct).ConfigureAwait(false);
        if (content is not null)
            _contentCache[key] = content;
        return content;
    }

    public async Task<PatchNoteContent?> GetWikiPatchNoteAsync(string version, bool chinese, bool refresh = false, CancellationToken ct = default)
    {
        var key = $"wiki:{(chinese ? "zh" : "en")}:{version.Trim()}";
        if (!refresh && _contentCache.TryGetValue(key, out var cached))
            return cached;

        var content = await news.GetWikiPatchNoteAsync(version, chinese, refresh, ct).ConfigureAwait(false);
        if (content is not null)
            _contentCache[key] = content;
        return content;
    }

    public void LookUpArticles()
    {
        if (_articles is null || (_articles.IsCompletedSuccessfully && _articles.Result.Count == 0))
            _articles = FetchArticlesAsync();
    }

    public async Task<Uri?> GetArticleUriAsync(string version, PatchNoteEntry? entry)
    {
        if (entry is null)
            return MojangNewsClient.ArticleUri(version);

        LookUpArticles();
        try
        {
            return MojangNewsClient.ArticleUri(entry, await _articles!.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false));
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
    }

    private async Task<IReadOnlyList<PatchNoteEntry>> TryGetPatchNotesAsync(bool refresh, CancellationToken ct)
    {
        if (!refresh && Volatile.Read(ref _seededNotes) is { Count: > 0 } seeded)
            return seeded;

        try
        {
            var notes = await news.GetPatchNotesAsync(ct).ConfigureAwait(false);
            if (notes.Count > 0)
                Volatile.Write(ref _seededNotes, [.. notes]);
            return notes;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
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

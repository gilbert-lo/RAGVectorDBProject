using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using WebAPI.Errors;
using WebAPI.Options;

namespace WebAPI.Ingestion;

/// <summary>
/// Working data for one Load → Chunk → Embed run. Lives only in memory; if it expires or the app
/// restarts, the user reloads their documents. Vectors themselves live in Qdrant, not here.
/// </summary>
public sealed class IngestionSession
{
    public required string Id { get; init; }
    public required IReadOnlyList<DocumentPage> Documents { get; init; }
    public required IReadOnlyList<LoadedFile> Files { get; init; }
    public IReadOnlyList<TextChunk>? Chunks { get; set; }
}

public interface ISessionStore
{
    IngestionSession Create(IReadOnlyList<DocumentPage> documents, IReadOnlyList<LoadedFile> files);

    /// <summary>Throws <see cref="SessionNotFoundException"/> if the session expired or never existed.</summary>
    IngestionSession Get(string id);

    /// <summary>Re-store after changing <see cref="IngestionSession.Chunks"/> (updates its size for eviction).</summary>
    void Update(IngestionSession session);
}

/// <summary>
/// <see cref="ISessionStore"/> backed by a dedicated size-limited MemoryCache.
/// Size is measured in characters; sliding expiry frees abandoned sessions.
/// Swap for a SQLite/Redis implementation if sessions must survive restarts or span servers.
/// </summary>
public sealed class MemorySessionStore : ISessionStore, IDisposable
{
    private readonly MemoryCache _cache;
    private readonly IngestionOptions _opts;

    public MemorySessionStore(IOptions<IngestionOptions> options)
    {
        _opts = options.Value;
        _cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = _opts.MaxCachedCharacters });
    }

    public IngestionSession Create(IReadOnlyList<DocumentPage> documents, IReadOnlyList<LoadedFile> files)
    {
        var session = new IngestionSession { Id = Guid.NewGuid().ToString("N"), Documents = documents, Files = files };
        Store(session);
        return session;
    }

    public IngestionSession Get(string id) =>
        _cache.TryGetValue(id, out IngestionSession? session) && session is not null
            ? session
            : throw new SessionNotFoundException();

    public void Update(IngestionSession session) => Store(session);

    private void Store(IngestionSession session)
    {
        var size = Math.Max(1, session.Documents.Sum(d => (long)d.PageContent.Length)
                               + (session.Chunks?.Sum(c => (long)c.PageContent.Length) ?? 0));

        // MemoryCache silently drops an entry bigger than the whole cache, so refuse it explicitly
        if (size > _opts.MaxCachedCharacters)
            throw new InvalidRequestException("These documents are too large to process in one upload. Try fewer files.");

        _cache.Set(session.Id, session, new MemoryCacheEntryOptions
        {
            Size = size,
            SlidingExpiration = TimeSpan.FromMinutes(_opts.SessionSlidingMinutes)
        });
    }

    public void Dispose() => _cache.Dispose();
}

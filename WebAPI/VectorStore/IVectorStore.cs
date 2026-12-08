namespace WebAPI.VectorStore;

/// <summary>
/// The vector database operations the app needs. Methods that take a <c>collectionId</c> expect
/// <see cref="VectorCollection.Id"/> from <see cref="GetCollectionAsync"/> or <see cref="GetOrCreateCollectionAsync"/>.
/// </summary>
public interface IVectorStore
{
    /// <summary>Returns the configured collection, or null when it does not exist.</summary>
    Task<VectorCollection?> GetCollectionAsync(CancellationToken ct);

    Task<int> CountAsync(string collectionId, CancellationToken ct);

    /// <summary>Nearest-neighbour search by embedding.</summary>
    Task<IReadOnlyList<ChunkRecord>> QueryAsync(string collectionId, float[] embedding, int nResults, CancellationToken ct);

    /// <summary>
    /// Full-text search: chunks matching a <c>where_document</c> filter (see <c>WebAPI.Chroma.WhereDocument</c>).
    /// Chroma Cloud limits how many predicates one filter may contain (8 on the default quota).
    /// </summary>
    Task<IReadOnlyList<ChunkRecord>> GetByDocumentFilterAsync(string collectionId, object whereDocument, int limit, CancellationToken ct);

    /// <summary>Distinct <c>metadata.source</c> values across the collection.</summary>
    Task<IReadOnlyList<string>> ListSourcesAsync(string collectionId, CancellationToken ct);

    Task<VectorCollection> GetOrCreateCollectionAsync(CancellationToken ct);

    /// <summary>Deletes the configured collection. Returns false if it didn't exist.</summary>
    Task<bool> DeleteCollectionAsync(CancellationToken ct);

    Task AddAsync(string collectionId, IReadOnlyList<VectorRecord> records, CancellationToken ct);

    /// <summary>Deletes every record whose <c>metadata.source</c> equals <paramref name="source"/>.</summary>
    Task DeleteBySourceAsync(string collectionId, string source, CancellationToken ct);

    /// <summary>Up to <paramref name="limit"/> chunks of one source document (used to sample documents for the profile).</summary>
    Task<IReadOnlyList<ChunkRecord>> GetBySourceAsync(string collectionId, string source, int limit, CancellationToken ct);

    /// <summary>Sets the collection's metadata (flat scalar values).</summary>
    Task UpdateCollectionMetadataAsync(string collectionId, IReadOnlyDictionary<string, object> metadata, CancellationToken ct);
}

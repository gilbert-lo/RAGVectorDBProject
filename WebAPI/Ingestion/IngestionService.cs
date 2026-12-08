using Microsoft.Extensions.Options;
using WebAPI.VectorStore;
using WebAPI.Errors;
using WebAPI.Options;
using WebAPI.Services;

namespace WebAPI.Ingestion;

/// <summary>
/// Allows one write (ingest or delete) to the collection at a time, so two users can't
/// rebuild/append over each other. Requests that find it busy get a 409.
/// </summary>
public sealed class CollectionWriteLock
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Acquire or throw <see cref="CollectionBusyException"/>. Dispose the result to release.</summary>
    public IDisposable Acquire() =>
        _gate.Wait(0) ? new Releaser(_gate) : throw new CollectionBusyException();

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) gate.Release();
        }
    }
}

public interface IIngestionService
{
    Task<IngestResult> IngestAsync(
        IReadOnlyList<TextChunk> chunks, IngestMode mode, Func<IngestProgress, Task> onProgress, CancellationToken ct);
}

/// <summary>Embeds chunks in batches and writes them to the vector store, reporting progress after each batch.</summary>
public sealed class IngestionService(
    IVectorStore vectorStore,
    IEmbeddingService embeddings,
    IOptions<IngestionOptions> options,
    ILogger<IngestionService> logger) : IIngestionService
{
    public async Task<IngestResult> IngestAsync(
        IReadOnlyList<TextChunk> chunks, IngestMode mode, Func<IngestProgress, Task> onProgress, CancellationToken ct)
    {
        if (chunks.Count == 0) throw new InvalidRequestException("There are no chunks to embed. Chunk the documents first.");

        var incoming = chunks.Select(c => c.Source).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        IReadOnlyList<string> replaced;
        IReadOnlyList<string> added;
        VectorCollection collection;

        if (mode == IngestMode.Replace)
        {
            // "Rebuild Collection": the old data is removed only now, when embedding actually starts
            var existed = await vectorStore.DeleteCollectionAsync(ct);
            logger.LogInformation("Rebuild: deleted existing collection={Existed}", existed);
            collection = await vectorStore.GetOrCreateCollectionAsync(ct);
            replaced = [];
            added = incoming;
        }
        else
        {
            // "Add Documents": a re-uploaded file replaces its old vectors instead of duplicating them
            collection = await vectorStore.GetOrCreateCollectionAsync(ct);
            var existing = (await vectorStore.ListSourcesAsync(collection.Id, ct)).ToHashSet(StringComparer.Ordinal);
            replaced = incoming.Where(existing.Contains).ToList();
            added = incoming.Where(s => !existing.Contains(s)).ToList();

            foreach (var source in replaced)
            {
                await vectorStore.DeleteBySourceAsync(collection.Id, source, ct);
                logger.LogInformation("Append: removed old vectors for {Source}", source);
            }
        }

        var batchSize = Math.Max(1, options.Value.EmbeddingBatchSize);
        await onProgress(new IngestProgress(0, chunks.Count));

        for (var i = 0; i < chunks.Count; i += batchSize)
        {
            var batch = chunks.Skip(i).Take(batchSize).ToList();
            var vectors = await embeddings.EmbedManyAsync(batch.Select(c => c.PageContent).ToList(), ct);

            var records = batch.Select((c, j) => new VectorRecord(
                Guid.NewGuid().ToString(), vectors[j], c.PageContent, c.Metadata)).ToList();
            await vectorStore.AddAsync(collection.Id, records, ct);

            await onProgress(new IngestProgress(Math.Min(i + batchSize, chunks.Count), chunks.Count));
        }

        var count = await vectorStore.CountAsync(collection.Id, ct);
        logger.LogInformation("Ingest {Mode} done: {Chunks} chunks, collection now {Count} vectors", mode, chunks.Count, count);
        return new IngestResult(added, replaced, count);
    }
}

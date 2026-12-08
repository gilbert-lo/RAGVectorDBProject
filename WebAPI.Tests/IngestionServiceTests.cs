using Microsoft.Extensions.Logging.Abstractions;
using WebAPI.Errors;
using WebAPI.Ingestion;
using WebAPI.Options;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace WebAPI.Tests;

public class IngestionServiceTests
{
    private static TextChunk Chunk(string source, string text) =>
        new(text, new Dictionary<string, object> { ["source"] = source, ["locFrom"] = 1, ["locTo"] = 1 });

    private static (IngestionService service, FakeEmbeddings embeddings) Create(InMemoryVectorStore store, int batchSize = 2)
    {
        var embeddings = new FakeEmbeddings();
        var service = new IngestionService(store, embeddings,
            MsOptions.Create(new IngestionOptions { EmbeddingBatchSize = batchSize }),
            NullLogger<IngestionService>.Instance);
        return (service, embeddings);
    }

    [Fact]
    public async Task Replace_DeletesCollection_ThenEmbedsInBatches_ReportingProgress()
    {
        var store = new InMemoryVectorStore().WithExisting(("old.pdf", "old text"));
        var (service, embeddings) = Create(store, batchSize: 2);
        var progress = new List<IngestProgress>();
        var chunks = new[] { Chunk("a.pdf", "a1"), Chunk("a.pdf", "a2"), Chunk("b.txt", "b1") };

        var result = await service.IngestAsync(chunks, IngestMode.Replace, p => { progress.Add(p); return Task.CompletedTask; }, CancellationToken.None);

        Assert.Equal(["delete-collection", "create", "add:2", "add:1"], store.Log);
        Assert.Equal([2, 1], embeddings.BatchSizes);
        Assert.Equal([new(0, 3), new(2, 3), new(3, 3)], progress);
        Assert.Equal(["a.pdf", "b.txt"], result.Added);
        Assert.Empty(result.Replaced);
        Assert.Equal(3, result.Count);
        Assert.DoesNotContain(store.Records, r => r.Document == "old text");
    }

    [Fact]
    public async Task Replace_StoresTextMetadataAndVectors()
    {
        var store = new InMemoryVectorStore();
        var (service, _) = Create(store);

        await service.IngestAsync([Chunk("a.pdf", "hello")], IngestMode.Replace, _ => Task.CompletedTask, CancellationToken.None);

        var record = Assert.Single(store.Records);
        Assert.Equal("hello", record.Document);
        Assert.Equal("a.pdf", record.Metadata["source"]);
        Assert.Equal(5f, record.Embedding[0]);
        Assert.True(Guid.TryParse(record.Id, out _));
    }

    [Fact]
    public async Task Append_ReplacesReuploadedSources_AndKeepsOthers()
    {
        var store = new InMemoryVectorStore().WithExisting(("keep.pdf", "keep me"), ("update.docx", "old version"));
        var (service, _) = Create(store);
        var chunks = new[] { Chunk("update.docx", "new version"), Chunk("new.txt", "brand new") };

        var result = await service.IngestAsync(chunks, IngestMode.Append, _ => Task.CompletedTask, CancellationToken.None);

        Assert.Equal(["update.docx"], result.Replaced);
        Assert.Equal(["new.txt"], result.Added);
        Assert.Equal(["keep me", "new version", "brand new"], store.Records.Select(r => r.Document));
        Assert.DoesNotContain("delete-collection", store.Log);
    }

    [Fact]
    public async Task Append_CreatesCollectionWhenMissing()
    {
        var store = new InMemoryVectorStore();
        var (service, _) = Create(store);

        var result = await service.IngestAsync([Chunk("a.pdf", "x")], IngestMode.Append, _ => Task.CompletedTask, CancellationToken.None);

        Assert.Equal("create", store.Log[0]);
        Assert.Equal(1, result.Count);
    }

    [Fact]
    public async Task NoChunks_Throws()
    {
        var (service, _) = Create(new InMemoryVectorStore());

        await Assert.ThrowsAsync<InvalidRequestException>(
            () => service.IngestAsync([], IngestMode.Replace, _ => Task.CompletedTask, CancellationToken.None));
    }

    [Fact]
    public void WriteLock_SecondAcquireFails_UntilReleased()
    {
        var gate = new CollectionWriteLock();

        var first = gate.Acquire();
        Assert.Throws<CollectionBusyException>(() => gate.Acquire());
        first.Dispose();
        first.Dispose(); // double dispose must not over-release

        using var second = gate.Acquire();
        Assert.Throws<CollectionBusyException>(() => gate.Acquire());
    }
}

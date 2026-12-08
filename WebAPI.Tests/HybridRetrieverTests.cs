using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using WebAPI.VectorStore;
using WebAPI.Errors;
using WebAPI.Options;
using WebAPI.Services;

namespace WebAPI.Tests;

public class HybridRetrieverTests
{
    private static ChunkRecord Chunk(string id, string text, string source = "doc.pdf") =>
        new(id, text, new Dictionary<string, JsonElement> { ["source"] = JsonSerializer.SerializeToElement(source) });

    // ─── Term handling ───────────────────────────────────────────────────────

    [Fact]
    public void ExtractTerms_DropsShortWordsAndStopWords_AndLowercases()
    {
        Assert.Equal(["deductible", "home", "policy"], HybridRetriever.ExtractTerms("What is the Deductible for my HOME policy?"));
    }

    [Fact]
    public void ExtractTerms_DeduplicatesTerms()
    {
        Assert.Equal(["claim"], HybridRetriever.ExtractTerms("claim Claim CLAIM"));
    }

    [Fact]
    public void SelectKeywordTerms_LongestFirst_StableForTies()
    {
        Assert.Equal(["deductible", "home", "fire", "car"], HybridRetriever.SelectKeywordTerms(["home", "deductible", "fire", "car"]));
    }

    [Fact]
    public void SelectKeywordTerms_CapsTermCount()
    {
        var terms = Enumerable.Range(0, 40).Select(i => $"term{i:D2}").ToList();

        Assert.Equal(HybridRetriever.MaxKeywordTerms, HybridRetriever.SelectKeywordTerms(terms).Count);
    }

    [Fact]
    public void Merge_PutsSemanticFirst_AndSkipsDuplicateText()
    {
        var merged = HybridRetriever.Merge(
            [Chunk("1", "alpha"), Chunk("2", "beta")],
            [Chunk("9", "beta"), Chunk("3", "gamma")]);

        Assert.Equal(["alpha", "beta", "gamma"], merged.Select(c => c.PageContent));
    }

    // ─── Retrieval behaviour ─────────────────────────────────────────────────

    [Fact]
    public async Task Retrieve_SendsSelectedTerms_AndMergesResults()
    {
        var store = new FakeStore
        {
            Semantic = [Chunk("1", "semantic hit")],
            Keyword = [Chunk("2", "keyword hit"), Chunk("1b", "semantic hit")]
        };

        var result = await Create(store).RetrieveAsync("collision deductible amount", 4, CancellationToken.None);

        Assert.Equal(["semantic hit", "keyword hit"], result.Select(c => c.PageContent));
        Assert.Equal(4, store.LastQueryN);
        var (terms, limit) = Assert.Single(store.KeywordCalls);
        Assert.Equal(["deductible", "collision", "amount"], terms);
        Assert.Equal(4, limit);
    }

    [Fact]
    public async Task Retrieve_KeywordSearchFails_StillReturnsSemanticResults()
    {
        var store = new FakeStore
        {
            Semantic = [Chunk("1", "semantic hit")],
            KeywordFailure = new VectorStoreException("Qdrant get failed (400): bad filter", 400)
        };

        var result = await Create(store).RetrieveAsync("collision deductible amount coverage", 4, CancellationToken.None);

        Assert.Equal(["semantic hit"], result.Select(c => c.PageContent));
    }

    [Fact]
    public async Task Retrieve_OnlyStopWords_SkipsKeywordSearch()
    {
        var store = new FakeStore { Semantic = [Chunk("1", "semantic hit")] };

        await Create(store).RetrieveAsync("what is the", 4, CancellationToken.None);

        Assert.Empty(store.KeywordCalls);
    }

    [Fact]
    public async Task Retrieve_ThrowsWhenCollectionMissing()
    {
        var retriever = Create(new FakeStore { Collection = null });

        await Assert.ThrowsAsync<CollectionNotFoundException>(
            () => retriever.RetrieveAsync("anything", 4, CancellationToken.None));
    }

    private static HybridRetriever Create(FakeStore store) =>
        new(store, new FakeEmbeddings(),
            Microsoft.Extensions.Options.Options.Create(new QdrantOptions()),
            NullLogger<HybridRetriever>.Instance);

    internal sealed class FakeStore : IVectorStore
    {
        public VectorCollection? Collection { get; init; } = new("col-1", "knowledge-base");
        public IReadOnlyList<ChunkRecord> Semantic { get; init; } = [];
        public IReadOnlyList<ChunkRecord> Keyword { get; init; } = [];
        public VectorStoreException? KeywordFailure { get; init; }
        public int LastQueryN { get; private set; }

        /// <summary>Every keyword search received: terms and limit.</summary>
        public List<(IReadOnlyList<string> Terms, int Limit)> KeywordCalls { get; } = [];

        public Task<VectorCollection?> GetCollectionAsync(CancellationToken ct) => Task.FromResult(Collection);
        public Task<int> CountAsync(string collectionId, CancellationToken ct) => Task.FromResult(Semantic.Count);

        public Task<IReadOnlyList<ChunkRecord>> QueryAsync(string collectionId, float[] embedding, int nResults, CancellationToken ct)
        {
            LastQueryN = nResults;
            return Task.FromResult(Semantic);
        }

        public Task<IReadOnlyList<ChunkRecord>> KeywordSearchAsync(string collectionId, IReadOnlyList<string> terms, int limit, CancellationToken ct)
        {
            lock (KeywordCalls) KeywordCalls.Add((terms, limit));
            if (KeywordFailure is not null) throw KeywordFailure;
            return Task.FromResult(Keyword);
        }

        public Task<IReadOnlyList<string>> ListSourcesAsync(string collectionId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        // Write operations aren't used by the retriever
        public Task<VectorCollection> GetOrCreateCollectionAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> DeleteCollectionAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task AddAsync(string collectionId, IReadOnlyList<VectorRecord> records, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteBySourceAsync(string collectionId, string source, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<ChunkRecord>> GetBySourceAsync(string collectionId, string source, int limit, CancellationToken ct) => throw new NotSupportedException();
        public Task UpdateCollectionMetadataAsync(string collectionId, IReadOnlyDictionary<string, object> metadata, CancellationToken ct) => throw new NotSupportedException();
    }
}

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
    public void BuildRegexPattern_IsCaseInsensitive_LongestTermsFirst()
    {
        Assert.Equal("(?i)(?:deductible|home|car)", HybridRetriever.BuildRegexPattern(["home", "deductible", "car"]));
    }

    [Fact]
    public void BuildRegexPattern_CapsTermCount()
    {
        var terms = Enumerable.Range(0, 40).Select(i => $"term{i:D2}").ToList();

        var pattern = HybridRetriever.BuildRegexPattern(terms);

        Assert.Equal(HybridRetriever.MaxRegexTerms, pattern.Count(c => c == '|') + 1);
    }

    [Fact]
    public void BuildContainsNeedles_StaysWithinPredicateQuota_PreferringLongTerms()
    {
        // The real failing case: 4 terms × 3 variants = 12 predicates > quota of 8
        var needles = HybridRetriever.BuildContainsNeedles(["covered", "flood", "damage", "policy"], 8);

        Assert.Equal(8, needles.Count);
        Assert.Equal(["covered", "Covered", "damage", "Damage", "policy", "Policy", "flood", "Flood"], needles);
    }

    [Fact]
    public void BuildContainsNeedles_SmallQuota_KeepsMostSpecificTerm()
    {
        Assert.Equal(["deductible", "Deductible"], HybridRetriever.BuildContainsNeedles(["car", "deductible"], 2));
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
    public async Task Retrieve_UsesSingleRegexPredicate_AndMergesResults()
    {
        var chroma = new FakeChroma
        {
            Semantic = [Chunk("1", "semantic hit")],
            Keyword = [Chunk("2", "keyword hit"), Chunk("1b", "semantic hit")]
        };

        var result = await Create(chroma).RetrieveAsync("collision deductible amount", 4, CancellationToken.None);

        Assert.Equal(["semantic hit", "keyword hit"], result.Select(c => c.PageContent));
        Assert.Equal(4, chroma.LastQueryN);
        var filter = Assert.Single(chroma.Filters);
        Assert.Equal("""{"$regex":"(?i)(?:deductible|collision|amount)"}""", filter);
    }

    [Fact]
    public async Task Retrieve_RegexRejected_FallsBackToCappedContains_AndRemembers()
    {
        var chroma = new FakeChroma
        {
            RejectRegex = new VectorStoreException("Chroma get failed (400): unknown operator $regex", 400),
            Keyword = [Chunk("2", "keyword hit")]
        };
        var state = new KeywordSearchState();
        var retriever = Create(chroma, state);

        var result = await retriever.RetrieveAsync("is flood damage covered by my policy", 4, CancellationToken.None);

        Assert.Equal(["keyword hit"], result.Select(c => c.PageContent));
        Assert.True(state.RegexUnsupported);
        Assert.Equal(2, chroma.Filters.Count);
        using var contains = JsonDocument.Parse(chroma.Filters[1]);
        Assert.Equal(8, contains.RootElement.GetProperty("$or").GetArrayLength());

        // Next question skips the regex attempt
        chroma.Filters.Clear();
        await retriever.RetrieveAsync("flood", 4, CancellationToken.None);
        Assert.DoesNotContain("$regex", Assert.Single(chroma.Filters));
    }

    [Fact]
    public async Task Retrieve_RegexQuotaError_DoesNotDisableRegex()
    {
        var chroma = new FakeChroma
        {
            RejectRegex = new VectorStoreException("Quota exceeded: 'Number of where document predicates'", 422)
        };
        var state = new KeywordSearchState();

        await Create(chroma, state).RetrieveAsync("flood damage", 4, CancellationToken.None);

        Assert.False(state.RegexUnsupported);
    }

    [Fact]
    public async Task Retrieve_KeywordSearchFails_StillReturnsSemanticResults()
    {
        var chroma = new FakeChroma
        {
            Semantic = [Chunk("1", "semantic hit")],
            RejectAllFilters = new VectorStoreException("Quota exceeded: 'Number of where document predicates'", 422)
        };

        var result = await Create(chroma).RetrieveAsync("collision deductible amount coverage", 4, CancellationToken.None);

        Assert.Equal(["semantic hit"], result.Select(c => c.PageContent));
    }

    [Fact]
    public async Task Retrieve_OnlyStopWords_SkipsKeywordSearch()
    {
        var chroma = new FakeChroma { Semantic = [Chunk("1", "semantic hit")] };

        await Create(chroma).RetrieveAsync("what is the", 4, CancellationToken.None);

        Assert.Empty(chroma.Filters);
    }

    [Fact]
    public async Task Retrieve_ThrowsWhenCollectionMissing()
    {
        var retriever = Create(new FakeChroma { Collection = null });

        await Assert.ThrowsAsync<CollectionNotFoundException>(
            () => retriever.RetrieveAsync("anything", 4, CancellationToken.None));
    }

    private static HybridRetriever Create(FakeChroma chroma, KeywordSearchState? state = null) =>
        new(chroma, new FakeEmbeddings(),
            Microsoft.Extensions.Options.Options.Create(new ChromaOptions { MaxWhereDocumentPredicates = 8 }),
            state ?? new KeywordSearchState(),
            NullLogger<HybridRetriever>.Instance);

    internal sealed class FakeChroma : IVectorStore
    {
        public VectorCollection? Collection { get; init; } = new("col-1", "knowledge-base");
        public IReadOnlyList<ChunkRecord> Semantic { get; init; } = [];
        public IReadOnlyList<ChunkRecord> Keyword { get; init; } = [];
        public VectorStoreException? RejectRegex { get; init; }
        public VectorStoreException? RejectAllFilters { get; init; }
        public int LastQueryN { get; private set; }

        /// <summary>Every where_document filter received, as JSON.</summary>
        public List<string> Filters { get; } = [];

        public Task<VectorCollection?> GetCollectionAsync(CancellationToken ct) => Task.FromResult(Collection);
        public Task<int> CountAsync(string collectionId, CancellationToken ct) => Task.FromResult(Semantic.Count);

        public Task<IReadOnlyList<ChunkRecord>> QueryAsync(string collectionId, float[] embedding, int nResults, CancellationToken ct)
        {
            LastQueryN = nResults;
            return Task.FromResult(Semantic);
        }

        public Task<IReadOnlyList<ChunkRecord>> GetByDocumentFilterAsync(string collectionId, object whereDocument, int limit, CancellationToken ct)
        {
            var json = JsonSerializer.Serialize(whereDocument);
            lock (Filters) Filters.Add(json);

            if (RejectAllFilters is not null) throw RejectAllFilters;
            if (RejectRegex is not null && json.Contains("$regex")) throw RejectRegex;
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

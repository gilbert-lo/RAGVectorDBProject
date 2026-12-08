using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using WebAPI.VectorStore;
using WebAPI.Errors;
using WebAPI.Options;

namespace WebAPI.Services;

public interface IRetriever
{
    Task<IReadOnlyList<ChunkRecord>> RetrieveAsync(string query, int k, CancellationToken ct);
}

/// <summary>
/// Semantic search (nearest neighbours) plus keyword search (full-text filter in the vector store).
/// Semantic finds conceptually related chunks; keyword finds exact terms such as names, amounts, dates.
/// Keyword search runs against the whole collection, so it also works after "Load existing collection".
///
/// Keyword search is best-effort: if it fails (quota, unsupported filter, network), the answer
/// still uses the semantic results.
/// </summary>
public sealed partial class HybridRetriever(
    IVectorStore vectorStore,
    IEmbeddingService embeddings,
    IOptions<ChromaOptions> chromaOptions,
    ILogger<HybridRetriever> logger) : IRetriever
{
    /// <summary>Keeps the keyword filter small for very long questions; longest (most specific) terms win.</summary>
    internal const int MaxKeywordTerms = 16;

    public async Task<IReadOnlyList<ChunkRecord>> RetrieveAsync(string query, int k, CancellationToken ct)
    {
        var collection = await vectorStore.GetCollectionAsync(ct)
                         ?? throw new CollectionNotFoundException(chromaOptions.Value.CollectionName);

        // Embedding + keyword search are independent, so run them together.
        var keywordTask = KeywordSearchAsync(collection.Id, SelectKeywordTerms(ExtractTerms(query)), k, ct);
        var vector = await embeddings.EmbedAsync(query, ct);
        var semantic = await vectorStore.QueryAsync(collection.Id, vector, k, ct);
        var keyword = await keywordTask;

        var merged = Merge(semantic, keyword);
        logger.LogInformation("HybridRetriever semantic={Semantic} keyword={Keyword} merged={Merged}",
            semantic.Count, keyword.Count, merged.Count);
        return merged;
    }

    private async Task<IReadOnlyList<ChunkRecord>> KeywordSearchAsync(
        string collectionId, IReadOnlyList<string> terms, int k, CancellationToken ct)
    {
        if (terms.Count == 0) return [];
        try
        {
            return await vectorStore.KeywordSearchAsync(collectionId, terms, k, ct);
        }
        catch (VectorStoreException ex)
        {
            logger.LogWarning("Keyword search skipped, using semantic results only: {Message}", ex.Message);
            return [];
        }
    }

    private static readonly HashSet<string> StopWords =
    [
        "the", "and", "for", "are", "was", "what", "this", "that", "with", "from", "have", "has", "its", "how", "which"
    ];

    [GeneratedRegex(@"\b\w{3,}\b")]
    private static partial Regex WordRegex();

    /// <summary>Meaningful lowercase terms (3+ chars, no stop words), same rules as the old JS retriever.</summary>
    public static IReadOnlyList<string> ExtractTerms(string query) =>
        WordRegex().Matches(query.ToLowerInvariant())
            .Select(m => m.Value)
            .Where(t => !StopWords.Contains(t))
            .Distinct()
            .ToList();

    /// <summary>
    /// Longest terms first (they are the most specific), capped at <see cref="MaxKeywordTerms"/>.
    /// OrderBy is stable, so ties keep question order.
    /// </summary>
    public static IReadOnlyList<string> SelectKeywordTerms(IReadOnlyList<string> terms) =>
        terms.OrderByDescending(t => t.Length).Take(MaxKeywordTerms).ToList();

    /// <summary>Semantic results first, then keyword-only extras, de-duplicated by text.</summary>
    public static IReadOnlyList<ChunkRecord> Merge(IReadOnlyList<ChunkRecord> semantic, IReadOnlyList<ChunkRecord> keyword)
    {
        var seen = new HashSet<string>(semantic.Select(d => d.PageContent), StringComparer.Ordinal);
        var merged = new List<ChunkRecord>(semantic);
        foreach (var doc in keyword)
        {
            if (seen.Add(doc.PageContent)) merged.Add(doc);
        }
        return merged;
    }
}

using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using WebAPI.Chroma;
using WebAPI.VectorStore;
using WebAPI.Errors;
using WebAPI.Options;

namespace WebAPI.Services;

public interface IRetriever
{
    Task<IReadOnlyList<ChunkRecord>> RetrieveAsync(string query, int k, CancellationToken ct);
}

/// <summary>
/// Remembers (per process) that this Chroma deployment rejected <c>$regex</c>,
/// so keyword search doesn't retry a failing request on every question.
/// </summary>
public sealed class KeywordSearchState
{
    public volatile bool RegexUnsupported;
}

/// <summary>
/// Semantic search (Chroma nearest neighbours) plus keyword search (Chroma full-text filter).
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
    KeywordSearchState keywordState,
    ILogger<HybridRetriever> logger) : IRetriever
{
    /// <summary>Keeps the regex short for very long questions; longest (most specific) terms win.</summary>
    internal const int MaxRegexTerms = 16;

    public async Task<IReadOnlyList<ChunkRecord>> RetrieveAsync(string query, int k, CancellationToken ct)
    {
        var collection = await vectorStore.GetCollectionAsync(ct)
                         ?? throw new CollectionNotFoundException(chromaOptions.Value.CollectionName);

        // Embedding + keyword search are independent, so run them together.
        var keywordTask = KeywordSearchAsync(collection.Id, ExtractTerms(query), k, ct);
        var vector = await embeddings.EmbedAsync(query, ct);
        var semantic = await vectorStore.QueryAsync(collection.Id, vector, k, ct);
        var keyword = await keywordTask;

        var merged = Merge(semantic, keyword);
        logger.LogInformation("HybridRetriever semantic={Semantic} keyword={Keyword} merged={Merged}",
            semantic.Count, keyword.Count, merged.Count);
        return merged;
    }

    /// <summary>
    /// 1. One case-insensitive <c>$regex</c> predicate (fits any predicate quota).
    /// 2. If Chroma rejects regex: <c>$contains</c> lower/Title variants, capped to the predicate quota.
    /// 3. If that fails too: no keyword results (semantic results still answer the question).
    /// </summary>
    private async Task<IReadOnlyList<ChunkRecord>> KeywordSearchAsync(
        string collectionId, IReadOnlyList<string> terms, int k, CancellationToken ct)
    {
        if (terms.Count == 0) return [];

        try
        {
            if (!keywordState.RegexUnsupported)
            {
                try
                {
                    return await vectorStore.GetByDocumentFilterAsync(collectionId, WhereDocument.Regex(BuildRegexPattern(terms)), k, ct);
                }
                catch (VectorStoreException ex) when (ex.StatusCode is 400 or 422)
                {
                    // A quota error is about this request; anything else means regex isn't supported here
                    if (!ex.Message.Contains("quota", StringComparison.OrdinalIgnoreCase))
                        keywordState.RegexUnsupported = true;
                    logger.LogWarning("Keyword $regex search rejected, falling back to $contains: {Message}", ex.Message);
                }
            }

            var needles = BuildContainsNeedles(terms, chromaOptions.Value.MaxWhereDocumentPredicates);
            return await vectorStore.GetByDocumentFilterAsync(collectionId, WhereDocument.ContainsAny(needles), k, ct);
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

    /// <summary>Longest terms first: they are the most specific, so they're kept when a cap applies.</summary>
    private static IEnumerable<string> BySpecificity(IReadOnlyList<string> terms) =>
        terms.OrderByDescending(t => t.Length); // OrderBy is stable, so ties keep question order

    /// <summary>
    /// Case-insensitive "contains any term" pattern, e.g. <c>(?i)(?:deductible|collision)</c>.
    /// Terms are word characters only, so escaping is a no-op safety net.
    /// </summary>
    public static string BuildRegexPattern(IReadOnlyList<string> terms) =>
        "(?i)(?:" + string.Join("|", BySpecificity(terms).Take(MaxRegexTerms).Select(Regex.Escape)) + ")";

    /// <summary>
    /// <c>$contains</c> is case-sensitive, so use lower + Title variants of each term, most specific
    /// terms first, stopping at the predicate quota (one predicate per needle).
    /// </summary>
    public static IReadOnlyList<string> BuildContainsNeedles(IReadOnlyList<string> terms, int maxPredicates) =>
        BySpecificity(terms)
            .SelectMany(t => new[] { t, char.ToUpperInvariant(t[0]) + t[1..] })
            .Distinct(StringComparer.Ordinal)
            .Take(Math.Max(1, maxPredicates))
            .ToList();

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

using System.Text.Json;
using WebAPI.VectorStore;
using WebAPI.Services;

namespace WebAPI.Tests;

/// <summary>Deterministic fake embeddings: vector = [length, call number].</summary>
public sealed class FakeEmbeddings : IEmbeddingService
{
    public List<int> BatchSizes { get; } = [];

    public Task<float[]> EmbedAsync(string text, CancellationToken ct) => Task.FromResult(new[] { text.Length, 0f });

    public Task<IReadOnlyList<float[]>> EmbedManyAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        lock (BatchSizes) BatchSizes.Add(texts.Count);
        return Task.FromResult<IReadOnlyList<float[]>>(texts.Select(t => new[] { t.Length, (float)BatchSizes.Count }).ToList());
    }
}

/// <summary>
/// Fake chat model. Answer calls echo the question; Fast (rewrite) calls return <see cref="RewriteReply"/>
/// applied to the follow-up, or the follow-up unchanged; FastLong (profile) calls return <see cref="ProfileReply"/>
/// or a small valid profile JSON. Every call is recorded.
/// </summary>
public sealed class FakeChat : IChatService
{
    public sealed record Call(string SystemPrompt, IReadOnlyList<ChatTurn> History, string UserMessage, ChatModelKind Model);

    public List<Call> Calls { get; } = [];
    public Func<string, string>? RewriteReply { get; set; }
    public Exception? RewriteFailure { get; set; }
    public Func<string, string>? ProfileReply { get; set; }

    public const string DefaultProfileJson =
        """{"description":"Test documents about coverage and deductibles.","keyTerms":["deductible","coverage"],"suggestedQuestions":["What is the deductible?","What does the policy cover?"]}""";

    public Task<string> CompleteAsync(
        string systemPrompt, IReadOnlyList<ChatTurn> history, string userMessage, ChatModelKind model, CancellationToken ct)
    {
        lock (Calls) Calls.Add(new Call(systemPrompt, history, userMessage, model));

        if (model == ChatModelKind.FastLong)
            return Task.FromResult(ProfileReply?.Invoke(userMessage) ?? DefaultProfileJson);

        if (model == ChatModelKind.Fast)
        {
            if (RewriteFailure is not null) throw RewriteFailure;
            var followUp = userMessage[(userMessage.LastIndexOf("Follow-up question: ", StringComparison.Ordinal) + 20)..];
            return Task.FromResult(RewriteReply?.Invoke(followUp) ?? followUp);
        }
        return Task.FromResult($"Answer to \"{userMessage}\" using {systemPrompt.Length} chars of prompt.");
    }
}

/// <summary>In-memory stand-in for Chroma that records what was written and deleted.</summary>
public sealed class InMemoryVectorStore : IVectorStore
{
    private readonly Lock _gate = new();
    private int _generation;

    public bool Exists { get; private set; }
    public List<VectorRecord> Records { get; } = [];
    public List<string> Log { get; } = [];

    /// <summary>Collection-level metadata (where the app stores the profile).</summary>
    public Dictionary<string, object> CollectionMetadata { get; } = [];
    public int GetCollectionCalls;

    private string CollectionId => $"col-{_generation}";

    public InMemoryVectorStore WithExisting(params (string Source, string Text)[] records)
    {
        Exists = true;
        foreach (var (source, text) in records)
            Records.Add(new VectorRecord(Guid.NewGuid().ToString(), [1f], text,
                new Dictionary<string, object> { ["source"] = source }));
        return this;
    }

    private VectorCollection Snapshot() => new(CollectionId, "knowledge-base",
        CollectionMetadata.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value)));

    public Task<VectorCollection?> GetCollectionAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref GetCollectionCalls);
        lock (_gate) return Task.FromResult(Exists ? Snapshot() : null);
    }

    public Task<VectorCollection> GetOrCreateCollectionAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (!Exists) Log.Add("create");
            Exists = true;
            return Task.FromResult(Snapshot());
        }
    }

    public Task<bool> DeleteCollectionAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            Log.Add("delete-collection");
            var existed = Exists;
            Exists = false;
            Records.Clear();
            CollectionMetadata.Clear();
            _generation++;
            return Task.FromResult(existed);
        }
    }

    public Task<IReadOnlyList<ChunkRecord>> GetBySourceAsync(string collectionId, string source, int limit, CancellationToken ct)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<ChunkRecord>>(Records
                .Where(r => Equals(r.Metadata.GetValueOrDefault("source"), source))
                .Take(limit).Select(ToChunk).ToList());
    }

    /// <summary>Chroma Cloud's quota: each metadata value at most 256 bytes. Enforced so tests catch oversized values.</summary>
    public const int MaxMetadataValueBytes = 256;

    public Task UpdateCollectionMetadataAsync(string collectionId, IReadOnlyDictionary<string, object> metadata, CancellationToken ct)
    {
        var tooBig = metadata.FirstOrDefault(kv => kv.Value is string s && System.Text.Encoding.UTF8.GetByteCount(s) > MaxMetadataValueBytes);
        if (tooBig.Key is not null)
            throw new WebAPI.Errors.VectorStoreException(
                $"Chroma update collection failed (422): Quota exceeded: 'Size of metadata dictionary value (bytes)' for key {tooBig.Key}", 422);

        lock (_gate)
        {
            Log.Add("update-metadata");
            CollectionMetadata.Clear();
            foreach (var (k, v) in metadata) CollectionMetadata[k] = v;
        }
        return Task.CompletedTask;
    }

    public Task<int> CountAsync(string collectionId, CancellationToken ct) => Task.FromResult(Records.Count);

    public Task AddAsync(string collectionId, IReadOnlyList<VectorRecord> records, CancellationToken ct)
    {
        lock (_gate)
        {
            Log.Add($"add:{records.Count}");
            Records.AddRange(records);
        }
        return Task.CompletedTask;
    }

    public Task DeleteBySourceAsync(string collectionId, string source, CancellationToken ct)
    {
        lock (_gate)
        {
            Log.Add($"delete-source:{source}");
            Records.RemoveAll(r => Equals(r.Metadata.GetValueOrDefault("source"), source));
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string>> ListSourcesAsync(string collectionId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>(Records.Select(r => r.Metadata.GetValueOrDefault("source") as string)
            .OfType<string>().Distinct().Order().ToList());

    public Task<IReadOnlyList<ChunkRecord>> QueryAsync(string collectionId, float[] embedding, int nResults, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ChunkRecord>>(Records.Take(nResults).Select(ToChunk).ToList());

    /// <summary>Evaluates the subset of where_document the app uses: $contains, $or, $regex.</summary>
    public Task<IReadOnlyList<ChunkRecord>> GetByDocumentFilterAsync(string collectionId, object whereDocument, int limit, CancellationToken ct)
    {
        using var filter = JsonDocument.Parse(JsonSerializer.Serialize(whereDocument));
        var root = filter.RootElement.Clone();
        return Task.FromResult<IReadOnlyList<ChunkRecord>>(Records
            .Where(r => Matches(root, r.Document))
            .Take(limit).Select(ToChunk).ToList());
    }

    private static bool Matches(JsonElement filter, string text)
    {
        if (filter.TryGetProperty("$contains", out var c)) return text.Contains(c.GetString()!, StringComparison.Ordinal);
        if (filter.TryGetProperty("$or", out var or)) return or.EnumerateArray().Any(f => Matches(f, text));
        if (filter.TryGetProperty("$regex", out var rx))
        {
            var pattern = rx.GetString()!;
            var options = System.Text.RegularExpressions.RegexOptions.None;
            if (pattern.StartsWith("(?i)", StringComparison.Ordinal))
            {
                pattern = pattern[4..];
                options = System.Text.RegularExpressions.RegexOptions.IgnoreCase;
            }
            return System.Text.RegularExpressions.Regex.IsMatch(text, pattern, options);
        }
        throw new NotSupportedException($"Filter not supported by InMemoryVectorStore: {filter}");
    }

    private static ChunkRecord ToChunk(VectorRecord r) => new(r.Id, r.Document,
        r.Metadata.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value)));
}

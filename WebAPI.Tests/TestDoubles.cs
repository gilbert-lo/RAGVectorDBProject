using System.Text.Json;
using WebAPI.Chroma;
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
/// applied to the follow-up, or the follow-up unchanged. Every call is recorded.
/// </summary>
public sealed class FakeChat : IChatService
{
    public sealed record Call(string SystemPrompt, IReadOnlyList<ChatTurn> History, string UserMessage, ChatModelKind Model);

    public List<Call> Calls { get; } = [];
    public Func<string, string>? RewriteReply { get; set; }
    public Exception? RewriteFailure { get; set; }

    public Task<string> CompleteAsync(
        string systemPrompt, IReadOnlyList<ChatTurn> history, string userMessage, ChatModelKind model, CancellationToken ct)
    {
        lock (Calls) Calls.Add(new Call(systemPrompt, history, userMessage, model));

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
public sealed class InMemoryChroma : IChromaClient
{
    private readonly Lock _gate = new();
    private int _generation;

    public bool Exists { get; private set; }
    public List<ChromaRecord> Records { get; } = [];
    public List<string> Log { get; } = [];

    private string CollectionId => $"col-{_generation}";

    public InMemoryChroma WithExisting(params (string Source, string Text)[] records)
    {
        Exists = true;
        foreach (var (source, text) in records)
            Records.Add(new ChromaRecord(Guid.NewGuid().ToString(), [1f], text,
                new Dictionary<string, object> { ["source"] = source }));
        return this;
    }

    public Task<ChromaCollection?> GetCollectionAsync(CancellationToken ct) =>
        Task.FromResult(Exists ? new ChromaCollection(CollectionId, "knowledge-base") : null);

    public Task<ChromaCollection> GetOrCreateCollectionAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (!Exists) Log.Add("create");
            Exists = true;
            return Task.FromResult(new ChromaCollection(CollectionId, "knowledge-base"));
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
            _generation++;
            return Task.FromResult(existed);
        }
    }

    public Task<int> CountAsync(string collectionId, CancellationToken ct) => Task.FromResult(Records.Count);

    public Task AddAsync(string collectionId, IReadOnlyList<ChromaRecord> records, CancellationToken ct)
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
        throw new NotSupportedException($"Filter not supported by InMemoryChroma: {filter}");
    }

    private static ChunkRecord ToChunk(ChromaRecord r) => new(r.Id, r.Document,
        r.Metadata.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value)));
}

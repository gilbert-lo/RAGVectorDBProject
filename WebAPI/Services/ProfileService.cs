using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using WebAPI.VectorStore;
using WebAPI.Errors;
using WebAPI.Options;

namespace WebAPI.Services;

/// <summary>
/// What a knowledge base (one Chroma collection) contains, generated from its documents.
/// Used to tailor the answer prompt and to suggest questions in the UI.
/// </summary>
public sealed record KnowledgeBaseProfile(
    string Description,
    IReadOnlyList<string> KeyTerms,
    IReadOnlyList<string> SuggestedQuestions,
    IReadOnlyList<string> Documents,
    DateTimeOffset GeneratedAt);

public interface IProfileService
{
    /// <summary>The current collection's profile (briefly cached), or null if none exists. Never throws for Chroma errors.</summary>
    Task<KnowledgeBaseProfile?> GetAsync(CancellationToken ct);

    /// <summary>
    /// Generates the profile from the collection's documents and stores it in the collection's metadata.
    /// Returns null when the collection is missing or empty.
    /// </summary>
    Task<KnowledgeBaseProfile?> RegenerateAsync(CancellationToken ct);

    /// <summary>Forget the cached profile (e.g. after the collection was deleted).</summary>
    void Invalidate();
}

/// <summary>Process-wide cache of the profile, so questions don't read collection metadata every time.</summary>
public sealed class ProfileCache
{
    private readonly Lock _gate = new();
    private (string Collection, KnowledgeBaseProfile? Profile, DateTimeOffset Expires)? _entry;

    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    public bool TryGet(string collection, out KnowledgeBaseProfile? profile)
    {
        lock (_gate)
        {
            if (_entry is { } e && e.Collection == collection && e.Expires > DateTimeOffset.UtcNow)
            {
                profile = e.Profile;
                return true;
            }
            profile = null;
            return false;
        }
    }

    public void Set(string collection, KnowledgeBaseProfile? profile)
    {
        lock (_gate) _entry = (collection, profile, DateTimeOffset.UtcNow + Lifetime);
    }

    public void Clear()
    {
        lock (_gate) _entry = null;
    }
}

public sealed class ProfileService(
    IVectorStore vectorStore,
    IChatService chat,
    ProfileCache cache,
    IOptions<ChromaOptions> chromaOptions,
    ILogger<ProfileService> logger) : IProfileService
{
    internal const int MaxSourcesSampled = 20;
    internal const int ChunksPerSource = 3;
    internal const int MaxSampleCharacters = 12_000;

    private string CollectionName => chromaOptions.Value.CollectionName;

    public async Task<KnowledgeBaseProfile?> GetAsync(CancellationToken ct)
    {
        if (cache.TryGet(CollectionName, out var cached)) return cached;
        try
        {
            var profile = FromCollection(await vectorStore.GetCollectionAsync(ct));
            cache.Set(CollectionName, profile);
            return profile;
        }
        catch (Exception ex) when (ex is VectorStoreException or ConfigurationMissingException)
        {
            logger.LogWarning("Could not read the knowledge-base profile: {Message}", ex.Message);
            return null;
        }
    }

    public async Task<KnowledgeBaseProfile?> RegenerateAsync(CancellationToken ct)
    {
        var collection = await vectorStore.GetCollectionAsync(ct);
        if (collection is null)
        {
            cache.Set(CollectionName, null);
            return null;
        }

        var sources = await vectorStore.ListSourcesAsync(collection.Id, ct);
        if (sources.Count == 0)
        {
            await vectorStore.UpdateCollectionMetadataAsync(collection.Id, ToMetadata(null), ct);
            cache.Set(CollectionName, null);
            return null;
        }

        // Sample a few chunks from each document, within an overall character budget
        var samples = new List<(string Source, IReadOnlyList<string> Excerpts)>();
        foreach (var source in sources.Take(MaxSourcesSampled))
        {
            var chunks = await vectorStore.GetBySourceAsync(collection.Id, source, ChunksPerSource, ct);
            samples.Add((source, chunks.Select(c => c.PageContent).ToList()));
        }

        var reply = await chat.CompleteAsync(ProfilePrompt, [], BuildProfileRequest(sources, samples), ChatModelKind.FastLong, ct);
        var profile = FitForStorage(ParseProfile(reply, sources, DateTimeOffset.UtcNow));

        await vectorStore.UpdateCollectionMetadataAsync(collection.Id, ToMetadata(profile), ct);
        cache.Set(CollectionName, profile);

        logger.LogInformation("Knowledge-base profile generated for {Collection}: {Description}", CollectionName, profile.Description);
        return profile;
    }

    public void Invalidate() => cache.Clear();

    // ─── Storage format ─────────────────────────────────────────────────────
    //
    // Chroma Cloud limits each collection-metadata value to 256 bytes, so the profile JSON is split into
    // numbered pieces: rag_profile_parts = N, rag_profile_0 … rag_profile_{N-1} (each ≤ MaxValueBytes).
    // The document list isn't stored: it's always available from the collection itself.

    public const string PartsKey = "rag_profile_parts";
    public const string PartKeyPrefix = "rag_profile_";
    internal const int MaxValueBytes = 240;   // under Chroma Cloud's 256-byte limit, with margin
    internal const int MaxParts = 12;

    private sealed record StoredProfile(
        string Description, List<string> KeyTerms, List<string> SuggestedQuestions, DateTimeOffset GeneratedAt);

    private static string Serialize(KnowledgeBaseProfile p) => JsonSerializer.Serialize(
        new StoredProfile(p.Description, [.. p.KeyTerms], [.. p.SuggestedQuestions], p.GeneratedAt), JsonSerializerOptions.Web);

    /// <summary>Drops questions, then terms, then shortens the description until the profile fits in <see cref="MaxParts"/> pieces.</summary>
    public static KnowledgeBaseProfile FitForStorage(KnowledgeBaseProfile profile)
    {
        var p = profile;
        while (SplitUtf8(Serialize(p), MaxValueBytes).Count > MaxParts)
        {
            if (p.SuggestedQuestions.Count > 2) p = p with { SuggestedQuestions = p.SuggestedQuestions.SkipLast(1).ToList() };
            else if (p.KeyTerms.Count > 0) p = p with { KeyTerms = p.KeyTerms.SkipLast(1).ToList() };
            else if (p.SuggestedQuestions.Count > 0) p = p with { SuggestedQuestions = p.SuggestedQuestions.SkipLast(1).ToList() };
            else p = p with { Description = p.Description[..(p.Description.Length * 3 / 4)].TrimEnd() + "…" };
        }
        return p;
    }

    /// <summary>Collection metadata holding the profile (or marking that there is none).</summary>
    public static Dictionary<string, object> ToMetadata(KnowledgeBaseProfile? profile)
    {
        if (profile is null) return new Dictionary<string, object> { [PartsKey] = 0 };

        var parts = SplitUtf8(Serialize(profile), MaxValueBytes);
        var metadata = new Dictionary<string, object> { [PartsKey] = parts.Count };
        for (var i = 0; i < parts.Count; i++) metadata[PartKeyPrefix + i] = parts[i];
        return metadata;
    }

    /// <summary>Reads the profile stored in a collection's metadata; null if absent or unreadable.</summary>
    public static KnowledgeBaseProfile? FromCollection(VectorCollection? collection)
    {
        var meta = collection?.Metadata;
        if (meta is null
            || !meta.TryGetValue(PartsKey, out var countValue)
            || countValue.ValueKind != JsonValueKind.Number
            || !countValue.TryGetInt32(out var count)
            || count <= 0 || count > MaxParts)
            return null;

        var sb = new StringBuilder();
        for (var i = 0; i < count; i++)
        {
            if (!meta.TryGetValue(PartKeyPrefix + i, out var part) || part.ValueKind != JsonValueKind.String) return null;
            sb.Append(part.GetString());
        }

        try
        {
            var stored = JsonSerializer.Deserialize<StoredProfile>(sb.ToString(), JsonSerializerOptions.Web);
            return stored is null || string.IsNullOrWhiteSpace(stored.Description)
                ? null
                : new KnowledgeBaseProfile(stored.Description, stored.KeyTerms ?? [], stored.SuggestedQuestions ?? [], [], stored.GeneratedAt);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Splits text into pieces of at most <paramref name="maxBytes"/> UTF-8 bytes, never splitting a character.</summary>
    public static List<string> SplitUtf8(string text, int maxBytes)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        var currentBytes = 0;
        for (var i = 0; i < text.Length; i++)
        {
            // Keep surrogate pairs (e.g. emoji) together
            var len = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? 2 : 1;
            var piece = text.Substring(i, len);
            var bytes = Encoding.UTF8.GetByteCount(piece);
            if (currentBytes + bytes > maxBytes)
            {
                parts.Add(current.ToString());
                current.Clear();
                currentBytes = 0;
            }
            current.Append(piece);
            currentBytes += bytes;
            i += len - 1;
        }
        if (current.Length > 0) parts.Add(current.ToString());
        return parts;
    }

    // ─── Generation ─────────────────────────────────────────────────────────

    /// <summary>Document list + excerpts, trimmed so the whole request stays within <see cref="MaxSampleCharacters"/>.</summary>
    public static string BuildProfileRequest(
        IReadOnlyList<string> sources, IReadOnlyList<(string Source, IReadOnlyList<string> Excerpts)> samples)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Documents ({sources.Count}):");
        foreach (var s in sources) sb.AppendLine($"- {s}");
        sb.AppendLine();
        sb.AppendLine("Excerpts:");

        var perSource = samples.Count == 0 ? 0 : MaxSampleCharacters / samples.Count;
        foreach (var (source, excerpts) in samples)
        {
            sb.AppendLine($"[{source}]");
            var budget = perSource;
            foreach (var text in excerpts)
            {
                if (budget <= 0) break;
                var piece = text.Length > budget ? text[..budget] + "…" : text;
                sb.AppendLine(piece.Trim());
                budget -= piece.Length;
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private sealed record ProfileDraft(string? Description, List<string>? KeyTerms, List<string>? SuggestedQuestions);

    /// <summary>
    /// Parses the model's JSON (tolerating ```json fences or surrounding text) and tidies it.
    /// Throws <see cref="InvalidOperationException"/> when no usable description comes back.
    /// </summary>
    public static KnowledgeBaseProfile ParseProfile(string? reply, IReadOnlyList<string> documents, DateTimeOffset generatedAt)
    {
        var text = reply ?? string.Empty;
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) throw new InvalidOperationException("The profile reply contained no JSON object.");

        ProfileDraft? draft;
        try
        {
            draft = JsonSerializer.Deserialize<ProfileDraft>(text[start..(end + 1)], JsonSerializerOptions.Web);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("The profile reply was not valid JSON.", ex);
        }

        var description = Clip(draft?.Description, 400);
        if (description.Length == 0) throw new InvalidOperationException("The profile reply had no description.");

        static List<string> Clean(IEnumerable<string>? items, int max, int maxLength) =>
            (items ?? [])
                .Select(i => Clip(i, maxLength))
                .Where(i => i.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(max)
                .ToList();

        return new KnowledgeBaseProfile(
            description,
            Clean(draft?.KeyTerms, 10, 40),
            Clean(draft?.SuggestedQuestions, 5, 160),
            documents.ToList(),
            generatedAt);
    }

    private static string Clip(string? s, int max)
    {
        var t = (s ?? string.Empty).Trim();
        return t.Length > max ? t[..max].TrimEnd() + "…" : t;
    }

    internal const string ProfilePrompt =
        """
        You describe a document knowledge base so that an assistant can answer questions about it well.
        You get the list of documents and short excerpts from each.

        Return ONLY a JSON object, with no markdown and no other text:
        {
          "description": "1-3 sentences: what these documents are and which topics they cover",
          "keyTerms": ["up to 10 important domain terms, product or plan names, identifiers"],
          "suggestedQuestions": ["4-5 specific questions that these documents can answer"]
        }

        Rules:
        - Base everything only on the excerpts. Do not invent facts.
        - Every suggested question must be answerable from the documents, and should mention the
          specific document, plan or topic it is about.
        - Use the same language as the documents.
        """;
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using WebAPI.Errors;
using WebAPI.Options;
using WebAPI.VectorStore;

namespace WebAPI.Qdrant;

/// <summary>
/// Thin typed client over the Qdrant REST API (Qdrant Cloud or self-hosted, port 6333).
/// The <c>api-key</c> header and base address are set when the HttpClient is registered.
///
/// Storage layout:
/// <list type="bullet">
/// <item>Collection <c>{CollectionName}</c>: one point per chunk. Id = the chunk's GUID, vector = embedding,
/// payload = the chunk's metadata plus its text under <see cref="TextKey"/>.
/// Payload indexes: <c>source</c> (keyword: delete/filter/facet) and <c>page_content</c> (full text, lowercase).</item>
/// <item>Collection <c>{CollectionName}__meta</c>: a single point (<see cref="MetadataPointId"/>) whose payload is the
/// collection-level metadata (the knowledge-base profile). Qdrant collections have no free-form metadata of their own.</item>
/// </list>
/// The <c>collectionId</c> of <see cref="IVectorStore"/> is the collection name.
/// </summary>
public sealed class QdrantVectorStore(HttpClient http, IOptions<QdrantOptions> options) : IVectorStore
{
    internal const string TextKey = "page_content";
    internal const string SourceKey = "source";
    internal const string MetadataSuffix = "__meta";
    internal const string MetadataPointId = "00000000-0000-0000-0000-000000000001";

    /// <summary>Upper bound on distinct documents returned by <see cref="ListSourcesAsync"/>.</summary>
    internal const int MaxFacetValues = 10_000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly QdrantOptions _opts = options.Value;

    private string CollectionName => _opts.CollectionName;
    private string MetadataCollectionName => _opts.CollectionName + MetadataSuffix;

    private static string CollectionPath(string name) => $"collections/{Uri.EscapeDataString(name)}";

    // ─── Collections ────────────────────────────────────────────────────────

    public async Task<VectorCollection?> GetCollectionAsync(CancellationToken ct)
    {
        EnsureConfigured();
        if (!await CollectionExistsAsync(CollectionName, ct)) return null;
        return new VectorCollection(CollectionName, CollectionName, await ReadMetadataAsync(ct));
    }

    public async Task<VectorCollection> GetOrCreateCollectionAsync(CancellationToken ct)
    {
        var existing = await GetCollectionAsync(ct);
        if (existing is not null) return existing;

        if (await CreateCollectionAsync(CollectionName, _opts.VectorSize, ct))
        {
            await CreateIndexAsync(SourceKey, "keyword", ct);
            await CreateIndexAsync(TextKey, new { type = "text", tokenizer = "word", lowercase = true }, ct);
        }
        return new VectorCollection(CollectionName, CollectionName);
    }

    public async Task<bool> DeleteCollectionAsync(CancellationToken ct)
    {
        EnsureConfigured();
        var existed = await DeleteCollectionAsync(CollectionName, ct);
        await DeleteCollectionAsync(MetadataCollectionName, ct);
        return existed;
    }

    public async Task<int> CountAsync(string collectionId, CancellationToken ct)
    {
        var result = await PostAsync($"{CollectionPath(collectionId)}/points/count", new { exact = true }, "count", ct);
        return result.GetProperty("count").GetInt32();
    }

    /// <summary>Replaces the collection-level metadata (stored on the sidecar collection's single point).</summary>
    public async Task UpdateCollectionMetadataAsync(
        string collectionId, IReadOnlyDictionary<string, object> metadata, CancellationToken ct)
    {
        if (!await CollectionExistsAsync(MetadataCollectionName, ct))
            await CreateCollectionAsync(MetadataCollectionName, 1, ct);

        var body = new { points = new[] { new { id = MetadataPointId, vector = new[] { 1f }, payload = metadata } } };
        await SendForResultAsync(() => http.PutAsJsonAsync($"{CollectionPath(MetadataCollectionName)}/points?wait=true", body, Json, ct),
            "update collection metadata", ct);
    }

    // ─── Points ─────────────────────────────────────────────────────────────

    public async Task AddAsync(string collectionId, IReadOnlyList<VectorRecord> records, CancellationToken ct)
    {
        if (records.Count == 0) return;
        var body = new
        {
            points = records.Select(r => new { id = r.Id, vector = r.Embedding, payload = ToPayload(r) }).ToArray()
        };
        // wait=true: the points are searchable (and counted) when the call returns
        await SendForResultAsync(() => http.PutAsJsonAsync($"{CollectionPath(collectionId)}/points?wait=true", body, Json, ct),
            "add", ct);
    }

    public async Task DeleteBySourceAsync(string collectionId, string source, CancellationToken ct) =>
        await PostAsync($"{CollectionPath(collectionId)}/points/delete?wait=true", new { filter = SourceFilter(source) }, "delete", ct);

    public async Task<IReadOnlyList<ChunkRecord>> QueryAsync(string collectionId, float[] embedding, int nResults, CancellationToken ct)
    {
        var result = await PostAsync($"{CollectionPath(collectionId)}/points/query",
            new { query = embedding, limit = nResults, with_payload = true }, "query", ct);
        return result.GetProperty("points").EnumerateArray().Select(ToChunk).ToList();
    }

    /// <summary>
    /// Full-text filter: any term (<c>should</c>), each matched as a whole word against the lowercase
    /// <c>page_content</c> index. Needs no regex and has no predicate quota.
    /// </summary>
    public Task<IReadOnlyList<ChunkRecord>> KeywordSearchAsync(
        string collectionId, IReadOnlyList<string> terms, int limit, CancellationToken ct)
    {
        if (terms.Count == 0) return Task.FromResult<IReadOnlyList<ChunkRecord>>([]);
        var filter = new { should = terms.Select(t => new { key = TextKey, match = new { text = t } }).ToArray() };
        return ScrollAsync(collectionId, filter, limit, ct);
    }

    public Task<IReadOnlyList<ChunkRecord>> GetBySourceAsync(string collectionId, string source, int limit, CancellationToken ct) =>
        ScrollAsync(collectionId, SourceFilter(source), limit, ct);

    /// <summary>
    /// Distinct <c>source</c> values via the facet API (uses the keyword index on <c>source</c>).
    /// An exact facet still lists values whose points were all deleted, with count 0 (seen on Qdrant 1.20),
    /// so only values with a positive count are documents.
    /// </summary>
    public async Task<IReadOnlyList<string>> ListSourcesAsync(string collectionId, CancellationToken ct)
    {
        var result = await PostAsync($"{CollectionPath(collectionId)}/facet",
            new { key = SourceKey, limit = MaxFacetValues, exact = true }, "list sources", ct);

        return result.GetProperty("hits").EnumerateArray()
            .Where(h => h.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number && c.GetInt64() > 0)
            .Select(h => h.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null)
            .OfType<string>()
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // ─── Helpers ────────────────────────────────────────────────────────────

    private async Task<IReadOnlyList<ChunkRecord>> ScrollAsync(string collectionId, object filter, int limit, CancellationToken ct)
    {
        var result = await PostAsync($"{CollectionPath(collectionId)}/points/scroll",
            new { filter, limit, with_payload = true, with_vector = false }, "get", ct);
        return result.GetProperty("points").EnumerateArray().Select(ToChunk).ToList();
    }

    private static object SourceFilter(string source) =>
        new { must = new[] { new { key = SourceKey, match = new { value = source } } } };

    private static Dictionary<string, object> ToPayload(VectorRecord r) =>
        new(r.Metadata) { [TextKey] = r.Document };

    /// <summary>A scored or scrolled point → chunk. Cosine score (higher = closer) becomes distance = 1 − score.</summary>
    internal static ChunkRecord ToChunk(JsonElement point)
    {
        var idElement = point.GetProperty("id");
        var id = idElement.ValueKind == JsonValueKind.String ? idElement.GetString()! : idElement.GetRawText();

        var text = string.Empty;
        var metadata = new Dictionary<string, JsonElement>();
        if (point.TryGetProperty("payload", out var payload) && payload.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in payload.EnumerateObject())
            {
                if (p.NameEquals(TextKey)) text = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : string.Empty;
                else metadata[p.Name] = p.Value.Clone();
            }
        }

        double? distance = point.TryGetProperty("score", out var s) && s.ValueKind == JsonValueKind.Number
            ? 1 - s.GetDouble()
            : null;
        return new ChunkRecord(id, text, metadata, distance);
    }

    private async Task<Dictionary<string, JsonElement>?> ReadMetadataAsync(CancellationToken ct)
    {
        var path = $"{CollectionPath(MetadataCollectionName)}/points/{MetadataPointId}";
        using var res = await SendAsync(() => http.GetAsync(path, ct));
        if (res.StatusCode == HttpStatusCode.NotFound) return null; // no sidecar collection or no point yet

        var result = await ReadResultAsync(res, "get collection metadata", ct);
        return result.TryGetProperty("payload", out var payload) && payload.ValueKind == JsonValueKind.Object
            ? payload.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone())
            : null;
    }

    private async Task<bool> CollectionExistsAsync(string name, CancellationToken ct)
    {
        using var res = await SendAsync(() => http.GetAsync(CollectionPath(name), ct));
        if (res.StatusCode == HttpStatusCode.NotFound) return false;
        await EnsureSuccessAsync(res, "get collection", ct);
        return true;
    }

    /// <summary>Returns false if another request created it first (409).</summary>
    private async Task<bool> CreateCollectionAsync(string name, int vectorSize, CancellationToken ct)
    {
        var body = new { vectors = new { size = vectorSize, distance = "Cosine" } };
        using var res = await SendAsync(() => http.PutAsJsonAsync(CollectionPath(name), body, Json, ct));
        if (res.StatusCode == HttpStatusCode.Conflict) return false;
        await EnsureSuccessAsync(res, "create collection", ct);
        return true;
    }

    private Task CreateIndexAsync(string field, object schema, CancellationToken ct) =>
        SendForResultAsync(() => http.PutAsJsonAsync($"{CollectionPath(CollectionName)}/index?wait=true",
            new { field_name = field, field_schema = schema }, Json, ct), $"create index on {field}", ct);

    /// <summary>Returns false if the collection didn't exist.</summary>
    private async Task<bool> DeleteCollectionAsync(string name, CancellationToken ct)
    {
        using var res = await SendAsync(() => http.DeleteAsync(CollectionPath(name), ct));
        if (res.StatusCode == HttpStatusCode.NotFound) return false;
        var result = await ReadResultAsync(res, "delete collection", ct);
        return result.ValueKind != JsonValueKind.False;
    }

    private Task<JsonElement> PostAsync(string path, object body, string operation, CancellationToken ct) =>
        SendForResultAsync(() => http.PostAsJsonAsync(path, body, Json, ct), operation, ct);

    private static async Task<JsonElement> SendForResultAsync(
        Func<Task<HttpResponseMessage>> send, string operation, CancellationToken ct)
    {
        using var res = await SendAsync(send);
        return await ReadResultAsync(res, operation, ct);
    }

    /// <summary>Qdrant wraps every response as <c>{"result": …, "status": "ok", "time": …}</c>.</summary>
    private static async Task<JsonElement> ReadResultAsync(HttpResponseMessage res, string operation, CancellationToken ct)
    {
        await EnsureSuccessAsync(res, operation, ct);
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return doc.RootElement.TryGetProperty("result", out var result)
            ? result.Clone()
            : throw new VectorStoreException($"Qdrant {operation} returned no result.");
    }

    private void EnsureConfigured()
    {
        if (!_opts.IsConfigured)
            throw new ConfigurationMissingException("Qdrant is not configured on the server. Set Qdrant:Url and Qdrant:ApiKey.");
    }

    /// <summary>Wraps network failures (DNS, TLS, timeout) as VectorStoreException.</summary>
    private static async Task<HttpResponseMessage> SendAsync(Func<Task<HttpResponseMessage>> send)
    {
        try
        {
            return await send();
        }
        catch (HttpRequestException ex)
        {
            throw new VectorStoreException("Could not reach Qdrant.", null, ex);
        }
        catch (TaskCanceledException ex) when (!ex.CancellationToken.IsCancellationRequested)
        {
            throw new VectorStoreException("Qdrant request timed out.", null, ex);
        }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage res, string operation, CancellationToken ct)
    {
        if (res.IsSuccessStatusCode) return;

        var status = (int)res.StatusCode;
        if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new VectorStoreException("Qdrant rejected the server's credentials (check Qdrant:ApiKey / Url).", status);

        var body = await res.Content.ReadAsStringAsync(ct);
        if (body.Length > 300) body = body[..300];
        throw new VectorStoreException($"Qdrant {operation} failed ({status}): {body}", status);
    }
}

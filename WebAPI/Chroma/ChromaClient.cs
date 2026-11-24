using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using WebAPI.Errors;
using WebAPI.Options;

namespace WebAPI.Chroma;

public interface IChromaClient
{
    /// <summary>Returns the configured collection, or null when it does not exist.</summary>
    Task<ChromaCollection?> GetCollectionAsync(CancellationToken ct);

    Task<int> CountAsync(string collectionId, CancellationToken ct);

    /// <summary>Nearest-neighbour search by embedding.</summary>
    Task<IReadOnlyList<ChunkRecord>> QueryAsync(string collectionId, float[] embedding, int nResults, CancellationToken ct);

    /// <summary>
    /// Full-text search: chunks matching a <c>where_document</c> filter (see <see cref="WhereDocument"/>).
    /// Chroma Cloud limits how many predicates one filter may contain (8 on the default quota).
    /// </summary>
    Task<IReadOnlyList<ChunkRecord>> GetByDocumentFilterAsync(string collectionId, object whereDocument, int limit, CancellationToken ct);

    /// <summary>Distinct <c>metadata.source</c> values across the collection.</summary>
    Task<IReadOnlyList<string>> ListSourcesAsync(string collectionId, CancellationToken ct);

    Task<ChromaCollection> GetOrCreateCollectionAsync(CancellationToken ct);

    /// <summary>Deletes the configured collection. Returns false if it didn't exist.</summary>
    Task<bool> DeleteCollectionAsync(CancellationToken ct);

    Task AddAsync(string collectionId, IReadOnlyList<ChromaRecord> records, CancellationToken ct);

    /// <summary>Deletes every record whose <c>metadata.source</c> equals <paramref name="source"/>.</summary>
    Task DeleteBySourceAsync(string collectionId, string source, CancellationToken ct);

    /// <summary>Up to <paramref name="limit"/> chunks of one source document (used to sample documents for the profile).</summary>
    Task<IReadOnlyList<ChunkRecord>> GetBySourceAsync(string collectionId, string source, int limit, CancellationToken ct);

    /// <summary>Sets the collection's metadata (flat scalar values).</summary>
    Task UpdateCollectionMetadataAsync(string collectionId, IReadOnlyDictionary<string, object> metadata, CancellationToken ct);
}

/// <summary>
/// Thin typed client over the Chroma v2 REST API (works with Chroma Cloud and self-hosted Chroma).
/// The <c>x-chroma-token</c> header and base address are set when the HttpClient is registered.
/// </summary>
public sealed class ChromaClient(HttpClient http, IOptions<ChromaOptions> options) : IChromaClient
{
    /// <summary>Page size for listing metadata. Kept small to stay under Chroma Cloud result limits.</summary>
    internal const int PageSize = 250;

    private readonly ChromaOptions _opts = options.Value;

    private string DbPath =>
        $"api/v2/tenants/{Uri.EscapeDataString(_opts.TenantId)}/databases/{Uri.EscapeDataString(_opts.Database)}";

    private string CollectionPath(string collectionId) => $"{DbPath}/collections/{Uri.EscapeDataString(collectionId)}";

    public async Task<ChromaCollection?> GetCollectionAsync(CancellationToken ct)
    {
        EnsureConfigured();
        using var res = await SendAsync(() => http.GetAsync($"{DbPath}/collections/{Uri.EscapeDataString(_opts.CollectionName)}", ct));

        if (await IsNotFoundAsync(res, ct)) return null;
        await EnsureSuccessAsync(res, "get collection", ct);
        return await res.Content.ReadFromJsonAsync<ChromaCollection>(ct)
               ?? throw new ChromaException("Chroma returned an empty collection response.");
    }

    public async Task<int> CountAsync(string collectionId, CancellationToken ct)
    {
        using var res = await SendAsync(() => http.GetAsync($"{CollectionPath(collectionId)}/count", ct));
        await EnsureSuccessAsync(res, "count", ct);
        return await res.Content.ReadFromJsonAsync<int>(ct);
    }

    public async Task<IReadOnlyList<ChunkRecord>> QueryAsync(string collectionId, float[] embedding, int nResults, CancellationToken ct)
    {
        var body = new ChromaQueryRequest { QueryEmbeddings = [embedding], NResults = nResults };
        using var res = await SendAsync(() => http.PostAsJsonAsync($"{CollectionPath(collectionId)}/query", body, ct));
        await EnsureSuccessAsync(res, "query", ct);

        var data = await res.Content.ReadFromJsonAsync<ChromaQueryResponse>(ct);
        var ids = data?.Ids?.FirstOrDefault() ?? [];
        var docs = data?.Documents?.FirstOrDefault();
        var metas = data?.Metadatas?.FirstOrDefault();
        var dists = data?.Distances?.FirstOrDefault();

        return ids.Select((id, i) => new ChunkRecord(
                id,
                docs?.ElementAtOrDefault(i) ?? string.Empty,
                metas?.ElementAtOrDefault(i) ?? EmptyMetadata,
                dists?.ElementAtOrDefault(i)))
            .ToList();
    }

    public async Task<IReadOnlyList<ChunkRecord>> GetByDocumentFilterAsync(
        string collectionId, object whereDocument, int limit, CancellationToken ct)
    {
        var data = await GetAsync(collectionId, new ChromaGetRequest
        {
            WhereDocument = whereDocument,
            Limit = limit,
            Include = ["documents", "metadatas"]
        }, ct);

        var ids = data.Ids ?? [];
        return ids.Select((id, i) => new ChunkRecord(
                id,
                data.Documents?.ElementAtOrDefault(i) ?? string.Empty,
                data.Metadatas?.ElementAtOrDefault(i) ?? EmptyMetadata))
            .ToList();
    }

    public async Task<ChromaCollection> GetOrCreateCollectionAsync(CancellationToken ct)
    {
        EnsureConfigured();
        var body = new ChromaCreateCollectionRequest { Name = _opts.CollectionName };
        using var res = await SendAsync(() => http.PostAsJsonAsync($"{DbPath}/collections", body, ct));
        await EnsureSuccessAsync(res, "create collection", ct);
        return await res.Content.ReadFromJsonAsync<ChromaCollection>(ct)
               ?? throw new ChromaException("Chroma returned an empty collection response.");
    }

    public async Task<bool> DeleteCollectionAsync(CancellationToken ct)
    {
        EnsureConfigured();
        using var res = await SendAsync(() => http.DeleteAsync($"{DbPath}/collections/{Uri.EscapeDataString(_opts.CollectionName)}", ct));
        if (await IsNotFoundAsync(res, ct)) return false;
        await EnsureSuccessAsync(res, "delete collection", ct);
        return true;
    }

    public async Task AddAsync(string collectionId, IReadOnlyList<ChromaRecord> records, CancellationToken ct)
    {
        if (records.Count == 0) return;
        var body = new ChromaAddRequest
        {
            Ids = records.Select(r => r.Id).ToArray(),
            Embeddings = records.Select(r => r.Embedding).ToArray(),
            Documents = records.Select(r => r.Document).ToArray(),
            Metadatas = records.Select(r => r.Metadata).ToArray()
        };
        using var res = await SendAsync(() => http.PostAsJsonAsync($"{CollectionPath(collectionId)}/add", body, ct));
        await EnsureSuccessAsync(res, "add", ct);
    }

    public async Task DeleteBySourceAsync(string collectionId, string source, CancellationToken ct)
    {
        var body = new ChromaDeleteRequest
        {
            Where = new Dictionary<string, object>
            {
                ["source"] = new Dictionary<string, object> { ["$eq"] = source }
            }
        };
        using var res = await SendAsync(() => http.PostAsJsonAsync($"{CollectionPath(collectionId)}/delete", body, ct));
        await EnsureSuccessAsync(res, "delete", ct);
    }

    public async Task<IReadOnlyList<ChunkRecord>> GetBySourceAsync(string collectionId, string source, int limit, CancellationToken ct)
    {
        var data = await GetAsync(collectionId, new ChromaGetRequest
        {
            Where = new Dictionary<string, object>
            {
                ["source"] = new Dictionary<string, object> { ["$eq"] = source }
            },
            Limit = limit,
            Include = ["documents", "metadatas"]
        }, ct);

        var ids = data.Ids ?? [];
        return ids.Select((id, i) => new ChunkRecord(
                id,
                data.Documents?.ElementAtOrDefault(i) ?? string.Empty,
                data.Metadatas?.ElementAtOrDefault(i) ?? EmptyMetadata))
            .ToList();
    }

    public async Task UpdateCollectionMetadataAsync(
        string collectionId, IReadOnlyDictionary<string, object> metadata, CancellationToken ct)
    {
        var body = new ChromaUpdateCollectionRequest { NewMetadata = metadata };
        using var res = await SendAsync(() => http.PutAsJsonAsync(CollectionPath(collectionId), body, ct));
        await EnsureSuccessAsync(res, "update collection", ct);
    }

    public async Task<IReadOnlyList<string>> ListSourcesAsync(string collectionId, CancellationToken ct)
    {
        // Ordinal: Chroma's $eq is case-sensitive, so "A.pdf" and "a.pdf" are different documents
        var sources = new HashSet<string>(StringComparer.Ordinal);
        for (var offset = 0; ; offset += PageSize)
        {
            var page = await GetAsync(collectionId, new ChromaGetRequest
            {
                Limit = PageSize,
                Offset = offset,
                Include = ["metadatas"]
            }, ct);

            var metas = page.Metadatas ?? [];
            foreach (var m in metas)
            {
                if (m is not null && m.TryGetValue("source", out var s) && s.ValueKind == JsonValueKind.String
                    && s.GetString() is { Length: > 0 } name)
                {
                    sources.Add(name);
                }
            }

            if ((page.Ids?.Count ?? 0) < PageSize) break;
        }
        return sources.Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ─── Helpers ────────────────────────────────────────────────────────────

    private static readonly IReadOnlyDictionary<string, JsonElement> EmptyMetadata = new Dictionary<string, JsonElement>();

    private async Task<ChromaGetResponse> GetAsync(string collectionId, ChromaGetRequest body, CancellationToken ct)
    {
        using var res = await SendAsync(() => http.PostAsJsonAsync($"{CollectionPath(collectionId)}/get", body, ct));
        await EnsureSuccessAsync(res, "get", ct);
        return await res.Content.ReadFromJsonAsync<ChromaGetResponse>(ct) ?? new ChromaGetResponse();
    }

    private void EnsureConfigured()
    {
        if (!_opts.IsConfigured)
            throw new ConfigurationMissingException(
                "Chroma is not configured on the server. Set Chroma:ApiKey and Chroma:TenantId.");
    }

    /// <summary>Wraps network failures (DNS, TLS, timeout) as ChromaException.</summary>
    private static async Task<HttpResponseMessage> SendAsync(Func<Task<HttpResponseMessage>> send)
    {
        try
        {
            return await send();
        }
        catch (HttpRequestException ex)
        {
            throw new ChromaException("Could not reach Chroma.", null, ex);
        }
        catch (TaskCanceledException ex) when (!ex.CancellationToken.IsCancellationRequested)
        {
            throw new ChromaException("Chroma request timed out.", null, ex);
        }
    }

    /// <summary>Chroma returns 404 for a missing collection; some versions return 400 "does not exist".</summary>
    private static async Task<bool> IsNotFoundAsync(HttpResponseMessage res, CancellationToken ct)
    {
        if (res.StatusCode == HttpStatusCode.NotFound) return true;
        if (res.StatusCode != HttpStatusCode.BadRequest) return false;
        var text = await res.Content.ReadAsStringAsync(ct);
        return text.Contains("does not exist", StringComparison.OrdinalIgnoreCase)
               || text.Contains("NotFound", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage res, string operation, CancellationToken ct)
    {
        if (res.IsSuccessStatusCode) return;

        var status = (int)res.StatusCode;
        if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new ChromaException("Chroma rejected the server's credentials (check Chroma:ApiKey / TenantId / Database).", status);

        var body = await res.Content.ReadAsStringAsync(ct);
        if (body.Length > 300) body = body[..300];
        throw new ChromaException($"Chroma {operation} failed ({status}): {body}", status);
    }
}

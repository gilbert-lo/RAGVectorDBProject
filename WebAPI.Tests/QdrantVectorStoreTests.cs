using System.Net;
using System.Text;
using System.Text.Json;
using WebAPI.Errors;
using WebAPI.Options;
using WebAPI.Qdrant;

namespace WebAPI.Tests;

public class QdrantVectorStoreTests
{
    private const string Kb = "/collections/knowledge-base";
    private const string Meta = "/collections/knowledge-base__meta";
    private const string MetaPoint = Meta + "/points/" + QdrantVectorStore.MetadataPointId;

    private static readonly QdrantOptions Opts = new()
    {
        Url = "https://qdrant.test:6333",
        ApiKey = "test-key",
        CollectionName = "knowledge-base",
        VectorSize = 3072
    };

    /// <summary>Routes are "METHOD /path" (query string excluded). Unrouted requests get 404.</summary>
    private static (QdrantVectorStore store, Stub stub) Create(
        Dictionary<string, Func<HttpResponseMessage>> routes, QdrantOptions? opts = null)
    {
        var stub = new Stub(routes);
        var http = new HttpClient(stub) { BaseAddress = new Uri("https://qdrant.test:6333/") };
        return (new QdrantVectorStore(http, Microsoft.Extensions.Options.Options.Create(opts ?? Opts)), stub);
    }

    private static HttpResponseMessage Ok(string resultJson) => Json($$"""{"result":{{resultJson}},"status":"ok","time":0.001}""");

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage NotFound() =>
        Json("""{"status":{"error":"Not found: Collection `x` doesn't exist!"},"time":0}""", HttpStatusCode.NotFound);

    // ─── Collections ─────────────────────────────────────────────────────────

    [Fact]
    public async Task GetCollection_Missing_ReturnsNull()
    {
        var (store, _) = Create(new() { [$"GET {Kb}"] = NotFound });

        Assert.Null(await store.GetCollectionAsync(CancellationToken.None));
    }

    [Fact]
    public async Task GetCollection_ReadsMetadataFromSidecarPoint()
    {
        var (store, _) = Create(new()
        {
            [$"GET {Kb}"] = () => Ok("""{"status":"green","points_count":3}"""),
            [$"GET {MetaPoint}"] = () => Ok("""{"id":"00000000-0000-0000-0000-000000000001","payload":{"rag_profile_parts":1,"rag_profile_0":"{}"}}""")
        });

        var col = await store.GetCollectionAsync(CancellationToken.None);

        Assert.Equal("knowledge-base", col!.Id);
        Assert.Equal("knowledge-base", col.Name);
        Assert.Equal(1, col.Metadata!["rag_profile_parts"].GetInt32());
        Assert.Equal("{}", col.Metadata["rag_profile_0"].GetString());
    }

    [Fact]
    public async Task GetCollection_NoSidecar_HasNullMetadata()
    {
        var (store, _) = Create(new() { [$"GET {Kb}"] = () => Ok("{}") });

        var col = await store.GetCollectionAsync(CancellationToken.None);

        Assert.NotNull(col);
        Assert.Null(col.Metadata);
    }

    [Fact]
    public async Task GetCollection_NotConfigured_Throws()
    {
        var (store, stub) = Create(new(), new QdrantOptions());

        await Assert.ThrowsAsync<ConfigurationMissingException>(() => store.GetCollectionAsync(CancellationToken.None));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task GetCollection_Unauthorized_ThrowsVectorStoreExceptionWithStatus()
    {
        var (store, _) = Create(new() { [$"GET {Kb}"] = () => Json("Unauthorized", HttpStatusCode.Unauthorized) });

        var ex = await Assert.ThrowsAsync<VectorStoreException>(() => store.GetCollectionAsync(CancellationToken.None));
        Assert.Equal(401, ex.StatusCode);
        Assert.Contains("Qdrant:ApiKey", ex.Message);
    }

    [Fact]
    public async Task GetOrCreate_Missing_CreatesCosineCollectionAndPayloadIndexes()
    {
        var (store, stub) = Create(new()
        {
            [$"GET {Kb}"] = NotFound,
            [$"PUT {Kb}"] = () => Ok("true"),
            [$"PUT {Kb}/index"] = () => Ok("""{"operation_id":1,"status":"completed"}""")
        });

        var col = await store.GetOrCreateCollectionAsync(CancellationToken.None);

        Assert.Equal("knowledge-base", col.Id);
        using var create = JsonDocument.Parse(stub.Single("PUT", Kb).Body);
        var vectors = create.RootElement.GetProperty("vectors");
        Assert.Equal(3072, vectors.GetProperty("size").GetInt32());
        Assert.Equal("Cosine", vectors.GetProperty("distance").GetString());

        var indexes = stub.All("PUT", $"{Kb}/index");
        Assert.Equal(2, indexes.Count);
        Assert.All(indexes, r => Assert.Contains("wait=true", r.Query));

        using var source = JsonDocument.Parse(indexes[0].Body);
        Assert.Equal("source", source.RootElement.GetProperty("field_name").GetString());
        Assert.Equal("keyword", source.RootElement.GetProperty("field_schema").GetString());

        using var text = JsonDocument.Parse(indexes[1].Body);
        Assert.Equal("page_content", text.RootElement.GetProperty("field_name").GetString());
        var schema = text.RootElement.GetProperty("field_schema");
        Assert.Equal("text", schema.GetProperty("type").GetString());
        Assert.True(schema.GetProperty("lowercase").GetBoolean());
    }

    [Fact]
    public async Task GetOrCreate_Existing_DoesNotCreate()
    {
        var (store, stub) = Create(new() { [$"GET {Kb}"] = () => Ok("{}") });

        await store.GetOrCreateCollectionAsync(CancellationToken.None);

        Assert.DoesNotContain(stub.Requests, r => r.Method == "PUT");
    }

    [Fact]
    public async Task GetOrCreate_CreatedConcurrently_SkipsIndexes()
    {
        var (store, stub) = Create(new()
        {
            [$"GET {Kb}"] = NotFound,
            [$"PUT {Kb}"] = () => Json("""{"status":{"error":"already exists"}}""", HttpStatusCode.Conflict)
        });

        await store.GetOrCreateCollectionAsync(CancellationToken.None);

        Assert.Empty(stub.All("PUT", $"{Kb}/index"));
    }

    [Fact]
    public async Task DeleteCollection_DeletesMainAndSidecar_ReportsWhetherMainExisted()
    {
        var (store, stub) = Create(new()
        {
            [$"DELETE {Kb}"] = () => Ok("true"),
            [$"DELETE {Meta}"] = NotFound
        });

        Assert.True(await store.DeleteCollectionAsync(CancellationToken.None));
        Assert.Single(stub.All("DELETE", Meta));
    }

    [Fact]
    public async Task DeleteCollection_Missing_ReturnsFalse()
    {
        var (store, _) = Create(new()
        {
            [$"DELETE {Kb}"] = () => Ok("false"),
            [$"DELETE {Meta}"] = () => Ok("false")
        });

        Assert.False(await store.DeleteCollectionAsync(CancellationToken.None));
    }

    [Fact]
    public async Task UpdateMetadata_CreatesSidecarIfMissing_AndUpsertsFixedPoint()
    {
        var (store, stub) = Create(new()
        {
            [$"GET {Meta}"] = NotFound,
            [$"PUT {Meta}"] = () => Ok("true"),
            [$"PUT {Meta}/points"] = () => Ok("""{"operation_id":2,"status":"completed"}""")
        });

        await store.UpdateCollectionMetadataAsync("knowledge-base",
            new Dictionary<string, object> { ["rag_profile_parts"] = 1, ["rag_profile_0"] = "{\"d\":1}" }, CancellationToken.None);

        using var create = JsonDocument.Parse(stub.Single("PUT", Meta).Body);
        Assert.Equal(1, create.RootElement.GetProperty("vectors").GetProperty("size").GetInt32());

        var upsert = stub.Single("PUT", $"{Meta}/points");
        Assert.Contains("wait=true", upsert.Query);
        using var body = JsonDocument.Parse(upsert.Body);
        var point = body.RootElement.GetProperty("points")[0];
        Assert.Equal(QdrantVectorStore.MetadataPointId, point.GetProperty("id").GetString());
        Assert.Equal(1, point.GetProperty("payload").GetProperty("rag_profile_parts").GetInt32());
        Assert.Equal("{\"d\":1}", point.GetProperty("payload").GetProperty("rag_profile_0").GetString());
    }

    [Fact]
    public async Task UpdateMetadata_ExistingSidecar_DoesNotRecreate()
    {
        var (store, stub) = Create(new()
        {
            [$"GET {Meta}"] = () => Ok("{}"),
            [$"PUT {Meta}/points"] = () => Ok("{}")
        });

        await store.UpdateCollectionMetadataAsync("knowledge-base", new Dictionary<string, object> { ["rag_profile_parts"] = 0 }, CancellationToken.None);

        Assert.Empty(stub.All("PUT", Meta));
    }

    // ─── Points ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Add_UpsertsPoints_WithTextAndMetadataInPayload_AndWaits()
    {
        var (store, stub) = Create(new() { [$"PUT {Kb}/points"] = () => Ok("""{"operation_id":3,"status":"completed"}""") });
        var id = Guid.NewGuid().ToString();

        await store.AddAsync("knowledge-base",
            [new(id, [0.1f, 0.2f], "chunk text", new Dictionary<string, object> { ["source"] = "a.pdf", ["page"] = 2 })],
            CancellationToken.None);

        var req = stub.Single("PUT", $"{Kb}/points");
        Assert.Contains("wait=true", req.Query);
        using var body = JsonDocument.Parse(req.Body);
        var point = body.RootElement.GetProperty("points")[0];
        Assert.Equal(id, point.GetProperty("id").GetString());
        Assert.Equal(2, point.GetProperty("vector").GetArrayLength());
        var payload = point.GetProperty("payload");
        Assert.Equal("chunk text", payload.GetProperty("page_content").GetString());
        Assert.Equal("a.pdf", payload.GetProperty("source").GetString());
        Assert.Equal(2, payload.GetProperty("page").GetInt32());
    }

    [Fact]
    public async Task Add_Empty_SendsNothing()
    {
        var (store, stub) = Create(new());

        await store.AddAsync("knowledge-base", [], CancellationToken.None);

        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task Query_SplitsPayload_AndConvertsScoreToDistance()
    {
        var (store, stub) = Create(new()
        {
            [$"POST {Kb}/points/query"] = () => Ok("""
                {"points":[
                  {"id":"a","version":1,"score":0.9,"payload":{"page_content":"text a","source":"x.pdf","page":2}},
                  {"id":7,"version":1,"score":0.25,"payload":{"page_content":"text b"}}
                ]}
                """)
        });

        var result = await store.QueryAsync("knowledge-base", [0.5f, 0.5f], 2, CancellationToken.None);

        Assert.Equal(2, result.Count);
        Assert.Equal("text a", result[0].PageContent);
        Assert.Equal("x.pdf", result[0].Source);
        Assert.False(result[0].Metadata.ContainsKey("page_content"));
        Assert.Equal(2, result[0].Metadata["page"].GetInt32());
        Assert.Equal(0.1, result[0].Distance!.Value, 6);
        Assert.Equal("7", result[1].Id);
        Assert.Empty(result[1].Metadata);

        using var body = JsonDocument.Parse(stub.Single("POST", $"{Kb}/points/query").Body);
        Assert.Equal(2, body.RootElement.GetProperty("limit").GetInt32());
        Assert.Equal(2, body.RootElement.GetProperty("query").GetArrayLength());
        Assert.True(body.RootElement.GetProperty("with_payload").GetBoolean());
    }

    [Fact]
    public async Task KeywordSearch_SendsOneTextMatchPerTerm_AsShould()
    {
        var (store, stub) = Create(new()
        {
            [$"POST {Kb}/points/scroll"] = () => Ok("""
                {"points":[{"id":"k1","payload":{"page_content":"The deductible is $500","source":"auto.docx"}}],"next_page_offset":null}
                """)
        });

        var rows = await store.KeywordSearchAsync("knowledge-base", ["deductible", "collision"], 4, CancellationToken.None);

        var row = Assert.Single(rows);
        Assert.Equal("auto.docx", row.Source);
        Assert.Null(row.Distance);

        using var body = JsonDocument.Parse(stub.Single("POST", $"{Kb}/points/scroll").Body);
        var should = body.RootElement.GetProperty("filter").GetProperty("should");
        Assert.Equal(2, should.GetArrayLength());
        Assert.Equal("page_content", should[0].GetProperty("key").GetString());
        Assert.Equal("deductible", should[0].GetProperty("match").GetProperty("text").GetString());
        Assert.Equal("collision", should[1].GetProperty("match").GetProperty("text").GetString());
        Assert.Equal(4, body.RootElement.GetProperty("limit").GetInt32());
        Assert.False(body.RootElement.GetProperty("with_vector").GetBoolean());
    }

    [Fact]
    public async Task KeywordSearch_NoTerms_SendsNothing()
    {
        var (store, stub) = Create(new());

        Assert.Empty(await store.KeywordSearchAsync("knowledge-base", [], 4, CancellationToken.None));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task GetBySource_ScrollsWithSourceFilter()
    {
        var (store, stub) = Create(new()
        {
            [$"POST {Kb}/points/scroll"] = () => Ok("""{"points":[{"id":"s1","payload":{"page_content":"x","source":"a.pdf"}}]}""")
        });

        var rows = await store.GetBySourceAsync("knowledge-base", "a.pdf", 3, CancellationToken.None);

        Assert.Single(rows);
        using var body = JsonDocument.Parse(stub.Single("POST", $"{Kb}/points/scroll").Body);
        var must = body.RootElement.GetProperty("filter").GetProperty("must")[0];
        Assert.Equal("source", must.GetProperty("key").GetString());
        Assert.Equal("a.pdf", must.GetProperty("match").GetProperty("value").GetString());
        Assert.Equal(3, body.RootElement.GetProperty("limit").GetInt32());
    }

    [Fact]
    public async Task DeleteBySource_PostsSourceFilter_AndWaits()
    {
        var (store, stub) = Create(new() { [$"POST {Kb}/points/delete"] = () => Ok("""{"operation_id":4,"status":"completed"}""") });

        await store.DeleteBySourceAsync("knowledge-base", "Old File.pdf", CancellationToken.None);

        var req = stub.Single("POST", $"{Kb}/points/delete");
        Assert.Contains("wait=true", req.Query);
        using var body = JsonDocument.Parse(req.Body);
        Assert.Equal("Old File.pdf",
            body.RootElement.GetProperty("filter").GetProperty("must")[0].GetProperty("match").GetProperty("value").GetString());
    }

    [Fact]
    public async Task Count_IsExact()
    {
        var (store, stub) = Create(new() { [$"POST {Kb}/points/count"] = () => Ok("""{"count":75}""") });

        Assert.Equal(75, await store.CountAsync("knowledge-base", CancellationToken.None));
        using var body = JsonDocument.Parse(stub.Single("POST", $"{Kb}/points/count").Body);
        Assert.True(body.RootElement.GetProperty("exact").GetBoolean());
    }

    [Fact]
    public async Task ListSources_UsesFacet_SortedIgnoringCase_SkippingDeletedValues()
    {
        // Real Qdrant 1.20 response shape: a deleted document stays in an exact facet with count 0
        var (store, stub) = Create(new()
        {
            [$"POST {Kb}/facet"] = () => Ok("""
                {"hits":[{"value":"b.docx","count":9},{"value":"A.pdf","count":3},{"value":"","count":1},{"value":"deleted.txt","count":0}]}
                """)
        });

        var sources = await store.ListSourcesAsync("knowledge-base", CancellationToken.None);

        Assert.Equal(["A.pdf", "b.docx"], sources);
        using var body = JsonDocument.Parse(stub.Single("POST", $"{Kb}/facet").Body);
        Assert.Equal("source", body.RootElement.GetProperty("key").GetString());
        Assert.Equal(QdrantVectorStore.MaxFacetValues, body.RootElement.GetProperty("limit").GetInt32());
    }

    [Fact]
    public async Task ServerError_ThrowsVectorStoreException_WithStatusAndBody()
    {
        var (store, _) = Create(new()
        {
            [$"POST {Kb}/points/scroll"] = () => Json("""{"status":{"error":"Bad request: Index required but not found for \"page_content\""}}""", HttpStatusCode.BadRequest)
        });

        var ex = await Assert.ThrowsAsync<VectorStoreException>(() =>
            store.KeywordSearchAsync("knowledge-base", ["x"], 4, CancellationToken.None));

        Assert.Equal(400, ex.StatusCode);
        Assert.Contains("Index required", ex.Message);
    }

    [Fact]
    public async Task NetworkFailure_ThrowsVectorStoreException()
    {
        var (store, _) = Create(new() { [$"GET {Kb}"] = () => throw new HttpRequestException("DNS failure") });

        var ex = await Assert.ThrowsAsync<VectorStoreException>(() => store.GetCollectionAsync(CancellationToken.None));
        Assert.Contains("Could not reach Qdrant", ex.Message);
    }

    // ─── Stub ────────────────────────────────────────────────────────────────

    internal sealed record Captured(string Method, string Path, string Query, string Body);

    internal sealed class Stub(Dictionary<string, Func<HttpResponseMessage>> routes) : HttpMessageHandler
    {
        public List<Captured> Requests { get; } = [];

        public List<Captured> All(string method, string path) =>
            Requests.Where(r => r.Method == method && r.Path == path).ToList();

        public Captured Single(string method, string path) => Assert.Single(All(method, path));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
            var uri = request.RequestUri!;
            Requests.Add(new Captured(request.Method.Method, uri.AbsolutePath, uri.Query, body));
            return routes.TryGetValue($"{request.Method.Method} {uri.AbsolutePath}", out var respond)
                ? respond()
                : NotFound();
        }
    }
}

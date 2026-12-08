using System.Net;
using System.Text;
using System.Text.Json;
using WebAPI.Chroma;
using WebAPI.VectorStore;
using WebAPI.Errors;
using WebAPI.Options;

namespace WebAPI.Tests;

public class ChromaClientTests
{
    private static readonly ChromaOptions Opts = new()
    {
        BaseUrl = "https://chroma.test",
        ApiKey = "test-key",
        TenantId = "tenant-1",
        Database = "Development",
        CollectionName = "knowledge-base"
    };

    private static (ChromaClient client, StubHandler handler) Create(Func<HttpRequestMessage, string, HttpResponseMessage> respond, ChromaOptions? opts = null)
    {
        var handler = new StubHandler(respond);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://chroma.test/") };
        return (new ChromaClient(http, Microsoft.Extensions.Options.Options.Create(opts ?? Opts)), handler);
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task GetCollection_UsesTenantDatabaseAndName()
    {
        var (client, handler) = Create((_, _) => Json("""{"id":"abc","name":"knowledge-base"}"""));

        var col = await client.GetCollectionAsync(CancellationToken.None);

        Assert.Equal("abc", col!.Id);
        Assert.Equal("/api/v2/tenants/tenant-1/databases/Development/collections/knowledge-base",
            handler.Requests.Single().Path);
    }

    [Fact]
    public async Task GetCollection_ReturnsNullOn404()
    {
        var (client, _) = Create((_, _) => Json("""{"error":"NotFoundError"}""", HttpStatusCode.NotFound));

        Assert.Null(await client.GetCollectionAsync(CancellationToken.None));
    }

    [Fact]
    public async Task GetCollection_Unauthorized_ThrowsVectorStoreExceptionWithStatus()
    {
        var (client, _) = Create((_, _) => Json("{}", HttpStatusCode.Unauthorized));

        var ex = await Assert.ThrowsAsync<VectorStoreException>(() => client.GetCollectionAsync(CancellationToken.None));
        Assert.Equal(401, ex.StatusCode);
    }

    [Fact]
    public async Task GetCollection_NotConfigured_Throws()
    {
        var (client, _) = Create((_, _) => Json("{}"), new ChromaOptions());

        await Assert.ThrowsAsync<ConfigurationMissingException>(() => client.GetCollectionAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Query_ParsesFirstResultRow()
    {
        var (client, handler) = Create((_, _) => Json("""
            {"ids":[["a","b"]],
             "documents":[["text a","text b"]],
             "metadatas":[[{"source":"x.pdf","page":2},null]],
             "distances":[[0.1,0.4]]}
            """));

        var result = await client.QueryAsync("col-1", [0.5f], 2, CancellationToken.None);

        Assert.Equal(2, result.Count);
        Assert.Equal("x.pdf", result[0].Source);
        Assert.Equal(0.4, result[1].Distance);
        Assert.Empty(result[1].Metadata);

        using var body = JsonDocument.Parse(handler.Requests.Single().Body);
        Assert.Equal(2, body.RootElement.GetProperty("n_results").GetInt32());
        Assert.EndsWith("/collections/col-1/query", handler.Requests.Single().Path);
    }

    [Fact]
    public async Task GetByDocumentFilter_SendsFilterAndLimit_AndParsesRows()
    {
        var (client, handler) = Create((_, _) => Json("""{"ids":["a"],"documents":["text a"],"metadatas":[{"source":"x.pdf"}]}"""));

        var rows = await client.GetByDocumentFilterAsync("col-1", WhereDocument.ContainsAny(["home", "Home"]), 5, CancellationToken.None);

        Assert.Equal("x.pdf", Assert.Single(rows).Source);
        using var body = JsonDocument.Parse(handler.Requests.Single().Body);
        var or = body.RootElement.GetProperty("where_document").GetProperty("$or");
        Assert.Equal("Home", or[1].GetProperty("$contains").GetString());
        Assert.Equal(5, body.RootElement.GetProperty("limit").GetInt32());
        Assert.False(body.RootElement.TryGetProperty("where", out _));
        Assert.EndsWith("/collections/col-1/get", handler.Requests.Single().Path);
    }

    [Fact]
    public async Task GetByDocumentFilter_QuotaError_ThrowsVectorStoreExceptionWithStatus()
    {
        var (client, _) = Create((_, _) => Json(
            """{"error":"ChromaError","message":"Quota exceeded: 'Number of where document predicates'"}""",
            HttpStatusCode.UnprocessableEntity));

        var ex = await Assert.ThrowsAsync<VectorStoreException>(() =>
            client.GetByDocumentFilterAsync("col-1", WhereDocument.Regex("(?i)x"), 5, CancellationToken.None));

        Assert.Equal(422, ex.StatusCode);
        Assert.Contains("Quota exceeded", ex.Message);
    }

    [Fact]
    public void WhereDocument_SingleNeedle_HasNoOr()
    {
        Assert.Equal("""{"$contains":"home"}""", JsonSerializer.Serialize(WhereDocument.ContainsAny(["home"])));
    }

    [Fact]
    public void WhereDocument_Regex_IsOnePredicate()
    {
        Assert.Equal("""{"$regex":"(?i)(?:a|b)"}""", JsonSerializer.Serialize(WhereDocument.Regex("(?i)(?:a|b)")));
    }

    [Fact]
    public async Task ListSources_PagesUntilShortPage_AndDeduplicates()
    {
        var page = 0;
        var (client, handler) = Create((_, _) =>
        {
            page++;
            var count = page == 1 ? ChromaClient.PageSize : 3;
            var ids = string.Join(",", Enumerable.Range(0, count).Select(i => $"\"{page}-{i}\""));
            var metas = string.Join(",", Enumerable.Range(0, count).Select(i => $$"""{"source":"{{(i % 2 == 0 ? "a.pdf" : "b.docx")}}"}"""));
            return Json($$"""{"ids":[{{ids}}],"metadatas":[{{metas}}]}""");
        });

        var sources = await client.ListSourcesAsync("col-1", CancellationToken.None);

        Assert.Equal(["a.pdf", "b.docx"], sources);
        Assert.Equal(2, handler.Requests.Count);
        using var second = JsonDocument.Parse(handler.Requests[1].Body);
        Assert.Equal(ChromaClient.PageSize, second.RootElement.GetProperty("offset").GetInt32());
    }

    internal sealed record CapturedRequest(string Path, string Body);

    internal sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
            Requests.Add(new CapturedRequest(request.RequestUri!.AbsolutePath, body));
            return respond(request, body);
        }
    }
}

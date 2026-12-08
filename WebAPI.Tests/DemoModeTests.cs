using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WebAPI.VectorStore;
using WebAPI.Demo;
using WebAPI.Endpoints;
using WebAPI.Options;
using WebAPI.Services;

namespace WebAPI.Tests;

public class DemoModeTests
{
    /// <summary>The app with Demo:Enabled=true, small limits, and fake Chroma/OpenAI.</summary>
    private sealed class DemoFactory(int perMinute = 3, int perDay = 100, int total = 1000, bool demo = true)
        : WebApplicationFactory<Program>
    {
        public InMemoryVectorStore Chroma { get; } = new InMemoryVectorStore().WithExisting(("home.docx", "The home deductible is $1,000."));
        public FakeChat Chat { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("OpenAI:ApiKey", "test");
            builder.UseSetting("Chroma:ApiKey", "test");
            builder.UseSetting("Chroma:TenantId", "test");
            builder.UseSetting("Demo:Enabled", demo ? "true" : "false");
            builder.UseSetting("Demo:QueriesPerMinutePerVisitor", perMinute.ToString());
            builder.UseSetting("Demo:QueriesPerDayPerVisitor", perDay.ToString());
            builder.UseSetting("Demo:QueriesPerDayTotal", total.ToString());
            builder.UseSetting("Demo:MaxQuestionLength", "100");
            builder.UseSetting("Demo:MaxK", "4");

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IVectorStore>();
                services.AddSingleton<IVectorStore>(Chroma);
                services.RemoveAll<IEmbeddingService>();
                services.AddSingleton<IEmbeddingService, FakeEmbeddings>();
                services.RemoveAll<IChatService>();
                services.AddSingleton<IChatService>(Chat);
            });
        }
    }

    private static Task<HttpResponseMessage> Ask(HttpClient client, string question = "What is the deductible?", int k = 8) =>
        client.PostAsJsonAsync("/api/query", new { question, k });

    // ─── Read-only ───────────────────────────────────────────────────────────

    public static TheoryData<string, string> WriteEndpoints() => new()
    {
        { "POST", "/api/documents" },
        { "POST", "/api/sessions/abc/chunks/preview" },
        { "POST", "/api/sessions/abc/chunks" },
        { "POST", "/api/collection/ingest" },
        { "POST", "/api/collection/profile" },
        { "DELETE", "/api/collection/sources?source=home.docx" },
        { "DELETE", "/api/collection" }
    };

    [Theory]
    [MemberData(nameof(WriteEndpoints))]
    public async Task WriteEndpoints_Return403_AndChangeNothing(string method, string url)
    {
        using var factory = new DemoFactory();
        var client = factory.CreateClient();
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method == "POST")
            request.Content = url == "/api/documents"
                ? new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes("x")), "files", "a.txt" } }
                : JsonContent.Create(new { sessionId = "abc", mode = "replace", chunkSize = 500, chunkOverlap = 50 });

        var res = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        var problem = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("read-only demo", problem.GetProperty("detail").GetString());
        Assert.Single(factory.Chroma.Records); // nothing deleted or added
        Assert.DoesNotContain(factory.Chroma.Log, l => l.StartsWith("delete") || l.StartsWith("add") || l == "update-metadata");
    }

    [Fact]
    public async Task ReadEndpoints_StillWork()
    {
        using var factory = new DemoFactory();
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/collection")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Ask(client)).StatusCode);
    }

    [Fact]
    public async Task Health_ReportsDemoAndLimits()
    {
        using var factory = new DemoFactory(perDay: 42);
        var demo = (await factory.CreateClient().GetFromJsonAsync<JsonElement>("/api/health")).GetProperty("demo");

        Assert.True(demo.GetProperty("enabled").GetBoolean());
        Assert.Equal(100, demo.GetProperty("maxQuestionLength").GetInt32());
        Assert.Equal(4, demo.GetProperty("maxK").GetInt32());
        Assert.Equal(42, demo.GetProperty("queriesPerDayPerVisitor").GetInt32());
    }

    // ─── Limits ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Questions_AreRateLimitedPerVisitor_WithFriendly429()
    {
        using var factory = new DemoFactory(perMinute: 3);
        var client = factory.CreateClient();

        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await Ask(client)).StatusCode);
        var limited = await Ask(client);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.RetryAfter is not null || limited.Headers.Contains("Retry-After"));
        var problem = await limited.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("Too many questions", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task GlobalDailyCap_StopsQuestions()
    {
        using var factory = new DemoFactory(perMinute: 100, total: 2);
        var client = factory.CreateClient();

        await Ask(client);
        await Ask(client);
        var limited = await Ask(client);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        var problem = await limited.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("question limit has been reached", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task OtherEndpoints_AreNotCountedOrLimited()
    {
        using var factory = new DemoFactory(perMinute: 1);
        var client = factory.CreateClient();

        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Ask(client)).StatusCode);
    }

    [Fact]
    public async Task DemoQuestionLengthLimit_Applies()
    {
        using var factory = new DemoFactory();

        var res = await Ask(factory.CreateClient(), new string('a', 150));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("100 characters", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task DemoOff_NoLimitsAndWritesAllowed()
    {
        using var factory = new DemoFactory(perMinute: 1, demo: false);
        var client = factory.CreateClient();

        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await Ask(client)).StatusCode);
        Assert.False((await client.GetFromJsonAsync<JsonElement>("/api/health")).GetProperty("demo").GetProperty("enabled").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/collection")).StatusCode);
    }

    // ─── Units ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("2001:db8:1234:5678:aaaa:bbbb:cccc:dddd", "2001:db8:1234:5678::/64")]
    [InlineData("2001:db8:1234:5678:1:2:3:4", "2001:db8:1234:5678::/64")]
    public void VisitorKey_GroupsIPv6By64(string ip, string expected)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(ip);

        Assert.Equal(expected, DemoRateLimits.VisitorKey(context));
    }

    [Fact]
    public void ResolveAnswerModel_DemoUsesCheaperModelAndLowerCap()
    {
        var openAi = new OpenAIOptions { ChatModel = "gpt-4o", MaxOutputTokens = 1024 };

        Assert.Equal(("gpt-4o", 1024), OpenAIChatService.ResolveAnswerModel(openAi, new DemoOptions { Enabled = false }));
        Assert.Equal(("gpt-4o-mini", 600), OpenAIChatService.ResolveAnswerModel(openAi, new DemoOptions { Enabled = true }));
    }

    [Fact]
    public void QueryLimits_DemoTightensButNeverLoosens()
    {
        var rag = new RagOptions { MaxQuestionLength = 300, MaxK = 20 };

        Assert.Equal((300, 20), ApiEndpoints.QueryLimits(rag, new DemoOptions { Enabled = false }));
        Assert.Equal((300, 8), ApiEndpoints.QueryLimits(rag, new DemoOptions { Enabled = true, MaxQuestionLength = 500, MaxK = 8 }));
    }
}

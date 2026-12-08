using System.Text.Json;
using Microsoft.Extensions.Options;
using WebAPI.VectorStore;
using WebAPI.Errors;
using WebAPI.Options;
using WebAPI.Services;

namespace WebAPI.Endpoints;

/// <summary>An earlier message sent by the browser. Role is "user" or "assistant".</summary>
public sealed record HistoryMessage(string? Role, string? Content);

/// <param name="History">Earlier turns, oldest first (optional). The server keeps only the most recent ones.</param>
public sealed record QueryRequest(string? Question, int? K, IReadOnlyList<HistoryMessage>? History = null);

public sealed record ContextDocument(string PageContent, IReadOnlyDictionary<string, JsonElement> Metadata);

/// <param name="StandaloneQuestion">The question used for search: the follow-up rewritten with the conversation, or the original.</param>
public sealed record QueryResponse(string Answer, string StandaloneQuestion, IReadOnlyList<ContextDocument> Context);

/// <param name="Profile">Generated description, key terms and suggested questions; null until generated.</param>
public sealed record CollectionInfo(string Name, bool Exists, int Count, IReadOnlyList<string> Sources, KnowledgeBaseProfile? Profile);

public sealed record HealthResponse(string Status, OpenAIHealth OpenAi, ChromaHealth Chroma, DemoHealth Demo);
public sealed record OpenAIHealth(bool Configured);
public sealed record ChromaHealth(bool Configured, string Status, string Database, string Collection, bool CollectionExists, string? Message);

/// <summary>Lets the frontend adapt (read-only UI, limits) without a separate build.</summary>
public sealed record DemoHealth(bool Enabled, int MaxQuestionLength, int MaxK, int QueriesPerDayPerVisitor);

public static class ApiEndpoints
{
    public static IEndpointRouteBuilder MapRagApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/health", GetHealthAsync);
        api.MapGet("/collection", GetCollectionAsync);
        api.MapPost("/query", QueryAsync);
        api.MapIngestionEndpoints();

        // Unknown /api routes must 404 instead of falling through to the SPA's index.html.
        api.MapFallback(() => Results.Problem(statusCode: 404, title: "Not found"));

        return app;
    }

    /// <summary>
    /// Reports whether OpenAI/Chroma are configured and Chroma is reachable with the server's credentials.
    /// Only booleans and status strings — never the keys.
    /// </summary>
    internal static async Task<HealthResponse> GetHealthAsync(
        IVectorStore vectorStore, IOptions<OpenAIOptions> openAi, IOptions<ChromaOptions> chromaOpts,
        IOptions<RagOptions> ragOpts, IOptions<DemoOptions> demoOpts, CancellationToken ct)
    {
        var c = chromaOpts.Value;
        ChromaHealth chromaHealth;

        if (!c.IsConfigured)
        {
            chromaHealth = new ChromaHealth(false, "not-configured", c.Database, c.CollectionName, false,
                "Chroma:ApiKey and Chroma:TenantId are not set on the server.");
        }
        else
        {
            try
            {
                // Looking up the collection checks connectivity, credentials, tenant and database in one call.
                var collection = await vectorStore.GetCollectionAsync(ct);
                chromaHealth = new ChromaHealth(true, "connected", c.Database, c.CollectionName, collection is not null, null);
            }
            catch (VectorStoreException ex)
            {
                var status = ex.StatusCode is 401 or 403 ? "unauthorized" : "disconnected";
                chromaHealth = new ChromaHealth(true, status, c.Database, c.CollectionName, false, ex.Message);
            }
        }

        var ok = openAi.Value.IsConfigured && chromaHealth.Status == "connected";
        var (maxQuestion, maxK) = QueryLimits(ragOpts.Value, demoOpts.Value);
        var demo = demoOpts.Value;
        return new HealthResponse(ok ? "ok" : "degraded", new OpenAIHealth(openAi.Value.IsConfigured), chromaHealth,
            new DemoHealth(demo.Enabled, maxQuestion, maxK, demo.Enabled ? demo.QueriesPerDayPerVisitor : 0));
    }

    /// <summary>Question length and k limits; demo mode tightens them.</summary>
    internal static (int MaxQuestionLength, int MaxK) QueryLimits(RagOptions rag, DemoOptions demo) =>
        demo.Enabled
            ? (Math.Min(rag.MaxQuestionLength, demo.MaxQuestionLength), Math.Min(rag.MaxK, demo.MaxK))
            : (rag.MaxQuestionLength, rag.MaxK);

    internal static async Task<CollectionInfo> GetCollectionAsync(
        IVectorStore vectorStore, IOptions<ChromaOptions> chromaOpts, CancellationToken ct)
    {
        var name = chromaOpts.Value.CollectionName;
        var collection = await vectorStore.GetCollectionAsync(ct);
        if (collection is null) return new CollectionInfo(name, false, 0, [], null);

        var countTask = vectorStore.CountAsync(collection.Id, ct);
        var sources = await vectorStore.ListSourcesAsync(collection.Id, ct);
        // The stored profile doesn't include the document list (metadata size limits); it's the collection's sources
        var profile = ProfileService.FromCollection(collection) is { } p ? p with { Documents = sources } : null;
        return new CollectionInfo(name, true, await countTask, sources, profile);
    }

    internal static async Task<IResult> QueryAsync(
        QueryRequest request, IRagService rag, IOptions<RagOptions> ragOpts, IOptions<DemoOptions> demoOpts, CancellationToken ct)
    {
        var o = ragOpts.Value;
        var (maxQuestion, maxK) = QueryLimits(o, demoOpts.Value);
        var question = request.Question?.Trim() ?? string.Empty;

        if (question.Length == 0)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["question"] = ["A question is required."] });
        if (question.Length > maxQuestion)
            return Results.ValidationProblem(new Dictionary<string, string[]>
                { ["question"] = [$"Questions are limited to {maxQuestion} characters."] });

        var k = Math.Clamp(request.K ?? o.DefaultK, 1, maxK);
        // Invalid roles / empty messages are dropped and the list is trimmed in RagService.PrepareHistory
        var history = (request.History ?? [])
            .Select(h => new ChatTurn(h.Role ?? string.Empty, h.Content ?? string.Empty))
            .ToList();
        var result = await rag.AskAsync(question, history, k, ct);

        return Results.Ok(new QueryResponse(
            result.Answer,
            result.StandaloneQuestion,
            result.Context.Select(c => new ContextDocument(c.PageContent, c.Metadata)).ToList()));
    }
}

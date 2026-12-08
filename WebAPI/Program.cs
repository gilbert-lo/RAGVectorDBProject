using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using WebAPI.Chroma;
using WebAPI.VectorStore;
using WebAPI.Demo;
using WebAPI.Ingestion;
using WebAPI.Endpoints;
using WebAPI.Errors;
using WebAPI.Options;
using WebAPI.Services;

var builder = WebApplication.CreateBuilder(args);

// ─── Configuration ──────────────────────────────────────────────────────────
// Secrets come from user-secrets (Development) or environment variables, e.g. OpenAI__ApiKey.
builder.Services.Configure<OpenAIOptions>(builder.Configuration.GetSection(OpenAIOptions.Section));
builder.Services.Configure<ChromaOptions>(builder.Configuration.GetSection(ChromaOptions.Section));
builder.Services.Configure<RagOptions>(builder.Configuration.GetSection(RagOptions.Section));
builder.Services.Configure<IngestionOptions>(builder.Configuration.GetSection(IngestionOptions.Section));
builder.Services.Configure<DemoOptions>(builder.Configuration.GetSection(DemoOptions.Section));

// ─── Demo mode: rate limits for questions (no limits when Demo:Enabled is false) ─
var demoOptions = builder.Configuration.GetSection(DemoOptions.Section).Get<DemoOptions>() ?? new DemoOptions();
builder.Services.AddRateLimiter(o =>
{
    o.GlobalLimiter = DemoRateLimits.Create(demoOptions);
    o.OnRejected = DemoRateLimits.OnRejectedAsync;
});

// ─── Upload size limit (Kestrel when self-hosted/Docker, IIS when in-process) ─
var maxUploadBytes = builder.Configuration.GetSection(IngestionOptions.Section).Get<IngestionOptions>()?.MaxUploadBytes
                     ?? new IngestionOptions().MaxUploadBytes;
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = maxUploadBytes);
builder.Services.Configure<IISServerOptions>(o => o.MaxRequestBodySize = maxUploadBytes);
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = maxUploadBytes);

// ─── Errors → ProblemDetails ────────────────────────────────────────────────
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();

// ─── Chroma (typed HttpClient) ──────────────────────────────────────────────
builder.Services.AddHttpClient<IVectorStore, ChromaClient>((sp, http) =>
{
    var opts = sp.GetRequiredService<IOptions<ChromaOptions>>().Value;
    http.BaseAddress = new Uri(opts.BaseUrl.TrimEnd('/') + "/");
    http.Timeout = TimeSpan.FromSeconds(60);
    if (!string.IsNullOrWhiteSpace(opts.ApiKey))
        http.DefaultRequestHeaders.Add("x-chroma-token", opts.ApiKey);
});

// ─── OpenAI + RAG ───────────────────────────────────────────────────────────
builder.Services.AddSingleton<IEmbeddingService, OpenAIEmbeddingService>();
builder.Services.AddSingleton<IChatService, OpenAIChatService>();
builder.Services.AddSingleton<KeywordSearchState>();
builder.Services.AddScoped<IRetriever, HybridRetriever>();
builder.Services.AddScoped<IRagService, RagService>();
builder.Services.AddSingleton<ProfileCache>();
builder.Services.AddScoped<IProfileService, ProfileService>();

// ─── Ingestion ──────────────────────────────────────────────────────────────
builder.Services.AddSingleton<IDocumentLoader, DocumentLoader>();
builder.Services.AddSingleton<ISessionStore, MemorySessionStore>();
builder.Services.AddSingleton<CollectionWriteLock>();
builder.Services.AddScoped<IIngestionService, IngestionService>();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

// Same-origin hosting: the built Vue app lives in wwwroot (empty during development,
// where Vite serves the frontend and proxies /api here).
// Caching: Vite's /assets files have content hashes in their names, so they can be cached forever;
// index.html must always be re-checked so users get new deployments straight away.
var staticFiles = new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        var headers = ctx.Context.Response.Headers;
        if (ctx.Context.Request.Path.StartsWithSegments("/assets"))
            headers.CacheControl = "public, max-age=31536000, immutable";
        else if (ctx.File.Name.Equals("index.html", StringComparison.OrdinalIgnoreCase))
            headers.CacheControl = "no-cache";
    }
};
app.UseDefaultFiles();
app.UseStaticFiles(staticFiles);

app.UseRateLimiter();

app.MapRagApi();

// Vue Router deep links (/query, /embed…) get index.html.
app.MapFallbackToFile("index.html", staticFiles);

app.Run();

/// <summary>Exposed for integration tests.</summary>
public partial class Program;

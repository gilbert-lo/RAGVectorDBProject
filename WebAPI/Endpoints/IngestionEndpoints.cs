using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using WebAPI.VectorStore;
using WebAPI.Demo;
using WebAPI.Errors;
using WebAPI.Ingestion;
using WebAPI.Options;
using WebAPI.Services;

namespace WebAPI.Endpoints;

public sealed record DocumentDto(string PageContent, IReadOnlyDictionary<string, object> Metadata);

public sealed record UploadResponse(string SessionId, IReadOnlyList<DocumentDto> Documents, IReadOnlyList<LoadedFile> Files);

public sealed record ChunkRequest(int ChunkSize, int ChunkOverlap);

public sealed record ChunkResponse(int TotalChunks, int AvgChunkSize, IReadOnlyList<DocumentDto> Chunks);

public sealed record IngestRequest(string? SessionId, string? Mode);

public static class IngestionEndpoints
{
    private const int PreviewCount = 5;

    /// <summary>
    /// Everything here uploads, changes or deletes data, so every endpoint gets <see cref="DemoReadOnlyFilter"/>:
    /// in demo mode they all return 403.
    /// </summary>
    public static RouteGroupBuilder MapIngestionEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/documents", UploadAsync).AddEndpointFilter<DemoReadOnlyFilter>();
        api.MapPost("/sessions/{sessionId}/chunks/preview", PreviewChunks).AddEndpointFilter<DemoReadOnlyFilter>();
        api.MapPost("/sessions/{sessionId}/chunks", CreateChunks).AddEndpointFilter<DemoReadOnlyFilter>();
        api.MapPost("/collection/ingest", IngestAsync).AddEndpointFilter<DemoReadOnlyFilter>();
        api.MapPost("/collection/profile", RegenerateProfileAsync).AddEndpointFilter<DemoReadOnlyFilter>();
        api.MapDelete("/collection/sources", DeleteSourceAsync).AddEndpointFilter<DemoReadOnlyFilter>();
        api.MapDelete("/collection", DeleteCollectionAsync).AddEndpointFilter<DemoReadOnlyFilter>();
        return api;
    }

    // ─── Stage 1: upload + parse ──────────────────────────────────────────────

    /// <summary>
    /// Multipart upload (field name "files"). Parses every file and opens an ingestion session.
    /// The form is read manually (no antiforgery needed: same-origin app without cookie auth).
    /// </summary>
    internal static async Task<IResult> UploadAsync(
        HttpRequest request, IDocumentLoader loader, ISessionStore sessions, IOptions<IngestionOptions> options,
        CancellationToken ct)
    {
        if (!request.HasFormContentType)
            throw new InvalidRequestException("Expected a multipart/form-data upload.");

        var form = await request.ReadFormAsync(ct);
        var files = form.Files;
        var opts = options.Value;

        if (files.Count == 0) throw new InvalidRequestException("No files were uploaded.");
        if (files.Count > opts.MaxFiles) throw new InvalidRequestException($"Upload at most {opts.MaxFiles} files at a time.");

        var unsupported = files.Where(f => DocumentLoader.GetFileType(f.FileName) is null)
            .Select(f => $"\"{Path.GetFileName(f.FileName)}\" is unsupported. Accepted: PDF, DOCX, TXT.")
            .ToList();
        if (unsupported.Count > 0) throw new InvalidRequestException(string.Join("\n", unsupported));

        var allPages = new List<DocumentPage>();
        var infos = new List<LoadedFile>();
        foreach (var file in files)
        {
            await using var stream = file.OpenReadStream();
            var (pages, info) = await loader.LoadAsync(file.FileName, stream, file.Length, ct);
            allPages.AddRange(pages);
            infos.Add(info);
        }

        if (allPages.Count == 0)
            throw new InvalidRequestException(
                "No text could be extracted from the uploaded files. Scanned PDFs need OCR before they can be used.");

        var session = sessions.Create(allPages, infos);
        return Results.Ok(new UploadResponse(session.Id, allPages.Select(ToDto).ToList(), infos));
    }

    // ─── Stage 2: chunking ───────────────────────────────────────────────────

    /// <summary>Chunk with the given settings and return the first few, without saving anything.</summary>
    internal static ChunkResponse PreviewChunks(
        string sessionId, ChunkRequest request, ISessionStore sessions, IOptions<IngestionOptions> options)
    {
        var session = sessions.Get(sessionId);
        var chunks = Split(session, request, options.Value);
        return new ChunkResponse(chunks.Count, AverageLength(chunks), chunks.Take(PreviewCount).Select(ToDto).ToList());
    }

    /// <summary>Chunk with the given settings and save the chunks in the session, ready to embed.</summary>
    internal static ChunkResponse CreateChunks(
        string sessionId, ChunkRequest request, ISessionStore sessions, IOptions<IngestionOptions> options)
    {
        var session = sessions.Get(sessionId);
        var chunks = Split(session, request, options.Value);
        session.Chunks = chunks;
        sessions.Update(session);
        return new ChunkResponse(chunks.Count, AverageLength(chunks), chunks.Select(ToDto).ToList());
    }

    private static IReadOnlyList<TextChunk> Split(IngestionSession session, ChunkRequest request, IngestionOptions opts)
    {
        if (request.ChunkSize < opts.MinChunkSize || request.ChunkSize > opts.MaxChunkSize)
            throw new InvalidRequestException($"Chunk size must be between {opts.MinChunkSize} and {opts.MaxChunkSize}.");

        return new RecursiveCharacterTextSplitter(request.ChunkSize, request.ChunkOverlap).SplitDocuments(session.Documents);
    }

    // ─── Stage 3: embed + store, streamed as Server-Sent Events ──────────────

    /// <summary>
    /// Embeds the session's chunks into the vector store, then regenerates the knowledge-base profile.
    /// Validation errors are normal ProblemDetails responses; once streaming starts, the response is
    /// <c>text/event-stream</c> with events: <c>progress</c> {current,total}, <c>status</c> {message},
    /// then <c>done</c> {added,replaced,count,profile,profileWarning} or <c>error</c> {status,title,message}.
    /// </summary>
    internal static async Task IngestAsync(
        HttpContext http, IngestRequest request, ISessionStore sessions, IIngestionService ingestion,
        IProfileService profiles, CollectionWriteLock writeLock, IOptions<OpenAIOptions> openAi,
        IOptions<QdrantOptions> qdrant, ILogger<IngestRequest> logger)
    {
        var mode = request.Mode?.ToLowerInvariant() switch
        {
            "replace" => IngestMode.Replace,
            "append" => IngestMode.Append,
            _ => throw new InvalidRequestException("Mode must be \"replace\" or \"append\".")
        };
        var session = sessions.Get(request.SessionId ?? string.Empty);
        var chunks = session.Chunks is { Count: > 0 } c
            ? c
            : throw new InvalidRequestException("There are no chunks to embed. Chunk the documents first.");

        if (!openAi.Value.IsConfigured)
            throw new ConfigurationMissingException("OpenAI is not configured on the server. Set OpenAI:ApiKey.");
        if (!qdrant.Value.IsConfigured)
            throw new ConfigurationMissingException("Qdrant is not configured on the server. Set Qdrant:Url and Qdrant:ApiKey.");

        using var writeSlot = writeLock.Acquire();

        var ct = http.RequestAborted;
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers["X-Accel-Buffering"] = "no"; // tell reverse proxies not to buffer
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        try
        {
            var result = await ingestion.IngestAsync(chunks, mode, p => WriteEventAsync(http.Response, "progress", p, ct), ct);

            await WriteEventAsync(http.Response, "status", new { message = "Generating knowledge base profile…" }, ct);
            var (profile, profileWarning) = await TryRegenerateProfileAsync(profiles, logger, ct);

            await WriteEventAsync(http.Response, "done",
                new { result.Added, result.Replaced, result.Count, profile, profileWarning }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            logger.LogWarning("Ingestion cancelled: the client disconnected");
        }
        catch (Exception ex)
        {
            var (status, title, detail) = ApiExceptionHandler.Describe(ex);
            logger.LogError(ex, "Ingestion failed: {Detail}", detail);
            try
            {
                await WriteEventAsync(http.Response, "error", new { status, title, message = detail }, CancellationToken.None);
            }
            catch (Exception writeEx) when (writeEx is IOException or OperationCanceledException)
            {
                // client already gone
            }
        }
    }

    private static async Task WriteEventAsync<T>(HttpResponse response, string eventName, T data, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(data, JsonSerializerOptions.Web);
        await response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", ct);
        await response.Body.FlushAsync(ct);
    }

    // ─── Collection management ───────────────────────────────────────────────

    /// <summary>DELETE /api/collection/sources?source=file.pdf — remove one document's vectors, then refresh the profile.</summary>
    internal static async Task<IResult> DeleteSourceAsync(
        string? source, IVectorStore vectorStore, IProfileService profiles, CollectionWriteLock writeLock,
        IOptions<QdrantOptions> vectorOptions, ILogger<IngestRequest> logger, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(source)) throw new InvalidRequestException("A source file name is required.");

        using var writeSlot = writeLock.Acquire();
        var collection = await vectorStore.GetCollectionAsync(ct)
                         ?? throw new CollectionNotFoundException(vectorOptions.Value.CollectionName);
        await vectorStore.DeleteBySourceAsync(collection.Id, source, ct);
        var count = await vectorStore.CountAsync(collection.Id, ct);
        var (profile, profileWarning) = await TryRegenerateProfileAsync(profiles, logger, ct);
        return Results.Ok(new { deleted = source, count, profile, profileWarning });
    }

    /// <summary>DELETE /api/collection — remove the whole collection (and with it, its profile).</summary>
    internal static async Task<IResult> DeleteCollectionAsync(
        IVectorStore vectorStore, IProfileService profiles, CollectionWriteLock writeLock, CancellationToken ct)
    {
        using var writeSlot = writeLock.Acquire();
        await vectorStore.DeleteCollectionAsync(ct);
        profiles.Invalidate();
        return Results.NoContent();
    }

    /// <summary>POST /api/collection/profile — regenerate the profile on demand (e.g. for a collection built before profiles existed).</summary>
    internal static async Task<IResult> RegenerateProfileAsync(
        IProfileService profiles, CollectionWriteLock writeLock, IOptions<QdrantOptions> vectorOptions, CancellationToken ct)
    {
        using var writeSlot = writeLock.Acquire();
        try
        {
            var profile = await profiles.RegenerateAsync(ct)
                          ?? throw new CollectionNotFoundException(vectorOptions.Value.CollectionName);
            return Results.Ok(profile);
        }
        catch (InvalidOperationException ex)
        {
            // The model's reply couldn't be used — report it like an upstream failure
            throw new VectorStoreException($"The profile could not be generated: {ex.Message} Please try again.");
        }
    }

    /// <summary>
    /// Regenerates the profile but never fails the surrounding operation: documents were already
    /// changed successfully, and a missing profile only means generic suggestions.
    /// </summary>
    private static async Task<(KnowledgeBaseProfile? Profile, string? Warning)> TryRegenerateProfileAsync(
        IProfileService profiles, ILogger logger, CancellationToken ct)
    {
        try
        {
            return (await profiles.RegenerateAsync(ct), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Knowledge-base profile generation failed");
            return (null, "The documents were saved, but the knowledge base profile could not be generated. " +
                          "You can regenerate it later.");
        }
    }

    // ─── Helpers ─────────────────────────────────────────────────────────────

    private static DocumentDto ToDto(DocumentPage p) => new(p.PageContent, p.Metadata);
    private static DocumentDto ToDto(TextChunk c) => new(c.PageContent, c.Metadata);

    private static int AverageLength(IReadOnlyList<TextChunk> chunks) =>
        chunks.Count == 0 ? 0 : (int)Math.Round(chunks.Average(c => c.PageContent.Length));
}

using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using WebAPI.Chroma;
using WebAPI.Errors;
using WebAPI.Ingestion;
using WebAPI.Options;

namespace WebAPI.Endpoints;

public sealed record DocumentDto(string PageContent, IReadOnlyDictionary<string, object> Metadata);

public sealed record UploadResponse(string SessionId, IReadOnlyList<DocumentDto> Documents, IReadOnlyList<LoadedFile> Files);

public sealed record ChunkRequest(int ChunkSize, int ChunkOverlap);

public sealed record ChunkResponse(int TotalChunks, int AvgChunkSize, IReadOnlyList<DocumentDto> Chunks);

public sealed record IngestRequest(string? SessionId, string? Mode);

public static class IngestionEndpoints
{
    private const int PreviewCount = 5;

    public static RouteGroupBuilder MapIngestionEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/documents", UploadAsync);
        api.MapPost("/sessions/{sessionId}/chunks/preview", PreviewChunks);
        api.MapPost("/sessions/{sessionId}/chunks", CreateChunks);
        api.MapPost("/collection/ingest", IngestAsync);
        api.MapDelete("/collection/sources", DeleteSourceAsync);
        api.MapDelete("/collection", DeleteCollectionAsync);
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
    /// Embeds the session's chunks into Chroma. Validation errors are normal ProblemDetails responses;
    /// once streaming starts, the response is <c>text/event-stream</c> with events:
    /// <c>progress</c> {current,total}, then <c>done</c> {added,replaced,count} or <c>error</c> {status,title,message}.
    /// </summary>
    internal static async Task IngestAsync(
        HttpContext http, IngestRequest request, ISessionStore sessions, IIngestionService ingestion,
        CollectionWriteLock writeLock, IOptions<OpenAIOptions> openAi, IOptions<ChromaOptions> chroma,
        ILogger<IngestRequest> logger)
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
        if (!chroma.Value.IsConfigured)
            throw new ConfigurationMissingException("Chroma is not configured on the server. Set Chroma:ApiKey and Chroma:TenantId.");

        using var writeSlot = writeLock.Acquire();

        var ct = http.RequestAborted;
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers["X-Accel-Buffering"] = "no"; // tell reverse proxies not to buffer
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        try
        {
            var result = await ingestion.IngestAsync(chunks, mode, p => WriteEventAsync(http.Response, "progress", p, ct), ct);
            await WriteEventAsync(http.Response, "done", result, ct);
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

    /// <summary>DELETE /api/collection/sources?source=file.pdf — remove one document's vectors.</summary>
    internal static async Task<IResult> DeleteSourceAsync(
        string? source, IChromaClient chroma, CollectionWriteLock writeLock, IOptions<ChromaOptions> chromaOpts,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(source)) throw new InvalidRequestException("A source file name is required.");

        using var writeSlot = writeLock.Acquire();
        var collection = await chroma.GetCollectionAsync(ct)
                         ?? throw new CollectionNotFoundException(chromaOpts.Value.CollectionName);
        await chroma.DeleteBySourceAsync(collection.Id, source, ct);
        var count = await chroma.CountAsync(collection.Id, ct);
        return Results.Ok(new { deleted = source, count });
    }

    /// <summary>DELETE /api/collection — remove the whole collection.</summary>
    internal static async Task<IResult> DeleteCollectionAsync(
        IChromaClient chroma, CollectionWriteLock writeLock, CancellationToken ct)
    {
        using var writeSlot = writeLock.Acquire();
        await chroma.DeleteCollectionAsync(ct);
        return Results.NoContent();
    }

    // ─── Helpers ─────────────────────────────────────────────────────────────

    private static DocumentDto ToDto(DocumentPage p) => new(p.PageContent, p.Metadata);
    private static DocumentDto ToDto(TextChunk c) => new(c.PageContent, c.Metadata);

    private static int AverageLength(IReadOnlyList<TextChunk> chunks) =>
        chunks.Count == 0 ? 0 : (int)Math.Round(chunks.Average(c => c.PageContent.Length));
}

using System.ClientModel;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace WebAPI.Errors;

/// <summary>
/// Turns known exceptions into RFC 7807 ProblemDetails responses.
/// The frontend shows <c>detail</c> to the user, so messages never include secrets.
/// </summary>
public sealed class ApiExceptionHandler(IProblemDetailsService problemDetails, ILogger<ApiExceptionHandler> logger)
    : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        var (status, title, detail) = Describe(exception);

        if (status >= 500) logger.LogError(exception, "{Title}: {Detail}", title, detail);
        else logger.LogWarning("{Title}: {Detail}", title, detail);

        context.Response.StatusCode = status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = exception,
            ProblemDetails = new ProblemDetails { Status = status, Title = title, Detail = detail }
        });
    }

    /// <summary>
    /// Status, title and a user-safe message for an exception. Also used for the
    /// error event of the ingestion progress stream, where ProblemDetails can't be sent.
    /// </summary>
    public static (int Status, string Title, string Detail) Describe(Exception exception) => exception switch
    {
        InvalidRequestException e       => (StatusCodes.Status400BadRequest, "Invalid request", e.Message),
        SessionNotFoundException e      => (StatusCodes.Status404NotFound, "Session not found", e.Message),
        CollectionNotFoundException e   => (StatusCodes.Status404NotFound, "Collection not found", e.Message),
        CollectionBusyException e       => (StatusCodes.Status409Conflict, "Busy", e.Message),
        BadHttpRequestException { StatusCode: 413 }
                                        => (413, "Upload too large", "The upload is too large."),
        BadHttpRequestException e       => (e.StatusCode, "Bad request", e.Message),
        InvalidDataException e          => (StatusCodes.Status400BadRequest, "Invalid upload", e.Message),
        ConfigurationMissingException e => (StatusCodes.Status503ServiceUnavailable, "Server not configured", e.Message),
        VectorStoreException e               => (StatusCodes.Status502BadGateway, "Vector database error", e.Message),
        ClientResultException e         => (StatusCodes.Status502BadGateway, "OpenAI error", $"OpenAI request failed ({e.Status})."),
        OperationCanceledException      => (499, "Request cancelled", "The request was cancelled."),
        _                               => (StatusCodes.Status500InternalServerError, "Unexpected error", "An unexpected server error occurred.")
    };
}

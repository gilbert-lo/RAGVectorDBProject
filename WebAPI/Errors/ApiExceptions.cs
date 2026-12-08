namespace WebAPI.Errors;

/// <summary>A required server setting (API key, tenant…) is missing. Mapped to 503.</summary>
public sealed class ConfigurationMissingException(string message) : Exception(message);

/// <summary>The vector store collection does not exist yet. Mapped to 404.</summary>
public sealed class CollectionNotFoundException(string collectionName)
    : Exception($"Collection \"{collectionName}\" does not exist. Ingest documents first.");

/// <summary>The client sent something unusable (bad file, bad settings). Mapped to 400.</summary>
public sealed class InvalidRequestException(string message) : Exception(message);

/// <summary>The ingestion session expired or never existed. Mapped to 404.</summary>
public sealed class SessionNotFoundException()
    : Exception("Your upload session has expired or was not found. Please load your documents again.");

/// <summary>Another write (ingest/delete) is already running against the collection. Mapped to 409.</summary>
public sealed class CollectionBusyException()
    : Exception("Another update to the knowledge base is in progress. Please try again when it finishes.");

/// <summary>The vector database returned an error or could not be reached. Mapped to 502.</summary>
public sealed class VectorStoreException(string message, int? statusCode = null, Exception? inner = null)
    : Exception(message, inner)
{
    public int? StatusCode { get; } = statusCode;
}

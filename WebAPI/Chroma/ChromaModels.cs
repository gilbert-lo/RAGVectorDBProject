using System.Text.Json;
using System.Text.Json.Serialization;

namespace WebAPI.Chroma;

/// <summary>A chunk as stored in Chroma: the text plus its metadata (source, page, type…).</summary>
public sealed record ChunkRecord(
    string Id,
    string PageContent,
    IReadOnlyDictionary<string, JsonElement> Metadata,
    double? Distance = null)
{
    public string? Source => Metadata.TryGetValue("source", out var v) && v.ValueKind == JsonValueKind.String
        ? v.GetString()
        : null;
}

/// <param name="Metadata">Collection-level metadata (flat scalar values). The app stores its knowledge-base profile here.</param>
public sealed record ChromaCollection(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("metadata")] Dictionary<string, JsonElement>? Metadata = null);

/// <summary>Builders for Chroma <c>where_document</c> filters.</summary>
public static class WhereDocument
{
    /// <summary>Text contains any of the needles (case-sensitive). One predicate per needle.</summary>
    public static Dictionary<string, object> ContainsAny(IReadOnlyList<string> needles)
    {
        if (needles.Count == 0) throw new ArgumentException("At least one needle is required.", nameof(needles));

        // Chroma requires at least two operands for $or, so a single needle is sent bare
        return needles.Count == 1
            ? new Dictionary<string, object> { ["$contains"] = needles[0] }
            : new Dictionary<string, object>
            {
                ["$or"] = needles.Select(n => new Dictionary<string, object> { ["$contains"] = n }).ToArray()
            };
    }

    /// <summary>Text matches a regular expression (Rust regex syntax). Counts as a single predicate.</summary>
    public static Dictionary<string, object> Regex(string pattern) => new() { ["$regex"] = pattern };
}

/// <summary>A record to write: id, vector, text and flat scalar metadata.</summary>
public sealed record ChromaRecord(
    string Id,
    float[] Embedding,
    string Document,
    IReadOnlyDictionary<string, object> Metadata);

// ─── Wire formats for the Chroma v2 REST API ────────────────────────────────

internal sealed class ChromaCreateCollectionRequest
{
    [JsonPropertyName("name")] public required string Name { get; init; }
    [JsonPropertyName("get_or_create")] public bool GetOrCreate { get; init; } = true;
}

internal sealed class ChromaAddRequest
{
    [JsonPropertyName("ids")] public required string[] Ids { get; init; }
    [JsonPropertyName("embeddings")] public required float[][] Embeddings { get; init; }
    [JsonPropertyName("documents")] public required string[] Documents { get; init; }
    [JsonPropertyName("metadatas")] public required IReadOnlyDictionary<string, object>[] Metadatas { get; init; }
}

internal sealed class ChromaDeleteRequest
{
    [JsonPropertyName("where")] public required object Where { get; init; }
}

internal sealed class ChromaUpdateCollectionRequest
{
    [JsonPropertyName("new_metadata")] public required IReadOnlyDictionary<string, object> NewMetadata { get; init; }
}

internal sealed class ChromaQueryRequest
{
    [JsonPropertyName("query_embeddings")] public required float[][] QueryEmbeddings { get; init; }
    [JsonPropertyName("n_results")] public required int NResults { get; init; }
    [JsonPropertyName("include")] public string[] Include { get; init; } = ["documents", "metadatas", "distances"];
}

internal sealed class ChromaQueryResponse
{
    [JsonPropertyName("ids")] public List<List<string>>? Ids { get; init; }
    [JsonPropertyName("documents")] public List<List<string?>>? Documents { get; init; }
    [JsonPropertyName("metadatas")] public List<List<Dictionary<string, JsonElement>?>>? Metadatas { get; init; }
    [JsonPropertyName("distances")] public List<List<double?>>? Distances { get; init; }
}

internal sealed class ChromaGetRequest
{
    [JsonPropertyName("where")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? Where { get; init; }

    [JsonPropertyName("where_document")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? WhereDocument { get; init; }

    [JsonPropertyName("limit")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Limit { get; init; }

    [JsonPropertyName("offset")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Offset { get; init; }

    [JsonPropertyName("include")] public required string[] Include { get; init; }
}

internal sealed class ChromaGetResponse
{
    [JsonPropertyName("ids")] public List<string>? Ids { get; init; }
    [JsonPropertyName("documents")] public List<string?>? Documents { get; init; }
    [JsonPropertyName("metadatas")] public List<Dictionary<string, JsonElement>?>? Metadatas { get; init; }
}

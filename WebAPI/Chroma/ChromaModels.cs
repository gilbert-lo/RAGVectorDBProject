using System.Text.Json;
using System.Text.Json.Serialization;

namespace WebAPI.Chroma;

/// <summary>Builders for Chroma <c>where_document</c> filters.</summary>
public static class WhereDocument
{
    /// <summary>Text contains any of the terms, ignoring case, e.g. <c>(?i)(?:deductible|collision)</c>. One predicate.</summary>
    public static Dictionary<string, object> AnyTerm(IReadOnlyList<string> terms)
    {
        if (terms.Count == 0) throw new ArgumentException("At least one term is required.", nameof(terms));
        return new() { ["$regex"] = BuildPattern(terms) };
    }

    /// <summary>Rust regex syntax. Terms are word characters, so escaping is a no-op safety net.</summary>
    public static string BuildPattern(IReadOnlyList<string> terms) =>
        "(?i)(?:" + string.Join("|", terms.Select(System.Text.RegularExpressions.Regex.Escape)) + ")";
}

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

using System.Text.Json;
using System.Text.Json.Serialization;

namespace WebAPI.VectorStore;

/// <summary>A stored chunk: the text plus its metadata (source, page, type…).</summary>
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
public sealed record VectorCollection(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("metadata")] Dictionary<string, JsonElement>? Metadata = null);

/// <summary>A record to write: id, vector, text and flat scalar metadata.</summary>
public sealed record VectorRecord(
    string Id,
    float[] Embedding,
    string Document,
    IReadOnlyDictionary<string, object> Metadata);

namespace WebAPI.Options;

/// <summary>OpenAI settings. The API key comes from user-secrets (dev) or environment variables (prod).</summary>
public sealed class OpenAIOptions
{
    public const string Section = "OpenAI";

    public string ApiKey { get; set; } = string.Empty;
    public string ChatModel { get; set; } = "gpt-4o";

    /// <summary>Cheaper model for helper tasks such as rewriting follow-up questions.</summary>
    public string FastModel { get; set; } = "gpt-4o-mini";

    /// <summary>Must match the model the existing Chroma collection was embedded with (3072 dims).</summary>
    public string EmbeddingModel { get; set; } = "text-embedding-3-large";

    public float Temperature { get; set; } = 0.1f;
    public int MaxOutputTokens { get; set; } = 1024;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);
}

/// <summary>Chroma Cloud settings. ApiKey and TenantId are secrets.</summary>
public sealed class ChromaOptions
{
    public const string Section = "Chroma";

    public string BaseUrl { get; set; } = "https://api.trychroma.com:8000";
    public string ApiKey { get; set; } = string.Empty;
    public string TenantId { get; set; } = string.Empty;
    public string Database { get; set; } = "Development";
    public string CollectionName { get; set; } = "knowledge-base";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(TenantId);
}

/// <summary>
/// Qdrant settings (Qdrant Cloud or self-hosted). ApiKey is a secret; it may be empty for a local Qdrant without auth.
/// </summary>
public sealed class QdrantOptions
{
    public const string Section = "Qdrant";

    /// <summary>REST endpoint, e.g. https://&lt;cluster-id&gt;.&lt;region&gt;.cloud.qdrant.io:6333 or http://localhost:6333.</summary>
    public string Url { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string CollectionName { get; set; } = "knowledge-base";

    /// <summary>Must match OpenAI:EmbeddingModel (text-embedding-3-large = 3072). Used when the collection is created.</summary>
    public int VectorSize { get; set; } = 3072;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Url);
}

/// <summary>Upload, chunking and embedding limits.</summary>
public sealed class IngestionOptions
{
    public const string Section = "Ingestion";

    /// <summary>Whole-request upload limit. IIS's default (maxAllowedContentLength) is ~30 MB too.</summary>
    public int MaxUploadMegabytes { get; set; } = 30;
    public int MaxFiles { get; set; } = 20;

    /// <summary>An ingestion session (parsed documents + chunks) expires after this much inactivity.</summary>
    public int SessionSlidingMinutes { get; set; } = 60;

    /// <summary>Total characters all sessions may hold in memory before old ones are evicted.</summary>
    public long MaxCachedCharacters { get; set; } = 200_000_000;

    /// <summary>Chunks per OpenAI embedding call / Chroma add call (also the progress granularity).</summary>
    public int EmbeddingBatchSize { get; set; } = 20;

    public int MinChunkSize { get; set; } = 50;
    public int MaxChunkSize { get; set; } = 8000;

    public long MaxUploadBytes => MaxUploadMegabytes * 1024L * 1024L;
}

/// <summary>Retrieval settings.</summary>
public sealed class RagOptions
{
    public const string Section = "Rag";

    public int DefaultK { get; set; } = 8;
    public int MaxK { get; set; } = 20;
    public int MaxQuestionLength { get; set; } = 2000;

    /// <summary>
    /// How many earlier messages (user + assistant) are used as conversation context.
    /// 6 = the last 3 question/answer exchanges. 0 turns conversation memory off.
    /// </summary>
    public int MaxHistoryMessages { get; set; } = 6;

    /// <summary>Earlier messages longer than this are shortened before being sent to the model.</summary>
    public int MaxHistoryMessageLength { get; set; } = 2000;

    /// <summary>
    /// Optional extra rules added to the answer prompt, on top of the generated knowledge-base profile
    /// (e.g. "Always mention the policy number."). Empty = none.
    /// </summary>
    public string CustomInstructions { get; set; } = string.Empty;
}

/// <summary>
/// Public read-only demo. Off by default; turn on per deployment with Demo__Enabled=true.
/// When on: uploads/changes/deletes are blocked, questions are rate-limited, and answers use a cheaper model.
/// </summary>
public sealed class DemoOptions
{
    public const string Section = "Demo";

    public bool Enabled { get; set; }

    /// <summary>Per visitor (IP address). 0 = no limit at this level.</summary>
    public int QueriesPerMinutePerVisitor { get; set; } = 10;

    /// <summary>Per visitor (IP address), rolling 24-hour window. 0 = no limit at this level.</summary>
    public int QueriesPerDayPerVisitor { get; set; } = 50;

    /// <summary>All visitors together, rolling 24-hour window: the cost circuit breaker. 0 = no limit.</summary>
    public int QueriesPerDayTotal { get; set; } = 500;

    /// <summary>Model used for answers in demo mode (instead of OpenAI:ChatModel).</summary>
    public string AnswerModel { get; set; } = "gpt-4o-mini";

    public int MaxQuestionLength { get; set; } = 500;
    public int MaxOutputTokens { get; set; } = 600;
    public int MaxK { get; set; } = 8;
}

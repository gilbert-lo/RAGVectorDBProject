using Microsoft.Extensions.Options;
using OpenAI.Chat;
using OpenAI.Embeddings;
using WebAPI.Errors;
using WebAPI.Options;

namespace WebAPI.Services;

public interface IEmbeddingService
{
    Task<float[]> EmbedAsync(string text, CancellationToken ct);

    /// <summary>Embeds several texts in one API call; results are in input order.</summary>
    Task<IReadOnlyList<float[]>> EmbedManyAsync(IReadOnlyList<string> texts, CancellationToken ct);
}

/// <summary>One earlier message in the conversation. Role is "user" or "assistant".</summary>
public sealed record ChatTurn(string Role, string Content)
{
    public const string User = "user";
    public const string Assistant = "assistant";
}

/// <summary>Which model to use: the main answering model, or a cheaper one for small helper tasks.</summary>
public enum ChatModelKind
{
    /// <summary>OpenAI:ChatModel (gpt-4o) — final answers.</summary>
    Answer,

    /// <summary>OpenAI:FastModel (gpt-4o-mini) — e.g. rewriting follow-up questions.</summary>
    Fast
}

public interface IChatService
{
    /// <summary>System prompt, then earlier turns (oldest first), then the new user message.</summary>
    Task<string> CompleteAsync(
        string systemPrompt, IReadOnlyList<ChatTurn> history, string userMessage, ChatModelKind model, CancellationToken ct);
}

/// <summary>OpenAI embeddings. The model must match the one used to build the collection.</summary>
public sealed class OpenAIEmbeddingService : IEmbeddingService
{
    private readonly EmbeddingClient? _client;

    public OpenAIEmbeddingService(IOptions<OpenAIOptions> options)
    {
        var o = options.Value;
        if (o.IsConfigured) _client = new EmbeddingClient(o.EmbeddingModel, o.ApiKey);
    }

    public async Task<float[]> EmbedAsync(string text, CancellationToken ct)
    {
        var client = _client ?? throw OpenAINotConfigured();
        OpenAIEmbedding embedding = await client.GenerateEmbeddingAsync(text, cancellationToken: ct);
        return embedding.ToFloats().ToArray();
    }

    public async Task<IReadOnlyList<float[]>> EmbedManyAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        if (texts.Count == 0) return [];
        var client = _client ?? throw OpenAINotConfigured();
        OpenAIEmbeddingCollection embeddings = await client.GenerateEmbeddingsAsync(texts, cancellationToken: ct);
        return embeddings.OrderBy(e => e.Index).Select(e => e.ToFloats().ToArray()).ToList();
    }

    internal static ConfigurationMissingException OpenAINotConfigured() =>
        new("OpenAI is not configured on the server. Set OpenAI:ApiKey.");
}

/// <summary>OpenAI chat completion: the answer model (low temperature) and a fast model for helper tasks.</summary>
public sealed class OpenAIChatService : IChatService
{
    /// <summary>Helper tasks (question rewriting) only need a short, deterministic reply.</summary>
    private const int FastMaxOutputTokens = 200;

    private readonly ChatClient? _answerClient;
    private readonly ChatClient? _fastClient;
    private readonly OpenAIOptions _opts;

    public OpenAIChatService(IOptions<OpenAIOptions> options)
    {
        _opts = options.Value;
        if (!_opts.IsConfigured) return;
        _answerClient = new ChatClient(_opts.ChatModel, _opts.ApiKey);
        _fastClient = new ChatClient(_opts.FastModel, _opts.ApiKey);
    }

    public async Task<string> CompleteAsync(
        string systemPrompt, IReadOnlyList<ChatTurn> history, string userMessage, ChatModelKind model, CancellationToken ct)
    {
        var client = (model == ChatModelKind.Fast ? _fastClient : _answerClient)
                     ?? throw OpenAIEmbeddingService.OpenAINotConfigured();

        var messages = new List<ChatMessage>(history.Count + 2) { new SystemChatMessage(systemPrompt) };
        foreach (var turn in history)
        {
            messages.Add(turn.Role == ChatTurn.Assistant
                ? new AssistantChatMessage(turn.Content)
                : new UserChatMessage(turn.Content));
        }
        messages.Add(new UserChatMessage(userMessage));

        var chatOptions = model == ChatModelKind.Fast
            ? new ChatCompletionOptions { Temperature = 0f, MaxOutputTokenCount = FastMaxOutputTokens }
            : new ChatCompletionOptions { Temperature = _opts.Temperature, MaxOutputTokenCount = _opts.MaxOutputTokens };

        ChatCompletion completion = await client.CompleteChatAsync(messages, chatOptions, ct);
        return completion.Content.Count > 0 ? completion.Content[0].Text : string.Empty;
    }
}

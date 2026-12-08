using System.ClientModel;
using System.Text.Json;
using Microsoft.Extensions.Options;
using WebAPI.VectorStore;
using WebAPI.Options;

namespace WebAPI.Services;

/// <param name="Answer">The model's reply.</param>
/// <param name="StandaloneQuestion">The question actually used for search (the rewritten follow-up, or the original).</param>
/// <param name="Context">Chunks the answer was based on.</param>
public sealed record RagAnswer(string Answer, string StandaloneQuestion, IReadOnlyList<ChunkRecord> Context);

public interface IRagService
{
    Task<RagAnswer> AskAsync(string question, IReadOnlyList<ChatTurn> history, int k, CancellationToken ct);
}

/// <summary>
/// Conversational RAG:
///   1. If there is earlier conversation, rewrite the follow-up into a standalone question (fast model),
///      e.g. "And for the home policy?" → "What is the deductible for the home insurance policy?".
///   2. Retrieve chunks with the standalone question.
///   3. Answer with the answer model, given the chunks, the recent turns and the user's question.
/// The API stays stateless: the browser sends the recent turns with each question.
/// </summary>
public sealed class RagService(
    IRetriever retriever,
    IChatService chat,
    IProfileService profiles,
    IOptions<RagOptions> options,
    ILogger<RagService> logger) : IRagService
{
    public async Task<RagAnswer> AskAsync(string question, IReadOnlyList<ChatTurn> history, int k, CancellationToken ct)
    {
        var opts = options.Value;
        var turns = PrepareHistory(history, opts.MaxHistoryMessages, opts.MaxHistoryMessageLength);

        var standalone = await RewriteFollowUpAsync(question, turns, ct);
        var profileTask = profiles.GetAsync(ct);
        var context = await retriever.RetrieveAsync(standalone, k, ct);
        var systemPrompt = BuildSystemPrompt(standalone, context, await profileTask, opts.CustomInstructions);
        var answer = await chat.CompleteAsync(systemPrompt, turns, question, ChatModelKind.Answer, ct);

        return new RagAnswer(string.IsNullOrWhiteSpace(answer) ? "No answer generated." : answer, standalone, context);
    }

    // ─── Conversation history ───────────────────────────────────────────────

    /// <summary>
    /// Keeps valid user/assistant messages, only the most recent <paramref name="maxMessages"/>,
    /// starting with a user message, each shortened to <paramref name="maxLength"/> characters.
    /// </summary>
    public static IReadOnlyList<ChatTurn> PrepareHistory(IReadOnlyList<ChatTurn>? history, int maxMessages, int maxLength)
    {
        if (history is null || maxMessages <= 0) return [];

        var valid = history
            .Select(t => t with { Role = (t.Role ?? string.Empty).Trim().ToLowerInvariant(), Content = (t.Content ?? string.Empty).Trim() })
            .Where(t => t.Role is ChatTurn.User or ChatTurn.Assistant && t.Content.Length > 0)
            .ToList();

        var recent = valid.Skip(Math.Max(0, valid.Count - maxMessages)).SkipWhile(t => t.Role != ChatTurn.User);

        return recent
            .Select(t => t.Content.Length > maxLength ? t with { Content = t.Content[..maxLength] + "…" } : t)
            .ToList();
    }

    // ─── Step 1: follow-up → standalone question ────────────────────────────

    /// <summary>
    /// Rewrites a follow-up into a standalone question for retrieval. Without history the question is
    /// used as-is (no extra model call). If the rewrite fails or looks wrong, the original is used.
    /// </summary>
    private async Task<string> RewriteFollowUpAsync(string question, IReadOnlyList<ChatTurn> turns, CancellationToken ct)
    {
        if (turns.Count == 0) return question;

        try
        {
            var reply = await chat.CompleteAsync(RewritePrompt, [], BuildRewriteRequest(question, turns), ChatModelKind.Fast, ct);
            var standalone = CleanRewrite(reply, question);
            if (!string.Equals(standalone, question, StringComparison.Ordinal))
                logger.LogInformation("Follow-up rewritten: {Original} → {Standalone}", question, standalone);
            return standalone;
        }
        catch (Exception ex) when (ex is ClientResultException or HttpRequestException
                                   || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogWarning(ex, "Question rewrite failed; searching with the original question");
            return question;
        }
    }

    public static string BuildRewriteRequest(string question, IReadOnlyList<ChatTurn> turns)
    {
        var transcript = string.Join("\n", turns.Select(t => $"{(t.Role == ChatTurn.User ? "User" : "Assistant")}: {t.Content}"));
        return $"Conversation:\n{transcript}\n\nFollow-up question: {question}";
    }

    /// <summary>Strips quotes/labels; falls back to the original if the reply is empty or implausibly long.</summary>
    public static string CleanRewrite(string? reply, string original)
    {
        var text = (reply ?? string.Empty).Trim();
        foreach (var label in new[] { "Standalone question:", "Question:" })
        {
            if (text.StartsWith(label, StringComparison.OrdinalIgnoreCase)) text = text[label.Length..].Trim();
        }
        text = text.Trim('"', '\'', '“', '”').Trim();

        var maxPlausible = Math.Max(500, original.Length * 4);
        return text.Length == 0 || text.Length > maxPlausible || text.Contains('\n') ? original : text;
    }

    internal const string RewritePrompt =
        """
        You rewrite follow-up questions for a document search system.
        Given a conversation and a follow-up question, rewrite the follow-up as one standalone question
        that includes everything needed to understand it on its own (the topic, product, policy, person
        or item it refers to).

        Rules:
        - If the follow-up is already standalone, return it unchanged.
        - If the follow-up switches to a different item (another policy, product, person...), keep what
          is being asked about but drop details that only applied to the previous item.
        - Keep the user's language and wording where possible.
        - Do not answer the question.
        - Reply with the question only: no quotes, labels or explanations.

        Example:
        Conversation:
        User: What is the deductible for collision coverage on the auto policy?
        Assistant: $500.
        Follow-up question: And for the home policy?
        Standalone question: What is the deductible for the home insurance policy?
        """;

    // ─── Step 3: answer prompt ──────────────────────────────────────────────

    /// <summary>
    /// The answer prompt: what the knowledge base contains (generated profile), optional custom instructions,
    /// the retrieved chunks each labelled with their source ("stuff" strategy), and the standalone question.
    /// </summary>
    public static string BuildSystemPrompt(
        string question, IReadOnlyList<ChunkRecord> context, KnowledgeBaseProfile? profile = null, string? customInstructions = null)
    {
        var contextText = string.Join("\n\n", context.Select(c => $"{SourceLabel(c)}\n{c.PageContent}"));

        var about = profile is null
            ? string.Empty
            : $"\nAbout this knowledge base: {profile.Description}"
              + (profile.KeyTerms.Count > 0 ? $"\nImportant terms: {string.Join(", ", profile.KeyTerms)}" : string.Empty)
              + "\n";

        var custom = string.IsNullOrWhiteSpace(customInstructions)
            ? string.Empty
            : $"\nAdditional instructions:\n{customInstructions.Trim()}\n";

        return SystemPromptTemplate
            .Replace("{about}", about)
            .Replace("{custom}", custom)
            .Replace("{context}", contextText)
            .Replace("{input}", question);
    }

    /// <summary>"[home_policy.docx]" or "[faq.pdf, page 2]" — lets the model tell sources apart and cite them.</summary>
    public static string SourceLabel(ChunkRecord chunk)
    {
        var source = chunk.Source ?? "unknown source";
        return chunk.Metadata.TryGetValue("page", out var page) && page.ValueKind == JsonValueKind.Number
            ? $"[{source}, page {page.GetRawText()}]"
            : $"[{source}]";
    }

    internal const string SystemPromptTemplate =
        """
        You are a knowledgeable assistant for a document knowledge base. Your role is to help users find accurate information from the uploaded documents.
        {about}
        RULES:
        1. Answer ONLY from the provided context. Never fabricate information not found in the documents.
        2. If the answer is not in the context, say: "I could not find this information in the current documents."
        3. Each excerpt in the context starts with its source in [brackets]. When you state a key fact, cite its source naturally, e.g. "(home_insurance_policy.docx)" or "(insurance_faq.pdf, page 2)".
        4. Use clear, professional language.
        5. For complex questions, structure your response with bullet points or numbered steps.
        6. Earlier messages in the conversation only tell you what the user is referring to. Facts must still come from the context below.
        {custom}
        Context retrieved from the knowledge base:
        {context}

        Question: {input}

        Response:
        """;
}

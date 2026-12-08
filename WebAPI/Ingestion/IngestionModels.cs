namespace WebAPI.Ingestion;

/// <summary>
/// A page (PDF) or whole document (DOCX/TXT) of extracted text.
/// Metadata values are strings or numbers, so they map directly to vector store payload fields.
/// Keys match what the LangChain.js pipeline stored: source, type, fileSize, page, totalPages.
/// </summary>
public sealed record DocumentPage(string PageContent, IReadOnlyDictionary<string, object> Metadata)
{
    public string? Source => Metadata.TryGetValue("source", out var s) ? s as string : null;
}

/// <summary>A chunk ready to embed. Metadata = its page's metadata + locFrom/locTo line numbers.</summary>
public sealed record TextChunk(string PageContent, IReadOnlyDictionary<string, object> Metadata)
{
    public string? Source => Metadata.TryGetValue("source", out var s) ? s as string : null;
}

/// <summary>Per-file summary shown on the Load Documents screen.</summary>
public sealed record LoadedFile(string Name, long Size, string Type, int PageCount, int DocCount);

public enum IngestMode
{
    /// <summary>Delete the whole collection, then embed everything ("Rebuild Collection").</summary>
    Replace,

    /// <summary>Keep the collection; re-uploaded sources replace their old vectors ("Add Documents").</summary>
    Append
}

public sealed record IngestProgress(int Current, int Total);

public sealed record IngestResult(IReadOnlyList<string> Added, IReadOnlyList<string> Replaced, int Count);

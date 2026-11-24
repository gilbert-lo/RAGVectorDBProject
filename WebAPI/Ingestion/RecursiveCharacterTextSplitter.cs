using System.Text.RegularExpressions;
using WebAPI.Errors;

namespace WebAPI.Ingestion;

/// <summary>
/// C# port of LangChain.js <c>RecursiveCharacterTextSplitter</c> (keepSeparator = true, length = UTF-16 code units),
/// so chunks match what the browser pipeline produced for the same text and settings.
///
/// It tries the separators in order (paragraph → line → sentence → word → character), splitting
/// recursively until every piece fits in <c>chunkSize</c>, then merges neighbouring pieces back
/// together with up to <c>chunkOverlap</c> characters shared between consecutive chunks.
/// </summary>
public sealed class RecursiveCharacterTextSplitter
{
    /// <summary>Same separators the frontend used: suited to documents with sections and paragraphs.</summary>
    public static readonly IReadOnlyList<string> DefaultSeparators = ["\n\n", "\n", ". ", "! ", "? ", " ", ""];

    private readonly int _chunkSize;
    private readonly int _chunkOverlap;
    private readonly IReadOnlyList<string> _separators;

    public RecursiveCharacterTextSplitter(int chunkSize, int chunkOverlap, IReadOnlyList<string>? separators = null)
    {
        if (chunkSize <= 0) throw new InvalidRequestException("Chunk size must be greater than 0.");
        if (chunkOverlap < 0) throw new InvalidRequestException("Chunk overlap cannot be negative.");
        if (chunkOverlap >= chunkSize)
            throw new InvalidRequestException("Chunk overlap must be smaller than chunk size.");

        _chunkSize = chunkSize;
        _chunkOverlap = chunkOverlap;
        _separators = separators ?? DefaultSeparators;
    }

    /// <summary>
    /// Split pages into chunks. Each chunk copies its page's metadata and adds <c>locFrom</c>/<c>locTo</c>
    /// (1-based line numbers), the flattened form LangChain's Chroma store saved for <c>loc.lines</c>.
    /// </summary>
    public IReadOnlyList<TextChunk> SplitDocuments(IEnumerable<DocumentPage> pages)
    {
        var result = new List<TextChunk>();
        foreach (var page in pages)
        {
            var text = page.PageContent;
            var lineCounter = 1;
            string? prevChunk = null;
            var indexPrevChunk = -1;

            foreach (var chunk in SplitText(text))
            {
                var searchFrom = Math.Min(indexPrevChunk + 1, text.Length);
                var indexChunk = text.IndexOf(chunk, searchFrom, StringComparison.Ordinal);

                // Count newlines dropped between chunks (or shared by overlapping chunks), as LangChain does
                if (prevChunk is null)
                {
                    lineCounter += CountNewLines(text, 0, indexChunk);
                }
                else
                {
                    var indexEndPrev = indexPrevChunk + prevChunk.Length;
                    if (indexEndPrev < indexChunk) lineCounter += CountNewLines(text, indexEndPrev, indexChunk);
                    else if (indexEndPrev > indexChunk) lineCounter -= CountNewLines(text, indexChunk, indexEndPrev);
                }

                var newLines = CountNewLines(chunk, 0, chunk.Length);
                var metadata = new Dictionary<string, object>(page.Metadata)
                {
                    ["locFrom"] = lineCounter,
                    ["locTo"] = lineCounter + newLines
                };
                result.Add(new TextChunk(chunk, metadata));

                lineCounter += newLines;
                prevChunk = chunk;
                indexPrevChunk = indexChunk;
            }
        }
        return result;
    }

    public IReadOnlyList<string> SplitText(string text) => SplitText(text, _separators);

    private List<string> SplitText(string text, IReadOnlyList<string> separators)
    {
        var finalChunks = new List<string>();

        // Pick the first separator present in the text; finer separators are kept for recursion
        var separator = separators[^1];
        IReadOnlyList<string>? newSeparators = null;
        for (var i = 0; i < separators.Count; i++)
        {
            var s = separators[i];
            if (s.Length == 0)
            {
                separator = s;
                break;
            }
            if (text.Contains(s, StringComparison.Ordinal))
            {
                separator = s;
                newSeparators = separators.Skip(i + 1).ToList();
                break;
            }
        }

        var splits = SplitOnSeparator(text, separator);

        // keepSeparator = true: separators stay attached to the pieces, so merging joins with ""
        var goodSplits = new List<string>();
        foreach (var s in splits)
        {
            if (s.Length < _chunkSize)
            {
                goodSplits.Add(s);
                continue;
            }

            if (goodSplits.Count > 0)
            {
                finalChunks.AddRange(MergeSplits(goodSplits, string.Empty));
                goodSplits.Clear();
            }

            if (newSeparators is null) finalChunks.Add(s);
            else finalChunks.AddRange(SplitText(s, newSeparators));
        }

        if (goodSplits.Count > 0) finalChunks.AddRange(MergeSplits(goodSplits, string.Empty));
        return finalChunks;
    }

    /// <summary>Split before each separator occurrence (lookahead), keeping the separator; drop empties.</summary>
    private static IEnumerable<string> SplitOnSeparator(string text, string separator)
    {
        IEnumerable<string> splits = separator.Length == 0
            ? text.Select(c => c.ToString())
            : Regex.Split(text, $"(?={Regex.Escape(separator)})");
        return splits.Where(s => s.Length > 0);
    }

    private List<string> MergeSplits(List<string> splits, string separator)
    {
        var docs = new List<string>();
        var currentDoc = new List<string>();
        var total = 0;

        foreach (var d in splits)
        {
            var len = d.Length;
            if (total + len + currentDoc.Count * separator.Length > _chunkSize)
            {
                if (currentDoc.Count > 0)
                {
                    var doc = JoinDocs(currentDoc, separator);
                    if (doc is not null) docs.Add(doc);

                    // Drop pieces from the front until what's left fits within the overlap
                    while (total > _chunkOverlap
                           || (total + len + currentDoc.Count * separator.Length > _chunkSize && total > 0))
                    {
                        total -= currentDoc[0].Length;
                        currentDoc.RemoveAt(0);
                    }
                }
            }
            currentDoc.Add(d);
            total += len;
        }

        var last = JoinDocs(currentDoc, separator);
        if (last is not null) docs.Add(last);
        return docs;
    }

    private static string? JoinDocs(List<string> docs, string separator)
    {
        var text = string.Join(separator, docs).Trim();
        return text.Length == 0 ? null : text;
    }

    private static int CountNewLines(string text, int start, int end)
    {
        if (start < 0 || end <= start) return 0;
        var count = 0;
        for (var i = start; i < end && i < text.Length; i++)
        {
            if (text[i] == '\n') count++;
        }
        return count;
    }
}

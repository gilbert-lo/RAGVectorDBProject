using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using WebAPI.Errors;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace WebAPI.Ingestion;

public interface IDocumentLoader
{
    /// <summary>Extract text from one uploaded file. PDFs give one page per entry; DOCX/TXT give one entry.</summary>
    Task<(IReadOnlyList<DocumentPage> Pages, LoadedFile Info)> LoadAsync(
        string fileName, Stream content, long size, CancellationToken ct);
}

/// <summary>Replaces the browser's pdfjs-dist / mammoth / FileReader loaders.</summary>
public sealed partial class DocumentLoader(ILogger<DocumentLoader> logger) : IDocumentLoader
{
    public static readonly string[] SupportedExtensions = [".pdf", ".docx", ".txt"];

    public static string? GetFileType(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".pdf" => "pdf",
        ".docx" => "docx",
        ".txt" => "txt",
        _ => null
    };

    public async Task<(IReadOnlyList<DocumentPage> Pages, LoadedFile Info)> LoadAsync(
        string fileName, Stream content, long size, CancellationToken ct)
    {
        var name = Path.GetFileName(fileName);
        var type = GetFileType(name)
                   ?? throw new InvalidRequestException($"\"{name}\" is unsupported. Accepted: PDF, DOCX, TXT.");

        // PdfPig and OpenXml need a seekable stream; uploads are capped, so buffering is fine
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, ct);
        buffer.Position = 0;

        try
        {
            IReadOnlyList<DocumentPage> pages = type switch
            {
                "pdf" => ReadPdf(name, buffer, size),
                "docx" => ReadDocx(name, buffer, size),
                _ => await ReadTxtAsync(name, buffer, size, ct)
            };

            var pageCount = type == "pdf"
                ? pages.Count > 0 ? Convert.ToInt32(pages[0].Metadata["totalPages"]) : 0
                : 1;

            logger.LogInformation("Loaded {File}: {Count} text block(s)", name, pages.Count);
            return (pages, new LoadedFile(name, size, type, pageCount, pages.Count));
        }
        catch (Exception ex) when (ex is not InvalidRequestException and not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not read {File}", name);
            throw new InvalidRequestException($"\"{name}\" could not be read. It may be damaged or password-protected.");
        }
    }

    // ─── PDF: one entry per page with text ─────────────────────────────────

    private static List<DocumentPage> ReadPdf(string name, Stream stream, long size)
    {
        using var pdf = PdfDocument.Open(stream);
        var total = pdf.NumberOfPages;
        var pages = new List<DocumentPage>();

        foreach (var page in pdf.GetPages())
        {
            var text = NormalizeWhitespace(ContentOrderTextExtractor.GetText(page));
            if (text.Length == 0) continue; // scanned/image-only pages have no text layer

            pages.Add(new DocumentPage(text, new Dictionary<string, object>
            {
                ["source"] = name,
                ["page"] = page.Number,
                ["totalPages"] = total,
                ["type"] = "pdf",
                ["fileSize"] = size
            }));
        }
        return pages;
    }

    // ─── DOCX: paragraphs separated by a blank line (like mammoth's raw text) ──

    private static List<DocumentPage> ReadDocx(string name, Stream stream, long size)
    {
        using var doc = WordprocessingDocument.Open(stream, false);
        var body = doc.MainDocumentPart?.Document?.Body;
        if (body is null) return [];

        var sb = new StringBuilder();
        foreach (var paragraph in body.Descendants<Paragraph>())
        {
            foreach (var element in paragraph.Descendants())
            {
                switch (element)
                {
                    case Text t: sb.Append(t.Text); break;
                    case TabChar: sb.Append('\t'); break;
                    case Break or CarriageReturn: sb.Append('\n'); break;
                }
            }
            sb.Append("\n\n");
        }

        var text = sb.ToString().Trim();
        return text.Length == 0
            ? []
            : [new DocumentPage(text, new Dictionary<string, object>
            {
                ["source"] = name,
                ["type"] = "docx",
                ["fileSize"] = size
            })];
    }

    // ─── TXT: whole file, UTF-8 unless a BOM says otherwise ──────────────────

    private static async Task<List<DocumentPage>> ReadTxtAsync(string name, Stream stream, long size, CancellationToken ct)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = (await reader.ReadToEndAsync(ct)).Replace("\r\n", "\n");
        return text.Trim().Length == 0
            ? []
            : [new DocumentPage(text, new Dictionary<string, object>
            {
                ["source"] = name,
                ["type"] = "txt",
                ["fileSize"] = size
            })];
    }

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex HorizontalWhitespace();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ExtraBlankLines();

    /// <summary>Same cleanup the browser PDF loader did: collapse spaces/tabs, at most one blank line.</summary>
    internal static string NormalizeWhitespace(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        text = HorizontalWhitespace().Replace(text, " ");
        text = ExtraBlankLines().Replace(text, "\n\n");
        return text.Trim();
    }
}

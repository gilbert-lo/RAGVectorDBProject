using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Extensions.Logging.Abstractions;
using WebAPI.Errors;
using WebAPI.Ingestion;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace WebAPI.Tests;

public class DocumentLoaderTests
{
    private readonly DocumentLoader _loader = new(NullLogger<DocumentLoader>.Instance);

    private Task<(IReadOnlyList<DocumentPage> Pages, LoadedFile Info)> Load(string name, byte[] bytes) =>
        _loader.LoadAsync(name, new MemoryStream(bytes), bytes.Length, CancellationToken.None);

    // ─── Generated files ─────────────────────────────────────────────────────

    [Fact]
    public async Task Txt_ReturnsWholeFile_WithMetadata()
    {
        var (pages, info) = await Load("notes.txt", Encoding.UTF8.GetBytes("Line one\r\nLine two"));

        var page = Assert.Single(pages);
        Assert.Equal("Line one\nLine two", page.PageContent);
        Assert.Equal("notes.txt", page.Metadata["source"]);
        Assert.Equal("txt", page.Metadata["type"]);
        Assert.Equal(new LoadedFile("notes.txt", 18, "txt", 1, 1), info);
    }

    [Fact]
    public async Task Docx_SeparatesParagraphsWithBlankLine()
    {
        var (pages, info) = await Load("policy.docx", MakeDocx("Coverage", "Deductible:\t$500"));

        var page = Assert.Single(pages);
        Assert.Equal("Coverage\n\nDeductible:\t$500", page.PageContent);
        Assert.Equal("docx", info.Type);
    }

    [Fact]
    public async Task Pdf_ReturnsOneEntryPerPage_SkippingEmptyPages()
    {
        var (pages, info) = await Load("faq.pdf", MakePdf("First page text", null, "Third page text"));

        Assert.Equal(2, pages.Count);
        Assert.Contains("First page text", pages[0].PageContent);
        Assert.Equal(1, pages[0].Metadata["page"]);
        Assert.Equal(3, pages[1].Metadata["page"]);
        Assert.Equal(3, pages[1].Metadata["totalPages"]);
        Assert.Equal(3, info.PageCount);
        Assert.Equal(2, info.DocCount);
    }

    [Fact]
    public async Task UnsupportedExtension_Throws()
    {
        var ex = await Assert.ThrowsAsync<InvalidRequestException>(() => Load("image.png", [1, 2, 3]));
        Assert.Contains("unsupported", ex.Message);
    }

    [Fact]
    public async Task CorruptPdf_ThrowsFriendlyError()
    {
        var ex = await Assert.ThrowsAsync<InvalidRequestException>(() => Load("broken.pdf", Encoding.ASCII.GetBytes("not a pdf")));
        Assert.Contains("could not be read", ex.Message);
    }

    [Fact]
    public void NormalizeWhitespace_CollapsesSpacesAndBlankLines()
    {
        Assert.Equal("a b\n\nc", DocumentLoader.NormalizeWhitespace("  a \t  b\r\n\r\n\r\n\r\nc  "));
    }

    // ─── The real sample documents ───────────────────────────────────────────

    [Theory]
    [InlineData("auto_insurance_policy.docx", "docx")]
    [InlineData("home_insurance_policy.docx", "docx")]
    [InlineData("health_insurance_benefits.pdf", "pdf")]
    [InlineData("insurance_faq.pdf", "pdf")]
    public async Task SampleDocs_ExtractText(string fileName, string type)
    {
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "SampleDocs", fileName));

        var (pages, info) = await Load(fileName, bytes);

        Assert.NotEmpty(pages);
        Assert.Equal(type, info.Type);
        Assert.All(pages, p =>
        {
            Assert.False(string.IsNullOrWhiteSpace(p.PageContent));
            Assert.Equal(fileName, p.Source);
        });
        Assert.True(pages.Sum(p => p.PageContent.Length) > 500, "expected a meaningful amount of text");
    }

    // ─── Helpers ─────────────────────────────────────────────────────────────

    private static byte[] MakeDocx(params string[] paragraphs)
    {
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            var body = new Body();
            foreach (var p in paragraphs)
            {
                var run = new Run();
                var parts = p.Split('\t');
                for (var i = 0; i < parts.Length; i++)
                {
                    if (i > 0) run.Append(new TabChar());
                    run.Append(new Text(parts[i]) { Space = SpaceProcessingModeValues.Preserve });
                }
                body.Append(new Paragraph(run));
            }
            main.Document = new Document(body);
        }
        return ms.ToArray();
    }

    private static byte[] MakePdf(params string?[] pageTexts)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var text in pageTexts)
        {
            var page = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
            if (text is not null) page.AddText(text, 12, new UglyToad.PdfPig.Core.PdfPoint(50, 700), font);
        }
        return builder.Build();
    }
}

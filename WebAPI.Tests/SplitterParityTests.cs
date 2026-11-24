using System.Text.Json;
using WebAPI.Errors;
using WebAPI.Ingestion;

namespace WebAPI.Tests;

/// <summary>The C# splitter must reproduce LangChain.js output exactly (text and line numbers).</summary>
public class SplitterParityTests
{
    public sealed record ExpectedChunk(string Text, int From, int To);
    public sealed record ParityCase(string Name, string Text, int ChunkSize, int ChunkOverlap, List<ExpectedChunk> Chunks);

    private static readonly Lazy<List<ParityCase>> Cases = new(() =>
        JsonSerializer.Deserialize<List<ParityCase>>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "splitter-parity.json")),
            JsonSerializerOptions.Web)!);

    public static TheoryData<string> CaseNames()
    {
        var data = new TheoryData<string>();
        foreach (var c in Cases.Value) data.Add(c.Name);
        return data;
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void MatchesLangChain(string caseName)
    {
        var c = Cases.Value.Single(x => x.Name == caseName);
        var splitter = new RecursiveCharacterTextSplitter(c.ChunkSize, c.ChunkOverlap);
        var page = new DocumentPage(c.Text, new Dictionary<string, object> { ["source"] = "x" });

        var actual = splitter.SplitDocuments([page]);

        Assert.Equal(c.Chunks.Count, actual.Count);
        for (var i = 0; i < actual.Count; i++)
        {
            Assert.Equal(c.Chunks[i].Text, actual[i].PageContent);
            Assert.Equal(c.Chunks[i].From, actual[i].Metadata["locFrom"]);
            Assert.Equal(c.Chunks[i].To, actual[i].Metadata["locTo"]);
        }
    }

    [Fact]
    public void FixtureIsNotEmpty() => Assert.True(Cases.Value.Count >= 20);

    [Fact]
    public void ChunksKeepPageMetadata()
    {
        var page = new DocumentPage("Hello world. " + new string('a', 300),
            new Dictionary<string, object> { ["source"] = "a.pdf", ["page"] = 3 });

        var chunks = new RecursiveCharacterTextSplitter(100, 10).SplitDocuments([page]);

        Assert.All(chunks, ch =>
        {
            Assert.Equal("a.pdf", ch.Source);
            Assert.Equal(3, ch.Metadata["page"]);
        });
    }

    [Theory]
    [InlineData(100, 100)]
    [InlineData(100, 150)]
    [InlineData(0, 0)]
    [InlineData(100, -1)]
    public void RejectsInvalidSettings(int size, int overlap)
    {
        Assert.Throws<InvalidRequestException>(() => new RecursiveCharacterTextSplitter(size, overlap));
    }
}

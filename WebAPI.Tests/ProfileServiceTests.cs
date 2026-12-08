using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using WebAPI.VectorStore;
using WebAPI.Options;
using WebAPI.Services;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace WebAPI.Tests;

public class ProfileServiceTests
{
    private static (ProfileService Service, InMemoryVectorStore Chroma, FakeChat Chat, ProfileCache Cache) Create(InMemoryVectorStore? chroma = null)
    {
        chroma ??= new InMemoryVectorStore();
        var chat = new FakeChat();
        var cache = new ProfileCache();
        var service = new ProfileService(chroma, chat, cache, MsOptions.Create(new ChromaOptions()), NullLogger<ProfileService>.Instance);
        return (service, chroma, chat, cache);
    }

    // ─── Parsing the model's reply ───────────────────────────────────────────

    [Fact]
    public void ParseProfile_ReadsJson_AndKeepsDocuments()
    {
        var profile = ProfileService.ParseProfile(FakeChat.DefaultProfileJson, ["a.pdf", "b.docx"], DateTimeOffset.UnixEpoch);

        Assert.Equal("Test documents about coverage and deductibles.", profile.Description);
        Assert.Equal(["deductible", "coverage"], profile.KeyTerms);
        Assert.Equal(2, profile.SuggestedQuestions.Count);
        Assert.Equal(["a.pdf", "b.docx"], profile.Documents);
    }

    [Fact]
    public void ParseProfile_ToleratesMarkdownFencesAndSurroundingText()
    {
        var reply = "Here you go:\n```json\n" + FakeChat.DefaultProfileJson + "\n```\nHope that helps.";

        Assert.Equal("Test documents about coverage and deductibles.",
            ProfileService.ParseProfile(reply, [], DateTimeOffset.UnixEpoch).Description);
    }

    [Fact]
    public void ParseProfile_CleansLists_DedupesTrimsAndCaps()
    {
        var questions = string.Join(",", Enumerable.Range(1, 9).Select(i => $"\"Question {i}?\""));
        var reply = $$"""{"description":"  D  ","keyTerms":["Deductible","deductible","  ","Premium"],"suggestedQuestions":[{{questions}}]}""";

        var profile = ProfileService.ParseProfile(reply, [], DateTimeOffset.UnixEpoch);

        Assert.Equal("D", profile.Description);
        Assert.Equal(["Deductible", "Premium"], profile.KeyTerms);
        Assert.Equal(5, profile.SuggestedQuestions.Count);
    }

    [Theory]
    [InlineData("no json here")]
    [InlineData("{ not valid json ")]
    [InlineData("""{"description":"","keyTerms":[]}""")]
    public void ParseProfile_UnusableReply_Throws(string reply)
    {
        Assert.Throws<InvalidOperationException>(() => ProfileService.ParseProfile(reply, [], DateTimeOffset.UnixEpoch));
    }

    // ─── Building the request ────────────────────────────────────────────────

    [Fact]
    public void BuildProfileRequest_ListsDocuments_AndStaysWithinBudget()
    {
        var huge = new string('x', 50_000);
        var samples = new List<(string, IReadOnlyList<string>)> { ("a.pdf", [huge, huge]), ("b.docx", ["short text"]) };

        var request = ProfileService.BuildProfileRequest(["a.pdf", "b.docx"], samples);

        Assert.Contains("- a.pdf", request);
        Assert.Contains("[b.docx]\nshort text", request.Replace("\r\n", "\n"));
        Assert.True(request.Length < ProfileService.MaxSampleCharacters + 1_000, $"request was {request.Length} chars");
    }

    // ─── Generate, store, read back ──────────────────────────────────────────

    [Fact]
    public async Task Regenerate_SamplesDocuments_StoresInCollectionMetadata_AndReadsBack()
    {
        var (service, chroma, chat, _) = Create(new InMemoryVectorStore().WithExisting(
            ("auto.docx", "Collision deductible is $500."), ("home.docx", "Home deductible is $1,000.")));

        var profile = await service.RegenerateAsync(CancellationToken.None);

        Assert.NotNull(profile);
        Assert.Equal(["auto.docx", "home.docx"], profile.Documents);

        var call = Assert.Single(chat.Calls);
        Assert.Equal(ChatModelKind.FastLong, call.Model);
        Assert.Contains("Collision deductible is $500.", call.UserMessage);
        Assert.Contains("[home.docx]", call.UserMessage);

        // Stored in the collection, so any app instance pointed at it sees the same profile
        var stored = ProfileService.FromCollection(await chroma.GetCollectionAsync(CancellationToken.None));
        Assert.Equal(profile.Description, stored?.Description);
    }

    [Fact]
    public async Task Regenerate_MissingCollection_ReturnsNull()
    {
        var (service, _, chat, _) = Create();

        Assert.Null(await service.RegenerateAsync(CancellationToken.None));
        Assert.Empty(chat.Calls);
    }

    [Fact]
    public async Task Regenerate_EmptyCollection_ClearsProfile()
    {
        var chroma = new InMemoryVectorStore().WithExisting(("a.txt", "x"));
        var (service, _, _, _) = Create(chroma);
        await service.RegenerateAsync(CancellationToken.None);
        chroma.Records.Clear();

        Assert.Null(await service.RegenerateAsync(CancellationToken.None));
        Assert.Null(ProfileService.FromCollection(await chroma.GetCollectionAsync(CancellationToken.None)));
    }

    [Fact]
    public async Task Get_UsesCache_SoQuestionsDontReadMetadataEveryTime()
    {
        var chroma = new InMemoryVectorStore().WithExisting(("a.txt", "x"));
        var (service, _, _, _) = Create(chroma);
        await service.RegenerateAsync(CancellationToken.None);
        var callsBefore = chroma.GetCollectionCalls;

        var first = await service.GetAsync(CancellationToken.None);
        var second = await service.GetAsync(CancellationToken.None);

        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.Equal(callsBefore, chroma.GetCollectionCalls); // served from the cache filled by Regenerate
    }

    [Fact]
    public async Task Get_AfterInvalidate_ReadsCollectionAgain()
    {
        var chroma = new InMemoryVectorStore().WithExisting(("a.txt", "x"));
        var (service, _, _, _) = Create(chroma);
        await service.RegenerateAsync(CancellationToken.None);

        service.Invalidate();
        var callsBefore = chroma.GetCollectionCalls;
        var profile = await service.GetAsync(CancellationToken.None);

        Assert.NotNull(profile);
        Assert.Equal(callsBefore + 1, chroma.GetCollectionCalls);
    }

    [Fact]
    public void FromCollection_MissingOrBrokenMetadata_ReturnsNull()
    {
        static VectorCollection With(Dictionary<string, object> meta) => new("id", "n",
            meta.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value)));

        Assert.Null(ProfileService.FromCollection(null));
        Assert.Null(ProfileService.FromCollection(new VectorCollection("id", "n")));
        Assert.Null(ProfileService.FromCollection(With(new() { [ProfileService.PartsKey] = 0 })));
        Assert.Null(ProfileService.FromCollection(With(new() { [ProfileService.PartsKey] = 1, ["rag_profile_0"] = "{broken" })));
        Assert.Null(ProfileService.FromCollection(With(new() { [ProfileService.PartsKey] = 2, ["rag_profile_0"] = "{}" }))); // part missing
    }

    // ─── Chroma Cloud's 256-byte metadata value limit ────────────────────────

    private static KnowledgeBaseProfile BigProfile(string word) => new(
        string.Concat(Enumerable.Repeat(word + " ", 120)).Trim(),
        Enumerable.Range(1, 10).Select(i => $"{word} term {i}").ToList(),
        Enumerable.Range(1, 5).Select(i => $"What does {word} {i} say about the long and detailed coverage rules?").ToList(),
        ["a.pdf"], DateTimeOffset.UnixEpoch);

    [Theory]
    [InlineData("coverage")]          // ASCII
    [InlineData("保険の補償内容")]       // 3 bytes per character in UTF-8
    [InlineData("couverture 🛡️")]     // emoji (surrogate pairs)
    public void StoredProfile_FitsChromaLimits_AndRoundTrips(string word)
    {
        var fitted = ProfileService.FitForStorage(BigProfile(word));
        var metadata = ProfileService.ToMetadata(fitted);

        Assert.All(metadata.Values.OfType<string>(), v =>
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(v) <= InMemoryVectorStore.MaxMetadataValueBytes));
        Assert.True((int)metadata[ProfileService.PartsKey] <= ProfileService.MaxParts);

        var collection = new VectorCollection("id", "n", metadata.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value)));
        var read = ProfileService.FromCollection(collection);
        Assert.NotNull(read);
        Assert.Equal(fitted.Description, read.Description);
        Assert.Equal(fitted.KeyTerms, read.KeyTerms);
        Assert.Equal(fitted.SuggestedQuestions, read.SuggestedQuestions);
    }

    [Fact]
    public void FitForStorage_SmallProfile_IsUnchanged()
    {
        var small = new KnowledgeBaseProfile("Short.", ["a"], ["Q?"], [], DateTimeOffset.UnixEpoch);

        Assert.Same(small, ProfileService.FitForStorage(small));
    }

    [Fact]
    public void SplitUtf8_NeverSplitsCharacters_AndRespectsLimit()
    {
        var text = string.Concat(Enumerable.Repeat("aé漢🙂", 100));

        var parts = ProfileService.SplitUtf8(text, 10);

        Assert.Equal(text, string.Concat(parts));
        Assert.All(parts, p => Assert.True(System.Text.Encoding.UTF8.GetByteCount(p) <= 10));
        Assert.All(parts, p => Assert.False(char.IsHighSurrogate(p[^1])));
    }

    [Fact]
    public async Task Regenerate_WithLongModelReply_StillStoresWithinChromaLimits()
    {
        var (service, chroma, chat, _) = Create(new InMemoryVectorStore().WithExisting(("a.pdf", "text")));
        var big = BigProfile("deductible");
        chat.ProfileReply = _ => JsonSerializer.Serialize(new
        {
            description = big.Description, keyTerms = big.KeyTerms, suggestedQuestions = big.SuggestedQuestions
        });

        var profile = await service.RegenerateAsync(CancellationToken.None);   // InMemoryVectorStore throws if any value > 256 bytes

        Assert.NotNull(profile);
        Assert.Equal(profile.Description, ProfileService.FromCollection(await chroma.GetCollectionAsync(CancellationToken.None))?.Description);
    }
}

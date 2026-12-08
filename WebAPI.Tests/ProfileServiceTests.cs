using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using WebAPI.VectorStore;
using WebAPI.Options;
using WebAPI.Services;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace WebAPI.Tests;

public class ProfileServiceTests
{
    private static (ProfileService Service, InMemoryVectorStore Store, FakeChat Chat, ProfileCache Cache) Create(InMemoryVectorStore? store = null)
    {
        store ??= new InMemoryVectorStore();
        var chat = new FakeChat();
        var cache = new ProfileCache();
        var service = new ProfileService(store, chat, cache, MsOptions.Create(new QdrantOptions()), NullLogger<ProfileService>.Instance);
        return (service, store, chat, cache);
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
        var (service, store, chat, _) = Create(new InMemoryVectorStore().WithExisting(
            ("auto.docx", "Collision deductible is $500."), ("home.docx", "Home deductible is $1,000.")));

        var profile = await service.RegenerateAsync(CancellationToken.None);

        Assert.NotNull(profile);
        Assert.Equal(["auto.docx", "home.docx"], profile.Documents);

        var call = Assert.Single(chat.Calls);
        Assert.Equal(ChatModelKind.FastLong, call.Model);
        Assert.Contains("Collision deductible is $500.", call.UserMessage);
        Assert.Contains("[home.docx]", call.UserMessage);

        // Stored in the collection, so any app instance pointed at it sees the same profile
        var stored = ProfileService.FromCollection(await store.GetCollectionAsync(CancellationToken.None));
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
        var store = new InMemoryVectorStore().WithExisting(("a.txt", "x"));
        var (service, _, _, _) = Create(store);
        await service.RegenerateAsync(CancellationToken.None);
        store.Records.Clear();

        Assert.Null(await service.RegenerateAsync(CancellationToken.None));
        Assert.Null(ProfileService.FromCollection(await store.GetCollectionAsync(CancellationToken.None)));
    }

    [Fact]
    public async Task Get_UsesCache_SoQuestionsDontReadMetadataEveryTime()
    {
        var store = new InMemoryVectorStore().WithExisting(("a.txt", "x"));
        var (service, _, _, _) = Create(store);
        await service.RegenerateAsync(CancellationToken.None);
        var callsBefore = store.GetCollectionCalls;

        var first = await service.GetAsync(CancellationToken.None);
        var second = await service.GetAsync(CancellationToken.None);

        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.Equal(callsBefore, store.GetCollectionCalls); // served from the cache filled by Regenerate
    }

    [Fact]
    public async Task Get_AfterInvalidate_ReadsCollectionAgain()
    {
        var store = new InMemoryVectorStore().WithExisting(("a.txt", "x"));
        var (service, _, _, _) = Create(store);
        await service.RegenerateAsync(CancellationToken.None);

        service.Invalidate();
        var callsBefore = store.GetCollectionCalls;
        var profile = await service.GetAsync(CancellationToken.None);

        Assert.NotNull(profile);
        Assert.Equal(callsBefore + 1, store.GetCollectionCalls);
    }

    [Fact]
    public void FromCollection_MissingOrBrokenMetadata_ReturnsNull()
    {
        static VectorCollection With(Dictionary<string, object> meta) => new("id", "n",
            meta.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value)));

        Assert.Null(ProfileService.FromCollection(null));
        Assert.Null(ProfileService.FromCollection(new VectorCollection("id", "n")));
        Assert.Null(ProfileService.FromCollection(With(ProfileService.ToMetadata(null))));
        Assert.Null(ProfileService.FromCollection(With(new() { [ProfileService.ProfileKey] = "{\"description\":\"as a string\"}" })));
        Assert.Null(ProfileService.FromCollection(With(new() { [ProfileService.ProfileKey] = new { description = "" } })));
        Assert.Null(ProfileService.FromCollection(With(new() { [ProfileService.ProfileKey] = new { description = "D", keyTerms = "not a list" } })));
    }

    [Theory]
    [InlineData("coverage")]          // ASCII
    [InlineData("保険の補償内容")]       // 3 bytes per character in UTF-8
    [InlineData("couverture 🛡️")]     // emoji (surrogate pairs)
    public void StoredProfile_RoundTripsThroughJson(string word)
    {
        var profile = new KnowledgeBaseProfile(
            string.Concat(Enumerable.Repeat(word + " ", 50)).Trim(),
            Enumerable.Range(1, 10).Select(i => $"{word} term {i}").ToList(),
            Enumerable.Range(1, 5).Select(i => $"What does {word} {i} say?").ToList(),
            ["a.pdf"], DateTimeOffset.UnixEpoch);

        // Same path as the real store: metadata values are serialized to JSON and read back as JsonElements
        var json = JsonSerializer.Serialize(ProfileService.ToMetadata(profile), JsonSerializerOptions.Web);
        var metadata = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
        var read = ProfileService.FromCollection(new VectorCollection("id", "n", metadata));

        Assert.NotNull(read);
        Assert.Equal(profile.Description, read.Description);
        Assert.Equal(profile.KeyTerms, read.KeyTerms);
        Assert.Equal(profile.SuggestedQuestions, read.SuggestedQuestions);
        Assert.Equal(profile.GeneratedAt, read.GeneratedAt);
        Assert.Empty(read.Documents); // documents come from the collection, not the stored profile
    }
}

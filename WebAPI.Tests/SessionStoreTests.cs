using WebAPI.Errors;
using WebAPI.Ingestion;
using WebAPI.Options;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace WebAPI.Tests;

public class SessionStoreTests
{
    private static DocumentPage Page(string text) => new(text, new Dictionary<string, object> { ["source"] = "a.txt" });
    private static LoadedFile File1 => new("a.txt", 10, "txt", 1, 1);

    private static MemorySessionStore Create(long maxChars = 1_000_000) =>
        new(MsOptions.Create(new IngestionOptions { MaxCachedCharacters = maxChars, SessionSlidingMinutes = 60 }));

    [Fact]
    public void CreateThenGet_ReturnsSameSession()
    {
        using var store = Create();

        var session = store.Create([Page("hello")], [File1]);

        Assert.Same(session, store.Get(session.Id));
    }

    [Fact]
    public void UnknownId_ThrowsSessionNotFound()
    {
        using var store = Create();

        Assert.Throws<SessionNotFoundException>(() => store.Get("nope"));
    }

    [Fact]
    public void Update_KeepsChunks()
    {
        using var store = Create();
        var session = store.Create([Page("hello")], [File1]);

        session.Chunks = [new TextChunk("hello", new Dictionary<string, object>())];
        store.Update(session);

        Assert.Single(store.Get(session.Id).Chunks!);
    }

    [Fact]
    public void SessionLargerThanCache_IsRejected()
    {
        using var store = Create(maxChars: 10);

        Assert.Throws<InvalidRequestException>(() => store.Create([Page(new string('x', 50))], [File1]));
    }
}

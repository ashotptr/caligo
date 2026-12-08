using System.Text.Json;
using Caligo.Api.Chat;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Caligo.Api.Tests.Chat;

public sealed class ChatGatewayTests : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);

    private readonly FakeAngelic _server = new();
    private AngelicPool _pool = null!;
    private ChatHub _hub = null!;

    public async Task InitializeAsync()
    {
        var options = Options.Create(new ChatOptions
        {
            Host = "127.0.0.1",
            Port = _server.Port,
            PoolSize = 3,
            PingEvery = TimeSpan.FromHours(1),
            ReplyTimeout = TimeSpan.FromSeconds(5),
            ResetPause = TimeSpan.FromMilliseconds(200)
        });

        _pool = new AngelicPool(options, NullLoggerFactory.Instance);
        _hub = new ChatHub(_pool, options, TimeProvider.System, NullLogger<ChatHub>.Instance);

        await _pool.StartAsync(CancellationToken.None);
        await Until(() => _server.Bound == 3);
    }

    public async Task DisposeAsync()
    {
        await _pool.StopAsync(CancellationToken.None);
        _pool.Dispose();
        await _server.DisposeAsync();
    }

    [Fact]
    public void EverySession_LogsInUnderItsOwnName()
    {
        Assert.Equal(new[] { "c01", "c02", "c03" }, _server.Users.Order());
        Assert.Equal(0, _server.Kicks);
        Assert.True(_hub.Status().Open);
    }

    [Fact]
    public async Task TwoVisitors_TalkThroughTheServer_WithTextKeptSafe()
    {
        var ann = Visitor("u1", "Ann");
        var bob = Visitor("u2", "Bob");

        await JoinedAsync(ann, "hearth");
        await JoinedAsync(bob, "hearth");

        await _hub.SayAsync(ann, "hi <b>&'\" there", CancellationToken.None);

        var seenByAnn = await NextAsync(ann, "message");
        var seenByBob = await NextAsync(bob, "message");

        Assert.Equal("hi <b>&'\" there", seenByBob.GetProperty("text").GetString());
        Assert.Equal("Ann", seenByBob.GetProperty("nick").GetString());
        Assert.Equal(seenByAnn.GetProperty("id").GetString(), seenByBob.GetProperty("id").GetString());
        Assert.Contains(_server.Payloads, payload => payload.Contains("&lt;b&gt;&amp;&apos;&quot;", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SameNames_GetNumbers_AndTakenNicksAreSkipped()
    {
        _server.StaleNicks.Add("Cleo");

        var first = Visitor("u1", "Ann");
        var second = Visitor("u2", "Ann");
        var third = Visitor("u3", "Cleo");

        Assert.Equal("Ann", (await JoinedAsync(first, "nobody")).GetProperty("nick").GetString());
        Assert.Equal("Ann 2", (await JoinedAsync(second, "nobody")).GetProperty("nick").GetString());
        Assert.Equal("Cleo 2", (await JoinedAsync(third, "nobody")).GetProperty("nick").GetString());
        Assert.Equal(new[] { "Ann", "Ann 2", "Cleo 2" }, _server.Nicks("nobody").Order());
    }

    [Fact]
    public async Task LongOrFastMessages_AreRefused()
    {
        var ann = Visitor("u1", "Ann");

        await JoinedAsync(ann, "hearth");

        await _hub.SayAsync(ann, new string('a', ChatHub.MaxTextLength + 1), CancellationToken.None);
        Assert.Equal("too_long", (await NextAsync(ann, "error")).GetProperty("code").GetString());

        await _hub.SayAsync(ann, "one", CancellationToken.None);
        await _hub.SayAsync(ann, "two", CancellationToken.None);
        Assert.Equal("slow_down", (await NextAsync(ann, "error")).GetProperty("code").GetString());
    }

    [Fact]
    public async Task WhenEverySessionIsLent_TheNextVisitorHearsChatIsFull()
    {
        foreach (var number in Enumerable.Range(1, 3))
        {
            await JoinedAsync(Visitor($"u{number}", $"Person {number}"), "room101");
        }

        var late = Visitor("u9", "Late");

        await _hub.JoinAsync(late, "room101", CancellationToken.None);

        Assert.Equal("full", (await NextAsync(late, "error")).GetProperty("code").GetString());
    }

    [Fact]
    public async Task LeavingGivesTheSessionBack()
    {
        var ann = Visitor("u1", "Ann");

        await JoinedAsync(ann, "symposium");
        await _hub.LeaveAsync(ann, "asked", CancellationToken.None);

        Assert.Equal("asked", (await NextAsync(ann, "left")).GetProperty("reason").GetString());
        Assert.Empty(_server.Nicks("symposium"));

        foreach (var number in Enumerable.Range(1, 3))
        {
            await JoinedAsync(Visitor($"u{number + 1}", $"Person {number}"), "symposium");
        }
    }

    [Fact]
    public async Task ADroppedSession_StartsEveryoneAgain_AndPeopleGetBackIn()
    {
        var ann = Visitor("u1", "Ann");
        var bob = Visitor("u2", "Bob");

        await JoinedAsync(ann, "hearth");
        await JoinedAsync(bob, "hearth");

        _server.DropOne();

        await NextAsync(ann, "reconnecting");
        await NextAsync(ann, "joined");
        await NextAsync(bob, "joined");
        await Until(() => _server.Bound == 3);

        Assert.Equal(new[] { "Ann", "Bob" }, _server.Nicks("hearth").Order());
        Assert.Equal(0, _server.Kicks);

        await _hub.SayAsync(bob, "still here", CancellationToken.None);

        Assert.Equal("still here", (await NextAsync(ann, "message")).GetProperty("text").GetString());
    }

    [Fact]
    public async Task NewcomersSeeEarlierMessages()
    {
        var ann = Visitor("u1", "Ann");

        await JoinedAsync(ann, "hearth");
        await _hub.SayAsync(ann, "first", CancellationToken.None);
        await NextAsync(ann, "message");

        var bob = Visitor("u2", "Bob");
        var joined = await JoinedAsync(bob, "hearth");
        var history = joined.GetProperty("history").EnumerateArray().Select(line => line.GetProperty("text").GetString()).ToList();
        var people = joined.GetProperty("people").EnumerateArray().Select(person => person.GetProperty("nick").GetString()).ToList();

        Assert.Equal(new[] { "first" }, history);
        Assert.Contains("Ann", people);
    }

    [Fact]
    public async Task Guests_GetNumberedNames_AndAreLimitedPerAddress()
    {
        var first = new ChatVisitor(null, string.Empty, "10.0.0.9", string.Empty, DateTimeOffset.UtcNow);
        var second = new ChatVisitor(null, string.Empty, "10.0.0.9", string.Empty, DateTimeOffset.UtcNow);
        var third = new ChatVisitor(null, string.Empty, "10.0.0.9", string.Empty, DateTimeOffset.UtcNow);

        Assert.True(_hub.Add(first));
        Assert.True(_hub.Add(second));
        Assert.False(_hub.Add(third));

        Assert.Equal("Guest-1", (await NextAsync(first, "welcome")).GetProperty("name").GetString());
        Assert.Equal("Guest-2", (await NextAsync(second, "welcome")).GetProperty("name").GetString());
    }

    [Fact]
    public async Task OneSignedInPerson_IsInOneRoomAtATime()
    {
        var tab = Visitor("u1", "Ann");
        var otherTab = Visitor("u1", "Ann");

        await JoinedAsync(tab, "hearth");
        await JoinedAsync(otherTab, "nobody");

        Assert.Equal("elsewhere", (await NextAsync(tab, "left")).GetProperty("reason").GetString());
        Assert.Empty(_server.Nicks("hearth"));
    }

    private ChatVisitor Visitor(string userId, string name)
    {
        var visitor = new ChatVisitor(userId, name, "10.0.0.1", "set/01", DateTimeOffset.UtcNow);

        Assert.True(_hub.Add(visitor));

        return visitor;
    }

    private async Task<JsonElement> JoinedAsync(ChatVisitor visitor, string room)
    {
        await _hub.JoinAsync(visitor, room, CancellationToken.None);

        return await NextAsync(visitor, "joined");
    }

    private static async Task<JsonElement> NextAsync(ChatVisitor visitor, string type)
    {
        using var timeout = new CancellationTokenSource(Wait);

        while (true)
        {
            var json = await visitor.Outbox.ReadAsync(timeout.Token);
            var element = JsonDocument.Parse(json).RootElement;

            if (element.GetProperty("type").GetString() == type)
            {
                return element;
            }
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Wait;

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The condition never came true.");
            }

            await Task.Delay(50);
        }
    }
}

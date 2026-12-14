using System.Collections.Concurrent;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Infrastructure.Engine;
using Xunit;

namespace Caligo.Api.Tests;

public class MixtapeVisibilityCacheTests
{
    private readonly Mock<ICaligoEngine> _engine = new();
    private readonly FakeTimeProvider _time = new();
    private readonly ConcurrentQueue<TaskCompletionSource<IReadOnlySet<string>?>> _answers = new();
    private int _asked;

    public MixtapeVisibilityCacheTests()
    {
        _engine.Setup(e => e.VisibleMixtapeFoldersAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
               .Returns(() =>
               {
                   Interlocked.Increment(ref _asked);

                   return _answers.TryDequeue(out var answer) ? answer.Task : Task.FromResult<IReadOnlySet<string>?>(null);
               });
    }

    private TaskCompletionSource<IReadOnlySet<string>?> Answer()
    {
        var answer = new TaskCompletionSource<IReadOnlySet<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _answers.Enqueue(answer);

        return answer;
    }

    private static IReadOnlySet<string> Folders(params string[] names) => names.ToHashSet();

    private async Task AskedAsync(int times)
    {
        for (var wait = 0; wait < 600 && Volatile.Read(ref _asked) < times; wait++)
        {
            await Task.Delay(100);
        }

        Assert.Equal(times, Volatile.Read(ref _asked));
    }

    private async Task<MixtapeVisibilityCache> FilledAsync(params string[] names)
    {
        var cache = new MixtapeVisibilityCache(_time);
        Answer().SetResult(Folders(names));
        await cache.RefreshAsync(null, _engine.Object);

        return cache;
    }

    [Fact]
    public async Task TheFirstVisitorsShareOneLookup()
    {
        var cache = new MixtapeVisibilityCache(_time);
        var answer = Answer();
        var visitors = Enumerable.Range(0, 5).Select(_ => cache.VisibleAsync(null, _engine.Object)).ToArray();

        Assert.False(cache.Known);
        answer.SetResult(Folders("one"));

        Assert.All(await Task.WhenAll(visitors), seen => Assert.Equal(Folders("one"), seen));
        Assert.Equal(1, _asked);
        Assert.True(cache.Known);
    }

    [Fact]
    public async Task AnOldList_IsShownAtOnce_WhileTheNewOneIsRead()
    {
        var cache = await FilledAsync("one");
        var answer = Answer();
        _time.Advance(TimeSpan.FromMinutes(6));

        Assert.Equal(Folders("one"), await cache.VisibleAsync(null, _engine.Object).WaitAsync(TimeSpan.FromSeconds(5)));

        var refresh = cache.RefreshAsync(null, _engine.Object);
        answer.SetResult(Folders("one", "two"));
        await refresh;

        Assert.Equal(Folders("one", "two"), await cache.VisibleAsync(null, _engine.Object));
        Assert.Equal(2, _asked);
    }

    [Fact]
    public async Task AChangeWhileReading_IsReadAgain()
    {
        var cache = await FilledAsync("one");
        var answer = Answer();
        var refresh = cache.RefreshAsync(null, _engine.Object);

        await AskedAsync(2);
        cache.Forget();
        answer.SetResult(Folders("one"));
        await refresh;

        Answer().SetResult(Folders("one", "new"));
        await cache.VisibleAsync(null, _engine.Object);

        await AskedAsync(3);
    }

    [Fact]
    public async Task APublishedAlbum_ShowsAtOnce_ToEveryone()
    {
        var cache = await FilledAsync("one");
        Answer().SetResult(Folders("one", "private"));
        await cache.RefreshAsync("levon", _engine.Object);

        cache.Publish("new");

        Assert.Equal(Folders("one", "new"), await cache.VisibleAsync(null, _engine.Object).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(Folders("one", "private", "new"),
            await cache.VisibleAsync("levon", _engine.Object).WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task AnAlbumPublishedWhileTheListIsRead_StaysVisible()
    {
        var cache = await FilledAsync("one");
        var answer = Answer();
        var refresh = cache.RefreshAsync(null, _engine.Object);

        await AskedAsync(2);
        cache.Publish("new");
        answer.SetResult(Folders("one"));
        await refresh;

        Assert.Equal(Folders("one", "new"), await cache.VisibleAsync(null, _engine.Object));
    }

    [Fact]
    public async Task ASignedInVisitor_SeesThePublicListUntilTheirOwnIsRead()
    {
        var cache = await FilledAsync("public");
        var answer = Answer();

        Assert.Equal(Folders("public"), await cache.VisibleAsync("levon", _engine.Object).WaitAsync(TimeSpan.FromSeconds(5)));

        var refresh = cache.RefreshAsync("levon", _engine.Object);
        answer.SetResult(Folders("public", "private"));
        await refresh;

        Assert.Equal(Folders("public", "private"), await cache.VisibleAsync("levon", _engine.Object));
        Assert.Equal(Folders("public"), await cache.VisibleAsync(null, _engine.Object));
    }

    [Fact]
    public async Task WhenNothingAnswers_NothingPrivateIsShown_AndAnOldListStays()
    {
        var empty = new MixtapeVisibilityCache(_time);
        Answer().SetResult(null);
        Assert.Empty(await empty.VisibleAsync(null, _engine.Object));

        var cache = await FilledAsync("one");
        _time.Advance(TimeSpan.FromMinutes(6));
        Answer().SetResult(null);
        await cache.RefreshAsync(null, _engine.Object);
        Answer().SetResult(null);

        Assert.Equal(Folders("one"), await cache.VisibleAsync(null, _engine.Object));
    }
}

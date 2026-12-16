using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Music;
using Xunit;

namespace Caligo.Catalog.UnitTests;

public class SongFactsTests
{
    private static readonly DateTimeOffset Today = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTime Now = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Unspecified);

    private readonly Mock<ISongFactsStore> _store = new();
    private readonly Mock<ISongPlaysSource> _plays = new();
    private readonly Mock<IDeezerCatalog> _deezer = new();
    private readonly Mock<IAlbumGenreStore> _genres = new();

    private SongFacts Facts() => new(_store.Object, _plays.Object, _deezer.Object, _genres.Object, new FakeTimeProvider(Today));

    [Fact]
    public async Task ASongNotFound_IsAskedAgainWithoutTheTailOfItsTitle()
    {
        _plays.Setup(p => p.Ready).Returns(true);
        _store.Setup(s => s.NextSongAsync(Now - SongFacts.PlaysFor, It.IsAny<CancellationToken>()))
              .ReturnsAsync(new SongToCount(7, "Radiohead", "Creep (Remastered)"));
        _plays.Setup(p => p.PlaysAsync("Radiohead", "Creep", It.IsAny<CancellationToken>()))
              .ReturnsAsync(new SongPlaysFound(100, 10, "ListenBrainz"));

        Assert.True(await Facts().CountPlaysAsync());

        _plays.Verify(p => p.PlaysAsync("Radiohead", "Creep (Remastered)", It.IsAny<CancellationToken>()), Times.Once);
        _store.Verify(s => s.SavePlaysAsync(7, new SongPlaysFound(100, 10, "ListenBrainz"), Now, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ASongNobodyKnows_IsStillMarkedAsChecked()
    {
        _plays.Setup(p => p.Ready).Returns(true);
        _store.Setup(s => s.NextSongAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
              .ReturnsAsync(new SongToCount(8, "Panchiko", "Zinc Spark"));

        Assert.True(await Facts().CountPlaysAsync());

        _plays.Verify(p => p.PlaysAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        _store.Verify(s => s.SavePlaysAsync(8, null, Now, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task WithoutAKey_NoSongIsTaken()
    {
        _plays.Setup(p => p.Ready).Returns(false);

        Assert.False(await Facts().CountPlaysAsync());

        _store.Verify(s => s.NextSongAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task TheDeezerLinkItWasAddedWith_IsUsedFirst()
    {
        var facts = new DeezerAlbumFacts(new DateOnly(2013, 9, 9), ["Rock", "Alternative"]);
        _store.Setup(s => s.NextReleaseAsync(Now - SongFacts.MissingFor, It.IsAny<CancellationToken>()))
              .ReturnsAsync(new ReleaseToFind("album", 3, "AM", "Arctic Monkeys", "Arctic Monkeys AM https://www.deezer.com/en/album/6899610"));
        _deezer.Setup(d => d.AlbumFactsAsync("6899610", It.IsAny<CancellationToken>())).ReturnsAsync(facts);

        Assert.True(await Facts().FindFactsAsync());

        _deezer.Verify(d => d.FindAlbumAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _store.Verify(s => s.SaveReleaseAsync("album", 3, facts, Now, It.IsAny<CancellationToken>()), Times.Once);
        _genres.Verify(g => g.TagAsync("album", 3, facts.Genres, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("AM", true)]
    [InlineData("AM (Deluxe)", true)]
    [InlineData("Favourite Worst Nightmare", false)]
    public async Task ASearch_CountsOnlyWhenTheTitleIsTheSame(string found, bool used)
    {
        _store.Setup(s => s.NextReleaseAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
              .ReturnsAsync(new ReleaseToFind("single", 4, "AM", "Arctic Monkeys", null));
        _deezer.Setup(d => d.FindAlbumAsync("Arctic Monkeys", "AM", It.IsAny<CancellationToken>()))
               .ReturnsAsync(new SpotifyAlbum("6899610", found, "Arctic Monkeys", "https://www.deezer.com/album/6899610", null, 12, "album"));
        _deezer.Setup(d => d.AlbumFactsAsync("6899610", It.IsAny<CancellationToken>()))
               .ReturnsAsync(new DeezerAlbumFacts(null, []));

        Assert.True(await Facts().FindFactsAsync());

        _deezer.Verify(d => d.AlbumFactsAsync("6899610", It.IsAny<CancellationToken>()), used ? Times.Once() : Times.Never());
        _store.Verify(s => s.SaveReleaseAsync("single", 4, It.Is<DeezerAlbumFacts?>(f => (f != null) == used), Now, It.IsAny<CancellationToken>()), Times.Once);
        _genres.Verify(g => g.TagAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ARefusedRelease_IsMarkedAsLookedAt_SoTheNextOneGetsItsTurn()
    {
        _store.Setup(s => s.NextReleaseAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
              .ReturnsAsync(new ReleaseToFind("album", 5, "Odd \"Title\"", "Band", null));
        _deezer.Setup(d => d.FindAlbumAsync("Band", "Odd \"Title\"", It.IsAny<CancellationToken>()))
               .ThrowsAsync(new HttpRequestException("Deezer refused the request (600)."));

        await Assert.ThrowsAsync<HttpRequestException>(() => Facts().FindFactsAsync());

        _store.Verify(s => s.SaveReleaseAsync("album", 5, null, Now, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ARefusedSong_IsMarkedAsLookedAt_ButABusySourceMarksNothing()
    {
        _plays.Setup(p => p.Ready).Returns(true);
        _store.Setup(s => s.NextSongAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
              .ReturnsAsync(new SongToCount(9, "Band", "Song"));
        _plays.SetupSequence(p => p.PlaysAsync("Band", "Song", It.IsAny<CancellationToken>()))
              .ThrowsAsync(new MusicSourceBusyException("Last.fm", TimeSpan.FromMinutes(10)))
              .ThrowsAsync(new HttpRequestException("Last.fm refused the request (7)."));

        await Assert.ThrowsAsync<MusicSourceBusyException>(() => Facts().CountPlaysAsync());

        _store.Verify(
            s => s.SavePlaysAsync(It.IsAny<int>(), It.IsAny<SongPlaysFound?>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Never);

        await Assert.ThrowsAsync<HttpRequestException>(() => Facts().CountPlaysAsync());

        _store.Verify(s => s.SavePlaysAsync(9, null, Now, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("connection")]
    [InlineData("timeout")]
    public async Task ASongTheNetworkDropped_IsNotMarked_SoTheSameOneIsAskedAgain(string blip)
    {
        _plays.Setup(p => p.Ready).Returns(true);
        _store.Setup(s => s.NextSongAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
              .ReturnsAsync(new SongToCount(10, "Band", "Song"));
        _plays.Setup(p => p.PlaysAsync("Band", "Song", It.IsAny<CancellationToken>())).ThrowsAsync(Failure(blip));

        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => Facts().CountPlaysAsync());

        Assert.True(SongFacts.Unreachable(thrown));
        _store.Verify(
            s => s.SavePlaysAsync(It.IsAny<int>(), It.IsAny<SongPlaysFound?>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task AReleaseTheNetworkDropped_IsNotMarked()
    {
        _store.Setup(s => s.NextReleaseAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
              .ReturnsAsync(new ReleaseToFind("album", 6, "AM", "Arctic Monkeys", null));
        _deezer.Setup(d => d.FindAlbumAsync("Arctic Monkeys", "AM", It.IsAny<CancellationToken>()))
               .ThrowsAsync(Failure("dns"));

        await Assert.ThrowsAsync<HttpRequestException>(() => Facts().FindFactsAsync());

        _store.Verify(
            s => s.SaveReleaseAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<DeezerAlbumFacts?>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData("connection", true)]
    [InlineData("dns", true)]
    [InlineData("reset", true)]
    [InlineData("socket", true)]
    [InlineData("timeout", true)]
    [InlineData("not found", false)]
    [InlineData("not json", false)]
    [InlineData("refused", false)]
    [InlineData("canceled", false)]
    [InlineData("other", false)]
    public void OnlyANetworkFailure_CountsAsUnreachable(string kind, bool unreachable)
    {
        Assert.Equal(unreachable, SongFacts.Unreachable(Failure(kind)));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 8)]
    [InlineData(4, 16)]
    [InlineData(5, 30)]
    [InlineData(40, 30)]
    public void TheWaitAfterANetworkFailure_DoublesUpToHalfAnHour(int blips, int minutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(minutes), SongFacts.RetryIn(blips));
    }

    [Fact]
    public async Task NothingLeft_MeansNoStep()
    {
        Assert.False(await Facts().FindFactsAsync());

        _deezer.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Creep (Remastered)", "Creep")]
    [InlineData("Hey Jude - Remastered 2015", "Hey Jude")]
    [InlineData("Old Town Road feat. Billy Ray Cyrus", "Old Town Road")]
    [InlineData("Señorita, ft. Camila Cabello", "Señorita")]
    [InlineData("Be Part of It", "Be Part of It")]
    [InlineData("Weird Fishes/Arpeggi", "Weird Fishes/Arpeggi")]
    [InlineData("(I Can't Get No) Satisfaction", "(I Can't Get No) Satisfaction")]
    public void ThePlainTitle_DropsOnlyTheTail(string title, string plain)
    {
        Assert.Equal(plain, SongFacts.Plain(title));
    }

    [Theory]
    [InlineData("Arctic Monkeys AM https://www.deezer.com/en/album/6899610", "6899610")]
    [InlineData("https://deezer.com/album/42?utm_source=x", "42")]
    [InlineData("https://www.deezer.com/fr-ca/album/7", "7")]
    [InlineData("https://www.deezer.com/track/5", null)]
    [InlineData("https://open.spotify.com/album/4", null)]
    [InlineData(null, null)]
    public void TheDeezerLink_GivesTheAlbum(string? link, string? id)
    {
        Assert.Equal(id, SongFacts.DeezerAlbumId(link));
    }

    private static Exception Failure(string kind) => kind switch
    {
        "connection" => new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused"),
        "dns" => new HttpRequestException(HttpRequestError.NameResolutionError, "No such host is known."),
        "reset" => new HttpRequestException("Error while copying content to a stream.", new IOException("Connection reset by peer")),
        "socket" => new HttpRequestException("An error occurred while sending the request.", new SocketException((int)SocketError.ConnectionReset)),
        "timeout" => new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing.", new TimeoutException()),
        "not found" => new HttpRequestException("Not Found", null, HttpStatusCode.NotFound),
        "not json" => new HttpRequestException("ListenBrainz did not answer with JSON.", new JsonException()),
        "refused" => new HttpRequestException("Deezer refused the request (600)."),
        "canceled" => new TaskCanceledException(),
        _ => new InvalidOperationException(),
    };
}

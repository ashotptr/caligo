using Microsoft.Extensions.Time.Testing;
using Moq;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Music;
using Xunit;

namespace Caligo.Catalog.UnitTests;

public class NewReleaseTests
{
    private readonly Mock<IArtistWatchStore> _watch = new();
    private readonly Mock<IMusicWorkerStore> _worker = new();
    private readonly Mock<ISpotifyCatalog> _spotify = new();
    private readonly Mock<IDeezerCatalog> _deezer = new();
    private readonly Mock<IMusicRequestStore> _requests = new();
    private readonly Mock<IMusicRemovalStore> _removalStore = new();
    private readonly Mock<ICatalogViewer> _viewer = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
    private readonly List<MusicRequest> _queued = new();
    private readonly List<MusicArtistWatch> _saved = new();
    private readonly MusicRules _rules = new() { NewReleasesEnabled = true, NewReleasesPerScan = 2 };

    public NewReleaseTests()
    {
        _spotify.Setup(s => s.IsConfigured).Returns(true);
        _watch.Setup(w => w.SaveAsync(It.IsAny<MusicArtistWatch>(), It.IsAny<CancellationToken>()))
              .Callback((MusicArtistWatch watch, CancellationToken _) => _saved.Add(watch))
              .Returns(Task.CompletedTask);
        _requests.Setup(s => s.AddAsync(It.IsAny<MusicRequest>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync((MusicRequest request, CancellationToken _) =>
                 {
                     request.RequestId = _queued.Count + 1;
                     _queued.Add(request);

                     return request;
                 });
    }

    private NewReleaseScanner Scanner(bool withDeezer = false)
    {
        var engine = new Mock<Caligo.Catalog.Application.Abstractions.ICaligoEngine>();
        var sync = new Mock<IMusicSync>();
        var requests = new MusicRequestService(
            _requests.Object, _removalStore.Object,
            new MusicRemovalService(_removalStore.Object, engine.Object, _viewer.Object, sync.Object, _time),
            Mock.Of<IPendingMusic>(), engine.Object, _viewer.Object, sync.Object, _time);

        return new NewReleaseScanner(_watch.Object, _worker.Object, _spotify.Object, requests, _rules, _time,
            deezer: withDeezer ? _deezer.Object : null);
    }

    private static SpotifyAlbum Album(string id, string name, string date) =>
        new(id, name, "Band", $"https://open.spotify.com/album/{id}", date, 10, "album");

    [Fact]
    public async Task TheFirstCheck_OnlyNotesTheDayWatchingStarts()
    {
        _watch.Setup(w => w.ListAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[] { new WatchedArtist(1, "Band", null) });
        _spotify.Setup(s => s.FindArtistAsync("Band", It.IsAny<CancellationToken>())).ReturnsAsync(new SpotifyArtist("sp-band", "Band"));

        var result = await Scanner().ScanAsync();

        Assert.Equal(0, result.Queued);
        Assert.Equal(("sp-band", new DateOnly(2026, 11, 30)), (_saved.Single().SpotifyArtistId, _saved.Single().WatchingSince));
        _spotify.Verify(s => s.ArtistAlbumsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task LaterChecks_QueueOnlyNewUnknownAlbums_UpToTheNightlyCap()
    {
        var watch = new MusicArtistWatch { ArtistId = 1, SpotifyArtistId = "sp-band", WatchingSince = new DateOnly(2026, 10, 1) };
        _watch.Setup(w => w.ListAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[] { new WatchedArtist(1, "Band", watch) });
        _spotify.Setup(s => s.ArtistAlbumsAsync("sp-band", It.IsAny<CancellationToken>())).ReturnsAsync(new[]
        {
            Album("old", "Old", "2025-05-01"),
            Album("known", "Known", "2026-10-05"),
            Album("first", "First", "2026-10-10"),
            Album("month", "Month", "2026-11"),
            Album("third", "Third", "2026-11-20")
        });
        _watch.Setup(w => w.AlbumKnownAsync("Known", "Band", "known", It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await Scanner().ScanAsync();

        Assert.Equal(2, result.Queued);
        Assert.Equal(new[] { "first", "month" }, _queued.Select(request => request.SpotifyAlbumId));
        Assert.All(_queued, request => Assert.Equal(
            (MusicRequest.NewReleaseSource, MusicRequest.PriorityNewReleases, MusicRequest.Curator),
            (request.Source, request.Priority, request.OwnerName)));
        Assert.Equal("Band - First, Band - Month", _saved.Single().LastFound);
    }

    [Fact]
    public async Task SwitchedOff_NothingIsChecked()
    {
        _rules.NewReleasesEnabled = false;

        var result = await Scanner().ScanAsync();

        Assert.False(result.Ran);
        _watch.Verify(w => w.ListAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SpotifyAskingToWait_StopsTheCheckEarly()
    {
        _watch.Setup(w => w.ListAsync(It.IsAny<CancellationToken>()))
              .ReturnsAsync(new[] { new WatchedArtist(1, "Band", null), new WatchedArtist(2, "Other", null) });
        _spotify.Setup(s => s.FindArtistAsync("Band", It.IsAny<CancellationToken>()))
                .ThrowsAsync(new MusicSourceBusyException("Spotify", TimeSpan.FromSeconds(30)));

        var result = await Scanner().ScanAsync();

        Assert.StartsWith("Stopped early", result.Summary);
        _spotify.Verify(s => s.FindArtistAsync("Other", It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task WithoutSpotify_DeezerFindsTheNewAlbums_AndNeverAsksTwice()
    {
        _spotify.Setup(s => s.IsConfigured).Returns(false);
        var watch = new MusicArtistWatch { ArtistId = 1, WatchingSince = new DateOnly(2026, 10, 1) };
        var artist = new SpotifyArtist("27", "Band");
        _watch.Setup(w => w.ListAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[] { new WatchedArtist(1, "Band", watch) });
        _deezer.Setup(d => d.FindArtistAsync("Band", It.IsAny<CancellationToken>())).ReturnsAsync(artist);
        _deezer.Setup(d => d.ArtistAlbumsAsync(artist, It.IsAny<CancellationToken>())).ReturnsAsync(new[]
        {
            new SpotifyAlbum("10", "Asked", "Band", "https://www.deezer.com/album/10", "2026-10-05", 0, "album"),
            new SpotifyAlbum("11", "Fresh", "Band", "https://www.deezer.com/album/11", "2026-11-02", 0, "single"),
            new SpotifyAlbum("12", "Old", "Band", "https://www.deezer.com/album/12", "2025-01-01", 0, "album")
        });
        _watch.Setup(w => w.RequestedAsync("Asked", "Band", "https://www.deezer.com/album/10", It.IsAny<CancellationToken>()))
              .ReturnsAsync(true);

        var result = await Scanner(withDeezer: true).ScanAsync();

        Assert.Equal(1, result.Queued);
        Assert.Equal(("https://www.deezer.com/album/11", "Fresh", (string?)null),
            (_queued.Single().ResolvedUrl, _queued.Single().Title, _queued.Single().SpotifyAlbumId));
        Assert.Null(_saved.Single().SpotifyArtistId);
        _spotify.Verify(s => s.FindArtistAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}

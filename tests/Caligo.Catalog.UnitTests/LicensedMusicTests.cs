using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Engine;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Music;
using Caligo.SharedKernel;
using Xunit;

namespace Caligo.Catalog.UnitTests;

public class LicensedMusicTests
{
    private static readonly Caller Writer = new("identity-writer", false, IsWriter: true);

    private readonly Mock<IJamendoCatalog> _jamendo = new();
    private readonly Mock<IMusicRequestStore> _requests = new();
    private readonly Mock<IMusicRemovalStore> _removalStore = new();
    private readonly Mock<IMusicWorkerStore> _worker = new();
    private readonly Mock<ICaligoEngine> _engine = new();
    private readonly Mock<ICatalogViewer> _viewer = new();
    private readonly Mock<IMusicSync> _sync = new();
    private readonly Mock<IMusicRequesters> _requesters = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
    private MusicRequest? _queued;

    public LicensedMusicTests()
    {
        _jamendo.Setup(j => j.IsConfigured).Returns(true);
        _engine.Setup(e => e.IsConfigured).Returns(true);
        _viewer.Setup(v => v.UserName).Returns("ashot");
        _requesters.Setup(r => r.CanAddAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _worker.Setup(w => w.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new WorkerState(false, 0, null, null, 0, null, null));
        _requests.Setup(s => s.AddAsync(It.IsAny<MusicRequest>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync((MusicRequest request, CancellationToken _) =>
                 {
                     request.RequestId = 3;
                     _queued = request;

                     return request;
                 });
    }

    private MusicRequestService Requests() =>
        new(_requests.Object, _removalStore.Object,
            new MusicRemovalService(_removalStore.Object, _engine.Object, _viewer.Object, _sync.Object, _time),
            Mock.Of<IPendingMusic>(), _engine.Object, _viewer.Object, _sync.Object, _time);

    private LicensedMusicService Service() => new(_jamendo.Object, Requests(), _viewer.Object);

    private static LicensedLinksCommand Links(string tracks) => new(
        "Open Album", "Free Band", "Free Music Archive", "https://freemusicarchive.org/music/free-band/open-album",
        "CC BY 4.0", "https://creativecommons.org/licenses/by/4.0/", "Free Band", null, tracks);

    [Theory]
    [InlineData("http://creativecommons.org/licenses/by-nc-sa/3.0/", "CC BY-NC-SA 3.0")]
    [InlineData("https://creativecommons.org/licenses/by/4.0/", "CC BY 4.0")]
    [InlineData("https://creativecommons.org/publicdomain/zero/1.0/", "CC0 1.0")]
    [InlineData(null, "Creative Commons")]
    public void LicenceNames_ComeFromTheirLinks(string? url, string name)
    {
        Assert.Equal(name, Licences.NameOf(url));
    }

    [Fact]
    public async Task PastedLinks_MustBeHttpsMp3Links()
    {
        var result = await Service().AddLinksAsync(Links("http://example.org/a.mp3 | A"), Writer);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.Contains("Line 1", result.Error);
    }

    [Fact]
    public async Task PastedLinks_BecomeALicensedDownload()
    {
        var result = await Service().AddLinksAsync(
            Links("# songs\nhttps://files.freemusicarchive.org/one.mp3 | One\nhttps://files.freemusicarchive.org/two.mp3"), Writer);

        var payload = JsonNode.Parse(_queued!.Payload!)!;

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal((MusicRequest.LinkSource, MusicRequest.LicensedFetch), (_queued.Source, _queued.FetchKind));
        Assert.Equal("CC BY 4.0", (string?)payload["licence"]!["name"]);
        Assert.Equal(new[] { "One", "Track 2" }, payload["tracks"]!.AsArray().Select(track => (string?)track!["title"]));
    }

    [Fact]
    public async Task AJamendoAlbum_KeepsEachSongsLicenceAndBacklink()
    {
        _jamendo.Setup(j => j.AlbumAsync("42", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new JamendoAlbum("42", "Open Album", "Free Band", "https://usercontent.jamendo.com/a.jpg", "2024-01-01",
                    "https://www.jamendo.com/album/42", new[]
                    {
                        new JamendoTrack("2", "Two", "Free Band", 2, "https://prod-1.storage.jamendo.com/2.mp3",
                            "http://creativecommons.org/licenses/by-sa/3.0/", "https://www.jamendo.com/track/2"),
                        new JamendoTrack("1", "One", "Free Band", 1, "https://prod-1.storage.jamendo.com/1.mp3",
                            "http://creativecommons.org/licenses/by-sa/3.0/", "https://www.jamendo.com/track/1")
                    }));

        await Service().AddJamendoAsync("42", Writer);

        var payload = JsonNode.Parse(_queued!.Payload!)!;
        var first = payload["tracks"]![0]!;

        Assert.Equal(("jamendo:42", "42"), (_queued.Query, _queued.JamendoAlbumId));
        Assert.Equal("One", (string?)first["title"]);
        Assert.Equal("CC BY-SA 3.0", (string?)first["licence"]!["name"]);
        Assert.Equal("https://www.jamendo.com/track/1", (string?)first["source"]!["url"]);
    }

    [Fact]
    public async Task WithoutAJamendoKey_SearchSaysSo()
    {
        _jamendo.Setup(j => j.IsConfigured).Returns(false);

        Assert.Equal(ResultStatus.Unavailable, (await Service().SearchJamendoAsync("ambient", Writer)).Status);
    }

    [Fact]
    public async Task TheWorker_SendsLicensedAlbumsToTheirOwnEngineScript()
    {
        string? sent = null;
        _requests.SetupSequence(s => s.ClaimAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<short>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new MusicRequest
                 {
                     RequestId = 8, Source = MusicRequest.LinkSource, FetchKind = MusicRequest.LicensedFetch, Query = "https://x.org/a",
                     Title = "Open Album", Artist = "Free Band", Payload = "{\"title\":\"Open Album\"}", RequestedBy = "identity-writer",
                     OwnerName = "ashot", Attempts = 1
                 });
        _engine.Setup(e => e.LicensedFetchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
               .Callback((string request, CancellationToken _) => sent = request)
               .Returns(Lines("SUCCESS. Album ready at: free-band-open-album"));

        await new MusicWorker(_requests.Object, _removalStore.Object, _worker.Object, Requests(), _engine.Object, Mock.Of<ISpotifyCatalog>(),
            _requesters.Object, Mock.Of<IMusicDisk>(), _sync.Object, new MusicRules(), _time).RunOnceAsync(CancellationToken.None);

        Assert.Equal("ashot", (string?)JsonNode.Parse(sent!)!["owner"]);
        _engine.Verify(e => e.RequestSongAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _requests.Verify(s => s.FinishAsync(8, MusicRequest.AwaitingApproval, It.IsAny<string>(), It.IsAny<FetchOutcome>(), It.IsAny<string>(),
            It.IsAny<DateTime>(), It.IsAny<CancellationToken>()));
    }

    private static async IAsyncEnumerable<string> Lines(params string[] lines)
    {
        foreach (var line in lines)
        {
            await Task.Yield();

            yield return line;
        }
    }
}

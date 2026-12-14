using System.Runtime.CompilerServices;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Engine;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Music;
using Caligo.SharedKernel;
using Xunit;

namespace Caligo.Catalog.UnitTests;

public class MusicBatchTests
{
    private static readonly Caller Writer = new("identity-writer", false, IsWriter: true);
    private static readonly MusicRules Rules = new();

    private readonly Mock<IMusicRequestStore> _requests = new();
    private readonly Mock<IMusicRemovalStore> _removalStore = new();
    private readonly Mock<IMusicWorkerStore> _worker = new();
    private readonly Mock<ISpotifyCatalog> _spotify = new();
    private readonly Mock<IDeezerCatalog> _deezer = new();
    private readonly Mock<ICaligoEngine> _engine = new();
    private readonly Mock<ICatalogViewer> _viewer = new();
    private readonly Mock<IMusicSync> _sync = new();
    private readonly Mock<IMusicRequesters> _requesters = new();
    private readonly Mock<IMusicDisk> _disk = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
    private readonly List<MusicRequest> _added = new();

    public MusicBatchTests()
    {
        _engine.Setup(e => e.IsConfigured).Returns(true);
        _viewer.Setup(v => v.UserName).Returns("ashot");
        _requesters.Setup(r => r.CanAddAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _worker.Setup(w => w.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new WorkerState(false, 0, null, null, 0, null, null));
        _requests.Setup(s => s.AddAsync(It.IsAny<MusicRequest>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync((MusicRequest request, CancellationToken _) =>
                 {
                     request.RequestId = _added.Count + 1;
                     _added.Add(request);

                     return request;
                 });
    }

    private MusicRequestService Requests() =>
        new(_requests.Object, _removalStore.Object,
            new MusicRemovalService(_removalStore.Object, _engine.Object, _viewer.Object, _sync.Object, _time),
            Mock.Of<IPendingMusic>(), _engine.Object, _viewer.Object, _sync.Object, _time);

    private MusicBatchService Batch() =>
        new(Requests(), _requests.Object, _worker.Object, _spotify.Object, _viewer.Object, Rules, _time);

    private MusicWorker Worker(bool withDeezer = false) =>
        new(_requests.Object, _removalStore.Object, _worker.Object, Requests(), _engine.Object, _spotify.Object, _requesters.Object,
            _disk.Object, _sync.Object, Rules, _time, deezer: withDeezer ? _deezer.Object : null);

    private static async IAsyncEnumerable<string> Lines(params string[] lines)
    {
        foreach (var line in lines)
        {
            await Task.Yield();

            yield return line;
        }
    }

    [Fact]
    public void ListLines_AreSorted_IntoLinksNamesAndMistakes()
    {
        var lines = MusicLines.Read(
            "# my list\n\nhttps://open.spotify.com/intl-de/album/4LH4d3cOWNNsVw41Gqt2kv?si=x\r\n" +
            "spotify:track:6rqhFgbbKwnb9MLmUQDhG6\nArctic Monkeys - AM\nRadiohead – OK Computer\nnot a line");

        Assert.Equal(new[] { 3, 4, 5, 6, 7 }, lines.Select(line => line.Number));
        Assert.Equal("https://open.spotify.com/album/4LH4d3cOWNNsVw41Gqt2kv", lines[0].Url);
        Assert.Equal("4LH4d3cOWNNsVw41Gqt2kv", lines[0].SpotifyAlbumId);
        Assert.Equal("https://open.spotify.com/track/6rqhFgbbKwnb9MLmUQDhG6", lines[1].Url);
        Assert.Null(lines[1].SpotifyAlbumId);
        Assert.Equal((LineKind.ArtistAndAlbum, "Arctic Monkeys", "AM"), (lines[2].Kind, lines[2].Artist, lines[2].Album));
        Assert.Equal(("Radiohead", "OK Computer"), (lines[3].Artist, lines[3].Album));
        Assert.Equal(LineKind.Invalid, lines[4].Kind);
    }

    [Theory]
    [InlineData("01:00", "06:00", "2026-11-30T03:00", "2026-11-30T01:00")]
    [InlineData("01:00", "06:00", "2026-11-30T06:00", null)]
    [InlineData("22:00", "04:00", "2026-11-30T23:30", "2026-11-30T22:00")]
    [InlineData("22:00", "04:00", "2026-12-01T02:00", "2026-11-30T22:00")]
    [InlineData("22:00", "04:00", "2026-11-30T12:00", null)]
    public void TheNightWindow_WorksAcrossMidnight(string start, string end, string at, string? expected)
    {
        var window = MusicSchedule.WindowStart(DateTime.Parse(at), TimeOnly.Parse(start), TimeOnly.Parse(end));

        Assert.Equal(expected is null ? null : DateTime.Parse(expected), window);
    }

    [Fact]
    public void ListsRunOnlyInTheWindow_UntilItsCapIsUsed()
    {
        var at3amYerevan = new DateTime(2026, 11, 29, 23, 0, 0);
        var windowStart = new DateTime(2026, 11, 29, 21, 0, 0);

        Assert.Equal(MusicRequest.PriorityNow, MusicSchedule.Plan(new WorkerState(false, 0, null, null, 0, null, null), new DateTime(2026, 11, 30, 12, 0, 0), Rules).MaxPriority);
        Assert.Equal(MusicRequest.PriorityNewReleases, MusicSchedule.Plan(new WorkerState(false, 0, null, null, 0, null, null), at3amYerevan, Rules).MaxPriority);
        Assert.Equal(windowStart, MusicSchedule.Plan(new WorkerState(false, 0, null, null, 0, null, null), at3amYerevan, Rules).WindowStart);
        Assert.Equal(MusicRequest.PriorityNow, MusicSchedule.Plan(new WorkerState(false, 0, null, windowStart, 20, null, null), at3amYerevan, Rules).MaxPriority);
        Assert.Equal(MusicRequest.PriorityNewReleases, MusicSchedule.Plan(new WorkerState(false, 0, null, windowStart.AddDays(-1), 20, null, null), at3amYerevan, Rules).MaxPriority);
    }

    [Fact]
    public void PauseStopsEverything_AndRunNowOpensTheLine()
    {
        var noon = new DateTime(2026, 11, 30, 12, 0, 0);

        Assert.Null(MusicSchedule.Plan(new WorkerState(true, 5, noon.AddHours(1), null, 0, null, null), noon, Rules).MaxPriority);

        var running = MusicSchedule.Plan(new WorkerState(false, 5, noon.AddHours(1), null, 0, null, null), noon, Rules);

        Assert.Equal((MusicRequest.PriorityNewReleases, true), (running.MaxPriority, running.UsesRunNow));
        Assert.Equal(MusicRequest.PriorityNow, MusicSchedule.Plan(new WorkerState(false, 5, noon.AddHours(-1), null, 0, null, null), noon, Rules).MaxPriority);
    }

    [Fact]
    public void ARequestNobodyTypedIn_IsShownAsCuration()
    {
        var automatic = new MusicRequest { RequestedBy = MusicRequest.Curator, OwnerName = MusicRequest.Curator, Status = MusicRequest.Queued };
        var person = new MusicRequest { RequestedBy = "identity-writer", OwnerName = "levon", Status = MusicRequest.Queued };

        Assert.Equal("New releases", MusicRequestService.ToDto(automatic).OwnerName);
        Assert.Equal("levon", MusicRequestService.ToDto(person).OwnerName);
    }

    [Fact]
    public async Task RunAll_OpensTheLineForEveryWaitingListAlbumForADay()
    {
        _worker.Setup(w => w.QueuedByPriorityAsync(It.IsAny<CancellationToken>()))
               .ReturnsAsync(new Dictionary<short, int>
               {
                   [MusicRequest.PriorityNow] = 1, [MusicRequest.PriorityLists] = 250, [MusicRequest.PriorityNewReleases] = 3
               });

        Assert.Equal(ResultStatus.Forbidden, (await Batch().RunAllAsync(Writer)).Status);
        Assert.Equal(ResultStatus.Ok, (await Batch().RunAllAsync(new Caller("identity-admin", true))).Status);

        var dayLater = new DateTime(2026, 12, 1, 12, 0, 0);
        _worker.Verify(w => w.SetRunNowAsync(253, It.Is<DateTime?>(until => until == dayLater), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AList_IsQueuedLineByLine()
    {
        _requests.Setup(s => s.FindActiveAsync("Arctic Monkeys - AM", null, It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new MusicRequest { RequestId = 40, Status = MusicRequest.Queued });

        var result = (await Batch().AddListAsync(
            "https://open.spotify.com/album/4LH4d3cOWNNsVw41Gqt2kv\nArctic Monkeys - AM\nRadiohead - OK Computer\nnonsense", Writer)).Value!;

        Assert.Equal((2, 1, 1), (result.Queued, result.AlreadyWaiting, result.Refused));
        Assert.All(_added, request => Assert.Equal((MusicRequest.ListSource, MusicRequest.PriorityLists, "ashot"),
            (request.Source, request.Priority, request.OwnerName)));
        Assert.Equal(("Radiohead", "OK Computer", (string?)null), (_added[1].Artist, _added[1].Title, _added[1].ResolvedUrl));
    }

    [Fact]
    public async Task AListAddedForSomeone_IsTheirsAndNotCurations()
    {
        await Batch().AddListForAsync("https://open.spotify.com/album/4LH4d3cOWNNsVw41Gqt2kv", "identity-owner", "owner");

        Assert.Equal(("identity-owner", "owner", MusicRequest.ListSource), (_added[0].RequestedBy, _added[0].OwnerName, _added[0].Source));
    }

    [Fact]
    public async Task TooLongAList_IsRefused()
    {
        var text = string.Join('\n', Enumerable.Range(1, Rules.MaxListLines + 1).Select(i => $"Band {i} - Album"));

        Assert.Equal(ResultStatus.Invalid, (await Batch().AddListAsync(text, Writer)).Status);
    }

    [Fact]
    public async Task ANamedAlbum_IsLookedUpOnSpotifyBeforeDownloading()
    {
        _time.SetUtcNow(new DateTimeOffset(2026, 11, 30, 22, 0, 0, TimeSpan.Zero));
        _requests.SetupSequence(s => s.ClaimAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<short>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new MusicRequest
                 {
                     RequestId = 5, Source = MusicRequest.ListSource, Priority = MusicRequest.PriorityLists, Query = "Radiohead - OK Computer",
                     Artist = "Radiohead", Title = "OK Computer", RequestedBy = "identity-writer", OwnerName = "ashot", Attempts = 1
                 });
        _spotify.Setup(s => s.IsConfigured).Returns(true);
        var album = new SpotifyAlbum("6dVIqQ8qmQ5GBnJ9shOYGE", "OK Computer", "Radiohead", "https://open.spotify.com/album/6dVIqQ8qmQ5GBnJ9shOYGE", "1997-05-21", 12, "album");
        _spotify.Setup(s => s.FindAlbumAsync("Radiohead", "OK Computer", It.IsAny<CancellationToken>())).ReturnsAsync(album);
        _requests.Setup(s => s.ResolveAsync(5, album, It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _engine.Setup(e => e.AlbumFetchAsync("ashot", album.Url, true, It.IsAny<CancellationToken>()))
               .Returns(Lines("SUCCESS. Album ready at: radiohead-ok-computer"));

        await Worker().RunOnceAsync(CancellationToken.None);

        _worker.Verify(w => w.ConsumeAsync(false, new DateTime(2026, 11, 30, 21, 0, 0), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()));
        _requests.Verify(s => s.FinishAsync(5, MusicRequest.AwaitingApproval, It.IsAny<string>(), It.IsAny<FetchOutcome>(), It.IsAny<string>(),
            It.IsAny<DateTime>(), It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task WithoutSpotifyKeys_ANamedAlbumIsMarkedUnresolved()
    {
        _requests.SetupSequence(s => s.ClaimAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<short>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new MusicRequest
                 {
                     RequestId = 6, Source = MusicRequest.ListSource, Priority = MusicRequest.PriorityLists, Query = "Band - Record",
                     Artist = "Band", Title = "Record", RequestedBy = "identity-writer", OwnerName = "ashot", Attempts = 1
                 });

        await Worker().RunOnceAsync(CancellationToken.None);

        _requests.Verify(s => s.FinishAsync(6, MusicRequest.Unresolved, It.IsAny<string>(), null, null, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()));
        _engine.Verify(e => e.RequestSongAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task WhenSpotifyIsDown_ANamedAlbumIsFoundOnDeezer_AndFetchedFromItsLink()
    {
        _requests.SetupSequence(s => s.ClaimAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<short>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new MusicRequest
                 {
                     RequestId = 7, Source = MusicRequest.ListSource, Priority = MusicRequest.PriorityLists, Query = "Daft Punk - Discovery",
                     Artist = "Daft Punk", Title = "Discovery", RequestedBy = "identity-writer", OwnerName = "ashot", Attempts = 1
                 });
        var album = new SpotifyAlbum("302127", "Discovery", "Daft Punk", "https://www.deezer.com/album/302127", null, 14, "album");
        _deezer.Setup(d => d.FindAlbumAsync("Daft Punk", "Discovery", It.IsAny<CancellationToken>())).ReturnsAsync(album);
        _requests.Setup(s => s.ResolveLinkAsync(7, album.Url, "Discovery", "Daft Punk", It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync(true);
        _engine.Setup(e => e.AlbumFetchAsync("ashot", album.Url, false, It.IsAny<CancellationToken>()))
               .Returns(Lines("SUCCESS. Album ready at: daft-punk-discovery"));

        await Worker(withDeezer: true).RunOnceAsync(CancellationToken.None);

        _requests.Verify(s => s.FinishAsync(7, MusicRequest.AwaitingApproval, It.IsAny<string>(), It.IsAny<FetchOutcome>(), It.IsAny<string>(),
            It.IsAny<DateTime>(), It.IsAny<CancellationToken>()));
        _requests.Verify(s => s.ResolveAsync(It.IsAny<int>(), It.IsAny<SpotifyAlbum>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _spotify.Verify(s => s.FindAlbumAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("https://open.spotify.com/intl-de/album/6dVIqQ8qmQ5GBnJ9shOYGE?si=x", "https://open.spotify.com/album/6dVIqQ8qmQ5GBnJ9shOYGE")]
    [InlineData("spotify:track:6rqhFgbbKwnb9MLmUQDhG6", "https://open.spotify.com/track/6rqhFgbbKwnb9MLmUQDhG6")]
    [InlineData("https://www.deezer.com/en/album/302127", "https://www.deezer.com/album/302127")]
    [InlineData("Daft Punk One More Time", null)]
    [InlineData("https://example.test/album/1", null)]
    public void ReleaseLinks_AreRecognisedAndTidied(string text, string? link)
    {
        Assert.Equal(link, MusicLines.ReleaseLink(text));
    }
}

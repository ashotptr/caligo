using Microsoft.Extensions.Time.Testing;
using Moq;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Collections;
using Caligo.Catalog.Application.Contents;
using Caligo.Catalog.Application.Engine;
using Caligo.SharedKernel;
using Xunit;

namespace Caligo.Catalog.UnitTests;

public class ThesaurariumServiceTests
{
    private static readonly Caller Reader = new("identity-1", false);
    private static readonly Caller Writer = new("identity-writer", false, IsWriter: true);
    private static readonly Caller Admin = new("identity-admin", true);

    private readonly Mock<ICollectionStore> _store = new();
    private readonly Mock<ICatalogViewer> _viewer = new();
    private readonly Mock<ICaligoEngine> _engine = new();
    private readonly Mock<IMixtapeLookup> _mixtape = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero));

    public ThesaurariumServiceTests()
    {
        _viewer.Setup(v => v.HiddenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(HiddenMusic.None);
        _viewer.Setup(v => v.PublicHiddenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(HiddenMusic.None);
        _viewer.Setup(v => v.UserName).Returns("ashot");
        _engine.Setup(e => e.IsConfigured).Returns(true);
        _store.Setup(s => s.OwnsAsync(It.IsAny<int>(), Reader.UserId!, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _store.Setup(s => s.MissingContentAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
              .ReturnsAsync(Array.Empty<int>());
    }

    private CollectionService Collections() => new(_store.Object, _viewer.Object, _time);

    private CaligoService Caligo() => new(_engine.Object, _viewer.Object, _mixtape.Object);

    private static HiddenMusic Hiding(params int[] contentIds) =>
        new(contentIds, Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>());

    [Fact]
    public async Task Guests_HaveNoCollections()
    {
        var result = await Collections().ListAsync(Caller.Anonymous);

        Assert.Equal(ResultStatus.Unauthorized, result.Status);
        _store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ACollection_NeedsAName(string name)
    {
        var result = await Collections().CreateAsync(new CollectionNameCommand(name), Reader);

        Assert.Equal(ResultStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task ACollectionName_HasAnUpperLimit()
    {
        var result = await Collections().CreateAsync(new CollectionNameCommand(new string('x', 101)), Reader);

        Assert.Equal(ResultStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task TheSameNameTwice_IsAConflict()
    {
        _store.Setup(s => s.NameTakenAsync(Reader.UserId!, "Late Night", null, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await Collections().CreateAsync(new CollectionNameCommand("Late Night"), Reader);

        Assert.Equal(ResultStatus.Conflict, result.Status);
    }

    [Fact]
    public async Task ANewCollection_IsCreatedUnderItsTrimmedName()
    {
        _store.Setup(s => s.CreateAsync(Reader.UserId!, "Late Night", It.Is<DateTime>(at => at.Kind == DateTimeKind.Unspecified), It.IsAny<CancellationToken>()))
              .ReturnsAsync(new CollectionSummaryDto(7, "Late Night", 0, 0, null));

        var result = await Collections().CreateAsync(new CollectionNameCommand("  Late Night "), Reader);

        Assert.True(result.IsSuccess);
        Assert.Equal(7, result.Value!.CollectionId);
    }

    [Fact]
    public async Task SomeoneElsesCollection_LooksLikeItDoesNotExist()
    {
        _store.Setup(s => s.OwnsAsync(5, Reader.UserId!, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await Collections().AddAsync(5, new AddTitlesCommand(new[] { 1 }), Reader);

        Assert.Equal(ResultStatus.NotFound, result.Status);
        _store.Verify(s => s.AddAsync(It.IsAny<int>(), It.IsAny<IReadOnlyList<int>>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task APrivateTitleOfSomeoneElse_CannotBeAdded()
    {
        _viewer.Setup(v => v.HiddenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Hiding(42));

        var result = await Collections().AddAsync(5, new AddTitlesCommand(new[] { 41, 42 }), Reader);

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task AMissingTitle_CannotBeAdded()
    {
        _store.Setup(s => s.MissingContentAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
              .ReturnsAsync(new[] { 99 });

        var result = await Collections().AddAsync(5, new AddTitlesCommand(new[] { 99 }), Reader);

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task TooManyTitlesAtOnce_AreRejected()
    {
        var ids = Enumerable.Range(1, CollectionService.MaxTitlesPerAdd + 1).ToArray();

        var result = await Collections().AddAsync(5, new AddTitlesCommand(ids), Reader);

        Assert.Equal(ResultStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task RepeatedTitles_AreAddedOnce()
    {
        _store.Setup(s => s.AddAsync(5, It.Is<IReadOnlyList<int>>(ids => ids.SequenceEqual(new[] { 3, 4 })), It.Is<DateTime>(at => at.Kind == DateTimeKind.Unspecified), It.IsAny<CancellationToken>()))
              .ReturnsAsync(new AddTitlesResult(2, 0));

        var result = await Collections().AddAsync(5, new AddTitlesCommand(new[] { 3, 4, 3 }), Reader);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value!.Added);
    }

    [Fact]
    public async Task SignedInListeners_KeepTheirAiMemoryOnTheirAccount()
    {
        _engine.Setup(e => e.AskAsync("user-identity-1", "who sang Creep", It.IsAny<CancellationToken>()))
               .ReturnsAsync(new AskAnswer("Radiohead", Array.Empty<AskSong>()));

        var result = await Caligo().AskAsync(new AskCommand("who sang Creep", "sess_1_abc"), Reader);

        Assert.Equal("Radiohead", result.Value!.Text);
    }

    [Fact]
    public async Task Guests_UseTheirBrowsersAiSession()
    {
        _engine.Setup(e => e.AskAsync("sess_1729_abc123", "hi", It.IsAny<CancellationToken>()))
               .ReturnsAsync(new AskAnswer("hello", Array.Empty<AskSong>()));

        var result = await Caligo().AskAsync(new AskCommand("hi", "sess_1729_abc123"), Caller.Anonymous);

        Assert.True(result.IsSuccess);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("has spaces")]
    [InlineData("$(rm -rf /)")]
    public async Task AGuestWithoutAUsableSession_IsAskedForOne(string? session)
    {
        var result = await Caligo().AskAsync(new AskCommand("hi", session), Caller.Anonymous);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        _engine.Verify(e => e.AskAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ASilentAi_IsReportedAsAFailedConnection()
    {
        _engine.Setup(e => e.AskAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
               .ReturnsAsync((AskAnswer?)null);

        var result = await Caligo().AskAsync(new AskCommand("hi", null), Reader);

        Assert.Equal(ResultStatus.Unavailable, result.Status);
        Assert.Equal("Connection Failed", result.Error);
    }

    [Fact]
    public async Task OnlyMixtapeSongs_GoToTheLiveRadio()
    {
        _mixtape.Setup(m => m.TrackAsync(8, It.IsAny<CancellationToken>())).ReturnsAsync((MixtapeTrack?)null);

        var result = await Caligo().QueueAsync(new QueueTrackCommand(8), Caller.Anonymous);

        Assert.Equal(ResultStatus.NotFound, result.Status);
        _engine.Verify(e => e.QueueToRadioAsync(It.IsAny<RadioQueueRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task QueueToLiveRadio_SendsCaligoThePathAndTheCatalogsNames()
    {
        _mixtape.Setup(m => m.TrackAsync(8, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MixtapeTrack("arctic-monkeys-am", "arabella.mp3", "Arabella", "Arctic Monkeys", "AM"));
        _engine.Setup(e => e.QueueToRadioAsync(new RadioQueueRequest("arctic-monkeys-am/arabella.mp3", "Arctic Monkeys", "AM", "Arabella"), It.IsAny<CancellationToken>()))
               .ReturnsAsync(new RadioQueueResult(true, "Queued successfully", "/tmp/radio_1.mp3"));

        var result = await Caligo().QueueAsync(new QueueTrackCommand(8), Caller.Anonymous);

        Assert.Equal("/tmp/radio_1.mp3", result.Value!.TrackId);
    }

    [Fact]
    public async Task APrivateSongOfSomeoneElse_StaysOffTheLiveRadio()
    {
        _viewer.Setup(v => v.PublicHiddenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Hiding(8));
        _mixtape.Setup(m => m.TrackAsync(8, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MixtapeTrack("private-album", "secret.mp3", "Secret", "Someone", "Private"));

        var result = await Caligo().QueueAsync(new QueueTrackCommand(8), Reader);

        Assert.Equal(ResultStatus.NotFound, result.Status);
        _engine.Verify(e => e.QueueToRadioAsync(It.IsAny<RadioQueueRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AnOwnersOwnPrivateSong_StillStaysOffTheLiveRadio()
    {
        _viewer.Setup(v => v.PublicHiddenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Hiding(8));
        _mixtape.Setup(m => m.TrackAsync(8, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MixtapeTrack("my-album", "mine.mp3", "Mine", "Me", "Private"));

        var result = await Caligo().QueueAsync(new QueueTrackCommand(8), Writer);

        Assert.Equal(ResultStatus.NotFound, result.Status);
        _engine.Verify(e => e.QueueToRadioAsync(It.IsAny<RadioQueueRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("100", 100)]
    [InlineData("-5", 0)]
    [InlineData("later", 0)]
    public async Task TheReleaseCursor_IsWhereThePageStarts(string? cursor, int offset)
    {
        var catalog = new Mock<ICatalogReader>();

        catalog.Setup(c => c.GetReleasesAsync(null, 4, null, offset, CatalogService.MaxPageSize, null, null, new ReleaseFilters(null, null, null), It.IsAny<CancellationToken>()))
               .ReturnsAsync(new PagedResult<ReleaseSummaryDto>());

        await new CatalogService(catalog.Object).GetReleasesAsync("  ", 4, null, cursor, 1000);

        catalog.VerifyAll();
    }

    [Theory]
    [InlineData("  Anime ", "Anime")]
    [InlineData("anime", "anime")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public async Task TheGenreFilter_IsTrimmedAndBlankMeansAll(string? genre, string? expected)
    {
        var catalog = new Mock<ICatalogReader>();

        catalog.Setup(c => c.GetReleasesAsync(null, null, expected, 0, 10, null, null, new ReleaseFilters(null, null, null), It.IsAny<CancellationToken>()))
               .ReturnsAsync(new PagedResult<ReleaseSummaryDto>());

        await new CatalogService(catalog.Object).GetReleasesAsync(null, null, genre, null, 10);

        catalog.VerifyAll();
    }

    [Theory]
    [InlineData(" Album ", 1990, "Newest", "album", 1990, "newest")]
    [InlineData("single", 2020, "plays", "single", 2020, "plays")]
    [InlineData(null, null, " ADDED ", null, null, "added")]
    [InlineData("movie", 1995, "loudest", null, null, null)]
    [InlineData(null, 1890, "title", null, null, null)]
    [InlineData(null, 2100, null, null, null, null)]
    [InlineData(null, 1999, null, null, null, null)]
    public void ReleaseFilters_KeepOnlyKnownChoices(
        string? kind, int? decade, string? sort, string? expectedKind, int? expectedDecade, string? expectedSort)
    {
        Assert.Equal(new ReleaseFilters(expectedKind, expectedDecade, expectedSort), ReleaseFilters.Parse(kind, decade, sort));
    }

    [Theory]
    [InlineData(" Songs ", "songs")]
    [InlineData("plays", "plays")]
    [InlineData("name", null)]
    [InlineData("loudest", null)]
    [InlineData(null, null)]
    public void ArtistSorts_KeepOnlyKnownChoices(string? sort, string? expected)
    {
        Assert.Equal(expected, ArtistSorts.Parse(sort));
    }

    [Fact]
    public async Task TheReleaseFilters_ReachTheReader()
    {
        var catalog = new Mock<ICatalogReader>();

        catalog.Setup(c => c.GetReleasesAsync(null, null, null, 0, 10, null, null, new ReleaseFilters("single", 1980, "oldest"), It.IsAny<CancellationToken>()))
               .ReturnsAsync(new PagedResult<ReleaseSummaryDto>());

        await new CatalogService(catalog.Object).GetReleasesAsync(null, null, null, null, 10, kind: "Single", decade: 1980, sort: "OLDEST");

        catalog.VerifyAll();
    }

    [Fact]
    public async Task TheArtistSort_ReachesTheReader()
    {
        var catalog = new Mock<ICatalogReader>();

        catalog.Setup(c => c.GetArtistsAsync(null, 0, 10, ArtistSorts.Songs, It.IsAny<CancellationToken>()))
               .ReturnsAsync(new PagedResult<ArtistSummaryDto>());

        await new CatalogService(catalog.Object).GetArtistsAsync(null, null, 10, "Songs");

        catalog.VerifyAll();
    }

    [Fact]
    public async Task WithoutCaligo_TheActionsSaySo()
    {
        _engine.Setup(e => e.IsConfigured).Returns(false);

        Assert.Equal(ResultStatus.Unavailable, (await Caligo().QueueAsync(new QueueTrackCommand(1), Reader)).Status);
        Assert.Equal(ResultStatus.Unavailable, (await Caligo().AskAsync(new AskCommand("x", null), Reader)).Status);
    }
}

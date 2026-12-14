using Moq;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Contents;
using Caligo.Catalog.Application.Engine;
using Caligo.Catalog.Application.Music;
using Caligo.SharedKernel;
using Xunit;

namespace Caligo.Catalog.UnitTests;

public class RadioStationServiceTests
{
    private static readonly Caller Admin = new("identity-admin", true);
    private static readonly Caller Writer = new("identity-writer", false, IsWriter: true);
    private static readonly DateTime Noon = new(2026, 12, 10, 12, 0, 0);

    private readonly Mock<IRadioStations> _stations = new();
    private readonly Mock<ICaligoEngine> _engine = new();
    private readonly Mock<ICatalogViewer> _viewer = new();

    public RadioStationServiceTests()
    {
        _engine.Setup(e => e.IsConfigured).Returns(true);
        _viewer.Setup(v => v.PublicHiddenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(HiddenMusic.None);
        _stations.Setup(s => s.OnAir()).Returns(new RadioOnAirDto(null, null, null));
        _stations.Setup(s => s.FindAsync(3, It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new RadioStationDto(3, "Night drive", 2, Noon));
        _stations.Setup(s => s.ListAsync(It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new[] { new RadioStationDto(3, "Night drive", 2, Noon) });
    }

    private RadioStationService Service() => new(_stations.Object, _engine.Object, _viewer.Object);

    private static async IAsyncEnumerable<string> Lines(params string[] lines)
    {
        foreach (var line in lines)
        {
            await Task.Yield();

            yield return line;
        }
    }

    private static RadioTrack Track(int songId) =>
        new(songId, "mixtape", "band-record", $"{songId}.mp3", "Band", "Record", $"Song {songId}");

    [Fact]
    public async Task OnlyAnAdmin_ManagesStations()
    {
        Assert.Equal(ResultStatus.Forbidden, (await Service().ListAsync(Writer)).Status);
        Assert.Equal(ResultStatus.Forbidden, (await Service().CreateAsync("Mine", Writer)).Status);
        Assert.Equal(ResultStatus.Forbidden, (await Service().AddAsync(3, 1, null, null, Writer)).Status);
        Assert.Equal(ResultStatus.Forbidden, (await Service().PutOnAirAsync(3, Writer)).Status);
        Assert.Equal(ResultStatus.Forbidden, Service().PutOriginalOnAir(Writer).Status);
    }

    [Fact]
    public async Task ANewStation_GetsItsTidiedName()
    {
        _stations.Setup(s => s.CreateAsync("Night drive", It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new RadioStationDto(4, "Night drive", 0, Noon));

        var result = await Service().CreateAsync("  Night   drive ", Admin);

        Assert.Equal(ResultStatus.Ok, result.Status);
        _stations.Verify(s => s.CreateAsync("Night drive", It.IsAny<CancellationToken>()));
    }

    [Theory]
    [InlineData("original")]
    [InlineData("Taken")]
    public async Task ANameInUse_IsAConflict(string name)
    {
        _stations.Setup(s => s.NameTakenAsync("Taken", null, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await Service().CreateAsync(name, Admin);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        _stations.Verify(s => s.CreateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task TheStationOnAir_CantBeDeleted()
    {
        _stations.Setup(s => s.OnAir()).Returns(new RadioOnAirDto(3, "Night drive", Noon));

        var result = await Service().DeleteAsync(3, Admin);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        _stations.Verify(s => s.DeleteAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task APrivateAlbum_CantJoinAStation()
    {
        _viewer.Setup(v => v.PublicHiddenAsync(It.IsAny<CancellationToken>()))
               .ReturnsAsync(new HiddenMusic(Array.Empty<int>(), Array.Empty<int>(), new[] { 5 }, Array.Empty<int>()));

        var result = await Service().AddAsync(3, 5, null, null, Admin);

        Assert.Equal(ResultStatus.NotFound, result.Status);
        _stations.Verify(s => s.AddSongsAsync(It.IsAny<int>(), It.IsAny<IReadOnlyList<int>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AStation_HoldsAtMost500Songs()
    {
        _stations.Setup(s => s.FindAsync(3, It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new RadioStationDto(3, "Night drive", 499, Noon));
        _stations.Setup(s => s.PlayableSongIdsAsync(5, null, null, It.IsAny<CancellationToken>())).ReturnsAsync(new[] { 1, 2 });

        var result = await Service().AddAsync(3, 5, null, null, Admin);

        Assert.Equal(ResultStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task HiddenSongs_StayOffTheAir()
    {
        _viewer.Setup(v => v.PublicHiddenAsync(It.IsAny<CancellationToken>()))
               .ReturnsAsync(new HiddenMusic(Array.Empty<int>(), new[] { 2 }, Array.Empty<int>(), Array.Empty<int>()));
        _stations.Setup(s => s.TracksAsync(3, It.IsAny<CancellationToken>())).ReturnsAsync(new[] { Track(1), Track(2) });
        _engine.Setup(e => e.RadioStationAsync(It.IsAny<RadioStationRequest>(), It.IsAny<CancellationToken>()))
               .Returns(Lines("SUCCESS."));

        var result = await Service().PutOnAirAsync(3, Admin);

        Assert.Equal(ResultStatus.Ok, result.Status);
        _engine.Verify(e => e.RadioStationAsync(
            It.Is<RadioStationRequest>(r => r.Action == "publish" && r.Id == 3 && r.Name == "Night drive"
                                            && r.Tracks.Select(t => t.SongId).SequenceEqual(new[] { 1 })),
            It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task AnEmptyStation_CantGoOnAir()
    {
        _stations.Setup(s => s.TracksAsync(3, It.IsAny<CancellationToken>())).ReturnsAsync(Array.Empty<RadioTrack>());

        var result = await Service().PutOnAirAsync(3, Admin);

        Assert.Equal(ResultStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task ChangesAfterGoingOnAir_AreFlagged()
    {
        _stations.Setup(s => s.OnAir()).Returns(new RadioOnAirDto(3, "Night drive", Noon.AddHours(-1)));

        var result = await Service().ListAsync(Admin);

        Assert.True(result.Value!.Changed);
    }

    [Fact]
    public async Task TheRadioPage_GetsTheCurrentNameOfTheStationOnAir()
    {
        _stations.Setup(s => s.OnAir()).Returns(new RadioOnAirDto(3, "Old name", Noon));

        Assert.Equal("Night drive", (await Service().OnAirAsync()).Name);
    }
}

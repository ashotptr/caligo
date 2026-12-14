using Moq;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Engine;
using Caligo.Catalog.Application.Music;
using Caligo.SharedKernel;
using Xunit;

namespace Caligo.Catalog.UnitTests;

public class MusicCreditServiceTests
{
    private static readonly Caller Admin = new("identity-admin", true);
    private static readonly Caller Writer = new("identity-writer", false, IsWriter: true);

    private readonly Mock<ICaligoEngine> _engine = new();
    private readonly Mock<IReleaseCredits> _credits = new();

    public MusicCreditServiceTests()
    {
        _engine.Setup(e => e.IsConfigured).Returns(true);
        _credits.Setup(c => c.FindAsync("album", 8, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ReleaseCredit("cast-a-star-is-born", new[] { "Cast" }));
    }

    private MusicCreditService Service() => new(_credits.Object, _engine.Object);

    private static async IAsyncEnumerable<string> Lines(params string[] lines)
    {
        foreach (var line in lines)
        {
            await Task.Yield();

            yield return line;
        }
    }

    private void Says(params string[] lines) =>
        _engine.Setup(e => e.MusicAdminAsync(It.Is<MusicAdminRequest>(r => r.Action == "credit"), It.IsAny<CancellationToken>()))
               .Returns(Lines(lines));

    [Fact]
    public async Task TheRealArtists_GoToTheFilesAndThenTheCatalog()
    {
        Says("CREDIT Lady Gaga, Bradley Cooper", "SUCCESS. cast-a-star-is-born is credited to Lady Gaga, Bradley Cooper.");

        var result = await Service().SetAsync("album", 8, new[] { " Lady Gaga ", "Bradley Cooper", "lady gaga", "" }, Admin);

        Assert.Equal(ResultStatus.Ok, result.Status);
        _engine.Verify(e => e.MusicAdminAsync(
            It.Is<MusicAdminRequest>(r => r.Folder == "cast-a-star-is-born" && r.Artists!.SequenceEqual(new[] { "Lady Gaga", "Bradley Cooper" })),
            It.IsAny<CancellationToken>()));
        _credits.Verify(c => c.SetAsync("album", 8,
            It.Is<IReadOnlyList<string>>(names => names.SequenceEqual(new[] { "Lady Gaga", "Bradley Cooper" })),
            It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task WhenTheFilesCantBeChanged_TheCatalogStaysAsItWas()
    {
        Says("ERROR: the album has no readable metadata.json.");

        var result = await Service().SetAsync("album", 8, new[] { "Lady Gaga" }, Admin);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Equal("the album has no readable metadata.json.", result.Error);
        _credits.Verify(c => c.SetAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task OnlyAnAdmin_CanChangeArtists()
    {
        var result = await Service().SetAsync("album", 8, new[] { "Lady Gaga" }, Writer);

        Assert.Equal(ResultStatus.Forbidden, result.Status);
    }

    [Fact]
    public async Task NoNames_AreRefused()
    {
        var result = await Service().SetAsync("album", 8, new[] { " ", "" }, Admin);

        Assert.Equal(ResultStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task MusicOutsideTheMusicFolder_CantBeChanged()
    {
        _credits.Setup(c => c.FindAsync("album", 3, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ReleaseCredit(null, new[] { "Band" }));

        var result = await Service().SetAsync("album", 3, new[] { "Lady Gaga" }, Admin);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        _engine.Verify(e => e.MusicAdminAsync(It.IsAny<MusicAdminRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}

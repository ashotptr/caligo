using Moq;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Music;
using Caligo.SharedKernel;
using Xunit;

namespace Caligo.Catalog.UnitTests;

public class AlbumGenreServiceTests
{
    private static readonly Caller Reader = new("identity-1", false);
    private static readonly Caller Writer = new("identity-writer", false, IsWriter: true);
    private static readonly Caller Admin = new("identity-admin", true);

    [Fact]
    public async Task AWriter_MarksAnAlbumAsAnAnimeScore()
    {
        var store = new Mock<IAlbumGenreStore>();

        store.Setup(s => s.SetAsync(10, "Anime", true, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await new AlbumGenreService(store.Object).SetAnimeAsync(10, true, Writer);

        Assert.Equal(ResultStatus.Ok, result.Status);
        store.VerifyAll();
    }

    [Fact]
    public async Task AnAdmin_TakesTheMarkAway()
    {
        var store = new Mock<IAlbumGenreStore>();

        store.Setup(s => s.SetAsync(10, "Anime", false, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await new AlbumGenreService(store.Object).SetAnimeAsync(10, false, Admin);

        Assert.Equal(ResultStatus.Ok, result.Status);
        store.VerifyAll();
    }

    [Fact]
    public async Task AListener_CannotChangeIt()
    {
        var store = new Mock<IAlbumGenreStore>(MockBehavior.Strict);

        var result = await new AlbumGenreService(store.Object).SetAnimeAsync(10, true, Reader);

        Assert.Equal(ResultStatus.Forbidden, result.Status);
    }

    [Fact]
    public async Task AnUnknownAlbum_IsNotFound()
    {
        var store = new Mock<IAlbumGenreStore>();

        store.Setup(s => s.SetAsync(99, "Anime", true, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await new AlbumGenreService(store.Object).SetAnimeAsync(99, true, Writer);

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }
}

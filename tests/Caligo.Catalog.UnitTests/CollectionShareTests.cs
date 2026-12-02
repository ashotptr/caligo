using Microsoft.Extensions.Time.Testing;
using Moq;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Collections;
using Caligo.Catalog.Application.Contents;
using Caligo.Catalog.Domain.Collections;
using Caligo.SharedKernel;
using Xunit;

namespace Caligo.Catalog.UnitTests;

public class CollectionShareTests
{
    private const int Mine = 7;
    private static readonly Caller Owner = new("identity-owner", false);
    private static readonly Caller Stranger = new("identity-stranger", false);

    private readonly Mock<ICollectionStore> _store = new();
    private readonly Mock<ICatalogViewer> _viewer = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));

    private static readonly HiddenMusic PublicHidden = new(new[] { 41 }, Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>());

    public CollectionShareTests()
    {
        _store.Setup(s => s.OwnsAsync(Mine, Owner.UserId!, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _viewer.Setup(v => v.HiddenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(HiddenMusic.None);
        _viewer.Setup(v => v.PublicHiddenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(PublicHidden);
    }

    private CollectionService Collections() => new(_store.Object, _viewer.Object, _time);

    [Fact]
    public async Task OnlyTheOwner_CanShare()
    {
        Assert.Equal(ResultStatus.Unauthorized, (await Collections().ShareAsync(Mine, Caller.Anonymous)).Status);
        Assert.Equal(ResultStatus.NotFound, (await Collections().ShareAsync(Mine, Stranger)).Status);
        Assert.Equal(ResultStatus.NotFound, (await Collections().UnshareAsync(Mine, Stranger)).Status);

        _store.Verify(s => s.ShareAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        _store.Verify(s => s.UnshareAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SharingAgain_KeepsTheLinkThatIsOut()
    {
        string? offered = null;

        _store.Setup(s => s.ShareAsync(Mine, It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
              .Callback<int, string, DateTime, CancellationToken>((_, token, _, _) => offered = token)
              .ReturnsAsync("existing-link-token-ab");

        var result = await Collections().ShareAsync(Mine, Owner);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal("existing-link-token-ab", result.Value!.Token);
        Assert.True(CollectionShare.LooksLikeToken(offered));
    }

    [Fact]
    public async Task TheOwner_CanStopSharing()
    {
        var result = await Collections().UnshareAsync(Mine, Owner);

        Assert.Equal(ResultStatus.Ok, result.Status);
        _store.Verify(s => s.UnshareAsync(Mine, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ASharedCollection_ShowsOnlyWhatThePublicMaySee()
    {
        var shared = new SharedCollectionDto("Late Night", "Ani Hakobyan", new List<CollectionTitleDto>());

        _store.Setup(s => s.SharedAsync("abcdefghijklmnopqrstuv", PublicHidden, It.IsAny<CancellationToken>())).ReturnsAsync(shared);

        var result = await Collections().SharedAsync("abcdefghijklmnopqrstuv");

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Same(shared, result.Value);
        _viewer.Verify(v => v.HiddenAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AStoppedOrUnknownLink_IsNotFound()
    {
        var result = await Collections().SharedAsync("abcdefghijklmnopqrstuv");

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("abcdefghijklmnopqrstu/")]
    [InlineData("abcdefghijklmnopqrstuvw")]
    public async Task AMalformedLink_NeverReachesTheDatabase(string token)
    {
        var result = await Collections().SharedAsync(token);

        Assert.Equal(ResultStatus.NotFound, result.Status);
        _store.VerifyNoOtherCalls();
    }

    [Fact]
    public void NewLinks_AreUrlSafeAndDifferEveryTime()
    {
        var first = CollectionShare.NewToken();
        var second = CollectionShare.NewToken();

        Assert.True(CollectionShare.LooksLikeToken(first));
        Assert.True(CollectionShare.LooksLikeToken(second));
        Assert.NotEqual(first, second);
    }
}

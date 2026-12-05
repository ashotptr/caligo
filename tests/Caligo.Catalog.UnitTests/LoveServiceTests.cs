using Moq;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Activity;
using Caligo.SharedKernel;
using Xunit;

namespace Caligo.Catalog.UnitTests;

public class LoveServiceTests
{
    private static readonly Caller Reader = new("identity-1", false);

    private readonly Mock<ICatalogReader> _catalog = new();
    private readonly Mock<IStreamingAccounts> _accounts = new();
    private readonly Mock<IActivityStore> _activity = new();
    private readonly Mock<ILovePredictions> _love = new();

    private LoveService Love() => new(_catalog.Object, _accounts.Object, _activity.Object, _love.Object);

    private void Listener(params int[] heard)
    {
        _accounts.Setup(a => a.FindUserIdAsync("identity-1", It.IsAny<CancellationToken>())).ReturnsAsync(21);
        _activity.Setup(a => a.GetHistoryAsync(21, LoveService.RecentlyHeard, It.IsAny<CancellationToken>()))
                 .ReturnsAsync(heard.Select(id => new WatchDto(id, id, $"Song {id}", "Song", null, new DateTime(2026, 12, 4))).ToList());
    }

    [Fact]
    public async Task Guests_AreAskedToSignIn()
    {
        var result = await Love().GetAsync(Caller.Anonymous);

        Assert.Equal(ResultStatus.Unauthorized, result.Status);
        _love.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PeopleWithoutAProfile_AreAskedToMakeOne()
    {
        var result = await Love().GetAsync(Reader);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        _love.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task HiddenAndJustHeardSongs_AreLeftOut_AndTheOrderIsKept()
    {
        Listener(5);
        _love.Setup(l => l.ForUserAsync(21, It.IsAny<CancellationToken>())).ReturnsAsync(new List<LovePick>
        {
            new(9, 0.9f, "More from Basalt"),
            new(5, 0.8f, "Because you liked Basalt 1"),
            new(7, 0.7f, "Fans of Basalt play this"),
            new(3, 0.6f, "Same mood as Basalt 2"),
            new(9, 0.5f, "More from Basalt")
        });
        _catalog.Setup(c => c.GetTitlesAsync(
                    It.Is<IReadOnlyCollection<int>>(ids => ids.OrderBy(id => id).SequenceEqual(new[] { 3, 5, 7, 9 })),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Dictionary<int, string> { [9] = "Granite", [5] = "Slate", [3] = "Shale" });

        var result = await Love().GetAsync(Reader);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            new[] { new LoveDto(9, "Granite", "More from Basalt"), new LoveDto(3, "Shale", "Same mood as Basalt 2") },
            result.Value);
    }

    [Fact]
    public async Task AtMostTenSongs_AreShown()
    {
        Listener();
        var picks = Enumerable.Range(1, 15).Select(id => new LovePick(id, 1f / id, "People with your taste play this")).ToList();
        _love.Setup(l => l.ForUserAsync(21, It.IsAny<CancellationToken>())).ReturnsAsync(picks);
        _catalog.Setup(c => c.GetTitlesAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Enumerable.Range(1, 15).ToDictionary(id => id, id => $"Song {id}"));

        var result = await Love().GetAsync(Reader);

        Assert.Equal(Enumerable.Range(1, LoveService.Shown), result.Value!.Select(love => love.ContentId));
    }

    [Fact]
    public async Task NothingPredicted_IsAnEmptyList()
    {
        Listener();
        _love.Setup(l => l.ForUserAsync(21, It.IsAny<CancellationToken>())).ReturnsAsync(Array.Empty<LovePick>());

        var result = await Love().GetAsync(Reader);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value!);
        _catalog.VerifyNoOtherCalls();
    }
}

using Moq;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Engine;
using Caligo.SharedKernel;
using Xunit;

namespace Caligo.Catalog.UnitTests;

public class SiteContextTests
{
    private static readonly Caller Listener = new("identity-1", false);

    private readonly Mock<ICaligoEngine> _engine = new();
    private readonly Mock<ICatalogViewer> _viewer = new();
    private readonly Mock<IMixtapeLookup> _mixtape = new();
    private readonly Mock<IMusicSync> _sync = new();
    private readonly Mock<ISiteContext> _context = new();
    private string? _asked;

    public SiteContextTests()
    {
        _engine.Setup(e => e.IsConfigured).Returns(true);
        _engine.Setup(e => e.AskAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
               .Callback<string, string, CancellationToken>((_, query, _) => _asked = query)
               .ReturnsAsync(new AskAnswer("An answer", Array.Empty<AskSong>()));
    }

    private CaligoService Caligo(ISiteContext? context) => new(_engine.Object, _viewer.Object, _mixtape.Object, _sync.Object, context);

    [Fact]
    public async Task CloseMatchesFromTheSite_AreAddedAfterTheQuestion()
    {
        _context.Setup(c => c.ForQuestionAsync("songs about the sea", It.IsAny<CancellationToken>()))
                .ReturnsAsync("From this site:\n- Low Tide (/thesaurarium/titles/32)");

        var result = await Caligo(_context.Object).AskAsync(new AskCommand("songs about the sea", null), Listener);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal("songs about the sea\n\nFrom this site:\n- Low Tide (/thesaurarium/titles/32)", _asked);
    }

    [Fact]
    public async Task WithNothingCloseOrNoContext_TheQuestionGoesAsItIs()
    {
        await Caligo(_context.Object).AskAsync(new AskCommand("what time is it", null), Listener);

        Assert.Equal("what time is it", _asked);

        await Caligo(null).AskAsync(new AskCommand("hello", null), Listener);

        Assert.Equal("hello", _asked);
    }

    [Fact]
    public async Task TheLengthLimit_StillAppliesToWhatThePersonTyped()
    {
        var longest = new string('a', CaligoService.MaxQueryLength);

        _context.Setup(c => c.ForQuestionAsync(longest, It.IsAny<CancellationToken>())).ReturnsAsync("From this site:\n- A (/posts/1)");

        Assert.Equal(ResultStatus.Ok, (await Caligo(_context.Object).AskAsync(new AskCommand(longest, null), Listener)).Status);
        Assert.Equal(ResultStatus.Invalid, (await Caligo(_context.Object).AskAsync(new AskCommand(longest + "a", null), Listener)).Status);
    }
}

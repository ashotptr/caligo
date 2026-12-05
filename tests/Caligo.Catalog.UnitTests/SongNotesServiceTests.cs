using Microsoft.Extensions.Time.Testing;
using Moq;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Activity;
using Caligo.Catalog.Application.Contents;
using Caligo.Catalog.Domain.Activity;
using Caligo.SharedKernel;
using Xunit;

namespace Caligo.Catalog.UnitTests;

public class SongNotesServiceTests
{
    private static readonly Caller Reader = new("identity-1", false);
    private static readonly Caller Writer = new("identity-writer", false, IsWriter: true);

    private readonly Mock<ICatalogReader> _catalog = new();
    private readonly Mock<IStreamingAccounts> _accounts = new();
    private readonly Mock<ISongNoteStore> _notes = new();
    private readonly Mock<IActivityStore> _activity = new();
    private readonly Mock<ICatalogViewer> _viewer = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 4, 18, 30, 0, TimeSpan.Zero));

    private SongNotesService Notes() => new(_catalog.Object, _accounts.Object, _notes.Object, _time);

    private ActivityService Activity() => new(_catalog.Object, _accounts.Object, _activity.Object, _viewer.Object, _time);

    private void ASong(int contentId, float minutes)
    {
        _catalog.Setup(c => c.ContentExistsAsync(contentId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _catalog.Setup(c => c.DurationOfAsync(contentId, It.IsAny<CancellationToken>())).ReturnsAsync(minutes);
        _accounts.Setup(a => a.FindUserIdAsync("identity-1", It.IsAny<CancellationToken>())).ReturnsAsync(21);
    }

    [Fact]
    public async Task ANote_IsSavedTrimmedForItsOwner()
    {
        ASong(3, 4f);
        _notes.Setup(n => n.SaveAsync(21, 3, "Our first dance", It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
              .ReturnsAsync(new SongNoteDto("Our first dance", new DateTime(2026, 12, 4, 18, 30, 0)));

        var result = await Notes().SaveNoteAsync(3, "  Our first dance  ", Reader);

        Assert.True(result.IsSuccess);
        _notes.Verify(n => n.SaveAsync(
            21,
            3,
            "Our first dance",
            It.Is<DateTime>(d => d.Kind == DateTimeKind.Unspecified && d == new DateTime(2026, 12, 4, 18, 30, 0)),
            It.IsAny<CancellationToken>()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task AnEmptyNote_IsRefused(string? text)
    {
        var result = await Notes().SaveNoteAsync(3, text, Reader);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        _notes.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ANoteOverTheLimit_IsRefused()
    {
        var result = await Notes().SaveNoteAsync(3, new string('a', SongNote.MaxLength + 1), Reader);

        Assert.Equal(ResultStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task Guests_HaveNoNotes()
    {
        var result = await Notes().GetNoteAsync(3, Caller.Anonymous);

        Assert.Equal(ResultStatus.Unauthorized, result.Status);
        _notes.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task NotesNeedAProfile()
    {
        _catalog.Setup(c => c.ContentExistsAsync(3, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await Notes().SaveNoteAsync(3, "Hello", Reader);

        Assert.Equal(ResultStatus.Conflict, result.Status);
    }

    [Fact]
    public async Task NoNoteYet_IsNotFound()
    {
        ASong(3, 4f);

        Assert.Equal(ResultStatus.NotFound, (await Notes().GetNoteAsync(3, Reader)).Status);
        Assert.Equal(ResultStatus.NotFound, (await Notes().RemoveNoteAsync(3, Reader)).Status);
    }

    [Fact]
    public async Task OnlyCurators_WriteWhatASongIsAbout()
    {
        var result = await Notes().SetDescriptionAsync(3, "About home.", Reader);

        Assert.Equal(ResultStatus.Forbidden, result.Status);
        _notes.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ABlankSummary_ClearsIt()
    {
        _notes.Setup(n => n.SetDescriptionAsync(3, null, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await Notes().SetDescriptionAsync(3, "   ", Writer);

        Assert.True(result.IsSuccess);
        _notes.VerifyAll();
    }

    [Fact]
    public async Task ASummaryOverTheLimit_IsRefused()
    {
        var result = await Notes().SetDescriptionAsync(3, new string('a', 2001), Writer);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        _notes.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ACommentKeepsItsMomentInWholeSeconds()
    {
        ASong(3, 4f);
        _activity.Setup(a => a.AddCommentAsync(3, 21, "The drop", 83f, It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new CommentDto(9, 3, "Ani", "The drop", 83f));

        var result = await Activity().AddCommentAsync(3, "The drop", 83.6f, Reader);

        Assert.True(result.IsSuccess);
        _activity.VerifyAll();
    }

    [Theory]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    [InlineData(242f)]
    public async Task AMomentOutsideTheSong_IsRefused(float at)
    {
        ASong(3, 4f);

        var result = await Activity().AddCommentAsync(3, "Hello", at, Reader);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        _activity.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TheLastSecondOfASong_IsAMoment()
    {
        ASong(3, 4f);
        _activity.Setup(a => a.AddCommentAsync(3, 21, "End", 240f, It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new CommentDto(9, 3, "Ani", "End", 240f));

        var result = await Activity().AddCommentAsync(3, "End", 240.5f, Reader);

        Assert.True(result.IsSuccess);
    }
}

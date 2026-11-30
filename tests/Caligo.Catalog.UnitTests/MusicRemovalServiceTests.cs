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

public class MusicRemovalServiceTests
{
    private static readonly Caller Admin = new("identity-admin", true);
    private static readonly Caller Writer = new("identity-writer", false, IsWriter: true);

    private const string Facts =
        "RESULT {\"exists\": true, \"files\": 3, \"bytes\": 9000, \"radio\": [\"One\"], " +
        "\"metadata\": {\"albumTitle\": \"Record\", \"albumArtist\": \"Band\", \"coverFile\": \"cover.png\"}}";

    private readonly Mock<IMusicRemovalStore> _store = new();
    private readonly Mock<ICaligoEngine> _engine = new();
    private readonly Mock<ICatalogViewer> _viewer = new();
    private readonly Mock<IMusicSync> _sync = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
    private readonly List<MusicAdminRequest> _calls = new();

    public MusicRemovalServiceTests()
    {
        _engine.Setup(e => e.IsConfigured).Returns(true);
        _viewer.Setup(v => v.UserName).Returns("ashot");
        _store.Setup(s => s.FindReleaseAsync("album", 4, It.IsAny<CancellationToken>()))
              .ReturnsAsync(new ReleaseToRemove("album", 4, "Record", "Band", "band-record", new[]
              {
                  new ReleaseSong(10, 100, "One", false),
                  new ReleaseSong(11, 101, "Two", true)
              }));
        _store.Setup(s => s.CountsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
              .ReturnsAsync(new RemovalCounts(5, 2, 1, 1));
        _store.Setup(s => s.StartAsync(It.IsAny<MusicRemoval>(), It.IsAny<IReadOnlyCollection<ReleaseSong>>(), It.IsAny<CancellationToken>()))
              .ReturnsAsync(7);
        _store.Setup(s => s.LockFilesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new Lease());
        _store.Setup(s => s.GetAsync(7, It.IsAny<CancellationToken>()))
              .ReturnsAsync(new MusicRemoval { RemovalId = 7, Title = "Record", Status = MusicRemoval.Removed, Stats = "{\"plays\":5}" });
        Engine("> Deleted the album folder (3 files).", "SUCCESS. Removed band-record.");
    }

    private void Engine(params string[] removeLines)
    {
        _engine.Setup(e => e.MusicAdminAsync(It.IsAny<MusicAdminRequest>(), It.IsAny<CancellationToken>()))
               .Returns((MusicAdminRequest request, CancellationToken _) =>
               {
                   _calls.Add(request);

                   return Lines(request.Action == "preview" ? new[] { Facts } : removeLines);
               });
    }

    private MusicRemovalService Service() => new(_store.Object, _engine.Object, _viewer.Object, _sync.Object, _time);

    private static async IAsyncEnumerable<string> Lines(string[] lines, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var line in lines)
        {
            await Task.Yield();

            yield return line;
        }
    }

    [Fact]
    public async Task OnlyAdmins_CanRemoveMusic()
    {
        var result = await Service().RemoveAsync(new RemoveMusicCommand("album", 4, "duplicate", false), Writer);

        Assert.Equal(ResultStatus.Forbidden, result.Status);
        _store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task ARemoval_NeedsAReason(string? reason)
    {
        var result = await Service().RemoveAsync(new RemoveMusicCommand("album", 4, reason, false), Admin);

        Assert.Equal(ResultStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task ThePreview_ListsWhatGoesAndWhatStays()
    {
        var preview = (await Service().PreviewAsync("album", 4, Admin)).Value!;

        Assert.Equal(new[] { "One" }, preview.Songs);
        Assert.Equal(new[] { "Two" }, preview.SharedSongs);
        Assert.Equal(new[] { "One" }, preview.RadioSongs);
        Assert.Equal(new RemovalStatsDto(5, 2, 1, 1, 3, 9000), preview.Stats);
    }

    [Fact]
    public async Task ARemoval_HidesTheUnsharedSongsFirst_ThenDeletesTheFolder()
    {
        MusicRemoval? started = null;
        IReadOnlyCollection<ReleaseSong>? hidden = null;
        _store.Setup(s => s.StartAsync(It.IsAny<MusicRemoval>(), It.IsAny<IReadOnlyCollection<ReleaseSong>>(), It.IsAny<CancellationToken>()))
              .Callback((MusicRemoval removal, IReadOnlyCollection<ReleaseSong> songs, CancellationToken _) => (started, hidden) = (removal, songs))
              .ReturnsAsync(7);

        var result = await Service().RemoveAsync(new RemoveMusicCommand("Album", 4, " a duplicate ", true), Admin);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal("a duplicate", started!.Reason);
        Assert.Equal(4, started.AlbumId);
        Assert.Equal("ashot", started.RemovedByName);
        Assert.Contains("\"query\":\"Band - Record\"", started.RestorePayload);
        Assert.Equal(new[] { 10 }, hidden!.Select(song => song.SongId));
        Assert.Equal(new MusicAdminRequest("remove", "band-record", 7), _calls.Last());
        _store.Verify(s => s.FinishAsync(7, MusicRemoval.Removed, It.IsAny<string>(), "cover.png", It.IsAny<CancellationToken>()));
        _store.Verify(s => s.NotifyListenersAsync(
            It.Is<IReadOnlyCollection<int>>(ids => ids.SequenceEqual(new[] { 100 })), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()));
        _sync.Verify(s => s.Request());
    }

    [Fact]
    public async Task AFailedDeletion_IsRecorded_AndNobodyIsNotified()
    {
        Engine("ERROR: Permission denied.");

        await Service().RemoveAsync(new RemoveMusicCommand("album", 4, "duplicate", true), Admin);

        _store.Verify(s => s.FinishAsync(7, MusicRemoval.Failed, "ERROR: Permission denied.", null, It.IsAny<CancellationToken>()));
        _store.Verify(s => s.NotifyListenersAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AnAlbumRemovedTwice_IsAConflict()
    {
        _store.Setup(s => s.IsRemovedAsync("album", 4, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await Service().RemoveAsync(new RemoveMusicCommand("album", 4, "duplicate", false), Admin);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.DoesNotContain(_calls, call => call.Action == "remove");
    }

    [Fact]
    public void TheEnginesAnswer_IsRead()
    {
        var facts = MusicRemovalService.ReadFacts(new[] { "> working", Facts })!;

        Assert.True(facts.Exists);
        Assert.Equal(9000, facts.Bytes);
        Assert.Equal("cover.png", facts.Cover);
        Assert.Null(MusicRemovalService.ReadFacts(new[] { "ERROR: send the album's folder name." }));
    }

    private sealed class Lease : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

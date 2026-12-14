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

public class MusicQueueTests
{
    private static readonly Caller Reader = new("identity-reader", false);
    private static readonly Caller Writer = new("identity-writer", false, IsWriter: true);

    private readonly Mock<IMusicRequestStore> _requests = new();
    private readonly Mock<IMusicRemovalStore> _removalStore = new();
    private readonly Mock<IPendingMusic> _pending = new();
    private readonly Mock<ICaligoEngine> _engine = new();
    private readonly Mock<ICatalogViewer> _viewer = new();
    private readonly Mock<IMusicSync> _sync = new();
    private readonly Mock<IMusicRequesters> _requesters = new();
    private readonly Mock<IMusicDisk> _disk = new();
    private readonly Mock<IMusicWorkerStore> _workerStore = new();
    private readonly Mock<ISpotifyCatalog> _spotify = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
    private readonly List<MusicAdminRequest> _admin = new();

    public MusicQueueTests()
    {
        _engine.Setup(e => e.IsConfigured).Returns(true);
        _viewer.Setup(v => v.UserName).Returns("ashot");
        _workerStore.Setup(w => w.GetAsync(It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new WorkerState(false, 0, null, null, 0, null, null));
        _requesters.Setup(r => r.CanAddAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _removalStore.Setup(s => s.LockFilesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new Lease());
        _requests.Setup(s => s.AddAsync(It.IsAny<MusicRequest>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync((MusicRequest request, CancellationToken _) =>
                 {
                     request.RequestId = 1;

                     return request;
                 });
        _engine.Setup(e => e.MusicAdminAsync(It.IsAny<MusicAdminRequest>(), It.IsAny<CancellationToken>()))
               .Returns((MusicAdminRequest request, CancellationToken _) =>
               {
                   _admin.Add(request);

                   return Lines("SUCCESS. done.");
               });
    }

    private MusicRemovalService Removals() => new(_removalStore.Object, _engine.Object, _viewer.Object, _sync.Object, _time);

    private MusicRequestService Service() =>
        new(_requests.Object, _removalStore.Object, Removals(), _pending.Object, _engine.Object, _viewer.Object, _sync.Object, _time);

    private MusicWorker Worker() =>
        new(_requests.Object, _removalStore.Object, _workerStore.Object, Service(), _engine.Object, _spotify.Object, _requesters.Object,
            _disk.Object, _sync.Object, new MusicRules(), _time);

    private void Claimed(MusicRequest request) =>
        _requests.SetupSequence(s => s.ClaimAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<short>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync(request)
                 .ReturnsAsync((MusicRequest?)null);

    private void Downloads(params string[] lines) =>
        _engine.Setup(e => e.RequestSongAsync("ashot", It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(Lines(lines));

    private static MusicRequest Waiting(int attempts = 1, string source = MusicRequest.SingleSource, int? removalId = null) => new()
    {
        RequestId = 9,
        Source = source,
        Query = "Band - Record",
        RequestedBy = "identity-writer",
        OwnerName = "ashot",
        Status = MusicRequest.Fetching,
        Attempts = attempts,
        RemovalId = removalId
    };

    private static async IAsyncEnumerable<string> Lines(params string[] lines)
    {
        foreach (var line in lines)
        {
            await Task.Yield();

            yield return line;
        }
    }

    [Fact]
    public void TheDownloadersLines_AreUnderstood()
    {
        var fetched = EngineOutcome.Read(new[]
        {
            ">> Queueing 3 tracks...", "[1/3] Downloading: One", "   Failed: timeout", "[2/3] Downloading: Two",
            "SUCCESS. Album ready at: band-record"
        });
        var duplicate = EngineOutcome.Read(new[] { ">> Album found at band-record. Updating permissions...", "   Album is public. No changes required." });
        var sharedPrivate = EngineOutcome.Read(new[] { ">> Album found at band-record. Updating permissions...", "   User 'ann' added to owners." });
        var failed = EngineOutcome.Read(new[] { ">> Detected URL. Fetching Spotify Metadata...", "Metadata Fetch Failed: 401" });

        Assert.Equal((FetchResult.Fetched, "band-record", 3, 2), (fetched.Result, fetched.Folder, fetched.Expected, fetched.Fetched));
        Assert.Equal((FetchResult.Duplicate, "band-record"), (duplicate.Result, duplicate.Folder));
        Assert.Equal(FetchResult.Fetched, sharedPrivate.Result);
        Assert.Equal((FetchResult.Failed, "The album's details couldn't be read."), (failed.Result, failed.Message));
        Assert.Equal("No songs could be downloaded.", EngineOutcome.Read(new[] { "[1/1] Downloading: One", "FAILURE: No tracks downloaded." }).Message);
        Assert.Equal("The download couldn't start.", EngineOutcome.Read(new[] { "ERROR: Caligo is not reachable." }).Message);
        Assert.Equal(FetchResult.Failed, EngineOutcome.Read(new[] { "[1/3] Downloading: One" }).Result);
        Assert.Equal(new FetchProgress(12, 2, "Downloading 3 of 12"), EngineOutcome.Progress("[3/12] Downloading: Three"));
    }

    [Fact]
    public async Task Readers_CannotQueueMusic()
    {
        Assert.Equal(ResultStatus.Forbidden, (await Service().EnqueueAsync(new AddMusicCommand("OK Computer"), Reader)).Status);
        _requests.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AnAdd_WaitsInLineUnderTheCuratorsName()
    {
        var result = await Service().EnqueueAsync(new AddMusicCommand(" Band - Record "), Writer);

        Assert.Equal("Waiting in line", result.Value!.StatusText);
        _requests.Verify(s => s.AddAsync(
            It.Is<MusicRequest>(r => r.Query == "Band - Record" && r.Priority == MusicRequest.PriorityNow && r.OwnerName == "ashot" &&
                                     r.RequestedBy == Writer.UserId),
            It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task AskingTwice_JoinsTheRequestThatIsWaiting()
    {
        _requests.Setup(s => s.FindActiveAsync("Band - Record", null, It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new MusicRequest { RequestId = 4, Query = "Band - Record", Status = MusicRequest.Queued });

        var result = await Service().EnqueueAsync(new AddMusicCommand("Band - Record"), Writer);

        Assert.Equal(4, result.Value!.RequestId);
        _requests.Verify(s => s.AddAsync(It.IsAny<MusicRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SomethingRemovedEarlier_IsNotFetchedAgain()
    {
        _removalStore.Setup(s => s.FindActiveByQueryAsync("Band - Record", It.IsAny<CancellationToken>()))
                     .ReturnsAsync(new MusicRemoval { RemovedAt = new DateTime(2026, 11, 2) });

        var result = await Service().EnqueueAsync(new AddMusicCommand("Band - Record"), Writer);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Contains("restore", result.Error);
    }

    [Fact]
    public async Task ADemotedRequester_IsCancelled()
    {
        Claimed(Waiting());
        _requesters.Setup(r => r.CanAddAsync("identity-writer", It.IsAny<CancellationToken>())).ReturnsAsync(false);

        Assert.True(await Worker().RunOnceAsync(CancellationToken.None));

        _requests.Verify(s => s.FinishAsync(9, MusicRequest.Cancelled, It.IsAny<string>(), null, null, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()));
        _engine.Verify(e => e.RequestSongAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AFullDisk_PausesWithoutTakingAnAlbumFromTheLine()
    {
        Claimed(Waiting());
        _disk.Setup(d => d.AvailableBytes()).Returns(9L * 1024 * 1024 * 1024);

        var worked = await Worker().RunOnceAsync(CancellationToken.None);

        Assert.False(worked);
        _requests.Verify(s => s.ClaimAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<short>(), It.IsAny<CancellationToken>()), Times.Never);
        _workerStore.Verify(w => w.ConsumeAsync(It.IsAny<bool>(), It.IsAny<DateTime?>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        _requests.Verify(s => s.RetryLaterAsync(It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task TheFreeSpaceMinimum_ComesFromTheSettings()
    {
        Claimed(Waiting());
        Downloads("SUCCESS. Album ready at: band-record");
        _disk.Setup(d => d.AvailableBytes()).Returns(9L * 1024 * 1024 * 1024);

        var worker = new MusicWorker(_requests.Object, _removalStore.Object, _workerStore.Object, Service(), _engine.Object, _spotify.Object,
            _requesters.Object, _disk.Object, _sync.Object, new MusicRules { MinFreeGigabytes = 8 }, _time);

        Assert.True(await worker.RunOnceAsync(CancellationToken.None));
        Assert.Equal(10L * 1024 * 1024 * 1024, new MusicRules().MinFreeBytes);
    }

    [Fact]
    public async Task AFetchedAlbum_KeepsItsFolderNameWithItsDots()
    {
        Claimed(Waiting());
        Downloads("SUCCESS. Album ready at: fiona-apple-when-the-pawn...");

        var worker = new MusicWorker(_requests.Object, _removalStore.Object, _workerStore.Object, Service(), _engine.Object, _spotify.Object,
            _requesters.Object, _disk.Object, _sync.Object, new MusicRules(), _time);

        await worker.RunOnceAsync(CancellationToken.None);

        _requests.Verify(s => s.FinishAsync(9, MusicRequest.AwaitingApproval, It.IsAny<string>(),
            It.Is<FetchOutcome>(o => o.Folder == "fiona-apple-when-the-pawn..."), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()));
        _engine.Verify(e => e.MusicAdminAsync(It.IsAny<MusicAdminRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(null, MusicRequest.Duplicate, "It's already in the Thesaurarium.", 0)]
    [InlineData(11, MusicRequest.Published, "Added.", 11)]
    public async Task AnInterruptedAlbum_FoundAlreadyPublished_IsItsOwnAndNotADuplicate(int? before, string status, string message, int tracks)
    {
        var request = Waiting(attempts: 3);
        request.TracksFetched = before;
        Claimed(request);
        Downloads(">> Queueing 12 tracks...", ">> Album found at band-record. Updating permissions...", "   Album is public. No changes required.");

        await Worker().RunOnceAsync(CancellationToken.None);

        _requests.Verify(s => s.FinishAsync(9, status, message,
            It.Is<FetchOutcome>(o => o.Folder == "band-record" && o.Fetched == tracks), It.IsAny<string>(), It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task AnInterruptedListAlbum_ResumedByDay_TakesNoPlaceInTheNightsList()
    {
        var request = Waiting(attempts: 2, source: MusicRequest.ListSource);
        request.Priority = MusicRequest.PriorityLists;
        request.Query = "https://open.spotify.com/album/4LH4d3cOWNNsVw41Gqt2kv";
        request.ResolvedUrl = request.Query;
        Claimed(request);
        _engine.Setup(e => e.AlbumFetchAsync("ashot", It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
               .Returns(Lines("SUCCESS. Album ready at: band-record"));

        Assert.True(await Worker().RunOnceAsync(CancellationToken.None));

        _requests.Verify(s => s.ClaimAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), MusicRequest.PriorityNow, It.IsAny<CancellationToken>()));
        _workerStore.Verify(w => w.ConsumeAsync(It.IsAny<bool>(), It.IsAny<DateTime?>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AFetchedAlbum_WaitsForApproval()
    {
        Claimed(Waiting());
        Downloads(">> Queueing 2 tracks...", "[1/2] Downloading: One", "SUCCESS. Album ready at: band-record");

        await Worker().RunOnceAsync(CancellationToken.None);

        _requests.Verify(s => s.FinishAsync(9, MusicRequest.AwaitingApproval, "Added.",
            It.Is<FetchOutcome>(o => o.Folder == "band-record"), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()));
        _requests.Verify(s => s.ProgressAsync(9, It.Is<FetchProgress>(p => p.Text == "Downloading 1 of 2"), It.IsAny<string>(),
            It.IsAny<DateTime>(), It.IsAny<CancellationToken>()));
        _sync.Verify(s => s.Request());
    }

    [Fact]
    public async Task AnAlbumThatWasRemoved_IsDeletedAgainInsteadOfComingBack()
    {
        Claimed(Waiting());
        Downloads("SUCCESS. Album ready at: band-record");
        _removalStore.Setup(s => s.FindActiveByFolderAsync("band-record", It.IsAny<CancellationToken>()))
                     .ReturnsAsync(new MusicRemoval { RemovalId = 3, RemovedAt = new DateTime(2026, 11, 2) });

        await Worker().RunOnceAsync(CancellationToken.None);

        Assert.Contains(new MusicAdminRequest("remove", "band-record", 3), _admin);
        _requests.Verify(s => s.FinishAsync(9, MusicRequest.Removed, It.IsAny<string>(), It.IsAny<FetchOutcome>(), It.IsAny<string>(),
            It.IsAny<DateTime>(), It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task ARestore_BringsTheRemovalBack_AndPublishes()
    {
        Claimed(Waiting(source: MusicRequest.RestoreSource, removalId: 3));
        Downloads("SUCCESS. Album ready at: band-record");
        _requests.Setup(s => s.DecideAsync("band-record", MusicRequest.AwaitingApproval, MusicRequest.Published, It.IsAny<string>(),
                It.IsAny<DateTime>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        await Worker().RunOnceAsync(CancellationToken.None);

        _removalStore.Verify(s => s.MarkRestoredAsync(3, "identity-writer", It.IsAny<DateTime>(), It.IsAny<CancellationToken>()));
        Assert.Contains(new MusicAdminRequest("publish", "band-record"), _admin);
        _sync.Verify(s => s.PublishedAsync("band-record"));
        _requests.Verify(s => s.FinishAsync(9, MusicRequest.Published, "Restored.", It.IsAny<FetchOutcome>(), It.IsAny<string>(),
            It.IsAny<DateTime>(), It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task TheNightlySearch_IsNotShownAsAPerson()
    {
        PendingFolder Album(string folder, params string[] owners) => new(folder, folder, "Band", owners, 1, 1, null, null);

        _pending.Setup(p => p.ListAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { Album("found", MusicRequest.Curator), Album("wanted", MusicRequest.Curator, "ann") });
        _requests.Setup(s => s.LatestByFolderAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new Dictionary<string, MusicRequest>());

        var pending = (await Service().PendingAsync(new Caller("identity-admin", true, true))).Value!;

        Assert.Empty(pending.Single(item => item.Folder == "found").Owners);
        Assert.Equal(new[] { "ann" }, pending.Single(item => item.Folder == "wanted").Owners);
    }

    [Fact]
    public async Task AFailure_IsTriedAgainLater_UntilTheThirdAttempt()
    {
        Downloads("Metadata Fetch Failed: 401");

        Claimed(Waiting(attempts: 1));
        await Worker().RunOnceAsync(CancellationToken.None);

        Claimed(Waiting(attempts: 3, source: MusicRequest.RestoreSource, removalId: 3));
        await Worker().RunOnceAsync(CancellationToken.None);

        _requests.Verify(s => s.RetryLaterAsync(9, new DateTime(2026, 11, 30, 12, 5, 0), "The album's details couldn't be read.", It.IsAny<string>(),
            It.IsAny<DateTime>(), It.IsAny<CancellationToken>()));
        _requests.Verify(s => s.FinishAsync(9, MusicRequest.Failed, "The album's details couldn't be read.", It.IsAny<FetchOutcome>(), It.IsAny<string>(),
            It.IsAny<DateTime>(), It.IsAny<CancellationToken>()));
        _removalStore.Verify(s => s.SetStatusAsync(3, MusicRemoval.Restoring, MusicRemoval.Removed, It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task TheRequestList_CountsEveryRequest_AndShowsAPageOfThem()
    {
        _requests.Setup(s => s.ListAsync("identity-writer", It.IsAny<int>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new[] { Waiting(attempts: 0) });
        _requests.Setup(s => s.CountAsync("identity-writer", It.IsAny<CancellationToken>()))
                 .ReturnsAsync(new[] { new MusicRequestCount(MusicRequest.Queued, 276), new MusicRequestCount(MusicRequest.Fetching, 2) });

        var list = (await Service().ListAsync(Writer, 400)).Value!;
        await Service().ListAsync(Writer, 1_000_000);

        Assert.Equal(278, list.Total);
        Assert.Single(list.Requests);
        Assert.Equal(2, list.Counts.Count);
        _requests.Verify(s => s.ListAsync("identity-writer", 400, It.IsAny<CancellationToken>()));
        _requests.Verify(s => s.ListAsync("identity-writer", MusicRequestService.MaxListLimit, It.IsAny<CancellationToken>()));
        Assert.Equal(ResultStatus.Forbidden, (await Service().ListAsync(Reader)).Status);
    }

    private sealed class Lease : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Testcontainers.PostgreSql;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Activity;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Domain.Users;
using Caligo.Catalog.Infrastructure;
using Caligo.Catalog.Infrastructure.Engine;
using Caligo.Catalog.Infrastructure.Music;
using Caligo.Catalog.Infrastructure.Persistence;
using Caligo.Catalog.Infrastructure.Schema;
using Xunit;

namespace Caligo.IntegrationTests.Catalog;

public class MusicRemovalStoreTests : IAsyncLifetime
{
    private const int SeededListener = 21;

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .WithDatabase("caligodb")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();

    private CatalogOptions _options = null!;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        _options = new CatalogOptions { Enabled = true, ConnectionString = _postgres.GetConnectionString() };

        new StreamingSchema(Options.Create(_options), NullLogger<StreamingSchema>.Instance).Ensure();
    }

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    private StreamingDbContext Context() => new(new DbContextOptionsBuilder<StreamingDbContext>()
        .UseNpgsql(
            CatalogServices.WithSearchPath(_options.ConnectionString),
            npgsql => npgsql.MapEnum<Gender>("gender", StreamingSchema.Name, CatalogServices.EnumLabels))
        .Options);

    private static LibraryTrack Track(string folder, string file, string title) =>
        new($"/mixtape/{folder}/{file}", title, "Band", 3f, new DateOnly(2020, 1, 1), new DateOnly(2026, 11, 30), null, null,
            Array.Empty<string>());

    private static readonly LibraryRelease Record = new(
        "Record", "Band", "/mixtape/band-record/cover.png", false,
        new[] { Track("band-record", "one.mp3", "One"), Track("band-record", "two.mp3", "Two") });

    private static readonly LibraryRelease TwoSingle = new(
        "Two", "Band", "/mixtape/band-two/cover.png", true, new[] { Track("band-two", "two.mp3", "Two") });

    private async Task ImportAsync(params LibraryRelease[] releases)
    {
        await using var db = Context();

        await new MusicImportStore(db).ImportAsync(new MusicLibrary(releases, Array.Empty<string>()));
    }

    private static MusicRemoval Removal(int albumId) => new()
    {
        Kind = MusicRemoval.AlbumKind,
        AlbumId = albumId,
        Folder = "band-record",
        Title = "Record",
        Reason = "test",
        RemovedBy = "identity-admin",
        RemovedAt = new DateTime(2026, 11, 30, 12, 0, 0),
        Snapshot = "{}",
        Stats = "{}"
    };

    [Fact]
    public async Task ARemovedAlbum_IsHiddenForEveryone_AndItsSharedSongMovesToTheSingle()
    {
        await ImportAsync(Record, TwoSingle);

        await using var context = Context();
        var store = new MusicRemovalStore(context, Options.Create(_options));
        var albumId = await context.Albums.Where(a => a.Title == "Record").Select(a => a.AlbumId).SingleAsync();
        var release = (await store.FindReleaseAsync(MusicRemoval.AlbumKind, albumId))!;
        var (one, two) = (release.Songs[0], release.Songs[1]);

        Assert.Equal("band-record", release.Folder);
        Assert.Equal(new[] { ("One", false), ("Two", true) }, release.Songs.Select(song => (song.Title, song.Shared)));

        context.WatchHistory.Add(new WatchHistory { ContentId = one.ContentId, UserId = SeededListener, Date = new DateTime(2026, 11, 1) });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        Assert.Equal(new RemovalCounts(1, 0, 0, 0), await store.CountsAsync(new[] { one.ContentId }));

        var id = await store.StartAsync(Removal(albumId), new[] { one });

        Assert.NotNull(id);
        Assert.Null(await store.StartAsync(Removal(albumId), Array.Empty<ReleaseSong>()));
        Assert.True(await store.IsRemovedAsync(MusicRemoval.AlbumKind, albumId));

        var engine = new Mock<ICaligoEngine>();
        engine.Setup(e => e.IsConfigured).Returns(false);
        var visibility = new MixtapeVisibility(context, engine.Object, new MixtapeVisibilityCache(TimeProvider.System), Options.Create(_options));
        var hidden = await visibility.HiddenForAsync(null);

        Assert.Contains(albumId, hidden.AlbumIds);
        Assert.Contains(one.ContentId, hidden.ContentIds);
        Assert.DoesNotContain(two.ContentId, hidden.ContentIds);
        Assert.Empty(hidden.ArtistIds);

        await using (await store.LockFilesAsync())
        {
        }

        await store.FinishAsync(id!.Value, MusicRemoval.Removed, "SUCCESS. Removed band-record.", "cover.png");

        Assert.Equal(1, await store.NotifyListenersAsync(new[] { one.ContentId }, new DateTime(2026, 11, 30)));
        Assert.Equal(MusicRemoval.Removed, (await store.GetAsync(id.Value))!.Status);
        Assert.Equal(MusicRemovalStore.ContentRemovedReason, await context.Notifications
            .Where(n => n.UserId == SeededListener).OrderByDescending(n => n.NotificationId).Select(n => n.ReasonId).FirstAsync());

        await ImportAsync(TwoSingle);

        await using var after = Context();

        Assert.Equal("/mixtape/band-two/two.mp3", await after.Songs.Where(s => s.SongId == two.SongId).Select(s => s.AudioUri).SingleAsync());
        Assert.Equal("/mixtape/band-record/one.mp3", await after.Songs.Where(s => s.SongId == one.SongId).Select(s => s.AudioUri).SingleAsync());
    }

    [Fact]
    public async Task TheQueue_HandsOutEachRequestOnce_InPriorityOrder()
    {
        var now = new DateTime(2026, 11, 30, 12, 0, 0);

        MusicRequest Request(string query, short priority) => new()
        {
            Source = MusicRequest.SingleSource,
            Priority = priority,
            Query = query,
            RequestedBy = "identity-writer",
            OwnerName = "ann",
            Status = MusicRequest.Queued,
            NextAttemptAt = now,
            CreatedAt = now,
            UpdatedAt = now
        };

        await using var context = Context();
        await using var otherContext = Context();
        var store = new MusicRequestStore(context);
        var other = new MusicRequestStore(otherContext);

        await store.AddAsync(Request("Band - Later", MusicRequest.PriorityLists));
        await store.AddAsync(Request("Band - First", MusicRequest.PriorityNow));

        Assert.Null(await store.AddAsync(Request("band - first", MusicRequest.PriorityNow)));
        Assert.Equal("Band - First", (await store.FindActiveAsync("BAND - FIRST", null))!.Query);

        var first = await store.ClaimAsync(now, now.AddMinutes(10), MusicRequest.PriorityNewReleases);
        var second = await other.ClaimAsync(now, now.AddMinutes(10), MusicRequest.PriorityNewReleases);

        Assert.Equal(("Band - First", 1), (first!.Query, first.Attempts));
        Assert.Equal("Band - Later", second!.Query);
        Assert.Null(await store.ClaimAsync(now, now.AddMinutes(10), MusicRequest.PriorityNewReleases));

        await store.RetryLaterAsync(first.RequestId, now.AddMinutes(5), "Try later.", null, now);

        Assert.Null(await store.ClaimAsync(now.AddMinutes(1), now.AddMinutes(11), MusicRequest.PriorityNow));

        var again = await store.ClaimAsync(now.AddMinutes(6), now.AddMinutes(16), MusicRequest.PriorityNow);

        Assert.Equal((first.RequestId, 2), (again!.RequestId, again.Attempts));

        await store.FinishAsync(again.RequestId, MusicRequest.AwaitingApproval, "Added.",
            new FetchOutcome(FetchResult.Fetched, "band-first", "Added.", 2, 2), "log", now);

        await store.AddAsync(Request("Band - Tonight", MusicRequest.PriorityLists));

        var abandoned = await store.ClaimAsync(now.AddMinutes(30), now.AddMinutes(40), MusicRequest.PriorityNow);

        Assert.Equal((second.RequestId, 2), (abandoned!.RequestId, abandoned.Attempts));
        Assert.Null(await store.ClaimAsync(now.AddMinutes(30), now.AddMinutes(40), MusicRequest.PriorityNow));

        Assert.Equal(1, await store.DecideAsync("band-first", MusicRequest.AwaitingApproval, MusicRequest.Published, "identity-admin", now, null));

        var latest = (await store.LatestByFolderAsync(new[] { "band-first" }))["band-first"];

        Assert.Equal((MusicRequest.Published, 2, "identity-admin"), (latest.Status, latest.TracksFetched, latest.DecidedBy));
    }

    [Fact]
    public async Task AnArtistWithOnlyRemovedMusic_IsHiddenToo()
    {
        await ImportAsync(new LibraryRelease("Lone", "Solo", "/mixtape/solo-lone/cover.png", false,
            new[] { new LibraryTrack("/mixtape/solo-lone/a.mp3", "A", "Solo", 3f, null, new DateOnly(2026, 11, 30), 1, null, Array.Empty<string>()) }));

        await using var context = Context();
        var store = new MusicRemovalStore(context, Options.Create(_options));
        var albumId = await context.Albums.Where(a => a.Title == "Lone").Select(a => a.AlbumId).SingleAsync();
        var release = (await store.FindReleaseAsync(MusicRemoval.AlbumKind, albumId))!;
        var artistId = await context.Artists.Where(a => a.Name == "Solo").Select(a => a.ArtistId).SingleAsync();

        var removal = Removal(albumId);
        removal.Folder = "solo-lone";
        await store.StartAsync(removal, release.Songs);

        var engine = new Mock<ICaligoEngine>();
        engine.Setup(e => e.IsConfigured).Returns(false);
        var hidden = await new MixtapeVisibility(context, engine.Object, new MixtapeVisibilityCache(TimeProvider.System), Options.Create(_options))
            .RemovedOnlyAsync();

        Assert.Contains(artistId, hidden.ArtistIds);
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Testcontainers.PostgreSql;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Contents;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Activity;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Domain.Users;
using Caligo.Catalog.Infrastructure;
using Caligo.Catalog.Infrastructure.Music;
using Caligo.Catalog.Infrastructure.Persistence;
using Caligo.Catalog.Infrastructure.Schema;
using Xunit;

namespace Caligo.IntegrationTests.Catalog;

public class ReleaseFiltersTests : IAsyncLifetime
{
    private static readonly DateTime Checked = new(2026, 12, 15, 0, 0, 0, DateTimeKind.Unspecified);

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

    private sealed class Viewer : ICatalogViewer
    {
        public string? UserName => "listener";

        public bool IsAdministrator => false;

        public Task<IReadOnlySet<string>> CuratorIdsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal) { "owner-id", MusicRequest.Curator });

        public Task<HiddenMusic> HiddenAsync(CancellationToken cancellationToken = default) => Task.FromResult(HiddenMusic.None);

        public Task<HiddenMusic> PublicHiddenAsync(CancellationToken cancellationToken = default) => Task.FromResult(HiddenMusic.None);
    }

    private static LibraryTrack Track(string folder, string title, string artist, DateOnly? released, string? genre) =>
        new($"/mixtape/{folder}/{title.Replace(' ', '-').ToLowerInvariant()}.mp3", title, artist, 3f, released,
            new DateOnly(2026, 12, 11), null, null, genre is null ? Array.Empty<string>() : new[] { genre });

    private async Task SeedAsync()
    {
        await using var db = Context();

        await new MusicImportStore(db).ImportAsync(new MusicLibrary(new[]
        {
            new LibraryRelease("Alpha", "Band A", null, false, new[]
            {
                Track("alpha", "Alpha One", "Band A", new DateOnly(1995, 5, 1), "Rock"),
                Track("alpha", "Alpha Two", "Band A", new DateOnly(1995, 5, 1), "Rock")
            }),
            new LibraryRelease("Beta", "Band B", null, false, new[] { Track("beta", "Beta One", "Band B", new DateOnly(2003, 2, 2), "Jazz") }),
            new LibraryRelease("Gamma", "Band A", null, true, new[] { Track("gamma", "Gamma", "Band A", new DateOnly(1999, 9, 9), "Rock") }),
            new LibraryRelease("Delta", "Other Act", null, false, new[] { Track("delta", "Delta One", "Other Act", null, null) })
        }, Array.Empty<string>()));

        var songs = await (
            from s in db.Songs
            join c in db.Contents on s.ContentId equals c.ContentId
            select new { s.SongId, s.ContentId, c.Title }).ToDictionaryAsync(song => song.Title);

        foreach (var (title, plays) in new[] { ("Alpha One", 300L), ("Alpha Two", 400L), ("Beta One", 5000L), ("Gamma", 500L) })
        {
            db.SongPlays.Add(new SongPlays { SongId = songs[title].SongId, Plays = plays, Listeners = plays / 10, Source = "Last.fm", CheckedAt = Checked });
        }

        var plan = await db.SubscriptionPlans.Select(p => p.SubscriptionPlanId).FirstAsync();
        var demo = Person("Demo", "someone" + StreamingUser.DemoEmailDomain, plan);
        var real = Person("Real", "real.person@example.com", plan);

        db.Users.AddRange(demo, real);
        await db.SaveChangesAsync();

        foreach (var (user, times) in new[] { (demo, 5), (real, 2) })
        {
            for (var i = 0; i < times; i++)
            {
                db.WatchHistory.Add(new WatchHistory { ContentId = songs["Alpha One"].ContentId, UserId = user.UserId, Date = Checked.AddMinutes(i) });
            }
        }

        await db.SaveChangesAsync();
    }

    private static StreamingUser Person(string name, string email, int plan) => new()
    {
        FirstName = name,
        LastName = "Listener",
        Dob = new DateOnly(2000, 1, 1),
        Email = email,
        Password = StreamingUser.ExternalPassword,
        Gender = Gender.Other,
        SubscriptionPlanId = plan,
        SubscriptionStartDate = new DateOnly(2026, 12, 1),
        SubscriptionEndDate = new DateOnly(2026, 12, 31)
    };

    private async Task<List<string>> TitlesAsync(string? search = null, string? genre = null, ReleaseFilters? filters = null)
    {
        await using var db = Context();

        var page = await new CatalogReader(db, new Viewer()).GetReleasesAsync(search, null, genre, 0, 50, null, null, filters);

        return page.Items.Select(release => release.Title).ToList();
    }

    [Fact]
    public async Task TheFilters_NarrowTheList_AndTheSearchAlsoFindsArtists()
    {
        await SeedAsync();

        Assert.Equal(new[] { "Alpha", "Beta", "Delta" }, await TitlesAsync(filters: new ReleaseFilters(ReleaseKinds.Album)));
        Assert.Equal(new[] { "Gamma" }, await TitlesAsync(filters: new ReleaseFilters(ReleaseKinds.Single)));
        Assert.Equal(new[] { "Alpha", "Gamma" }, await TitlesAsync(filters: new ReleaseFilters(Decade: 1990)));
        Assert.Equal(new[] { "Alpha", "Gamma" }, await TitlesAsync(genre: "rock"));
        Assert.Equal(new[] { "Alpha", "Gamma" }, await TitlesAsync(search: "band a"));
        Assert.Equal(new[] { "Beta" }, await TitlesAsync(search: "bet"));
        Assert.Equal(new[] { "Alpha" }, await TitlesAsync(search: "band a", filters: new ReleaseFilters(ReleaseKinds.Album, 1990)));
    }

    [Fact]
    public async Task TheOrders_PutDatesAndPlaysFirst_AndTheUnknownLast()
    {
        await SeedAsync();

        Assert.Equal(new[] { "Alpha", "Beta", "Delta", "Gamma" }, await TitlesAsync());
        Assert.Equal(new[] { "Beta", "Gamma", "Alpha", "Delta" }, await TitlesAsync(filters: new ReleaseFilters(Sort: ReleaseSorts.Newest)));
        Assert.Equal(new[] { "Alpha", "Gamma", "Beta", "Delta" }, await TitlesAsync(filters: new ReleaseFilters(Sort: ReleaseSorts.Oldest)));
        Assert.Equal(new[] { "Beta", "Alpha", "Gamma", "Delta" }, await TitlesAsync(filters: new ReleaseFilters(Sort: ReleaseSorts.Plays)));
        Assert.Equal(new[] { "Delta", "Gamma", "Beta", "Alpha" }, await TitlesAsync(filters: new ReleaseFilters(Sort: ReleaseSorts.Added)));
    }

    [Fact]
    public async Task TheGenreList_ForSongs_HasOnlyTheGenresSongsUse()
    {
        await SeedAsync();
        await using var db = Context();
        var reader = new CatalogReader(db, new Viewer());

        var songs = await reader.GetGenresAsync(ContentKinds.Song);
        var all = await reader.GetGenresAsync();
        var used = await db.ContentGenres.Select(cg => cg.GenreId).Distinct().ToListAsync();

        Assert.Equal(new[] { "Jazz", "Rock" }, songs.Select(g => g.Name));
        Assert.Contains(all, g => g.Name == "Rock");
        Assert.True(all.Count > songs.Count);
        Assert.All(all, g => Assert.Contains(g.Id, used));
    }

    [Fact]
    public async Task TheChoices_CountOnlyWhatIsThere()
    {
        await SeedAsync();
        await using var db = Context();

        var choices = await new CatalogReader(db, new Viewer()).GetReleaseFiltersAsync();

        Assert.Equal(new[] { new CountedName("Rock", 2), new CountedName("Jazz", 1) }, choices.Genres);
        Assert.Equal(new[] { new CountedDecade(2000, 1), new CountedDecade(1990, 2) }, choices.Decades);
        Assert.Equal((3, 1, true, 0, 0), (choices.Albums, choices.Singles, choices.Played, choices.NewReleases, choices.Listeners));
    }

    [Fact]
    public async Task ASong_CarriesItsPlays_AndOnlyRealPeopleCountHere()
    {
        await SeedAsync();
        await using var db = Context();
        var albumId = await db.Albums.Where(a => a.Title == "Alpha").Select(a => a.AlbumId).SingleAsync();

        var album = await new CatalogReader(db, new Viewer()).GetAlbumAsync(albumId);

        var one = album!.Tracks.Single(t => t.Title == "Alpha One");
        var two = album.Tracks.Single(t => t.Title == "Alpha Two");
        Assert.Equal(((long?)300, (long?)30, 2, "Last.fm"), (one.Plays, one.Listeners, one.PlaysHere, one.PlaysFrom));
        Assert.Equal(((long?)400, 0), (two.Plays, two.PlaysHere));
    }

    [Fact]
    public async Task Artists_CanBeOrderedBySongsOrByPlays()
    {
        await SeedAsync();
        await using var db = Context();
        var reader = new CatalogReader(db, new Viewer());
        var ours = new[] { "Band A", "Band B", "Other Act" };

        var bySongs = await reader.GetArtistsAsync(null, 0, 50, ArtistSorts.Songs);
        var byPlays = await reader.GetArtistsAsync(null, 0, 50, ArtistSorts.Plays);

        Assert.Equal(new[] { "Band A", "Band B", "Other Act" }, bySongs.Items.Select(a => a.Name).Where(ours.Contains));
        Assert.Equal(new[] { "Band B", "Band A", "Other Act" }, byPlays.Items.Select(a => a.Name).Where(ours.Contains));
    }

    [Fact]
    public async Task TheFactsStore_TakesNewSongsFirst_AndNeverLosesNumbersOrDates()
    {
        await SeedAsync();
        await using var db = Context();
        var store = new SongFactsStore(db);

        var next = await store.NextSongAsync(Checked.AddDays(-7));
        Assert.Equal(new SongToCount(next!.SongId, "Other Act", "Delta One"), next);

        var gamma = await db.Songs.Join(db.Contents, s => s.ContentId, c => c.ContentId, (s, c) => new { s.SongId, c.Title })
            .Where(song => song.Title == "Gamma").Select(song => song.SongId).SingleAsync();
        await store.SavePlaysAsync(gamma, null, Checked.AddDays(1));
        var kept = await db.SongPlays.AsNoTracking().SingleAsync(p => p.SongId == gamma);
        Assert.Equal(((long?)500, Checked.AddDays(1)), (kept.Plays, kept.CheckedAt));

        await store.SavePlaysAsync(gamma, new SongPlaysFound(700, 70, "ListenBrainz"), Checked.AddDays(2));
        var counted = await db.SongPlays.AsNoTracking().SingleAsync(p => p.SongId == gamma);
        Assert.Equal(((long?)700, (long?)70, "ListenBrainz"), (counted.Plays, counted.Listeners, counted.Source));

        var release = await store.NextReleaseAsync(Checked.AddDays(-30));
        Assert.Equal(("album", "Alpha", "Band A"), (release!.Kind, release.Title, release.Artist));

        var delta = await db.Albums.Where(a => a.Title == "Delta").Select(a => a.AlbumId).SingleAsync();
        var alpha = release.Id;
        await store.SaveReleaseAsync("album", alpha, new DeezerAlbumFacts(new DateOnly(1990, 1, 1), ["Rock"]), Checked);
        await store.SaveReleaseAsync("album", delta, new DeezerAlbumFacts(new DateOnly(2011, 3, 4), []), Checked);

        var dates = await db.Albums.AsNoTracking().Where(a => a.AlbumId == alpha || a.AlbumId == delta)
            .ToDictionaryAsync(a => a.Title, a => a.ReleaseDate);
        Assert.Equal(new DateOnly(1995, 5, 1), dates["Alpha"]);
        Assert.Equal(new DateOnly(2011, 3, 4), dates["Delta"]);

        var after = await store.NextReleaseAsync(Checked.AddDays(-30));
        Assert.Equal("Beta", after!.Title);
    }
}

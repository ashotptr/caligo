using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Testcontainers.PostgreSql;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Domain.Users;
using Caligo.Catalog.Infrastructure;
using Caligo.Catalog.Infrastructure.Music;
using Caligo.Catalog.Infrastructure.Persistence;
using Caligo.Catalog.Infrastructure.Schema;
using Xunit;

namespace Caligo.IntegrationTests.Catalog;

public class MusicImportStoreTests : IAsyncLifetime
{
    private static readonly string LongTitle =
        string.Join(" ", Enumerable.Repeat("Chicago, or, the Long Way Round to Somewhere Far", 6));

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

    private static LibraryRelease Release(string albumTitle, string songTitle) => new(
        albumTitle, "Band", "/mixtape/band-long/cover.png", false,
        new[]
        {
            new LibraryTrack("/mixtape/band-long/one.mp3", songTitle, "Band", 3f, new DateOnly(2020, 1, 1),
                new DateOnly(2026, 12, 3), 1, null, Array.Empty<string>())
        });

    private async Task ImportAsync(LibraryRelease release)
    {
        await using var db = Context();

        await new MusicImportStore(db).ImportAsync(new MusicLibrary(new[] { release }, Array.Empty<string>()));
    }

    private static Task<List<string>> SongTitlesAsync(StreamingDbContext db) =>
        (from s in db.Songs
         join c in db.Contents on s.ContentId equals c.ContentId
         select c.Title).ToListAsync();

    [Fact]
    public async Task LongTitles_AreStoredWhole()
    {
        Assert.True(LongTitle.Length > 250);

        await ImportAsync(Release(LongTitle, LongTitle));

        await using var db = Context();

        Assert.Equal(new[] { LongTitle }, await SongTitlesAsync(db));
        Assert.Equal(LongTitle, await db.Albums.Select(a => a.Title).SingleAsync());
    }

    [Fact]
    public async Task JoinedArtists_AreLinkedOneByOne()
    {
        await ImportAsync(new LibraryRelease(
            "Nothing but the Beat", $"David Guetta{MusicArtists.Separator}Sia", "/mixtape/guetta/cover.png", false,
            new[]
            {
                new LibraryTrack("/mixtape/guetta/titanium.mp3", "Titanium (feat. Sia)", "David Guetta", 4f,
                    new DateOnly(2011, 8, 26), new DateOnly(2026, 12, 10), 1, null, Array.Empty<string>())
            }));

        await using var db = Context();

        Assert.Equal(new[] { "David Guetta", "Sia" }, await db.Artists.OrderBy(a => a.Name).Select(a => a.Name).ToListAsync());
        Assert.Equal(2, await db.AlbumArtists.CountAsync());
        Assert.Equal(2, await db.SongArtists.CountAsync(link => link.Role == SongArtist.PrimaryRole));
        Assert.Equal(0, await db.SongArtists.CountAsync(link => link.Role == SongArtist.FeaturedRole));
    }

    [Fact]
    public async Task AFeaturedNameThatIsAnArtist_IsLinkedAsFeatured()
    {
        await ImportAsync(Release("Hot Space", "Cool Cat"));
        await ImportAsync(new LibraryRelease(
            "Singles", "Queen", "/mixtape/queen/cover.png", false,
            new[]
            {
                new LibraryTrack("/mixtape/queen/pressure.mp3", "Under Pressure (feat. Band)", "Queen", 4f,
                    new DateOnly(1981, 10, 26), new DateOnly(2026, 12, 10), 1, null, Array.Empty<string>())
            }));

        await using var db = Context();

        var featured = await (
            from link in db.SongArtists
            join a in db.Artists on link.ArtistId equals a.ArtistId
            where link.Role == SongArtist.FeaturedRole
            select a.Name).ToListAsync();

        Assert.Equal(new[] { "Band" }, featured);
    }

    [Fact]
    public async Task AnAlbumWhoseArtistsWereSetByHand_IsStillFoundByItsFolder()
    {
        var release = Release("A Star Is Born", "Shallow") with { Artist = "Cast" };

        await ImportAsync(release);

        await using (var db = Context())
        {
            var album = await db.Albums.SingleAsync();
            var gaga = new Artist { Name = "Lady Gaga" };

            db.Artists.Add(gaga);
            await db.SaveChangesAsync();

            db.AlbumArtists.RemoveRange(await db.AlbumArtists.ToListAsync());
            db.AlbumArtists.Add(new AlbumArtist { AlbumId = album.AlbumId, ArtistId = gaga.ArtistId });
            await db.SaveChangesAsync();
        }

        await ImportAsync(release);

        await using var check = Context();

        Assert.Equal(1, await check.Albums.CountAsync());
        Assert.Equal(1, await check.Songs.CountAsync());
    }

    [Fact]
    public async Task ArtistsSetByHand_ReplaceTheCreditOnTheAlbumAndItsSongs()
    {
        await ImportAsync(Release("A Star Is Born", "Shallow") with { Artist = "Cast" });

        int albumId;

        await using (var db = Context())
        {
            albumId = await db.Albums.Select(a => a.AlbumId).SingleAsync();

            var store = new ReleaseCreditStore(db, Options.Create(_options));
            var found = await store.FindAsync("album", albumId);

            Assert.Equal("band-long", found!.Folder);
            Assert.Equal(new[] { "Cast" }, found.Artists);

            await store.SetAsync("album", albumId, new[] { "Lady Gaga", "Bradley Cooper" });
        }

        await using var check = Context();

        var credited = await (
            from link in check.AlbumArtists
            join a in check.Artists on link.ArtistId equals a.ArtistId
            where link.AlbumId == albumId
            orderby a.Name
            select a.Name).ToListAsync();
        var sung = await (
            from link in check.SongArtists
            join a in check.Artists on link.ArtistId equals a.ArtistId
            orderby a.Name
            select a.Name).ToListAsync();

        Assert.Equal(new[] { "Bradley Cooper", "Lady Gaga" }, credited);
        Assert.Equal(new[] { "Bradley Cooper", "Lady Gaga" }, sung);
        Assert.False(await check.Artists.AnyAsync(a => a.Name == "Cast"));
    }

    private static LibraryRelease Album(string folder, float minutes) => new(
        folder, "Band", $"/mixtape/{folder}/a.png", false,
        new[]
        {
            new LibraryTrack($"/mixtape/{folder}/one.mp3", $"{folder} one", "Band", minutes, new DateOnly(2020, 1, 1),
                new DateOnly(2026, 12, 15), 1, null, Array.Empty<string>())
        });

    private async Task<MusicImportResult> ImportAsync(MusicImportMemory memory, params LibraryRelease[] releases)
    {
        await using var db = Context();

        return await new MusicImportStore(db, memory).ImportAsync(new MusicLibrary(releases, Array.Empty<string>()));
    }

    private async Task<float> MinutesAsync(string folder)
    {
        await using var db = Context();

        return await (
            from s in db.Songs
            join c in db.Contents on s.ContentId equals c.ContentId
            where s.AudioUri == $"/mixtape/{folder}/one.mp3"
            select c.Duration).SingleAsync();
    }

    private async Task SetMinutesAsync(string folder, float minutes)
    {
        await using var db = Context();

        var contentId = await db.Songs.Where(s => s.AudioUri == $"/mixtape/{folder}/one.mp3").Select(s => s.ContentId).SingleAsync();

        await db.Contents.Where(c => c.ContentId == contentId).ExecuteUpdateAsync(set => set.SetProperty(c => c.Duration, minutes));
    }

    [Fact]
    public async Task ASongWhoseFileChanged_GetsTheLengthOfTheNewFile()
    {
        var memory = new MusicImportMemory();

        await ImportAsync(memory, Album("chimera", 104.2f));
        var again = await ImportAsync(memory, Album("chimera", 2.42f));

        Assert.Equal(2.42f, await MinutesAsync("chimera"));
        Assert.Equal((1, 0, 1), (again.SongsAlreadyThere, again.SongsAdded, again.LengthsFixed));
    }

    [Fact]
    public async Task AnAlbumThatDidNotChange_IsSkipped_UntilAFileOfTheLibraryIsGone()
    {
        var memory = new MusicImportMemory();
        var kept = Album("kept", 3f);
        var gone = Album("gone", 4f);

        await ImportAsync(memory, kept, gone);
        await SetMinutesAsync("kept", 9f);

        var skipped = await ImportAsync(memory, kept, gone);

        Assert.Equal(9f, await MinutesAsync("kept"));
        Assert.Equal((2, 0), (skipped.SongsAlreadyThere, skipped.LengthsFixed));

        await ImportAsync(memory, kept);

        Assert.Equal(3f, await MinutesAsync("kept"));
    }

    [Fact]
    public async Task ASongCutByTheOldColumn_GetsItsFullTitleBack()
    {
        await ImportAsync(Release("Record", LongTitle[..50]));
        await ImportAsync(Release("Record", LongTitle));

        await using var db = Context();

        Assert.Equal(new[] { LongTitle }, await SongTitlesAsync(db));
    }
}

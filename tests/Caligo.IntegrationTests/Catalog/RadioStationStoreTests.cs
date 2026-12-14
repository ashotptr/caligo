using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Testcontainers.PostgreSql;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Users;
using Caligo.Catalog.Infrastructure;
using Caligo.Catalog.Infrastructure.Music;
using Caligo.Catalog.Infrastructure.Persistence;
using Caligo.Catalog.Infrastructure.Schema;
using Xunit;

namespace Caligo.IntegrationTests.Catalog;

public class RadioStationStoreTests : IAsyncLifetime
{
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

    private static LibraryTrack Track(string uri, string title, int number) =>
        new(uri, title, "Band", 3f, new DateOnly(2020, 1, 1), new DateOnly(2026, 12, 10), number, null, Array.Empty<string>());

    private async Task ImportAsync(params LibraryRelease[] releases)
    {
        await using var db = Context();

        await new MusicImportStore(db).ImportAsync(new MusicLibrary(releases, Array.Empty<string>()));
    }

    [Fact]
    public async Task AStation_KeepsItsSongsInOrderAndKnowsWhereEachFileIs()
    {
        await ImportAsync(
            new LibraryRelease("Record", "Band", "/mixtape/band-record/cover.png", false, new[]
            {
                Track("/mixtape/band-record/one.mp3", "One", 1),
                Track("/mixtape/band-record/two%20b.mp3", "Two", 2)
            }),
            new LibraryRelease("Radio", "Band", null, false, new[] { Track("/music/abc.mp3", "Old Song", 1) }));

        await using var db = Context();
        var store = new RadioStationStore(db, Options.Create(_options));
        var record = await db.Albums.Where(a => a.Title == "Record").Select(a => a.AlbumId).SingleAsync();
        var radio = await db.Albums.Where(a => a.Title == "Radio").Select(a => a.AlbumId).SingleAsync();

        var station = await store.CreateAsync("Night drive");
        var albumSongs = await store.PlayableSongIdsAsync(record, null, null);

        Assert.Equal(2, await store.AddSongsAsync(station.Id, albumSongs));
        Assert.Equal(0, await store.AddSongsAsync(station.Id, albumSongs));
        Assert.Equal(1, await store.AddSongsAsync(station.Id, await store.PlayableSongIdsAsync(radio, null, null)));

        var songs = await store.SongsAsync(station.Id);

        Assert.Equal(new[] { "One", "Two", "Old Song" }, songs.Select(song => song.Title));
        Assert.Equal(("Band", "Record"), (songs[0].Artist, songs[0].Album));

        var tracks = await store.TracksAsync(station.Id);

        Assert.Equal(("mixtape", "band-record", "one.mp3"), (tracks[0].Source, tracks[0].Folder, tracks[0].File));
        Assert.Equal("two b.mp3", tracks[1].File);
        Assert.Equal(("music", (string?)null, "abc.mp3"), (tracks[2].Source, tracks[2].Folder, tracks[2].File));

        Assert.True(await store.RemoveSongAsync(station.Id, songs[1].SongId));
        Assert.Equal(2, (await store.FindAsync(station.Id))!.Songs);
        Assert.True(await store.NameTakenAsync("NIGHT DRIVE", null));
        Assert.False(await store.NameTakenAsync("Night drive", station.Id));

        await store.RenameAsync(station.Id, "Morning");

        Assert.Equal("Morning", (await store.ListAsync()).Single().Name);

        await store.DeleteAsync(station.Id);

        Assert.Empty(await store.ListAsync());
        Assert.Equal(0, await db.RadioStationSongs.CountAsync());
    }

    [Fact]
    public async Task TheStationOnAir_IsReadFromTheMusicFolder()
    {
        var root = Directory.CreateTempSubdirectory("caligo-radio-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "music"));
        _options.CaligoPublicRoot = root;

        await using var db = Context();
        var store = new RadioStationStore(db, Options.Create(_options));

        Assert.Null(store.OnAir().StationId);

        await File.WriteAllTextAsync(Path.Combine(root, "music", "station.json"),
            """{"id": 3, "name": "Night drive", "since": "2026-12-10T21:30:00Z", "songs": 2}""");

        Assert.Equal(new RadioOnAirDto(3, "Night drive", new DateTime(2026, 12, 10, 21, 30, 0)), store.OnAir());

        await File.WriteAllTextAsync(Path.Combine(root, "music", "station.json"), "{ broken");

        Assert.Null(store.OnAir().StationId);
    }
}

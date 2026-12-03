using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql.NameTranslation;
using Testcontainers.PostgreSql;
using Caligo.Catalog.Application.Music;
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
            npgsql => npgsql.MapEnum<Gender>("gender", StreamingSchema.Name, new NpgsqlNullNameTranslator()))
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
    public async Task ASongCutByTheOldColumn_GetsItsFullTitleBack()
    {
        await ImportAsync(Release("Record", LongTitle[..50]));
        await ImportAsync(Release("Record", LongTitle));

        await using var db = Context();

        Assert.Equal(new[] { LongTitle }, await SongTitlesAsync(db));
    }
}

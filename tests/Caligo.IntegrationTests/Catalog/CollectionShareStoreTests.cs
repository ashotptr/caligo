using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql.NameTranslation;
using Testcontainers.PostgreSql;
using Caligo.Catalog.Application.Contents;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Users;
using Caligo.Catalog.Infrastructure;
using Caligo.Catalog.Infrastructure.Music;
using Caligo.Catalog.Infrastructure.Persistence;
using Caligo.Catalog.Infrastructure.Schema;
using Xunit;

namespace Caligo.IntegrationTests.Catalog;

public class CollectionShareStoreTests : IAsyncLifetime
{
    private const int SeededListener = 21;
    private const string Owner = "identity-owner";
    private static readonly DateTime Today = new(2026, 12, 2, 12, 0, 0);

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

    private static LibraryTrack Track(string file, string title) =>
        new($"/mixtape/band-record/{file}", title, "Band", 3f, new DateOnly(2020, 1, 1), new DateOnly(2026, 11, 30), null, null,
            Array.Empty<string>());

    [Fact]
    public async Task ASharedCollection_OpensByItsLink_UntilSharingStopsOrItIsDeleted()
    {
        await using (var seed = Context())
        {
            await new MusicImportStore(seed).ImportAsync(new MusicLibrary(
                new[] { new LibraryRelease("Record", "Band", "/mixtape/band-record/cover.png", false, new[] { Track("one.mp3", "One"), Track("two.mp3", "Two") }) },
                Array.Empty<string>()));

            seed.BlogUsers.Add(new BlogUser { UserId = SeededListener, IdentityId = Owner });
            await seed.SaveChangesAsync();
            await seed.Users.Where(u => u.UserId == SeededListener)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.FirstName, "Ani").SetProperty(u => u.LastName, "Hakobyan"));
        }

        await using var db = Context();
        var store = new CollectionStore(db);
        var songs = await db.Songs
            .Where(s => s.AudioUri != null && s.AudioUri.StartsWith("/mixtape/band-record/"))
            .OrderBy(s => s.ContentId)
            .Select(s => s.ContentId)
            .ToListAsync();
        var collection = (await store.CreateAsync(Owner, "Late Night", Today))!;

        await store.AddAsync(collection.CollectionId, songs, Today);

        var token = await store.ShareAsync(collection.CollectionId, "abcdefghijklmnopqrstuv", Today);

        Assert.Equal("abcdefghijklmnopqrstuv", token);
        Assert.Equal(token, await store.ShareAsync(collection.CollectionId, "zzzzzzzzzzzzzzzzzzzzzz", Today));
        Assert.Equal(token, (await store.GetAsync(collection.CollectionId, Owner, HiddenMusic.None))!.ShareToken);

        var hideTwo = new HiddenMusic(new[] { songs[1] }, Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>());
        var shared = (await store.SharedAsync(token, hideTwo))!;

        Assert.Equal("Late Night", shared.Name);
        Assert.Equal("Ani Hakobyan", shared.Owner);
        Assert.Equal(new[] { "One" }, shared.Titles.Select(t => t.Title));
        Assert.Equal(new[] { "Band" }, shared.Titles[0].Artists);
        Assert.Equal("Record", shared.Titles[0].AlbumTitle);

        await store.UnshareAsync(collection.CollectionId);

        Assert.Null(await store.SharedAsync(token, HiddenMusic.None));
        Assert.Null((await store.GetAsync(collection.CollectionId, Owner, HiddenMusic.None))!.ShareToken);

        var other = (await store.CreateAsync("identity-without-profile", "Gone", Today))!;
        var otherToken = await store.ShareAsync(other.CollectionId, "gonegonegonegonegonego", Today);

        Assert.Null((await store.SharedAsync(otherToken, HiddenMusic.None))!.Owner);

        await store.DeleteAsync(other.CollectionId);

        Assert.Null(await store.SharedAsync(otherToken, HiddenMusic.None));
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Testcontainers.PostgreSql;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Contents;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Domain.Users;
using Caligo.Catalog.Infrastructure;
using Caligo.Catalog.Infrastructure.Music;
using Caligo.Catalog.Infrastructure.Persistence;
using Caligo.Catalog.Infrastructure.Schema;
using Xunit;

namespace Caligo.IntegrationTests.Catalog;

public class ReleaseAddedTests : IAsyncLifetime
{
    private const string Owner = "owner-id";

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

    private static LibraryRelease Release(string folder, string title) =>
        new(title, "Band", $"/mixtape/{folder}/a.png", false, new[]
        {
            new LibraryTrack($"/mixtape/{folder}/one.mp3", title + " Song", "Band", 3f, new DateOnly(2020, 1, 1),
                new DateOnly(2026, 12, 11), 1, null, Array.Empty<string>())
        });

    private sealed class Viewer(bool administrator) : ICatalogViewer
    {
        public string? UserName => administrator ? "owner" : "listener";

        public bool IsAdministrator => administrator;

        public Task<IReadOnlySet<string>> CuratorIdsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal) { Owner, MusicRequest.Curator });

        public Task<HiddenMusic> HiddenAsync(CancellationToken cancellationToken = default) => Task.FromResult(HiddenMusic.None);

        public Task<HiddenMusic> PublicHiddenAsync(CancellationToken cancellationToken = default) => Task.FromResult(HiddenMusic.None);
    }

    private async Task<List<ReleaseSummaryDto>> ReleasesAsync(bool administrator, string added)
    {
        await using var db = Context();

        var page = await new CatalogReader(db, new Viewer(administrator)).GetReleasesAsync(null, null, null, 0, 50, added, null);

        return page.Items.OrderBy(release => release.Title, StringComparer.Ordinal).ToList();
    }

    [Fact]
    public async Task NewReleases_AreTheirOwnGroup_ForTheOwnerAndForEveryoneElse()
    {
        await using (var db = Context())
        {
            await new MusicImportStore(db).ImportAsync(new MusicLibrary(new[]
            {
                Release("old", "Old Record"),
                Release("mine", "My Record"),
                Release("curated", "Curated Record"),
                Release("listener", "Listener Record"),
                Release("both", "Both Record")
            }, Array.Empty<string>()));

            var albums = await db.Albums.ToDictionaryAsync(album => album.Title, album => album.AlbumId);
            var now = new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Unspecified);

            foreach (var (title, by, name) in new[]
                     {
                         ("My Record", Owner, "owner"),
                         ("Curated Record", MusicRequest.Curator, "owner"),
                         ("Listener Record", "listener-id", "levon"),
                         ("Both Record", MusicRequest.Curator, "owner"),
                         ("Both Record", "listener-id", "levon")
                     })
            {
                db.MusicRequests.Add(new MusicRequest
                {
                    Query = title, RequestedBy = by, OwnerName = name, Status = MusicRequest.Published,
                    AlbumId = albums[title], NextAttemptAt = now, CreatedAt = now, UpdatedAt = now
                });
            }

            await db.SaveChangesAsync();
        }

        foreach (var administrator in new[] { true, false })
        {
            Assert.Equal(new[] { "My Record", "Old Record" }, (await ReleasesAsync(administrator, ReleaseAdded.Mine)).Select(r => r.Title));
            Assert.Equal(new[] { "Curated Record" }, (await ReleasesAsync(administrator, ReleaseAdded.NewReleases)).Select(r => r.Title));
            Assert.Equal(new[] { "Both Record", "Listener Record" }, (await ReleasesAsync(administrator, ReleaseAdded.Others)).Select(r => r.Title));
        }

        var all = await ReleasesAsync(true, "");
        Assert.Equal((false, true, ReleaseAdded.CurationName), (all[1].Curated, all[1].NewRelease, all[1].AddedBy));
        Assert.Equal((false, false, "levon"), (all[0].Curated, all[0].NewRelease, all[0].AddedBy));
        Assert.Equal((true, false), (all[3].Curated, all[3].NewRelease));

        var seen = await ReleasesAsync(false, "");
        Assert.Equal((false, true, (string?)null), (seen[1].Curated, seen[1].NewRelease, seen[1].AddedBy));
        Assert.Equal((false, false, (string?)null), (seen[0].Curated, seen[0].NewRelease, seen[0].AddedBy));

        await using var reader = Context();
        var filters = await new CatalogReader(reader, new Viewer(false)).GetReleaseFiltersAsync();
        Assert.Equal((1, 2), (filters.NewReleases, filters.Listeners));
    }
}

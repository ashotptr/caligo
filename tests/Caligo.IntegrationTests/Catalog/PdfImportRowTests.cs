using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql.NameTranslation;
using Testcontainers.PostgreSql;
using Caligo.Api.PdfImport;
using Caligo.Catalog.Domain.Users;
using Caligo.Catalog.Infrastructure;
using Caligo.Catalog.Infrastructure.PdfImports;
using Caligo.Catalog.Infrastructure.Persistence;
using Caligo.Catalog.Infrastructure.Schema;
using Xunit;

namespace Caligo.IntegrationTests.Catalog;

public class PdfImportRowTests : IAsyncLifetime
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
            npgsql => npgsql.MapEnum<Gender>("gender", StreamingSchema.Name, new NpgsqlNullNameTranslator()))
        .Options);

    private static DateTime Plain(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Unspecified);

    private static PdfImportRow Row(string status, DateTime createdAt) => new()
    {
        AuthorId = "writer-1",
        FileName = "night-radio.pdf",
        Status = status,
        Step = "Reading page 1 of 2",
        CreatedAt = createdAt
    };

    [Fact]
    public async Task A_finished_import_is_saved_and_read_back()
    {
        var created = Plain(new DateTime(2026, 12, 8, 21, 47, 0, DateTimeKind.Utc));
        var row = Row(PdfImportStatus.Done, created);
        row.Step = null;
        row.Attempts = 2;
        row.Pages = 2;
        row.TextPages = 1;
        row.ScannedPages = 1;
        row.Dropped = 1;
        row.PostId = 7;
        row.FinishedAt = created.AddSeconds(40);

        await using (var db = Context())
        {
            db.PdfImports.Add(row);
            await db.SaveChangesAsync();
        }

        await using var check = Context();
        var saved = await check.PdfImports.AsNoTracking().SingleAsync(r => r.ImportId == row.ImportId);

        Assert.Equal(created, saved.CreatedAt);
        Assert.Equal(created.AddSeconds(40), saved.FinishedAt);
        Assert.Equal(PdfImportStatus.Done, saved.Status);
        Assert.Equal(2, saved.Attempts);
        Assert.Equal(1, saved.ScannedPages);
        Assert.Equal(1, saved.Dropped);
        Assert.Equal(7, saved.PostId);
    }

    [Fact]
    public async Task Imports_cut_short_by_a_restart_are_failed_when_the_site_starts()
    {
        var now = DateTime.UtcNow;
        var cutShort = Row(PdfImportStatus.Reading, Plain(now.AddMinutes(-5)));
        var finished = Row(PdfImportStatus.Done, Plain(now.AddMinutes(-6)));
        var newer = Row(PdfImportStatus.Waiting, Plain(now.AddMinutes(5)));

        await using (var db = Context())
        {
            db.PdfImports.AddRange(cutShort, finished, newer);
            await db.SaveChangesAsync();
        }

        await using var services = new ServiceCollection().AddScoped(_ => Context()).BuildServiceProvider();
        using var service = new PdfImportService(
            services.GetRequiredService<IServiceScopeFactory>(), new PdfImportQueue(), Options.Create(_options),
            TimeProvider.System, NullLogger<PdfImportService>.Instance);

        await service.StartAsync(CancellationToken.None);

        var status = cutShort.Status;

        for (var wait = 0; wait < 100 && status != PdfImportStatus.Failed; wait++)
        {
            await Task.Delay(100);
            await using var db = Context();
            status = await db.PdfImports.Where(r => r.ImportId == cutShort.ImportId).Select(r => r.Status).SingleAsync();
        }

        await service.StopAsync(CancellationToken.None);

        await using var check = Context();
        var rows = await check.PdfImports.AsNoTracking().ToDictionaryAsync(r => r.ImportId);

        Assert.Equal(PdfImportStatus.Failed, rows[cutShort.ImportId].Status);
        Assert.Equal(PdfImportService.Restarted, rows[cutShort.ImportId].Error);
        Assert.Null(rows[cutShort.ImportId].Step);
        Assert.NotNull(rows[cutShort.ImportId].FinishedAt);
        Assert.Equal(PdfImportStatus.Done, rows[finished.ImportId].Status);
        Assert.Equal(PdfImportStatus.Waiting, rows[newer.ImportId].Status);
    }
}

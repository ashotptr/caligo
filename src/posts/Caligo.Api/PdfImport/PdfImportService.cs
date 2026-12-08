using System.ClientModel;
using System.Diagnostics;
using System.Threading.Channels;
using Caligo.Api.Screenshots;
using Caligo.Catalog.Infrastructure;
using Caligo.Catalog.Infrastructure.PdfImports;
using Caligo.Catalog.Infrastructure.Persistence;
using Caligo.Posts.Application.Posts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Caligo.Api.PdfImport;

public sealed class PdfImportQueue
{
    public const int Capacity = 5;

    private readonly Channel<PdfImportWork> _waiting = Channel.CreateBounded<PdfImportWork>(Capacity);

    public bool TryAdd(PdfImportWork work) => _waiting.Writer.TryWrite(work);

    public IAsyncEnumerable<PdfImportWork> ReadAllAsync(CancellationToken cancellationToken) =>
        _waiting.Reader.ReadAllAsync(cancellationToken);
}

public sealed class PdfImportService(
    IServiceScopeFactory scopes,
    PdfImportQueue queue,
    IOptions<CatalogOptions> catalog,
    TimeProvider time,
    ILogger<PdfImportService> log) : BackgroundService
{
    public const string Closed = "Starting from a PDF is closed right now.";
    public const string Busy = "The draft couldn't be written right now. Try again in a few minutes.";
    public const string Restarted = "The site restarted while reading. Send the PDF again.";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!catalog.Value.Enabled)
        {
            return;
        }

        await FailUnfinishedAsync(Now(), stoppingToken);

        try
        {
            await foreach (var work in queue.ReadAllAsync(stoppingToken))
            {
                await RunAsync(work, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunAsync(PdfImportWork work, CancellationToken stoppingToken)
    {
        var clock = Stopwatch.StartNew();
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StreamingDbContext>();
        var row = await db.PdfImports.FirstOrDefaultAsync(r => r.ImportId == work.ImportId, stoppingToken);

        if (row is null)
        {
            return;
        }

        async Task Report(PdfImportStep step)
        {
            row.Status = step.Status;
            row.Step = step.Step;
            row.Attempts = Math.Max(row.Attempts, step.Attempt);
            await db.SaveChangesAsync(CancellationToken.None);
        }

        try
        {
            var result = await scope.ServiceProvider.GetRequiredService<PdfImporter>().RunAsync(work, Report, stoppingToken);
            var draft = result.Draft;
            var saved = await scope.ServiceProvider.GetRequiredService<PostService>().CreateAsync(
                new WritePostCommand(draft.Title, draft.Content, draft.Tags, Draft: true), work.Caller, stoppingToken);

            row.Pages = result.Pages.Count;
            row.TextPages = result.Pages.Count(page => page.Source == PageSource.Text);
            row.ScannedPages = row.Pages - row.TextPages;
            row.Dropped = draft.Dropped;

            if (!saved.IsSuccess || saved.Value is null)
            {
                await FailAsync(db, row, "The draft couldn't be saved.", saved.Error);
                return;
            }

            row.PostId = saved.Value.Id;
            row.Status = PdfImportStatus.Done;
            row.Step = null;
            row.FinishedAt = Now();
            await db.SaveChangesAsync(CancellationToken.None);

            log.LogInformation(
                "PDF import {ImportId} done in {Milliseconds} ms: {Pages} pages ({TextPages} text, {ScannedPages} scanned), {Dropped} dropped, draft {PostId}",
                row.ImportId, clock.ElapsedMilliseconds, row.Pages, row.TextPages, row.ScannedPages, row.Dropped, row.PostId);
        }
        catch (PdfProblem e)
        {
            await FailAsync(db, row, e.Message, null);
        }
        catch (ClientResultException e) when (e.Status is 401 or 402 or 403)
        {
            scope.ServiceProvider.GetRequiredService<ScreenshotAccess>().Refused();
            await FailAsync(db, row, Closed, e.Message);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            await FailAsync(db, row, Restarted, null);
        }
        catch (Exception e) when (PdfImporter.Temporary(e, stoppingToken))
        {
            await FailAsync(db, row, Busy, e.Message);
        }
        catch (Exception e)
        {
            log.LogError(e, "PDF import {ImportId} failed", row.ImportId);
            await FailAsync(db, row, "Something went wrong while reading this PDF.", null);
        }
    }

    private async Task FailAsync(StreamingDbContext db, PdfImportRow row, string message, string? reason)
    {
        row.Status = PdfImportStatus.Failed;
        row.Step = null;
        row.Error = message.Length <= 300 ? message : message[..300];
        row.FinishedAt = Now();
        await db.SaveChangesAsync(CancellationToken.None);

        log.LogWarning("PDF import {ImportId} failed: {Message} {Reason}", row.ImportId, message, reason);
    }

    private async Task FailUnfinishedAsync(DateTime started, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<StreamingDbContext>();
            var failed = await db.PdfImports
                .Where(row => PdfImportStatus.Open.Contains(row.Status) && row.CreatedAt < started)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(row => row.Status, PdfImportStatus.Failed)
                    .SetProperty(row => row.Step, (string?)null)
                    .SetProperty(row => row.Error, Restarted)
                    .SetProperty(row => row.FinishedAt, started), cancellationToken);

            if (failed > 0)
            {
                log.LogWarning("{Count} PDF imports were cut short by a restart", failed);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "Unfinished PDF imports couldn't be checked");
        }
    }

    private DateTime Now() => DateTime.SpecifyKind(time.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified);
}

public static class PdfImportSetup
{
    public static IServiceCollection AddPdfImport(this IServiceCollection services)
    {
        services.AddSingleton<PdfImportQueue>();
        services.AddSingleton<PdfPages>();
        services.AddSingleton(provider =>
            new PdfImportAi(ScreenshotSetup.ChatClient(provider.GetRequiredService<IOptions<ScreenshotOptions>>().Value)));
        services.AddSingleton<PdfImporter>();
        services.AddHostedService<PdfImportService>();

        return services;
    }
}

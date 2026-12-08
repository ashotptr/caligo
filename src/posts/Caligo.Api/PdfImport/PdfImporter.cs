using System.ClientModel;
using System.Diagnostics;
using Caligo.Catalog.Infrastructure.PdfImports;
using Caligo.SharedKernel;

namespace Caligo.Api.PdfImport;

public sealed record PdfImportWork(int ImportId, Caller Caller, string FileName, byte[] Pdf);

public sealed record PdfImportStep(string Status, string Step, int Attempt);

public sealed record PdfImportResult(IReadOnlyList<PdfPage> Pages, DraftPost Draft, int Attempts);

public sealed class PdfImporter(PdfPages pages, PdfImportAi ai, TimeProvider time, ILogger<PdfImporter> log)
{
    public const int MaxAttempts = 3;

    public IReadOnlyList<TimeSpan> Waits { get; init; } = [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];

    public async Task<PdfImportResult> RunAsync(PdfImportWork work, Func<PdfImportStep, Task> report, CancellationToken cancellationToken)
    {
        var read = await pages.ReadAsync(
            work.Pdf, step => report(new PdfImportStep(PdfImportStatus.Reading, step, 0)), cancellationToken);

        if (read.All(page => page.Lines.All(line => line.Length == 0)))
        {
            throw new PdfProblem("No text was found in this PDF.");
        }

        for (var attempt = 1; ; attempt++)
        {
            await report(new PdfImportStep(
                PdfImportStatus.Writing, attempt == 1 ? "Writing the draft" : $"Trying again ({attempt} of {MaxAttempts})", attempt));

            var clock = Stopwatch.StartNew();

            try
            {
                var answer = await ai.OutlineAsync(read, cancellationToken);

                log.LogInformation(
                    "PDF import {ImportId}: outline in {Milliseconds} ms on try {Attempt}", work.ImportId, clock.ElapsedMilliseconds, attempt);

                return new PdfImportResult(read, PdfDraft.Build(work.FileName, read, answer), attempt);
            }
            catch (Exception e) when (attempt < MaxAttempts && Temporary(e, cancellationToken))
            {
                log.LogWarning(
                    "PDF import {ImportId}: try {Attempt} of {MaxAttempts} failed after {Milliseconds} ms ({Reason})",
                    work.ImportId, attempt, MaxAttempts, clock.ElapsedMilliseconds, e.Message);

                await Task.Delay(Waits[Math.Min(attempt, Waits.Count) - 1], time, cancellationToken);
            }
        }
    }

    public static bool Temporary(Exception e, CancellationToken cancellationToken) => e switch
    {
        ClientResultException { Status: 0 or 408 or 429 or >= 500 } => true,
        HttpRequestException => true,
        TaskCanceledException => !cancellationToken.IsCancellationRequested,
        _ => false
    };
}

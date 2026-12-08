using Caligo.Api.Catalog;
using Caligo.Api.Controllers;
using Caligo.Api.Screenshots;
using Caligo.Catalog.Infrastructure.PdfImports;
using Caligo.Catalog.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Caligo.Api.PdfImport;

public sealed record PdfImportDto(
    int Id, string Status, string? Step, int Pages, int TextPages, int ScannedPages, int Dropped, string? Error, int? PostId)
{
    public static PdfImportDto Of(PdfImportRow row) =>
        new(row.ImportId, row.Status, row.Step, row.Pages, row.TextPages, row.ScannedPages, row.Dropped, row.Error, row.PostId);
}

[ApiController]
[Route("api/pdf-imports")]
[RequireCatalog]
[Authorize(Roles = "Admin,Writer")]
public class PdfImportController(
    ScreenshotAccess access, PdfImportQueue queue, StreamingDbContext db, TimeProvider time, ILogger<PdfImportController> log)
    : ApiControllerBase
{
    private const long MaxBytes = 10 * 1024 * 1024;
    private const long MaxRequest = MaxBytes + 64 * 1024;

    [HttpPost]
    [EnableRateLimiting("caligo")]
    [RequestSizeLimit(MaxRequest)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequest)]
    public async Task<IActionResult> Start([FromForm(Name = "file")] IFormFile? file, CancellationToken cancellationToken)
    {
        if (!await access.OpenAsync(cancellationToken))
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, PdfImportService.Closed);
        }

        if (file is null || file.Length == 0)
        {
            return BadRequest("Pick a PDF.");
        }

        if (file.Length > MaxBytes)
        {
            return BadRequest("The PDF must be under 10 MB.");
        }

        using var memory = new MemoryStream();
        await file.CopyToAsync(memory, cancellationToken);
        var pdf = memory.ToArray();

        if (!PdfPages.LooksLikePdf(pdf))
        {
            return BadRequest("Only PDF files can be used.");
        }

        var caller = CurrentCaller();

        if (await db.PdfImports.AnyAsync(row => row.AuthorId == caller.UserId && PdfImportStatus.Open.Contains(row.Status), cancellationToken))
        {
            return Conflict("Your last PDF is still being read.");
        }

        var row = new PdfImportRow
        {
            AuthorId = caller.UserId!,
            FileName = FileName(file.FileName),
            Status = PdfImportStatus.Waiting,
            Step = "Waiting for its turn",
            CreatedAt = Now()
        };

        db.PdfImports.Add(row);
        await db.SaveChangesAsync(cancellationToken);

        if (!queue.TryAdd(new PdfImportWork(row.ImportId, caller, row.FileName, pdf)))
        {
            row.Status = PdfImportStatus.Failed;
            row.Step = null;
            row.Error = "Many PDFs are being read right now. Try again in a few minutes.";
            row.FinishedAt = Now();
            await db.SaveChangesAsync(CancellationToken.None);

            return StatusCode(StatusCodes.Status503ServiceUnavailable, row.Error);
        }

        log.LogInformation("PDF import {ImportId} queued: {Bytes} bytes", row.ImportId, pdf.Length);

        return Accepted($"/api/pdf-imports/{row.ImportId}", PdfImportDto.Of(row));
    }

    [HttpGet("{id:int}")]
    [EnableRateLimiting("reads")]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken)
    {
        var userId = CurrentCaller().UserId;
        var row = await db.PdfImports.AsNoTracking()
            .FirstOrDefaultAsync(r => r.ImportId == id && r.AuthorId == userId, cancellationToken);

        return row is null ? NotFound() : Ok(PdfImportDto.Of(row));
    }

    private DateTime Now() => DateTime.SpecifyKind(time.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified);

    private static string FileName(string? name)
    {
        var plain = Path.GetFileName(name ?? "").Trim();

        if (plain.Length == 0)
        {
            plain = "document.pdf";
        }

        return plain.Length <= 200 ? plain : plain[^200..];
    }
}

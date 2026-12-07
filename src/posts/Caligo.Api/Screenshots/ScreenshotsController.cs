using System.ClientModel;
using Caligo.Api.Catalog;
using Caligo.Api.Controllers;
using Caligo.Catalog.Infrastructure.Persistence;
using Caligo.Catalog.Infrastructure.Screenshots;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Caligo.Api.Screenshots;

public sealed record ScreenshotStatusDto(bool Open, int DailyReads, int? ReadsLeft);

public sealed record ScreenshotSummaryDto(int Id, string Kind, string Title, DateTimeOffset CreatedAt);

public sealed record ScreenshotItemDto(
    string Kind,
    int Position,
    string Name,
    string? Artist,
    string? Album,
    int? ContentId,
    int? ArtistId,
    string? CurationLine);

public sealed record ScreenshotDto(
    int Id,
    string Kind,
    string Title,
    string? Service,
    int? Year,
    int? MinutesListened,
    string Summary,
    int Pictures,
    int Dropped,
    DateTimeOffset CreatedAt,
    string ScreenText,
    IReadOnlyList<ScreenshotItemDto> Items)
{
    public static ScreenshotDto Of(ScreenshotReadRow read) => new(
        read.ReadId,
        read.Kind.ToString(),
        read.Title,
        read.Service,
        read.Year,
        read.MinutesListened,
        read.Summary,
        read.Pictures,
        read.Dropped,
        Utc(read.CreatedAt),
        read.ScreenText,
        read.Items
            .OrderBy(item => item.Kind)
            .ThenBy(item => item.Position)
            .Select(item => new ScreenshotItemDto(
                item.Kind.ToString(), item.Position, item.Name, item.Artist, item.Album, item.ContentId, item.ArtistId, item.CurationLine))
            .ToList());

    public static DateTimeOffset Utc(DateTime time) => new(DateTime.SpecifyKind(time, DateTimeKind.Utc));
}

[ApiController]
[Route("api/screenshots")]
[RequireCatalog]
public class ScreenshotsController(ScreenshotAccess access, StreamingDbContext db, ILogger<ScreenshotsController> log)
    : ApiControllerBase
{
    private const long MaxPictureBytes = 10 * 1024 * 1024;
    private const long MaxUploadBytes = 31 * 1024 * 1024;

    [HttpGet("status")]
    [EnableRateLimiting("reads")]
    public async Task<ScreenshotStatusDto> Status(CancellationToken cancellationToken)
    {
        var open = await access.OpenAsync(cancellationToken);
        var caller = CurrentCaller();

        if (!open || caller.UserId is null || Unlimited(caller))
        {
            return new ScreenshotStatusDto(open, access.DailyReads, null);
        }

        var userId = await access.UserIdAsync(caller.UserId, cancellationToken);
        var used = userId is null ? 0 : await access.ReadsUsedAsync(userId.Value, cancellationToken);

        return new ScreenshotStatusDto(open, access.DailyReads, Math.Max(0, access.DailyReads - used));
    }

    [Authorize]
    [HttpPost]
    [EnableRateLimiting("caligo")]
    [RequestSizeLimit(MaxUploadBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUploadBytes)]
    public async Task<IActionResult> Read(
        [FromForm(Name = "files")] List<IFormFile> files, [FromServices] ScreenshotReader reader, CancellationToken cancellationToken)
    {
        if (!await access.OpenAsync(cancellationToken))
        {
            return Closed();
        }

        var caller = CurrentCaller();
        var userId = await access.UserIdAsync(caller.UserId, cancellationToken);

        if (userId is null)
        {
            return Forbid();
        }

        if (files.Count is 0 or > ScreenshotReader.MaxPictures)
        {
            return BadRequest($"Send between 1 and {ScreenshotReader.MaxPictures} pictures.");
        }

        var pictures = new List<byte[]>();

        foreach (var file in files)
        {
            if (file.Length > MaxPictureBytes)
            {
                return BadRequest("Each picture must be under 10 MB.");
            }

            using var memory = new MemoryStream();
            await file.CopyToAsync(memory, cancellationToken);
            var picture = memory.ToArray();

            if (ScreenOcr.Problem(picture) is { } problem)
            {
                return BadRequest(problem);
            }

            pictures.Add(picture);
        }

        var taken = false;

        if (!Unlimited(caller))
        {
            if (!await access.TakeReadAsync(userId.Value, cancellationToken))
            {
                return StatusCode(
                    StatusCodes.Status429TooManyRequests, $"You've used today's {access.DailyReads} reads. You get new ones tomorrow.");
            }

            taken = true;
        }

        var keep = false;

        try
        {
            var outcome = await reader.ReadAsync(pictures, cancellationToken);

            if (outcome.Read is null)
            {
                keep = outcome.Counts;
                return UnprocessableEntity(outcome.Error);
            }

            outcome.Read.UserId = userId.Value;
            db.ScreenshotReads.Add(outcome.Read);
            await db.SaveChangesAsync(cancellationToken);
            keep = true;

            return Created($"/api/screenshots/{outcome.Read.ReadId}", ScreenshotDto.Of(outcome.Read));
        }
        catch (ClientResultException e)
        {
            return AiFailed(e.Status, e.Message);
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return AiFailed(0, e.Message);
        }
        finally
        {
            if (taken && !keep)
            {
                await access.GiveBackAsync(userId.Value);
            }
        }
    }

    [Authorize]
    [HttpGet]
    [EnableRateLimiting("reads")]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        if (await access.UserIdAsync(CurrentCaller().UserId, cancellationToken) is not { } userId)
        {
            return Forbid();
        }

        var reads = await db.ScreenshotReads.AsNoTracking()
            .Where(read => read.UserId == userId)
            .OrderByDescending(read => read.CreatedAt)
            .Take(50)
            .Select(read => new { read.ReadId, read.Kind, read.Title, read.CreatedAt })
            .ToListAsync(cancellationToken);

        return Ok(reads.Select(read => new ScreenshotSummaryDto(read.ReadId, read.Kind.ToString(), read.Title, ScreenshotDto.Utc(read.CreatedAt))));
    }

    [Authorize]
    [HttpGet("{id:int}")]
    [EnableRateLimiting("reads")]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) =>
        await FindAsync(cancellationToken, id) is [var read] ? Ok(ScreenshotDto.Of(read)) : NotFound();

    [Authorize]
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
    {
        if (await access.UserIdAsync(CurrentCaller().UserId, cancellationToken) is not { } userId)
        {
            return Forbid();
        }

        var deleted = await db.ScreenshotReads
            .Where(read => read.ReadId == id && read.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken);

        return deleted > 0 ? NoContent() : NotFound();
    }

    [Authorize]
    [HttpGet("compare")]
    [EnableRateLimiting("reads")]
    public async Task<IActionResult> Compare(int a, int b, CancellationToken cancellationToken)
    {
        var reads = await FindAsync(cancellationToken, a, b);
        var first = reads.FirstOrDefault(read => read.ReadId == a);
        var second = reads.FirstOrDefault(read => read.ReadId == b);

        if (a == b || first is null || second is null)
        {
            return NotFound("Pick two different reads.");
        }

        if (first.Kind != ScreenshotKind.Wrapped || second.Kind != ScreenshotKind.Wrapped)
        {
            return BadRequest("Only two Wrapped can be compared.");
        }

        return Ok(TasteMatch.Of(first, second));
    }

    private async Task<List<ScreenshotReadRow>> FindAsync(CancellationToken cancellationToken, params int[] ids)
    {
        if (await access.UserIdAsync(CurrentCaller().UserId, cancellationToken) is not { } userId)
        {
            return [];
        }

        return await db.ScreenshotReads.AsNoTracking()
            .Include(read => read.Items)
            .Where(read => read.UserId == userId && ids.Contains(read.ReadId))
            .ToListAsync(cancellationToken);
    }

    private static bool Unlimited(Caligo.SharedKernel.Caller caller) => caller.IsAdministrator || caller.IsWriter;

    private ObjectResult Closed() =>
        StatusCode(StatusCodes.Status503ServiceUnavailable, "Reading screenshots is closed right now.");

    private ObjectResult AiFailed(int status, string message)
    {
        log.LogWarning("Screenshot reading failed at the AI service ({Status}): {Message}", status, message);

        if (status is 401 or 402 or 403)
        {
            access.Refused();

            return Closed();
        }

        return status == 429
            ? StatusCode(StatusCodes.Status503ServiceUnavailable, "Many screenshots are being read right now. Try again in a minute.")
            : StatusCode(StatusCodes.Status502BadGateway, "The screenshot couldn't be read right now. Try again.");
    }
}

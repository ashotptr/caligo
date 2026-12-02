using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Caligo.Api.Meaning;
using Caligo.Api.Usage;

namespace Caligo.Api.Controllers;

[Route("api/search/meaning")]
[ApiController]
[EnableRateLimiting("reads")]
public class MeaningController : ControllerBase
{
    public const int MaxQueryLength = 200;

    private readonly MeaningSearch _search;

    public MeaningController(MeaningSearch search)
    {
        _search = search;
    }

    [HttpGet]
    [RecordActivity(ActivityKinds.Search, OnlyWithQuery = "q")]
    public async Task<IActionResult> Get([FromQuery] string? q, [FromQuery] int limit = 10, CancellationToken cancellationToken = default)
    {
        var query = q?.Trim() ?? string.Empty;

        if (query.Length is 0 or > MaxQueryLength)
        {
            return BadRequest($"Type 1 to {MaxQueryLength} characters.");
        }

        return Ok(await _search.SearchAsync(query, limit, cancellationToken));
    }
}

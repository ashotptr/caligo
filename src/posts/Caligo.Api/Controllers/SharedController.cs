using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Caligo.Api.Catalog;
using Caligo.Catalog.Application.Collections;

namespace Caligo.Api.Controllers;

[Route("api/shared")]
[ApiController]
[RequireCatalog]
[ConditionalGet]
[EnableRateLimiting("reads")]
public class SharedController : ApiControllerBase
{
    private readonly CollectionService _collections;

    public SharedController(CollectionService collections)
    {
        _collections = collections;
    }

    [HttpGet("{token}")]
    public async Task<IActionResult> Get(string token, CancellationToken cancellationToken) =>
        Respond(await _collections.SharedAsync(token, cancellationToken));
}

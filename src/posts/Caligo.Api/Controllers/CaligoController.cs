using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Caligo.Api.Catalog;
using Caligo.Api.Dtos;
using Caligo.Api.Usage;
using Caligo.Catalog.Application.Engine;

namespace Caligo.Api.Controllers;

[Route("api/caligo")]
[ApiController]
[RequireCatalog]
[EnableRateLimiting("caligo")]
public class CaligoController : ApiControllerBase
{
    private readonly CaligoService _caligo;

    public CaligoController(CaligoService caligo)
    {
        _caligo = caligo;
    }

    [HttpPost("radio-queue")]
    public async Task<IActionResult> QueueToRadio(QueueTrackRequest request, CancellationToken cancellationToken) =>
        Respond(await _caligo.QueueAsync(new QueueTrackCommand(request.ContentId), CurrentCaller(), cancellationToken));

    [HttpPost("ask")]
    [RecordActivity(ActivityKinds.AiQuestion)]
    public async Task<IActionResult> Ask(AskRequest request, CancellationToken cancellationToken) =>
        Respond(await _caligo.AskAsync(new AskCommand(request.Query, request.SessionId), CurrentCaller(), cancellationToken));
}

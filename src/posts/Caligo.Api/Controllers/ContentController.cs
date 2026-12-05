using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Caligo.Api.Catalog;
using Caligo.Api.Composition;
using Caligo.Api.Dtos;
using Caligo.Api.MachineLearning;
using Caligo.Api.Usage;
using Caligo.Catalog.Application.Activity;
using Caligo.Catalog.Application.Contents;

namespace Caligo.Api.Controllers;

[Route("api/content")]
[ApiController]
[RequireCatalog]
[ConditionalGet]
[EnableRateLimiting("reads")]
public class ContentController : ApiControllerBase
{
    private readonly CatalogService _catalog;
    private readonly ActivityService _activity;
    private readonly CastService _cast;
    private readonly MachineLearningClient _ml;

    public ContentController(CatalogService catalog, ActivityService activity, CastService cast, MachineLearningClient ml)
    {
        _catalog = catalog;
        _activity = activity;
        _cast = cast;
        _ml = ml;
    }

    [HttpGet]
    [RecordActivity(ActivityKinds.Search, OnlyWithQuery = "query")]
    public async Task<IActionResult> GetPage(
        [FromQuery] string? kind,
        [FromQuery] int? genreId,
        [FromQuery] string? query,
        [FromQuery] string? cursor,
        [FromQuery] int limit = CatalogService.DefaultPageSize,
        CancellationToken cancellationToken = default) =>
        Respond(await _catalog.GetPageAsync(kind, genreId, query, cursor, limit, cancellationToken));

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) =>
        Respond(await _catalog.GetAsync(id, cancellationToken));

    [HttpGet("{id:int}/similar")]
    public async Task<IActionResult> GetSimilar(int id, CancellationToken cancellationToken) =>
        Respond(await _catalog.GetSimilarAsync(id, cancellationToken));

    [HttpGet("{id:int}/comments")]
    public async Task<IActionResult> GetComments(
        int id,
        [FromQuery] int? before,
        [FromQuery] int limit = CatalogService.DefaultPageSize,
        CancellationToken cancellationToken = default) =>
        Respond(await _catalog.GetCommentsAsync(id, before, limit, cancellationToken));

    [HttpPost("{id:int}/comments")]
    [Authorize]
    [RecordActivity(ActivityKinds.Comment, Subject = "id")]
    public async Task<IActionResult> AddComment(int id, CommentRequest request, CancellationToken cancellationToken)
    {
        var result = await _activity.AddCommentAsync(id, request.Comment, request.At, CurrentCaller(), cancellationToken);

        if (result.Value is { } comment)
        {
            await _ml.ScoreCommentAsync(comment, cancellationToken);
        }

        return Respond(result);
    }

    [HttpGet("{id:int}/moments")]
    public async Task<IActionResult> GetMoments(int id, [FromServices] SongNotesService notes, CancellationToken cancellationToken) =>
        Respond(await notes.GetMomentsAsync(id, cancellationToken));

    [HttpGet("{id:int}/note")]
    [Authorize]
    public async Task<IActionResult> GetNote(int id, [FromServices] SongNotesService notes, CancellationToken cancellationToken) =>
        Respond(await notes.GetNoteAsync(id, CurrentCaller(), cancellationToken));

    [HttpPut("{id:int}/note")]
    [Authorize]
    public async Task<IActionResult> SaveNote(
        int id, SongNoteRequest request, [FromServices] SongNotesService notes, CancellationToken cancellationToken) =>
        Respond(await notes.SaveNoteAsync(id, request.Note, CurrentCaller(), cancellationToken));

    [HttpDelete("{id:int}/note")]
    [Authorize]
    public async Task<IActionResult> RemoveNote(int id, [FromServices] SongNotesService notes, CancellationToken cancellationToken) =>
        Respond(await notes.RemoveNoteAsync(id, CurrentCaller(), cancellationToken));

    [HttpPut("{id:int}/description")]
    [Authorize(Policy = MusicPolicies.AddMusic)]
    public async Task<IActionResult> SetDescription(
        int id, DescriptionRequest request, [FromServices] SongNotesService notes, CancellationToken cancellationToken) =>
        Respond(await notes.SetDescriptionAsync(id, request.Description, CurrentCaller(), cancellationToken));

    [HttpGet("{id:int}/interaction")]
    [Authorize]
    public async Task<IActionResult> GetInteraction(int id, CancellationToken cancellationToken) =>
        Respond(await _activity.GetInteractionAsync(id, CurrentCaller(), cancellationToken));

    [HttpPut("{id:int}/interaction")]
    [Authorize]
    [RecordActivity(ActivityKinds.Rating, Subject = "id")]
    public async Task<IActionResult> SetInteraction(int id, InteractionRequest request, CancellationToken cancellationToken) =>
        Respond(await _activity.SetInteractionAsync(
            id, new SetInteractionCommand(request.Liked, request.Rating), CurrentCaller(), cancellationToken));

    [HttpDelete("{id:int}/interaction")]
    [Authorize]
    public async Task<IActionResult> RemoveInteraction(int id, CancellationToken cancellationToken) =>
        Respond(await _activity.RemoveInteractionAsync(id, CurrentCaller(), cancellationToken));

    [HttpPost("{id:int}/watch")]
    [Authorize]
    public async Task<IActionResult> Watch(int id, WatchRequest request, CancellationToken cancellationToken) =>
        Respond(await _activity.LogWatchAsync(id, new WatchCommand(request.Timestamp), CurrentCaller(), cancellationToken));

    [HttpPut("{id:int}/cast/{actorId:int}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> SetCastPayment(
        int id, int actorId, CastPaymentRequest request, CancellationToken cancellationToken) =>
        Respond(await _cast.SetPaymentAsync(id, actorId, request.Payment, cancellationToken));
}

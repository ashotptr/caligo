using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Caligo.Api.Catalog;
using Caligo.Api.Dtos;
using Caligo.Catalog.Application.Music;
using Caligo.SharedKernel;

namespace Caligo.Api.Controllers;

[Route("api/radio/stations")]
[ApiController]
[RequireCatalog]
[Authorize(Roles = "Admin")]
public class RadioStationsController : ApiControllerBase
{
    private readonly RadioStationService _stations;

    public RadioStationsController(RadioStationService stations)
    {
        _stations = stations;
    }

    [HttpGet("/api/radio/on-air")]
    [AllowAnonymous]
    [EnableRateLimiting("reads")]
    public async Task<IActionResult> OnAir(CancellationToken cancellationToken) =>
        Ok(await _stations.OnAirAsync(cancellationToken));

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellationToken) =>
        Respond(await _stations.ListAsync(CurrentCaller(), cancellationToken));

    [HttpPost]
    public async Task<IActionResult> Create(StationNameRequest request, CancellationToken cancellationToken) =>
        Respond(await _stations.CreateAsync(request.Name, CurrentCaller(), cancellationToken));

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Rename(int id, StationNameRequest request, CancellationToken cancellationToken) =>
        Respond(await _stations.RenameAsync(id, request.Name, CurrentCaller(), cancellationToken));

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken) =>
        Respond(await _stations.DeleteAsync(id, CurrentCaller(), cancellationToken));

    [HttpGet("{id:int}/songs")]
    public async Task<IActionResult> Songs(int id, CancellationToken cancellationToken) =>
        Respond(await _stations.SongsAsync(id, CurrentCaller(), cancellationToken));

    [HttpPost("{id:int}/songs")]
    public async Task<IActionResult> AddSongs(int id, StationSongsRequest request, CancellationToken cancellationToken) =>
        Respond(await _stations.AddAsync(id, request.AlbumId, request.SingleId, request.ContentId, CurrentCaller(), cancellationToken));

    [HttpDelete("{id:int}/songs/{songId:int}")]
    public async Task<IActionResult> RemoveSong(int id, int songId, CancellationToken cancellationToken) =>
        Respond(await _stations.RemoveSongAsync(id, songId, CurrentCaller(), cancellationToken));

    [HttpPost("{id:int}/on-air")]
    public async Task<IActionResult> PutOnAir(int id, CancellationToken cancellationToken) =>
        await StreamAsync(await _stations.PutOnAirAsync(id, CurrentCaller(), cancellationToken), cancellationToken);

    [HttpPost("original/on-air")]
    public async Task<IActionResult> PutOriginalOnAir(CancellationToken cancellationToken) =>
        await StreamAsync(_stations.PutOriginalOnAir(CurrentCaller()), cancellationToken);

    private async Task<IActionResult> StreamAsync(Result<IAsyncEnumerable<string>> result, CancellationToken cancellationToken)
    {
        if (result.Status != ResultStatus.Ok || result.Value is null)
        {
            return Failure(result.Status, result.Error);
        }

        Response.ContentType = "text/event-stream; charset=utf-8";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";

        await Response.Body.FlushAsync(cancellationToken);

        await foreach (var line in result.Value.WithCancellation(cancellationToken))
        {
            await Response.WriteAsync("data: " + line.Replace("\r", " ").Replace("\n", " ") + "\n\n", cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
        }

        await Response.WriteAsync("event: end\ndata: done\n\n", cancellationToken);
        await Response.Body.FlushAsync(cancellationToken);

        return new EmptyResult();
    }
}

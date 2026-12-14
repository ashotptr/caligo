using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Options;
using Caligo.Api.Catalog;
using Caligo.Api.Composition;
using Caligo.Api.Dtos;
using Caligo.Api.MachineLearning;
using Caligo.Api.Usage;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Infrastructure;
using Caligo.SharedKernel;

namespace Caligo.Api.Controllers;

[Route("api/music")]
[ApiController]
[RequireCatalog]
[Authorize]
public class MusicController : ApiControllerBase
{
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    private readonly MusicRemovalService _removals;
    private readonly MusicRequestService _requests;
    private readonly MusicBatchService _batch;
    private readonly LicensedMusicService _licensed;
    private readonly MusicSources _sources;
    private readonly NewReleaseScanner _scanner;
    private readonly MachineLearningClient _ml;
    private readonly CatalogOptions _options;
    private readonly ILogger<MusicController> _logger;

    public MusicController(
        MusicRemovalService removals,
        MusicRequestService requests,
        MusicBatchService batch,
        LicensedMusicService licensed,
        MusicSources sources,
        NewReleaseScanner scanner,
        MachineLearningClient ml,
        IOptions<CatalogOptions> options,
        ILogger<MusicController> logger)
    {
        _removals = removals;
        _requests = requests;
        _batch = batch;
        _licensed = licensed;
        _sources = sources;
        _scanner = scanner;
        _ml = ml;
        _options = options.Value;
        _logger = logger;
    }

    [HttpGet("artists")]
    [Authorize(Policy = MusicPolicies.ApproveMusic)]
    public async Task<IActionResult> Artists(CancellationToken cancellationToken) =>
        Respond(await _scanner.ArtistsAsync(CurrentCaller(), cancellationToken));

    [HttpPut("artists/{id:int}")]
    [Authorize(Policy = MusicPolicies.ApproveMusic)]
    public async Task<IActionResult> WatchArtist(int id, WatchArtistRequest request, CancellationToken cancellationToken) =>
        Respond(await _scanner.SetEnabledAsync(id, request.Enabled, CurrentCaller(), cancellationToken));

    [HttpPut("albums/{id:int}/anime")]
    [Authorize(Policy = MusicPolicies.AddMusic)]
    public async Task<IActionResult> MarkAnime(int id, [FromServices] AlbumGenreService genres, CancellationToken cancellationToken) =>
        Respond(await genres.SetAnimeAsync(id, true, CurrentCaller(), cancellationToken));

    [HttpDelete("albums/{id:int}/anime")]
    [Authorize(Policy = MusicPolicies.AddMusic)]
    public async Task<IActionResult> UnmarkAnime(int id, [FromServices] AlbumGenreService genres, CancellationToken cancellationToken) =>
        Respond(await genres.SetAnimeAsync(id, false, CurrentCaller(), cancellationToken));

    [HttpPut("albums/{id:int}/artists")]
    [Authorize(Policy = MusicPolicies.ApproveMusic)]
    public async Task<IActionResult> SetAlbumArtists(
        int id, SetArtistsRequest request, [FromServices] MusicCreditService credits, CancellationToken cancellationToken) =>
        Respond(await credits.SetAsync(MusicCreditService.Album, id, request.Artists, CurrentCaller(), cancellationToken));

    [HttpPut("singles/{id:int}/artists")]
    [Authorize(Policy = MusicPolicies.ApproveMusic)]
    public async Task<IActionResult> SetSingleArtists(
        int id, SetArtistsRequest request, [FromServices] MusicCreditService credits, CancellationToken cancellationToken) =>
        Respond(await credits.SetAsync(MusicCreditService.Single, id, request.Artists, CurrentCaller(), cancellationToken));

    [HttpPost("artists/scan")]
    [Authorize(Policy = MusicPolicies.ApproveMusic)]
    public async Task<IActionResult> Scan(CancellationToken cancellationToken) =>
        Respond(await _scanner.ScanNowAsync(CurrentCaller(), cancellationToken));

    [HttpGet("sources")]
    [Authorize(Policy = MusicPolicies.AddMusic)]
    public async Task<IActionResult> Sources(CancellationToken cancellationToken) =>
        Ok(await _sources.CheckAsync(cancellationToken));

    [HttpGet("jamendo/search")]
    [Authorize(Policy = MusicPolicies.AddMusic)]
    public async Task<IActionResult> SearchJamendo([FromQuery] string? q, CancellationToken cancellationToken) =>
        Respond(await _licensed.SearchJamendoAsync(q, CurrentCaller(), cancellationToken));

    [HttpPost("jamendo")]
    [Authorize(Policy = MusicPolicies.AddMusic)]
    public async Task<IActionResult> AddJamendo(AddJamendoRequest request, CancellationToken cancellationToken) =>
        Respond(await _licensed.AddJamendoAsync(request.AlbumId, CurrentCaller(), cancellationToken));

    [HttpPost("links")]
    [Authorize(Policy = MusicPolicies.AddMusic)]
    public async Task<IActionResult> AddLinks(AddLinksRequest request, CancellationToken cancellationToken) =>
        Respond(await _licensed.AddLinksAsync(
            new LicensedLinksCommand(request.Title, request.Artist, request.SourceName, request.SourceUrl, request.LicenceName,
                request.LicenceUrl, request.Attribution, request.CoverUrl, request.Tracks),
            CurrentCaller(),
            cancellationToken));

    [HttpPost("lists")]
    [Authorize(Policy = MusicPolicies.AddMusic)]
    public async Task<IActionResult> AddList(AddListRequest request, CancellationToken cancellationToken) =>
        Respond(await _batch.AddListAsync(request.Text, CurrentCaller(), cancellationToken));

    [HttpGet("schedule")]
    [Authorize(Policy = MusicPolicies.ApproveMusic)]
    public async Task<IActionResult> Schedule(CancellationToken cancellationToken) =>
        Respond(await _batch.ScheduleAsync(CurrentCaller(), cancellationToken));

    [HttpPost("schedule/pause")]
    [Authorize(Policy = MusicPolicies.ApproveMusic)]
    public async Task<IActionResult> Pause(CancellationToken cancellationToken) =>
        Respond(await _batch.PauseAsync(true, CurrentCaller(), cancellationToken));

    [HttpPost("schedule/resume")]
    [Authorize(Policy = MusicPolicies.ApproveMusic)]
    public async Task<IActionResult> Resume(CancellationToken cancellationToken) =>
        Respond(await _batch.PauseAsync(false, CurrentCaller(), cancellationToken));

    [HttpPost("schedule/run-now")]
    [Authorize(Policy = MusicPolicies.ApproveMusic)]
    public async Task<IActionResult> RunNow(RunNowRequest request, CancellationToken cancellationToken) =>
        Respond(await _batch.RunNowAsync(request.Count, CurrentCaller(), cancellationToken));

    [HttpPost("schedule/run-all")]
    [Authorize(Policy = MusicPolicies.ApproveMusic)]
    public async Task<IActionResult> RunAll(CancellationToken cancellationToken) =>
        Respond(await _batch.RunAllAsync(CurrentCaller(), cancellationToken));

    [HttpPost("requests")]
    [Authorize(Policy = MusicPolicies.AddMusic)]
    [RecordActivity(ActivityKinds.MusicRequest)]
    public async Task<IActionResult> Add(AddMusicRequest request, CancellationToken cancellationToken) =>
        Respond(await _requests.EnqueueAsync(new AddMusicCommand(request.Query), CurrentCaller(), cancellationToken));

    [HttpGet("suggestions")]
    [Authorize(Policy = MusicPolicies.AddMusic)]
    public async Task<IActionResult> Suggestions([FromServices] MusicSuggestions suggestions, CancellationToken cancellationToken) =>
        Respond(await suggestions.ListAsync(CurrentCaller(), cancellationToken));

    [HttpPost("suggestions/{id:int}/queue")]
    [Authorize(Policy = MusicPolicies.AddMusic)]
    [RecordActivity(ActivityKinds.MusicRequest)]
    public async Task<IActionResult> QueueSuggestion(
        int id, [FromServices] MusicSuggestions suggestions, CancellationToken cancellationToken) =>
        Respond(await suggestions.QueueAsync(id, CurrentCaller(), cancellationToken));

    [HttpPost("suggestions/{id:int}/dismiss")]
    [Authorize(Policy = MusicPolicies.AddMusic)]
    public async Task<IActionResult> DismissSuggestion(
        int id, [FromServices] MusicSuggestions suggestions, CancellationToken cancellationToken) =>
        Respond(await suggestions.DismissAsync(id, CurrentCaller(), cancellationToken));

    [HttpGet("requests")]
    [Authorize(Policy = MusicPolicies.AddMusic)]
    public async Task<IActionResult> Requests(
        [FromQuery] int limit = MusicRequestService.ListLimit, CancellationToken cancellationToken = default) =>
        Respond(await _requests.ListAsync(CurrentCaller(), limit, cancellationToken));

    [HttpGet("requests/{id:int}")]
    [Authorize(Policy = MusicPolicies.AddMusic)]
    public async Task<IActionResult> GetRequest(int id, CancellationToken cancellationToken) =>
        Respond(await _requests.GetAsync(id, CurrentCaller(), cancellationToken));

    [HttpPost("requests/{id:int}/cancel")]
    [Authorize(Policy = MusicPolicies.AddMusic)]
    public async Task<IActionResult> Cancel(int id, CancellationToken cancellationToken) =>
        Respond(await _requests.CancelAsync(id, CurrentCaller(), cancellationToken));

    [HttpGet("adders")]
    [Authorize(Policy = MusicPolicies.ApproveMusic)]
    public async Task<IActionResult> Adders(CancellationToken cancellationToken) =>
        Respond(await _requests.AddersAsync(CurrentCaller(), cancellationToken));

    [HttpGet("pending")]
    [Authorize(Policy = MusicPolicies.ApproveMusic)]
    public async Task<IActionResult> Pending(CancellationToken cancellationToken) =>
        Respond(await _requests.PendingAsync(CurrentCaller(), cancellationToken));

    [HttpPost("pending/publish")]
    [Authorize(Policy = MusicPolicies.ApproveMusic)]
    [RecordActivity(ActivityKinds.MusicPublish)]
    public async Task<IActionResult> Publish(PublishMusicRequest request, CancellationToken cancellationToken) =>
        Respond(await _requests.PublishAsync(request.Folder, CurrentCaller(), cancellationToken));

    [HttpPost("pending/reject")]
    [Authorize(Policy = MusicPolicies.ApproveMusic)]
    public async Task<IActionResult> Reject(RejectMusicRequest request, CancellationToken cancellationToken)
    {
        var result = await _requests.RejectAsync(
            new RejectMusicCommand(request.Kind, request.Id, request.Reason), CurrentCaller(), cancellationToken);

        if (result.Value?.Status == MusicRemoval.Removed)
        {
            await RefreshAnalysisAsync();
        }

        return Respond(result);
    }

    [HttpGet("removals/preview")]
    [Authorize(Policy = MusicPolicies.RemoveMusic)]
    public async Task<IActionResult> Preview([FromQuery] string? kind, [FromQuery] int id, CancellationToken cancellationToken) =>
        Respond(await _removals.PreviewAsync(kind, id, CurrentCaller(), cancellationToken));

    [HttpPost("removals")]
    [Authorize(Policy = MusicPolicies.RemoveMusic)]
    [RecordActivity(ActivityKinds.MusicRemove)]
    public async Task<IActionResult> Remove(RemoveMusicRequest request, CancellationToken cancellationToken)
    {
        var result = await _removals.RemoveAsync(
            new RemoveMusicCommand(request.Kind, request.Id, request.Reason, request.Notify), CurrentCaller(), cancellationToken);

        if (result.Value?.Status == MusicRemoval.Removed)
        {
            await RefreshAnalysisAsync();
        }

        return Respond(result);
    }

    [HttpGet("removals")]
    [Authorize(Policy = MusicPolicies.RemoveMusic)]
    public async Task<IActionResult> Removals(CancellationToken cancellationToken) =>
        Respond(await _removals.ListAsync(CurrentCaller(), cancellationToken));

    [HttpPost("removals/{id:int}/retry")]
    [Authorize(Policy = MusicPolicies.RemoveMusic)]
    public async Task<IActionResult> Retry(int id, CancellationToken cancellationToken)
    {
        var result = await _removals.RetryAsync(id, CurrentCaller(), cancellationToken);

        if (result.Value?.Status == MusicRemoval.Removed)
        {
            await RefreshAnalysisAsync();
        }

        return Respond(result);
    }

    [HttpPost("removals/{id:int}/restore")]
    [Authorize(Policy = MusicPolicies.RemoveMusic)]
    public async Task<IActionResult> Restore(int id, CancellationToken cancellationToken) =>
        Respond(await _requests.RestoreAsync(id, CurrentCaller(), cancellationToken));

    [HttpGet("removals/{id:int}/cover")]
    [Authorize(Policy = MusicPolicies.RemoveMusic)]
    public async Task<IActionResult> Cover(int id, CancellationToken cancellationToken)
    {
        var result = await _removals.ArchivedCoverAsync(id, CurrentCaller(), cancellationToken);

        if (result.Status != ResultStatus.Ok)
        {
            return Failure(result.Status, result.Error);
        }

        var (folder, file) = result.Value;

        if (string.IsNullOrWhiteSpace(_options.CaligoRemovedRoot) || Path.GetFileName(file) != file)
        {
            return NotFound();
        }

        var path = Path.GetFullPath(Path.Combine(_options.CaligoRemovedRoot, folder, file));

        if (!System.IO.File.Exists(path))
        {
            return NotFound();
        }

        return PhysicalFile(path, ContentTypes.TryGetContentType(file, out var type) ? type : "application/octet-stream");
    }

    private async Task RefreshAnalysisAsync()
    {
        foreach (var job in new[] { "jobs/score_songs", "jobs/album_palettes" })
        {
            try
            {
                await _ml.SendAsync(HttpMethod.Post, job, null, CancellationToken.None);
            }
            catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or TaskCanceledException)
            {
                _logger.LogInformation("The music analysis wasn't refreshed after a removal ({Reason})", exception.GetType().Name);
            }
        }
    }
}

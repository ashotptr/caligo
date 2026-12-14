using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Engine;
using Caligo.Catalog.Domain.Music;

namespace Caligo.Catalog.Application.Music;

public class MusicWorker
{
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan LeaseRenewal = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan ProgressEvery = TimeSpan.FromSeconds(2);
    public const int LogLines = 100;

    private static readonly SemaphoreSlim ClaimGate = new(1, 1);

    private readonly IMusicRequestStore _requests;
    private readonly IMusicRemovalStore _removals;
    private readonly IMusicWorkerStore _worker;
    private readonly MusicRequestService _service;
    private readonly ICaligoEngine _engine;
    private readonly ISpotifyCatalog _spotify;
    private readonly IMusicRequesters _requesters;
    private readonly IMusicDisk _disk;
    private readonly IMusicSync _sync;
    private readonly MusicRules _rules;
    private readonly TimeProvider _time;
    private readonly MusicSources? _sources;
    private readonly IDeezerCatalog? _deezer;

    public MusicWorker(
        IMusicRequestStore requests,
        IMusicRemovalStore removals,
        IMusicWorkerStore worker,
        MusicRequestService service,
        ICaligoEngine engine,
        ISpotifyCatalog spotify,
        IMusicRequesters requesters,
        IMusicDisk disk,
        IMusicSync sync,
        MusicRules rules,
        TimeProvider time,
        MusicSources? sources = null,
        IDeezerCatalog? deezer = null)
    {
        _requests = requests;
        _removals = removals;
        _worker = worker;
        _service = service;
        _engine = engine;
        _spotify = spotify;
        _requesters = requesters;
        _disk = disk;
        _sync = sync;
        _rules = rules;
        _time = time;
        _sources = sources;
        _deezer = deezer;
    }

    public async Task<bool> RunOnceAsync(CancellationToken stoppingToken)
    {
        if (!_engine.IsConfigured || DiskLow())
        {
            return false;
        }

        var request = await ClaimAsync(stoppingToken);

        if (request is null)
        {
            return false;
        }

        try
        {
            await ProcessAsync(request, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            await _requests.ReleaseAsync(request.RequestId, Now(), CancellationToken.None);

            throw;
        }

        return true;
    }

    public bool DiskLow() => _disk.AvailableBytes() is { } free && free < _rules.MinFreeBytes;

    private async Task<MusicRequest?> ClaimAsync(CancellationToken stoppingToken)
    {
        await ClaimGate.WaitAsync(stoppingToken);

        try
        {
            var now = Now();
            var plan = MusicSchedule.Plan(await _worker.GetAsync(stoppingToken), now, _rules);

            if (plan.MaxPriority is not { } maxPriority)
            {
                return null;
            }

            var request = await _requests.ClaimAsync(now, now + Lease, maxPriority, stoppingToken);

            if (request is not null && request.Priority > MusicRequest.PriorityNow && request.Priority <= maxPriority)
            {
                await _worker.ConsumeAsync(plan.UsesRunNow, plan.WindowStart, now, CancellationToken.None);
            }

            return request;
        }
        finally
        {
            ClaimGate.Release();
        }
    }

    private async Task ProcessAsync(MusicRequest request, CancellationToken stoppingToken)
    {
        if (request.RequestedBy != MusicRequest.Curator && !await _requesters.CanAddAsync(request.RequestedBy, stoppingToken))
        {
            await _requests.FinishAsync(request.RequestId, MusicRequest.Cancelled,
                "The person who asked for it can no longer add music.", null, null, Now(), CancellationToken.None);
            await RestoreEndedAsync(request);

            return;
        }

        if (NeedsLookup(request) && !await ResolveAsync(request))
        {
            return;
        }

        var lines = new List<string>();
        var lastProgress = DateTime.MinValue;
        var lastLease = Now();
        string? shown = null;
        int? expected = null;

        var target = request.ResolvedUrl ?? request.Query;
        var link = request.FetchKind == MusicRequest.EngineFetch ? MusicLines.ReleaseLink(target) : null;
        var download = request.FetchKind == MusicRequest.LicensedFetch
            ? _engine.LicensedFetchAsync(LicensedRequest(request), stoppingToken)
            : link is not null
                ? _engine.AlbumFetchAsync(request.OwnerName, link, await SpotifyWorksAsync(), stoppingToken)
                : _engine.RequestSongAsync(request.OwnerName, target, stoppingToken);

        await foreach (var line in download)
        {
            lines.Add(line);

            var progress = EngineOutcome.Progress(line);
            expected = progress.Expected ?? expected;
            var now = Now();

            if (progress.Text is not null && (progress.Text != shown || now - lastProgress >= ProgressEvery))
            {
                shown = progress.Text;
                lastProgress = now;

                await _requests.ProgressAsync(request.RequestId, progress with { Expected = expected }, Log(lines), now,
                    CancellationToken.None);
            }

            if (now - lastLease >= LeaseRenewal)
            {
                lastLease = now;

                await _requests.ExtendAsync(request.RequestId, now + Lease, CancellationToken.None);
            }
        }

        var outcome = EngineOutcome.Read(lines);
        var log = Log(lines);

        switch (outcome.Result)
        {
            case FetchResult.Fetched:
                await FetchedAsync(request, outcome, log);
                break;

            case FetchResult.Duplicate when request.TracksFetched > 0 && request.Source != MusicRequest.RestoreSource:
                _sync.Request();
                await _requests.FinishAsync(request.RequestId, MusicRequest.Published, "Added.",
                    outcome with { Fetched = outcome.Expected ?? request.TracksFetched.Value }, log, Now(), CancellationToken.None);
                break;

            case FetchResult.Duplicate:
                await _requests.FinishAsync(request.RequestId, MusicRequest.Duplicate, outcome.Message, outcome, log, Now(),
                    CancellationToken.None);
                await RestoreEndedAsync(request);
                break;

            default:
                await FailedAsync(request, outcome.Message, outcome, log);
                break;
        }
    }

    private static bool NeedsLookup(MusicRequest request) =>
        request.FetchKind == MusicRequest.EngineFetch && request.ResolvedUrl is null && request.Source != MusicRequest.SingleSource &&
        !string.IsNullOrWhiteSpace(request.Artist) && !string.IsNullOrWhiteSpace(request.Title);

    public static string LicensedRequest(MusicRequest request)
    {
        var payload = System.Text.Json.Nodes.JsonNode.Parse(request.Payload ?? "{}") as System.Text.Json.Nodes.JsonObject
            ?? new System.Text.Json.Nodes.JsonObject();

        payload["owner"] = request.OwnerName;

        return payload.ToJsonString();
    }

    private async Task<bool> ResolveAsync(MusicRequest request)
    {
        var spotify = await SpotifyWorksAsync();

        if (!spotify && _deezer is null)
        {
            await _requests.FinishAsync(request.RequestId, MusicRequest.Unresolved,
                "It can't be looked up by name right now. Paste its link instead.", null, null, Now(), CancellationToken.None);
            await RestoreEndedAsync(request);

            return false;
        }

        SpotifyAlbum? album = null;
        var fromSpotify = false;
        var answered = false;
        TimeSpan? wait = null;

        if (spotify)
        {
            try
            {
                album = await _spotify.FindAlbumAsync(request.Artist!, request.Title!, CancellationToken.None);
                fromSpotify = album is not null;
                answered = true;
            }
            catch (MusicSourceBusyException busy)
            {
                wait = busy.RetryAfter;
            }
            catch (HttpRequestException)
            {
            }
        }

        if (album is null && _deezer is not null)
        {
            try
            {
                album = await _deezer.FindAlbumAsync(request.Artist!, request.Title!, CancellationToken.None);
                answered = true;
            }
            catch (MusicSourceBusyException busy)
            {
                wait ??= busy.RetryAfter;
            }
            catch (HttpRequestException)
            {
            }
        }

        if (album is null && wait is { } later)
        {
            await _requests.RetryLaterAsync(request.RequestId, Now() + later, "The album lookup asked to wait.", null, Now(),
                CancellationToken.None);

            return false;
        }

        if (album is null && !answered)
        {
            await FailedAsync(request, "The album lookup didn't answer.", null, null);

            return false;
        }

        if (album is null)
        {
            await _requests.FinishAsync(request.RequestId, MusicRequest.Unresolved,
                "Not found by name. Paste its link instead.", null, null, Now(), CancellationToken.None);
            await RestoreEndedAsync(request);

            return false;
        }

        var resolved = fromSpotify
            ? await _requests.ResolveAsync(request.RequestId, album, Now(), CancellationToken.None)
            : await _requests.ResolveLinkAsync(request.RequestId, album.Url, album.Name, album.Artist, Now(), CancellationToken.None);

        if (!resolved)
        {
            await _requests.FinishAsync(request.RequestId, MusicRequest.Duplicate, "It's already waiting in line.", null, null, Now(),
                CancellationToken.None);
            await RestoreEndedAsync(request);

            return false;
        }

        request.ResolvedUrl = album.Url;
        request.SpotifyAlbumId = fromSpotify ? album.Id : request.SpotifyAlbumId;

        return true;
    }

    private async Task FetchedAsync(MusicRequest request, FetchOutcome outcome, string log)
    {
        var folder = outcome.Folder!;

        _sync.Request();

        if (request.Source == MusicRequest.RestoreSource && request.RemovalId is { } removalId)
        {
            await _removals.MarkRestoredAsync(removalId, request.RequestedBy, Now(), CancellationToken.None);

            var published = await _service.PublishFolderAsync(folder, request.RequestedBy);

            await _requests.FinishAsync(
                request.RequestId,
                published is null ? MusicRequest.AwaitingApproval : MusicRequest.Published,
                published is null ? "Restored, but it still needs to be published." : "Restored.",
                outcome,
                log,
                Now(),
                CancellationToken.None);

            return;
        }

        if (await _removals.FindActiveByFolderAsync(folder, CancellationToken.None) is { } removal)
        {
            await using (await _removals.LockFilesAsync(CancellationToken.None))
            {
                await foreach (var _ in _engine.MusicAdminAsync(new MusicAdminRequest("remove", folder, removal.RemovalId), CancellationToken.None))
                {
                }
            }

            await _requests.FinishAsync(request.RequestId, MusicRequest.Removed,
                $"This was removed on {removal.RemovedAt:yyyy-MM-dd}. Ask an admin to restore it instead.", outcome, log, Now(),
                CancellationToken.None);

            return;
        }

        await _requests.FinishAsync(request.RequestId, MusicRequest.AwaitingApproval, outcome.Message, outcome, log, Now(),
            CancellationToken.None);
    }

    private async Task FailedAsync(MusicRequest request, string message, FetchOutcome? outcome, string? log)
    {
        if (request.Attempts < MusicRequest.MaxAttempts)
        {
            await _requests.RetryLaterAsync(request.RequestId, Now() + MusicRequest.Backoff(request.Attempts), message, log,
                Now(), CancellationToken.None);

            return;
        }

        await _requests.FinishAsync(request.RequestId, MusicRequest.Failed, message, outcome, log, Now(), CancellationToken.None);
        await RestoreEndedAsync(request);
    }

    private async Task RestoreEndedAsync(MusicRequest request)
    {
        if (request.Source == MusicRequest.RestoreSource && request.RemovalId is { } removalId)
        {
            await _removals.SetStatusAsync(removalId, MusicRemoval.Restoring, MusicRemoval.Removed, CancellationToken.None);
        }
    }

    private static string Log(List<string> lines) => string.Join('\n', lines.TakeLast(LogLines));

    private async Task<bool> SpotifyWorksAsync() =>
        _sources is null ? _spotify.IsConfigured : await _sources.SpotifyWorksAsync(CancellationToken.None);

    private DateTime Now() => DateTime.SpecifyKind(_time.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified);
}

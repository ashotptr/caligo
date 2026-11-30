using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Engine;
using Caligo.Catalog.Domain.Music;

namespace Caligo.Catalog.Application.Music;

public class MusicWorker
{
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan LeaseRenewal = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan ProgressEvery = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan DiskWait = TimeSpan.FromMinutes(30);
    public const long MinFreeBytes = 2L * 1024 * 1024 * 1024;
    public const int LogLines = 100;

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
        TimeProvider time)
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
    }

    public async Task<bool> RunOnceAsync(CancellationToken stoppingToken)
    {
        if (!_engine.IsConfigured)
        {
            return false;
        }

        var now = Now();
        var plan = MusicSchedule.Plan(await _worker.GetAsync(stoppingToken), now, _rules);

        if (plan.MaxPriority is not { } maxPriority)
        {
            return false;
        }

        var request = await _requests.ClaimAsync(now, now + Lease, maxPriority, stoppingToken);

        if (request is null)
        {
            return false;
        }

        if (request.Priority > MusicRequest.PriorityNow)
        {
            await _worker.ConsumeAsync(plan.UsesRunNow, plan.WindowStart, now, CancellationToken.None);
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

    private async Task ProcessAsync(MusicRequest request, CancellationToken stoppingToken)
    {
        if (request.RequestedBy != MusicRequest.Curator && !await _requesters.CanAddAsync(request.RequestedBy, stoppingToken))
        {
            await _requests.FinishAsync(request.RequestId, MusicRequest.Cancelled,
                "The person who asked for it can no longer add music.", null, null, Now(), CancellationToken.None);
            await RestoreEndedAsync(request);

            return;
        }

        if (_disk.AvailableBytes() is { } free && free < MinFreeBytes)
        {
            await _requests.RetryLaterAsync(request.RequestId, Now() + DiskWait, "Waiting for free disk space.", null, Now(),
                CancellationToken.None);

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

        var download = request.FetchKind == MusicRequest.LicensedFetch
            ? _engine.LicensedFetchAsync(LicensedRequest(request), stoppingToken)
            : _engine.RequestSongAsync(request.OwnerName, request.ResolvedUrl ?? request.Query, stoppingToken);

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
        if (!_spotify.IsConfigured)
        {
            await _requests.FinishAsync(request.RequestId, MusicRequest.Unresolved,
                "Spotify keys aren't set up, so it can't be looked up by name. Paste its Spotify link instead.", null, null, Now(),
                CancellationToken.None);
            await RestoreEndedAsync(request);

            return false;
        }

        SpotifyAlbum? album;

        try
        {
            album = await _spotify.FindAlbumAsync(request.Artist!, request.Title!, CancellationToken.None);
        }
        catch (MusicSourceBusyException busy)
        {
            await _requests.RetryLaterAsync(request.RequestId, Now() + busy.RetryAfter, busy.Message, null, Now(), CancellationToken.None);

            return false;
        }
        catch (HttpRequestException)
        {
            await FailedAsync(request, "Spotify didn't answer.", null, null);

            return false;
        }

        if (album is null)
        {
            await _requests.FinishAsync(request.RequestId, MusicRequest.Unresolved,
                "Not found on Spotify. Paste its Spotify link instead.", null, null, Now(), CancellationToken.None);
            await RestoreEndedAsync(request);

            return false;
        }

        if (!await _requests.ResolveAsync(request.RequestId, album, Now(), CancellationToken.None))
        {
            await _requests.FinishAsync(request.RequestId, MusicRequest.Duplicate, "It's already waiting in line.", null, null, Now(),
                CancellationToken.None);
            await RestoreEndedAsync(request);

            return false;
        }

        request.ResolvedUrl = album.Url;
        request.SpotifyAlbumId = album.Id;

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

    private DateTime Now() => DateTime.SpecifyKind(_time.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified);
}

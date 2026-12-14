using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Domain.Music;
using Caligo.SharedKernel;

namespace Caligo.Catalog.Application.Music;

public record ListLineDto(int Line, string Text, string Outcome, string? Message, int? RequestId);

public record ListResultDto(int Queued, int AlreadyWaiting, int Refused, IReadOnlyList<ListLineDto> Lines);

public record ScheduleDto(
    bool Paused,
    int RunNowLeft,
    DateTime? RunNowUntil,
    string TimeZone,
    string WindowStart,
    string WindowEnd,
    int BatchPerWindow,
    int UsedThisWindow,
    bool InWindow,
    DateTime NextWindowUtc,
    int WaitingNow,
    int WaitingLists,
    int WaitingNewReleases,
    bool SpotifyReady,
    bool NewReleasesEnabled,
    DateTime? LastScanAt,
    string? LastScan,
    bool DeezerReady = false,
    bool LowDisk = false,
    int MinFreeGigabytes = 0);

public class MusicBatchService
{
    public const string Queued = "queued";
    public const string AlreadyWaiting = "waiting";
    public const string Refused = "refused";
    public const int MaxListCharacters = 100_000;

    private readonly MusicRequestService _requests;
    private readonly IMusicRequestStore _store;
    private readonly IMusicWorkerStore _worker;
    private readonly ISpotifyCatalog _spotify;
    private readonly ICatalogViewer _viewer;
    private readonly MusicRules _rules;
    private readonly TimeProvider _time;
    private readonly MusicSources? _sources;
    private readonly IMusicDisk? _disk;

    public MusicBatchService(
        MusicRequestService requests,
        IMusicRequestStore store,
        IMusicWorkerStore worker,
        ISpotifyCatalog spotify,
        ICatalogViewer viewer,
        MusicRules rules,
        TimeProvider time,
        MusicSources? sources = null,
        IMusicDisk? disk = null)
    {
        _requests = requests;
        _store = store;
        _worker = worker;
        _spotify = spotify;
        _viewer = viewer;
        _rules = rules;
        _time = time;
        _sources = sources;
        _disk = disk;
    }

    public async Task<Result<ListResultDto>> AddListAsync(string? text, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanAdd(caller))
        {
            return Result<ListResultDto>.Forbidden("ACCESS DENIED: CURATORS ONLY");
        }

        return await AddLinesAsync(text, caller.UserId!, _viewer.UserName ?? caller.UserId!, cancellationToken);
    }

    public Task<Result<ListResultDto>> AddListForAsync(
        string? text, string userId, string userName, CancellationToken cancellationToken = default) =>
        AddLinesAsync(text, userId, userName, cancellationToken);

    public async Task<Result<ScheduleDto>> ScheduleAsync(Caller caller, CancellationToken cancellationToken = default) =>
        MusicRights.CanRemove(caller)
            ? Result<ScheduleDto>.Ok(await StatusAsync(cancellationToken))
            : Result<ScheduleDto>.Forbidden();

    public async Task<Result<ScheduleDto>> PauseAsync(bool paused, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanRemove(caller))
        {
            return Result<ScheduleDto>.Forbidden();
        }

        await SetPausedAsync(paused, cancellationToken);

        return Result<ScheduleDto>.Ok(await StatusAsync(cancellationToken));
    }

    public async Task<Result<ScheduleDto>> RunNowAsync(int count, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanRemove(caller))
        {
            return Result<ScheduleDto>.Forbidden();
        }

        if (count < 0 || count > _rules.MaxRunNow)
        {
            return Result<ScheduleDto>.Invalid($"Choose between 0 and {_rules.MaxRunNow}.");
        }

        await SetRunNowAsync(count, cancellationToken);

        return Result<ScheduleDto>.Ok(await StatusAsync(cancellationToken));
    }

    public async Task<Result<ScheduleDto>> RunAllAsync(Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanRemove(caller))
        {
            return Result<ScheduleDto>.Forbidden();
        }

        var waiting = await _worker.QueuedByPriorityAsync(cancellationToken);
        var count = waiting.GetValueOrDefault(MusicRequest.PriorityLists) + waiting.GetValueOrDefault(MusicRequest.PriorityNewReleases);

        await _worker.SetRunNowAsync(count, count > 0 ? Now() + _rules.RunAllFor : null, Now(), cancellationToken);

        return Result<ScheduleDto>.Ok(await StatusAsync(cancellationToken));
    }

    public Task SetPausedAsync(bool paused, CancellationToken cancellationToken = default) =>
        _worker.SetPausedAsync(paused, Now(), cancellationToken);

    public Task SetRunNowAsync(int count, CancellationToken cancellationToken = default) =>
        _worker.SetRunNowAsync(count, count > 0 ? Now() + _rules.RunNowFor : null, Now(), cancellationToken);

    public async Task<ScheduleDto> StatusAsync(CancellationToken cancellationToken = default)
    {
        var state = await _worker.GetAsync(cancellationToken);
        var waiting = await _worker.QueuedByPriorityAsync(cancellationToken);
        var now = Now();
        var zone = _rules.Zone();
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(now, DateTimeKind.Utc), zone);
        var windowLocal = MusicSchedule.WindowStart(local, _rules.WindowStart, _rules.WindowEnd);
        var windowUtc = windowLocal is { } start
            ? DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(start, DateTimeKind.Unspecified), zone), DateTimeKind.Unspecified)
            : (DateTime?)null;
        var next = MusicSchedule.NextWindow(local, _rules.WindowStart, _rules.WindowEnd);

        return new ScheduleDto(
            state.Paused,
            state.RunNowUntil > now ? state.RunNowLeft : 0,
            state.RunNowUntil > now ? state.RunNowUntil : null,
            _rules.TimeZone,
            _rules.WindowStart.ToString("HH:mm"),
            _rules.WindowEnd.ToString("HH:mm"),
            _rules.BatchPerWindow,
            windowUtc is not null && state.WindowStartedAt == windowUtc ? state.WindowUsed : 0,
            windowUtc is not null,
            DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(next, DateTimeKind.Unspecified), zone), DateTimeKind.Unspecified),
            waiting.GetValueOrDefault(MusicRequest.PriorityNow),
            waiting.GetValueOrDefault(MusicRequest.PriorityLists),
            waiting.GetValueOrDefault(MusicRequest.PriorityNewReleases),
            _sources is null ? _spotify.IsConfigured : await _sources.SpotifyWorksAsync(cancellationToken),
            _rules.NewReleasesEnabled,
            state.LastScanAt,
            state.LastScan,
            _sources is not null && await _sources.DeezerWorksAsync(cancellationToken),
            _disk?.AvailableBytes() is { } free && free < _rules.MinFreeBytes,
            _rules.MinFreeGigabytes);
    }

    private async Task<Result<ListResultDto>> AddLinesAsync(
        string? text, string requestedBy, string ownerName, CancellationToken cancellationToken)
    {
        if (text?.Length > MaxListCharacters)
        {
            return Result<ListResultDto>.Invalid("The list is too long.");
        }

        var lines = MusicLines.Read(text);

        if (lines.Count == 0)
        {
            return Result<ListResultDto>.Invalid("The list is empty.");
        }

        if (lines.Count > _rules.MaxListLines)
        {
            return Result<ListResultDto>.Invalid($"Send at most {_rules.MaxListLines} lines at a time.");
        }

        var results = new List<ListLineDto>();

        foreach (var line in lines)
        {
            if (line.Kind == LineKind.Invalid)
            {
                results.Add(new ListLineDto(line.Number, line.Text, Refused, MusicLines.Help, null));

                continue;
            }

            var query = line.Url ?? $"{line.Artist} - {line.Album}";

            if (await _store.FindActiveAsync(query, line.SpotifyAlbumId, cancellationToken) is { } waiting)
            {
                results.Add(new ListLineDto(line.Number, line.Text, AlreadyWaiting, "It's already waiting in line.", waiting.RequestId));

                continue;
            }

            var queued = await _requests.QueueAsync(
                new MusicRequest
                {
                    Source = MusicRequest.ListSource,
                    Priority = MusicRequest.PriorityLists,
                    Query = query,
                    ResolvedUrl = line.Url,
                    SpotifyAlbumId = line.SpotifyAlbumId,
                    Artist = line.Artist,
                    Title = line.Album,
                    RequestedBy = requestedBy,
                    OwnerName = ownerName
                },
                checkRemovals: true,
                cancellationToken);

            results.Add(queued.Value is { } request
                ? new ListLineDto(line.Number, line.Text, Queued, null, request.RequestId)
                : new ListLineDto(line.Number, line.Text, Refused, queued.Error, null));
        }

        return Result<ListResultDto>.Ok(new ListResultDto(
            results.Count(r => r.Outcome == Queued),
            results.Count(r => r.Outcome == AlreadyWaiting),
            results.Count(r => r.Outcome == Refused),
            results));
    }

    private DateTime Now() => DateTime.SpecifyKind(_time.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified);
}

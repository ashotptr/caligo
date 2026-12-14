using System.Text.Json;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Contents;
using Caligo.Catalog.Application.Engine;
using Caligo.Catalog.Domain.Music;
using Caligo.SharedKernel;

namespace Caligo.Catalog.Application.Music;

public record AddMusicCommand(string? Query);

public record RejectMusicCommand(string? Kind, int Id, string? Reason);

public record MusicRequestDto(
    int RequestId,
    string Source,
    string Query,
    string? Title,
    string? Artist,
    string OwnerName,
    string Status,
    string StatusText,
    string? Progress,
    int? TracksExpected,
    int? TracksFetched,
    string? Message,
    string? Folder,
    int Attempts,
    DateTime NextAttemptAt,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public record PendingMusicDto(
    string Folder,
    string Title,
    string Artist,
    IReadOnlyList<string> Owners,
    int Tracks,
    int? AlbumId,
    int? SingleId,
    string? CoverUri,
    int? RequestId,
    DateTime? RequestedAt,
    bool GenericArtist = false);

public record PublishedDto(string Folder, int Requests);

public record AdderDto(string Id, string Name, int Releases);

public record MusicRequestCount(string Status, int Count);

public record MusicRequestListDto(IReadOnlyList<MusicRequestDto> Requests, IReadOnlyList<MusicRequestCount> Counts, int Total);

public class MusicRequestService
{
    public const int ListLimit = 200;
    public const int MaxListLimit = 2000;

    private readonly IMusicRequestStore _requests;
    private readonly IMusicRemovalStore _removalStore;
    private readonly MusicRemovalService _removals;
    private readonly IPendingMusic _pending;
    private readonly ICaligoEngine _engine;
    private readonly ICatalogViewer _viewer;
    private readonly IMusicSync _sync;
    private readonly TimeProvider _time;

    public MusicRequestService(
        IMusicRequestStore requests,
        IMusicRemovalStore removalStore,
        MusicRemovalService removals,
        IPendingMusic pending,
        ICaligoEngine engine,
        ICatalogViewer viewer,
        IMusicSync sync,
        TimeProvider time)
    {
        _requests = requests;
        _removalStore = removalStore;
        _removals = removals;
        _pending = pending;
        _engine = engine;
        _viewer = viewer;
        _sync = sync;
        _time = time;
    }

    public static string StatusText(MusicRequest request) => request.Status switch
    {
        MusicRequest.Queued when request.Attempts > 0 => "Waiting to try again",
        MusicRequest.Queued => "Waiting in line",
        MusicRequest.Fetching => request.Progress ?? "Downloading",
        MusicRequest.AwaitingApproval => "Added. It stays private until it's published.",
        MusicRequest.Duplicate => "It's already in the Thesaurarium.",
        MusicRequest.Published => "Published.",
        MusicRequest.Rejected => "Not accepted.",
        MusicRequest.Failed => "It couldn't be added.",
        MusicRequest.Cancelled => "Cancelled.",
        MusicRequest.Unresolved => "Not found. Paste its Spotify link instead.",
        MusicRequest.Removed => "This was removed earlier.",
        _ => request.Status
    };

    public static MusicRequestDto ToDto(MusicRequest request) => new(
        request.RequestId,
        request.Source,
        request.Query,
        request.Title,
        request.Artist,
        request.RequestedBy == MusicRequest.Curator ? ReleaseAdded.CurationName : request.OwnerName,
        request.Status,
        StatusText(request),
        request.Progress,
        request.TracksExpected,
        request.TracksFetched,
        request.Message,
        request.Folder,
        request.Attempts,
        request.NextAttemptAt,
        request.CreatedAt,
        request.UpdatedAt);

    public async Task<Result<MusicRequestDto>> EnqueueAsync(
        AddMusicCommand command, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanAdd(caller))
        {
            return Result<MusicRequestDto>.Forbidden("ACCESS DENIED: CURATORS ONLY");
        }

        if (!_engine.IsConfigured)
        {
            return Result<MusicRequestDto>.Unavailable("Caligo isn't connected here.");
        }

        var query = MusicRequest.CleanQuery(command.Query);

        if (query is null)
        {
            return Result<MusicRequestDto>.Invalid($"Send a Spotify link or a search of up to {MusicRequest.MaxQueryLength} characters.");
        }

        return await QueueAsync(
            new MusicRequest
            {
                Source = MusicRequest.SingleSource,
                Priority = MusicRequest.PriorityNow,
                Query = query,
                RequestedBy = caller.UserId!,
                OwnerName = _viewer.UserName ?? caller.UserId!
            },
            checkRemovals: true,
            cancellationToken);
    }

    public async Task<Result<MusicRequestDto>> QueueAsync(
        MusicRequest request, bool checkRemovals, CancellationToken cancellationToken = default)
    {
        if (checkRemovals && await _removalStore.FindActiveByQueryAsync(request.Query, cancellationToken) is { } removal)
        {
            return Result<MusicRequestDto>.Conflict(
                $"This was removed on {removal.RemovedAt:yyyy-MM-dd}. Ask an admin to restore it instead.");
        }

        if (await _requests.FindActiveAsync(request.Query, request.SpotifyAlbumId, cancellationToken) is { } waiting)
        {
            return Result<MusicRequestDto>.Ok(ToDto(waiting));
        }

        var now = Now();

        request.Status = MusicRequest.Queued;
        request.NextAttemptAt = now;
        request.CreatedAt = now;
        request.UpdatedAt = now;

        var added = await _requests.AddAsync(request, cancellationToken)
            ?? await _requests.FindActiveAsync(request.Query, request.SpotifyAlbumId, cancellationToken);

        return added is null
            ? Result<MusicRequestDto>.Conflict("It's already waiting in line.")
            : Result<MusicRequestDto>.Ok(ToDto(added));
    }

    public async Task<Result<MusicRequestDto>> GetAsync(int requestId, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanAdd(caller))
        {
            return Result<MusicRequestDto>.Forbidden();
        }

        var request = await _requests.GetAsync(requestId, cancellationToken);

        return request is not null && (caller.IsAdministrator || request.RequestedBy == caller.UserId)
            ? Result<MusicRequestDto>.Ok(ToDto(request))
            : Result<MusicRequestDto>.NotFound();
    }

    public async Task<Result<MusicRequestListDto>> ListAsync(
        Caller caller, int limit = ListLimit, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanAdd(caller))
        {
            return Result<MusicRequestListDto>.Forbidden();
        }

        var owner = caller.IsAdministrator ? null : caller.UserId;
        var requests = await _requests.ListAsync(owner, Math.Clamp(limit, 1, MaxListLimit), cancellationToken);
        var counts = await _requests.CountAsync(owner, cancellationToken);

        return Result<MusicRequestListDto>.Ok(
            new MusicRequestListDto(requests.Select(ToDto).ToList(), counts, counts.Sum(count => count.Count)));
    }

    public async Task<Result> CancelAsync(int requestId, Caller caller, CancellationToken cancellationToken = default)
    {
        var request = (await GetAsync(requestId, caller, cancellationToken)).Value;

        if (request is null)
        {
            return MusicRights.CanAdd(caller) ? Result.NotFound() : Result.Forbidden();
        }

        return await _requests.CancelAsync(requestId, Now(), cancellationToken)
            ? Result.Ok()
            : Result.Conflict("Only a request that is still waiting can be cancelled.");
    }

    public async Task<Result<IReadOnlyList<AdderDto>>> AddersAsync(Caller caller, CancellationToken cancellationToken = default) =>
        MusicRights.CanRemove(caller)
            ? Result<IReadOnlyList<AdderDto>>.Ok(await _requests.AddersAsync(cancellationToken))
            : Result<IReadOnlyList<AdderDto>>.Forbidden();

    public async Task<Result<IReadOnlyList<PendingMusicDto>>> PendingAsync(Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanRemove(caller))
        {
            return Result<IReadOnlyList<PendingMusicDto>>.Forbidden();
        }

        var folders = await _pending.ListAsync(cancellationToken);
        var requests = await _requests.LatestByFolderAsync(folders.Select(folder => folder.Folder).ToList(), cancellationToken);

        return Result<IReadOnlyList<PendingMusicDto>>.Ok(folders
            .Select(folder =>
            {
                var request = requests.GetValueOrDefault(folder.Folder);

                return new PendingMusicDto(
                    folder.Folder,
                    folder.Title,
                    folder.Artist,
                    folder.Owners.Where(owner => owner != MusicRequest.Curator).ToList(),
                    folder.Tracks,
                    folder.AlbumId,
                    folder.SingleId,
                    folder.CoverUri,
                    request?.RequestId,
                    request?.CreatedAt,
                    MusicArtists.Split(folder.Artist).Any(MusicArtists.IsGeneric));
            })
            .OrderByDescending(item => item.RequestedAt ?? DateTime.MinValue)
            .ThenBy(item => item.Folder, StringComparer.Ordinal)
            .ToList());
    }

    public async Task<Result<PublishedDto>> PublishAsync(string? folder, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanRemove(caller))
        {
            return Result<PublishedDto>.Forbidden();
        }

        if (!_engine.IsConfigured)
        {
            return Result<PublishedDto>.Unavailable("Caligo isn't connected here.");
        }

        if (!SafeFolder(folder))
        {
            return Result<PublishedDto>.Invalid("Send the album's folder name.");
        }

        var published = await PublishFolderAsync(folder!, caller.UserId!);

        return published is null
            ? Result<PublishedDto>.Unavailable("Caligo couldn't publish it. Try again.")
            : Result<PublishedDto>.Ok(new PublishedDto(folder!, published.Value));
    }

    public async Task<int?> PublishFolderAsync(string folder, string decidedBy)
    {
        var lines = new List<string>();

        await using (await _removalStore.LockFilesAsync(CancellationToken.None))
        {
            await foreach (var line in _engine.MusicAdminAsync(new MusicAdminRequest("publish", folder), CancellationToken.None))
            {
                lines.Add(line);
            }
        }

        if (lines.LastOrDefault()?.StartsWith("SUCCESS", StringComparison.Ordinal) != true)
        {
            return null;
        }

        var decided = await _requests.DecideAsync(
            folder, MusicRequest.AwaitingApproval, MusicRequest.Published, decidedBy, Now(), null, CancellationToken.None);

        await _sync.PublishedAsync(folder);

        return decided;
    }

    public async Task<Result<RemovalDto>> RejectAsync(
        RejectMusicCommand command, Caller caller, CancellationToken cancellationToken = default)
    {
        var reason = MusicRemoval.CleanReason(command.Reason);

        var result = await _removals.RemoveAsync(
            new RemoveMusicCommand(command.Kind, command.Id, reason is null ? null : $"Not accepted: {reason}", false),
            caller,
            cancellationToken);

        if (result.Value is { } removal)
        {
            await _requests.DecideAsync(
                removal.Folder, MusicRequest.AwaitingApproval, MusicRequest.Rejected, caller.UserId!, Now(), removal.RemovalId,
                CancellationToken.None);
        }

        return result;
    }

    public async Task<Result<MusicRequestDto>> RestoreAsync(int removalId, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanRemove(caller))
        {
            return Result<MusicRequestDto>.Forbidden();
        }

        if (!_engine.IsConfigured)
        {
            return Result<MusicRequestDto>.Unavailable("Caligo isn't connected here.");
        }

        var removal = await _removalStore.GetAsync(removalId, cancellationToken);

        if (removal is null)
        {
            return Result<MusicRequestDto>.NotFound();
        }

        var query = removal.SourceUrl ?? removal.RestoreQuery();

        if (removal.Status != MusicRemoval.Removed || query is null)
        {
            return Result<MusicRequestDto>.Conflict("Only a finished removal can be restored.");
        }

        var queued = await QueueAsync(
            new MusicRequest
            {
                Source = MusicRequest.RestoreSource,
                Priority = MusicRequest.PriorityNow,
                Query = query,
                Title = removal.Title,
                Artist = removal.Artist,
                RemovalId = removal.RemovalId,
                RequestedBy = caller.UserId!,
                OwnerName = _viewer.UserName ?? caller.UserId!,
                Payload = JsonSerializer.Serialize(new { removalId = removal.RemovalId })
            },
            checkRemovals: false,
            cancellationToken);

        if (queued.Value is not null)
        {
            await _removalStore.SetStatusAsync(removal.RemovalId, MusicRemoval.Removed, MusicRemoval.Restoring, CancellationToken.None);
        }

        return queued;
    }

    public static bool SafeFolder(string? folder) =>
        !string.IsNullOrWhiteSpace(folder) && folder.Length <= 255 && folder is not ("." or "..") &&
        folder.IndexOfAny(new[] { '/', '\\', '\0' }) < 0;

    private DateTime Now() => DateTime.SpecifyKind(_time.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified);
}

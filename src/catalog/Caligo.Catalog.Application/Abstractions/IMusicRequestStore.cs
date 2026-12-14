using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Music;

namespace Caligo.Catalog.Application.Abstractions;

public record PendingFolder(
    string Folder,
    string Title,
    string Artist,
    IReadOnlyList<string> Owners,
    int Tracks,
    int? AlbumId,
    int? SingleId,
    string? CoverUri);

public interface IMusicRequestStore
{
    Task<MusicRequest?> AddAsync(MusicRequest request, CancellationToken cancellationToken = default);

    Task<MusicRequest?> FindActiveAsync(string query, string? spotifyAlbumId, CancellationToken cancellationToken = default);

    Task<MusicRequest?> GetAsync(int requestId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MusicRequest>> ListAsync(string? requestedBy, int limit, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MusicRequestCount>> CountAsync(string? requestedBy, CancellationToken cancellationToken = default);

    Task<MusicRequest?> ClaimAsync(DateTime now, DateTime claimedUntil, short maxPriority, CancellationToken cancellationToken = default);

    Task<bool> ExtendAsync(int requestId, DateTime claimedUntil, CancellationToken cancellationToken = default);

    Task<bool> ResolveAsync(int requestId, SpotifyAlbum album, DateTime now, CancellationToken cancellationToken = default);

    Task<bool> ResolveLinkAsync(
        int requestId, string url, string title, string artist, DateTime now, CancellationToken cancellationToken = default);

    Task ProgressAsync(int requestId, FetchProgress progress, string log, DateTime now, CancellationToken cancellationToken = default);

    Task FinishAsync(int requestId, string status, string message, FetchOutcome? outcome, string? log, DateTime now,
        CancellationToken cancellationToken = default);

    Task RetryLaterAsync(int requestId, DateTime nextAttemptAt, string message, string? log, DateTime now,
        CancellationToken cancellationToken = default);

    Task ReleaseAsync(int requestId, DateTime now, CancellationToken cancellationToken = default);

    Task<bool> CancelAsync(int requestId, DateTime now, CancellationToken cancellationToken = default);

    Task<int> DecideAsync(string folder, string fromStatus, string toStatus, string decidedBy, DateTime now, int? removalId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, MusicRequest>> LatestByFolderAsync(IReadOnlyCollection<string> folders,
        CancellationToken cancellationToken = default);


    Task<int> LinkPublishedAsync(string mixtapePrefix, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AdderDto>> AddersAsync(CancellationToken cancellationToken = default);
}

public interface IPendingMusic
{
    Task<IReadOnlyList<PendingFolder>> ListAsync(CancellationToken cancellationToken = default);
}

public interface IMusicRequesters
{
    Task<bool> CanAddAsync(string identityId, CancellationToken cancellationToken = default);
}

public interface IMusicDisk
{
    long? AvailableBytes();
}

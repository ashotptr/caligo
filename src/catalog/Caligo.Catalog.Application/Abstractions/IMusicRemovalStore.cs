using Caligo.Catalog.Domain.Music;

namespace Caligo.Catalog.Application.Abstractions;

public record ReleaseSong(int SongId, int ContentId, string Title, bool Shared);

public record ReleaseToRemove(string Kind, int Id, string Title, string? Artist, string Folder, IReadOnlyList<ReleaseSong> Songs);

public record RemovalCounts(int Plays, int Ratings, int Comments, int Collections);

public interface IMusicRemovalStore
{
    Task<ReleaseToRemove?> FindReleaseAsync(string kind, int id, CancellationToken cancellationToken = default);

    Task<bool> IsRemovedAsync(string kind, int id, CancellationToken cancellationToken = default);

    Task<RemovalCounts> CountsAsync(IReadOnlyCollection<int> contentIds, CancellationToken cancellationToken = default);

    Task<int?> StartAsync(MusicRemoval removal, IReadOnlyCollection<ReleaseSong> hidden, CancellationToken cancellationToken = default);

    Task FinishAsync(int removalId, string status, string? message, string? archivedCover, CancellationToken cancellationToken = default);

    Task<bool> MarkRetryingAsync(int removalId, CancellationToken cancellationToken = default);

    Task<int> NotifyListenersAsync(IReadOnlyCollection<int> contentIds, DateTime at, CancellationToken cancellationToken = default);

    Task<IAsyncDisposable> LockFilesAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MusicRemoval>> ListAsync(int limit, CancellationToken cancellationToken = default);

    Task<MusicRemoval?> GetAsync(int removalId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<int>> ContentIdsAsync(int removalId, CancellationToken cancellationToken = default);

    Task<MusicRemoval?> FindActiveByQueryAsync(string query, CancellationToken cancellationToken = default);

    Task<MusicRemoval?> FindActiveByFolderAsync(string folder, CancellationToken cancellationToken = default);

    Task<bool> SetStatusAsync(int removalId, string fromStatus, string toStatus, CancellationToken cancellationToken = default);

    Task MarkRestoredAsync(int removalId, string restoredBy, DateTime at, CancellationToken cancellationToken = default);
}

namespace Caligo.Catalog.Application.Abstractions;

public interface IAlbumGenreStore
{
    Task<bool> SetAsync(int albumId, string genre, bool tagged, CancellationToken cancellationToken = default);

    Task TagAsync(string kind, int id, IReadOnlyList<string> genres, CancellationToken cancellationToken = default);
}

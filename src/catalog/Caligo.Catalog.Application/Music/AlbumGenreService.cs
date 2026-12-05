using Caligo.Catalog.Application.Abstractions;
using Caligo.SharedKernel;

namespace Caligo.Catalog.Application.Music;

public class AlbumGenreService
{
    public const string Anime = "Anime";

    private readonly IAlbumGenreStore _store;

    public AlbumGenreService(IAlbumGenreStore store)
    {
        _store = store;
    }

    public async Task<Result> SetAnimeAsync(int albumId, bool tagged, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanAdd(caller))
        {
            return Result.Forbidden();
        }

        return await _store.SetAsync(albumId, Anime, tagged, cancellationToken) ? Result.Ok() : Result.NotFound();
    }
}

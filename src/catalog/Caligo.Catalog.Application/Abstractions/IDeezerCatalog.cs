namespace Caligo.Catalog.Application.Abstractions;

public interface IDeezerCatalog
{
    Task<SpotifyAlbum?> FindAlbumAsync(string artist, string album, CancellationToken cancellationToken = default);

    Task<SpotifyArtist?> FindArtistAsync(string name, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SpotifyAlbum>> ArtistAlbumsAsync(SpotifyArtist artist, CancellationToken cancellationToken = default);
}

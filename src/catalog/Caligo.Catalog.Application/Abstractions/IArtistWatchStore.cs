using Caligo.Catalog.Domain.Music;

namespace Caligo.Catalog.Application.Abstractions;

public record WatchedArtist(int ArtistId, string Name, MusicArtistWatch? Watch);

public interface IArtistWatchStore
{
    Task<IReadOnlyList<WatchedArtist>> ListAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(MusicArtistWatch watch, CancellationToken cancellationToken = default);

    Task<bool> SetEnabledAsync(int artistId, bool enabled, CancellationToken cancellationToken = default);

    Task<bool> AlbumKnownAsync(string title, string artist, string spotifyAlbumId, CancellationToken cancellationToken = default);

    Task<bool> RequestedAsync(string title, string artist, string link, CancellationToken cancellationToken = default);
}

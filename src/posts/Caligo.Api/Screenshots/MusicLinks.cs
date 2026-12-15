using Caligo.Catalog.Application.Abstractions;

namespace Caligo.Api.Screenshots;

public interface IMusicLinks
{
    Task<int?> ArtistIdAsync(string name, CancellationToken cancellationToken);

    Task<int?> ContentIdAsync(string artist, string title, CancellationToken cancellationToken);

    Task<string?> SongAlbumLineAsync(string artist, string title, CancellationToken cancellationToken);

    Task<string?> ArtistAlbumLineAsync(string artist, CancellationToken cancellationToken);
}

public sealed class CatalogMusicLinks(ICatalogReader catalog, IDeezerCatalog deezer, ILogger<CatalogMusicLinks> log) : IMusicLinks
{
    private const int MaxName = 200;

    public async Task<int?> ArtistIdAsync(string name, CancellationToken cancellationToken)
    {
        var key = Grounding.Key(name);
        var found = await catalog.GetArtistsAsync(Fit(name), 0, 10, cancellationToken: cancellationToken);

        return found.Items.FirstOrDefault(artist => Grounding.Key(artist.Name) == key)?.ArtistId;
    }

    public async Task<int?> ContentIdAsync(string artist, string title, CancellationToken cancellationToken) =>
        (await catalog.FindSongAsync(Fit(artist), Fit(title), cancellationToken))?.ContentId;

    public async Task<string?> SongAlbumLineAsync(string artist, string title, CancellationToken cancellationToken) =>
        Line(await QuietlyAsync(() => deezer.FindSongAlbumAsync(artist, title, cancellationToken), cancellationToken));

    public async Task<string?> ArtistAlbumLineAsync(string artist, CancellationToken cancellationToken)
    {
        var found = await QuietlyAsync(() => deezer.FindArtistAsync(artist, cancellationToken), cancellationToken);

        if (found is null)
        {
            return null;
        }

        var albums = await QuietlyAsync(() => deezer.ArtistAlbumsAsync(found, cancellationToken), cancellationToken) ?? [];

        return Line(albums.FirstOrDefault(album => album.AlbumType == "album") ?? albums.FirstOrDefault());
    }

    private static string? Line(SpotifyAlbum? album) => album is null ? null : $"{album.Artist} - {album.Name}";

    private static string Fit(string text) => text.Length <= MaxName ? text.Trim() : text[..MaxName].Trim();

    private async Task<T?> QuietlyAsync<T>(Func<Task<T>> lookup, CancellationToken cancellationToken)
    {
        try
        {
            return await lookup();
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            log.LogWarning("Album lookup for a screenshot failed: {Message}", e.Message);

            return default;
        }
    }
}

namespace Caligo.Catalog.Application.Abstractions;

public record JamendoTrack(string Id, string Title, string Artist, int Position, string DownloadUrl, string? LicenceUrl, string PageUrl);

public record JamendoAlbum(
    string Id,
    string Name,
    string Artist,
    string? Image,
    string? ReleaseDate,
    string PageUrl,
    IReadOnlyList<JamendoTrack> Tracks);

public interface IJamendoCatalog
{
    bool IsConfigured { get; }

    Task<IReadOnlyList<JamendoAlbum>> SearchAsync(string query, CancellationToken cancellationToken = default);

    Task<JamendoAlbum?> AlbumAsync(string albumId, CancellationToken cancellationToken = default);
}

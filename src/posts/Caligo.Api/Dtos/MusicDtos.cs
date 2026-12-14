namespace Caligo.Api.Dtos;

public record RemoveMusicRequest(string? Kind, int Id, string? Reason, bool Notify);

public record AddMusicRequest(string? Query);

public record RejectMusicRequest(string? Kind, int Id, string? Reason);

public record PublishMusicRequest(string? Folder);

public record AddListRequest(string? Text);

public record RunNowRequest(int Count);

public record AddJamendoRequest(string? AlbumId);

public record WatchArtistRequest(bool Enabled);

public record SetArtistsRequest(IReadOnlyList<string?>? Artists);

public record AddLinksRequest(
    string? Title,
    string? Artist,
    string? SourceName,
    string? SourceUrl,
    string? LicenceName,
    string? LicenceUrl,
    string? Attribution,
    string? CoverUrl,
    string? Tracks);

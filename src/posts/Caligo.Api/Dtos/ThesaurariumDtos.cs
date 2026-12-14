namespace Caligo.Api.Dtos;

public record CollectionNameRequest(string Name);

public record AddTitlesRequest(List<int> ContentIds);

public record QueueTrackRequest(int ContentId);

public record AskRequest(string Query, string? SessionId);

public record StationSongsRequest(int? AlbumId, int? SingleId, int? ContentId);

public record StationNameRequest(string? Name);

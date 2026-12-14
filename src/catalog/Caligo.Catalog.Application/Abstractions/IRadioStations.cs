namespace Caligo.Catalog.Application.Abstractions;

public record RadioStationDto(int Id, string Name, int Songs, DateTime UpdatedAt);

public record RadioStationSongDto(int SongId, int ContentId, string Title, string Artist, string? Album);

public record RadioOnAirDto(int? StationId, string? Name, DateTime? Since);

public record RadioTrack(int SongId, string Source, string? Folder, string File, string Artist, string Album, string Title);

public interface IRadioStations
{
    Task<IReadOnlyList<RadioStationDto>> ListAsync(CancellationToken cancellationToken = default);

    Task<RadioStationDto?> FindAsync(int stationId, CancellationToken cancellationToken = default);

    Task<bool> NameTakenAsync(string name, int? exceptId, CancellationToken cancellationToken = default);

    Task<RadioStationDto> CreateAsync(string name, CancellationToken cancellationToken = default);

    Task RenameAsync(int stationId, string name, CancellationToken cancellationToken = default);

    Task DeleteAsync(int stationId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RadioStationSongDto>> SongsAsync(int stationId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<int>> PlayableSongIdsAsync(
        int? albumId, int? singleId, int? contentId, CancellationToken cancellationToken = default);

    Task<int> AddSongsAsync(int stationId, IReadOnlyList<int> songIds, CancellationToken cancellationToken = default);

    Task<bool> RemoveSongAsync(int stationId, int songId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RadioTrack>> TracksAsync(int stationId, CancellationToken cancellationToken = default);

    RadioOnAirDto OnAir();
}

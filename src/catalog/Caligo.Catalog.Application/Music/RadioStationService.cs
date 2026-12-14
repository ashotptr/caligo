using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Engine;
using Caligo.Catalog.Domain.Music;
using Caligo.SharedKernel;

namespace Caligo.Catalog.Application.Music;

public record RadioStationsDto(IReadOnlyList<RadioStationDto> Stations, RadioOnAirDto OnAir, bool Changed);

public record PublicOnAirDto(string? Name);

public class RadioStationService
{
    public const int MaxStations = 50;
    public const string OriginalName = "Original";

    private const string CantPlay = "This can't go on the radio.";

    private readonly IRadioStations _stations;
    private readonly ICaligoEngine _engine;
    private readonly ICatalogViewer _viewer;

    public RadioStationService(IRadioStations stations, ICaligoEngine engine, ICatalogViewer viewer)
    {
        _stations = stations;
        _engine = engine;
        _viewer = viewer;
    }

    public static string? Clean(string? name)
    {
        var cleaned = string.Join(' ', (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        return cleaned.Length is > 0 and <= RadioStation.MaxNameLength ? cleaned : null;
    }

    public async Task<PublicOnAirDto> OnAirAsync(CancellationToken cancellationToken = default)
    {
        var onAir = _stations.OnAir();

        if (onAir.StationId is not { } id)
        {
            return new PublicOnAirDto(null);
        }

        var station = await _stations.FindAsync(id, cancellationToken);

        return new PublicOnAirDto(station?.Name ?? onAir.Name);
    }

    public async Task<Result<RadioStationsDto>> ListAsync(Caller caller, CancellationToken cancellationToken = default)
    {
        if (!caller.IsAdministrator)
        {
            return Result<RadioStationsDto>.Forbidden();
        }

        var stations = await _stations.ListAsync(cancellationToken);
        var onAir = _stations.OnAir();
        var playing = stations.FirstOrDefault(station => station.Id == onAir.StationId);
        var changed = playing is not null && onAir.Since is { } since && playing.UpdatedAt > since;

        return Result<RadioStationsDto>.Ok(new RadioStationsDto(stations, onAir, changed));
    }

    public async Task<Result<RadioStationDto>> CreateAsync(string? name, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!caller.IsAdministrator)
        {
            return Result<RadioStationDto>.Forbidden();
        }

        var cleaned = Clean(name);

        if (cleaned is null)
        {
            return Result<RadioStationDto>.Invalid($"Give the station a name of at most {RadioStation.MaxNameLength} characters.");
        }

        if (await NameTakenAsync(cleaned, null, cancellationToken))
        {
            return Result<RadioStationDto>.Conflict("A station with this name exists.");
        }

        if ((await _stations.ListAsync(cancellationToken)).Count >= MaxStations)
        {
            return Result<RadioStationDto>.Invalid($"You can keep at most {MaxStations} stations.");
        }

        return Result<RadioStationDto>.Ok(await _stations.CreateAsync(cleaned, cancellationToken));
    }

    public async Task<Result> RenameAsync(int stationId, string? name, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!caller.IsAdministrator)
        {
            return Result.Forbidden();
        }

        var cleaned = Clean(name);

        if (cleaned is null)
        {
            return Result.Invalid($"Give the station a name of at most {RadioStation.MaxNameLength} characters.");
        }

        if (await _stations.FindAsync(stationId, cancellationToken) is null)
        {
            return Result.NotFound();
        }

        if (await NameTakenAsync(cleaned, stationId, cancellationToken))
        {
            return Result.Conflict("A station with this name exists.");
        }

        await _stations.RenameAsync(stationId, cleaned, cancellationToken);

        return Result.Ok();
    }

    public async Task<Result> DeleteAsync(int stationId, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!caller.IsAdministrator)
        {
            return Result.Forbidden();
        }

        if (await _stations.FindAsync(stationId, cancellationToken) is null)
        {
            return Result.NotFound();
        }

        if (_stations.OnAir().StationId == stationId)
        {
            return Result.Conflict("This station is on air. Put another one on air first.");
        }

        await _stations.DeleteAsync(stationId, cancellationToken);

        return Result.Ok();
    }

    public async Task<Result<IReadOnlyList<RadioStationSongDto>>> SongsAsync(
        int stationId, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!caller.IsAdministrator)
        {
            return Result<IReadOnlyList<RadioStationSongDto>>.Forbidden();
        }

        if (await _stations.FindAsync(stationId, cancellationToken) is null)
        {
            return Result<IReadOnlyList<RadioStationSongDto>>.NotFound();
        }

        return Result<IReadOnlyList<RadioStationSongDto>>.Ok(await _stations.SongsAsync(stationId, cancellationToken));
    }

    public async Task<Result<int>> AddAsync(
        int stationId, int? albumId, int? singleId, int? contentId, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!caller.IsAdministrator)
        {
            return Result<int>.Forbidden();
        }

        if (new[] { albumId, singleId, contentId }.Count(id => id is not null) != 1)
        {
            return Result<int>.Invalid("Choose one album, single or song.");
        }

        var station = await _stations.FindAsync(stationId, cancellationToken);

        if (station is null)
        {
            return Result<int>.NotFound();
        }

        var hidden = await _viewer.PublicHiddenAsync(cancellationToken);

        if ((albumId is { } album && hidden.AlbumIds.Contains(album))
            || (singleId is { } single && hidden.SingleIds.Contains(single))
            || (contentId is { } content && hidden.ContentIds.Contains(content)))
        {
            return Result<int>.NotFound(CantPlay);
        }

        var songIds = (await _stations.PlayableSongIdsAsync(albumId, singleId, contentId, cancellationToken))
            .Where(id => !hidden.SongIds.Contains(id))
            .ToList();

        if (songIds.Count == 0)
        {
            return Result<int>.NotFound(CantPlay);
        }

        if (station.Songs + songIds.Count > RadioStation.MaxSongs)
        {
            return Result<int>.Invalid($"A station holds at most {RadioStation.MaxSongs} songs.");
        }

        return Result<int>.Ok(await _stations.AddSongsAsync(stationId, songIds, cancellationToken));
    }

    public async Task<Result> RemoveSongAsync(int stationId, int songId, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!caller.IsAdministrator)
        {
            return Result.Forbidden();
        }

        return await _stations.RemoveSongAsync(stationId, songId, cancellationToken) ? Result.Ok() : Result.NotFound();
    }

    public async Task<Result<IAsyncEnumerable<string>>> PutOnAirAsync(
        int stationId, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!caller.IsAdministrator)
        {
            return Result<IAsyncEnumerable<string>>.Forbidden();
        }

        if (!_engine.IsConfigured)
        {
            return Result<IAsyncEnumerable<string>>.Unavailable("The radio isn't connected here.");
        }

        var station = await _stations.FindAsync(stationId, cancellationToken);

        if (station is null)
        {
            return Result<IAsyncEnumerable<string>>.NotFound();
        }

        var hidden = await _viewer.PublicHiddenAsync(cancellationToken);
        var tracks = (await _stations.TracksAsync(stationId, cancellationToken))
            .Where(track => !hidden.SongIds.Contains(track.SongId))
            .ToList();

        if (tracks.Count == 0)
        {
            return Result<IAsyncEnumerable<string>>.Invalid("Add songs to the station first.");
        }

        return Result<IAsyncEnumerable<string>>.Ok(
            _engine.RadioStationAsync(new RadioStationRequest("publish", stationId, station.Name, tracks), CancellationToken.None));
    }

    public Result<IAsyncEnumerable<string>> PutOriginalOnAir(Caller caller)
    {
        if (!caller.IsAdministrator)
        {
            return Result<IAsyncEnumerable<string>>.Forbidden();
        }

        if (!_engine.IsConfigured)
        {
            return Result<IAsyncEnumerable<string>>.Unavailable("The radio isn't connected here.");
        }

        return Result<IAsyncEnumerable<string>>.Ok(
            _engine.RadioStationAsync(new RadioStationRequest("original", null, null, Array.Empty<RadioTrack>()), CancellationToken.None));
    }

    private async Task<bool> NameTakenAsync(string name, int? exceptId, CancellationToken cancellationToken) =>
        string.Equals(name, OriginalName, StringComparison.OrdinalIgnoreCase)
        || await _stations.NameTakenAsync(name, exceptId, cancellationToken);
}

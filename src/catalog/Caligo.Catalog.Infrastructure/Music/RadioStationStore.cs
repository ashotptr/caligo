using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Infrastructure.Engine;
using Caligo.Catalog.Infrastructure.Persistence;

namespace Caligo.Catalog.Infrastructure.Music
{
    public class RadioStationStore : IRadioStations
    {
        public const string MixtapeSource = "mixtape";
        public const string MusicSource = "music";
        public const string OnAirFile = "station.json";

        private static readonly RadioOnAirDto Original = new(null, null, null);

        private readonly StreamingDbContext _db;
        private readonly CatalogOptions _options;

        public RadioStationStore(StreamingDbContext db, IOptions<CatalogOptions> options)
        {
            _db = db;
            _options = options.Value;
        }

        public async Task<IReadOnlyList<RadioStationDto>> ListAsync(CancellationToken cancellationToken = default) =>
            await Stations(_db.RadioStations.OrderBy(s => s.Name)).ToListAsync(cancellationToken);

        public Task<RadioStationDto?> FindAsync(int stationId, CancellationToken cancellationToken = default) =>
            Stations(_db.RadioStations.Where(s => s.StationId == stationId)).FirstOrDefaultAsync(cancellationToken);

        public Task<bool> NameTakenAsync(string name, int? exceptId, CancellationToken cancellationToken = default)
        {
            var lowered = name.ToLower(CultureInfo.InvariantCulture);

            return _db.RadioStations.AnyAsync(
                s => s.Name.ToLower() == lowered && (exceptId == null || s.StationId != exceptId), cancellationToken);
        }

        public async Task<RadioStationDto> CreateAsync(string name, CancellationToken cancellationToken = default)
        {
            var now = Now();
            var station = new RadioStation { Name = name, CreatedAt = now, UpdatedAt = now };

            _db.RadioStations.Add(station);
            await _db.SaveChangesAsync(cancellationToken);

            return new RadioStationDto(station.StationId, station.Name, 0, station.UpdatedAt);
        }

        public Task RenameAsync(int stationId, string name, CancellationToken cancellationToken = default) =>
            _db.RadioStations.Where(s => s.StationId == stationId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.Name, name).SetProperty(s => s.UpdatedAt, Now()), cancellationToken);

        public Task DeleteAsync(int stationId, CancellationToken cancellationToken = default) =>
            _db.RadioStations.Where(s => s.StationId == stationId).ExecuteDeleteAsync(cancellationToken);

        public async Task<IReadOnlyList<RadioStationSongDto>> SongsAsync(int stationId, CancellationToken cancellationToken = default)
        {
            var rows = await Rows(stationId).ToListAsync(cancellationToken);
            var names = await NamesAsync(rows.Select(row => row.SongId).ToList(), cancellationToken);

            return rows
                .Select(row => new RadioStationSongDto(
                    row.SongId, row.ContentId, row.Title, names.Artist(row.SongId), names.Album(row.SongId)))
                .ToList();
        }

        public async Task<IReadOnlyList<int>> PlayableSongIdsAsync(
            int? albumId, int? singleId, int? contentId, CancellationToken cancellationToken = default)
        {
            var songs = albumId is { } album
                ? from link in _db.AlbumSongs
                  join s in _db.Songs on link.SongId equals s.SongId
                  where link.AlbumId == album
                  orderby link.DiscNumber, link.TrackNumber, s.SongId
                  select new { s.SongId, s.AudioUri }
                : singleId is { } single
                    ? from link in _db.SingleSongs
                      join s in _db.Songs on link.SongId equals s.SongId
                      where link.SingleId == single
                      orderby link.TrackNumber, s.SongId
                      select new { s.SongId, s.AudioUri }
                    : from s in _db.Songs
                      where s.ContentId == contentId
                      orderby s.SongId
                      select new { s.SongId, s.AudioUri };

            var found = await songs.AsNoTracking().ToListAsync(cancellationToken);

            return found.Where(song => Source(song.AudioUri) is not null).Select(song => song.SongId).Distinct().ToList();
        }

        public async Task<int> AddSongsAsync(int stationId, IReadOnlyList<int> songIds, CancellationToken cancellationToken = default)
        {
            var station = await _db.RadioStations.FirstOrDefaultAsync(s => s.StationId == stationId, cancellationToken);

            if (station is null)
            {
                return 0;
            }

            var links = _db.RadioStationSongs.Where(link => link.StationId == stationId);
            var present = (await links.Select(link => link.SongId).ToListAsync(cancellationToken)).ToHashSet();
            var position = await links.Select(link => (int?)link.Position).MaxAsync(cancellationToken) ?? 0;
            var now = Now();
            var added = 0;

            foreach (var songId in songIds.Where(present.Add))
            {
                _db.RadioStationSongs.Add(new RadioStationSong
                {
                    StationId = stationId,
                    SongId = songId,
                    Position = ++position,
                    AddedAt = now
                });
                added++;
            }

            if (added > 0)
            {
                station.UpdatedAt = now;
                await _db.SaveChangesAsync(cancellationToken);
            }

            return added;
        }

        public async Task<bool> RemoveSongAsync(int stationId, int songId, CancellationToken cancellationToken = default)
        {
            var removed = await _db.RadioStationSongs
                .Where(link => link.StationId == stationId && link.SongId == songId)
                .ExecuteDeleteAsync(cancellationToken);

            if (removed > 0)
            {
                await _db.RadioStations.Where(s => s.StationId == stationId)
                    .ExecuteUpdateAsync(set => set.SetProperty(s => s.UpdatedAt, Now()), cancellationToken);
            }

            return removed > 0;
        }

        public async Task<IReadOnlyList<RadioTrack>> TracksAsync(int stationId, CancellationToken cancellationToken = default)
        {
            var rows = await Rows(stationId).ToListAsync(cancellationToken);
            var names = await NamesAsync(rows.Select(row => row.SongId).ToList(), cancellationToken);
            var tracks = new List<RadioTrack>();

            foreach (var row in rows)
            {
                if (Source(row.AudioUri) is { } source)
                {
                    tracks.Add(new RadioTrack(
                        row.SongId, source.Kind, source.Folder, source.File,
                        names.Artist(row.SongId), names.Album(row.SongId) ?? "Unknown Album", row.Title));
                }
            }

            return tracks;
        }

        public RadioOnAirDto OnAir()
        {
            if (string.IsNullOrWhiteSpace(_options.CaligoPublicRoot))
            {
                return Original;
            }

            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(_options.CaligoPublicRoot, "music", OnAirFile)));
                var root = document.RootElement;

                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out var stationId))
                {
                    return Original;
                }

                var name = root.TryGetProperty("name", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString() : null;
                DateTime? since = root.TryGetProperty("since", out var stamp) && stamp.ValueKind == JsonValueKind.String
                    && DateTime.TryParse(stamp.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
                    ? DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified)
                    : null;

                return new RadioOnAirDto(stationId, name, since);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return Original;
            }
        }

        private (string Kind, string? Folder, string File)? Source(string? uri)
        {
            if (MixtapePaths.Split(uri, _options.MixtapeUrlPrefix) is { } mixtape)
            {
                return (MixtapeSource, mixtape.Folder, mixtape.File);
            }

            if (uri is null || !uri.StartsWith(_options.MusicUrlPrefix, StringComparison.Ordinal))
            {
                return null;
            }

            var file = Uri.UnescapeDataString(uri[_options.MusicUrlPrefix.Length..]);

            return file.Length > 0 && file != "." && file != ".." && file.IndexOfAny(new[] { '/', '\\', '\0' }) < 0
                ? (MusicSource, null, file)
                : null;
        }

        private IQueryable<RadioStationDto> Stations(IQueryable<RadioStation> stations) =>
            stations.AsNoTracking().Select(s => new RadioStationDto(
                s.StationId, s.Name, _db.RadioStationSongs.Count(link => link.StationId == s.StationId), s.UpdatedAt));

        private IQueryable<StationRow> Rows(int stationId) =>
            from link in _db.RadioStationSongs.AsNoTracking()
            join s in _db.Songs on link.SongId equals s.SongId
            join c in _db.Contents on s.ContentId equals c.ContentId
            where link.StationId == stationId
            orderby link.Position
            select new StationRow(link.SongId, s.ContentId, c.Title, s.AudioUri);

        private async Task<SongNames> NamesAsync(IReadOnlyList<int> songIds, CancellationToken cancellationToken)
        {
            var artists = await (
                from link in _db.SongArtists.AsNoTracking()
                join a in _db.Artists on link.ArtistId equals a.ArtistId
                where songIds.Contains(link.SongId)
                select new { link.SongId, link.Role, a.Name }).ToListAsync(cancellationToken);
            var albums = await (
                from link in _db.AlbumSongs.AsNoTracking()
                join a in _db.Albums on link.AlbumId equals a.AlbumId
                where songIds.Contains(link.SongId)
                orderby a.AlbumId
                select new { link.SongId, a.Title }).ToListAsync(cancellationToken);
            var singles = await (
                from link in _db.SingleSongs.AsNoTracking()
                join s in _db.Singles on link.SingleId equals s.SingleId
                where songIds.Contains(link.SongId)
                orderby s.SingleId
                select new { link.SongId, s.Title }).ToListAsync(cancellationToken);

            return new SongNames(
                artists.GroupBy(row => row.SongId).ToDictionary(
                    group => group.Key,
                    group => group.OrderByDescending(row => row.Role == SongArtist.PrimaryRole)
                        .ThenBy(row => row.Name, StringComparer.Ordinal).First().Name),
                albums.Concat(singles).GroupBy(row => row.SongId).ToDictionary(group => group.Key, group => group.First().Title));
        }

        private static DateTime Now() => DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified);

        private sealed record StationRow(int SongId, int ContentId, string Title, string? AudioUri);

        private sealed record SongNames(IReadOnlyDictionary<int, string> Artists, IReadOnlyDictionary<int, string> Albums)
        {
            public string Artist(int songId) => Artists.TryGetValue(songId, out var name) ? name : "Unknown Artist";

            public string? Album(int songId) => Albums.TryGetValue(songId, out var title) ? title : null;
        }
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Infrastructure.Engine;
using Caligo.Catalog.Infrastructure.Persistence;

namespace Caligo.Catalog.Infrastructure.Music
{
    public class RecentMusic : IRecentMusic
    {
        private readonly StreamingDbContext _db;
        private readonly ICatalogViewer _viewer;
        private readonly string _prefix;

        public RecentMusic(StreamingDbContext db, ICatalogViewer viewer, IOptions<CatalogOptions> options)
        {
            _db = db;
            _viewer = viewer;
            _prefix = options.Value.MixtapeUrlPrefix;
        }

        public async Task<IReadOnlyList<RecentRelease>> PublishedAsync(
            DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
        {
            var from = DateTime.SpecifyKind(fromUtc, DateTimeKind.Unspecified);
            var to = DateTime.SpecifyKind(toUtc, DateTimeKind.Unspecified);

            var folders = await _db.MusicRequests.AsNoTracking()
                .Where(request => request.Status == MusicRequest.Published
                    && request.Source != MusicRequest.RestoreSource
                    && request.Folder != null
                    && request.DecidedAt >= from
                    && request.DecidedAt < to)
                .OrderBy(request => request.DecidedAt)
                .Select(request => request.Folder!)
                .ToListAsync(cancellationToken);

            if (folders.Count == 0)
            {
                return Array.Empty<RecentRelease>();
            }

            var hidden = await _viewer.PublicHiddenAsync(cancellationToken);
            var albumIds = new List<int>();
            var singleIds = new List<int>();

            foreach (var folder in folders.Distinct())
            {
                var start = _prefix + MixtapePaths.Segment(folder) + "/";
                var songs = _db.Songs.Where(song => song.AudioUri != null && song.AudioUri.StartsWith(start)).Select(song => song.SongId);

                albumIds.AddRange(await _db.Albums.AsNoTracking()
                    .Where(album => (album.CoverUri != null && album.CoverUri.StartsWith(start))
                        || _db.AlbumSongs.Any(link => link.AlbumId == album.AlbumId && songs.Contains(link.SongId)))
                    .Select(album => album.AlbumId)
                    .ToListAsync(cancellationToken));

                singleIds.AddRange(await _db.Singles.AsNoTracking()
                    .Where(single => (single.CoverUri != null && single.CoverUri.StartsWith(start))
                        || _db.SingleSongs.Any(link => link.SingleId == single.SingleId && songs.Contains(link.SongId)))
                    .Select(single => single.SingleId)
                    .ToListAsync(cancellationToken));
            }

            var albums = albumIds.Distinct().Where(id => !hidden.AlbumIds.Contains(id)).ToList();
            var singles = singleIds.Distinct().Where(id => !hidden.SingleIds.Contains(id)).ToList();

            var albumRows = await _db.Albums.AsNoTracking()
                .Where(album => albums.Contains(album.AlbumId))
                .Select(album => new { album.AlbumId, album.Title })
                .ToListAsync(cancellationToken);

            var albumArtists = await (
                from link in _db.AlbumArtists.AsNoTracking()
                join artist in _db.Artists.AsNoTracking() on link.ArtistId equals artist.ArtistId
                where albums.Contains(link.AlbumId)
                orderby artist.Name
                select new { link.AlbumId, artist.Name }).ToListAsync(cancellationToken);

            var singleRows = await _db.Singles.AsNoTracking()
                .Where(single => singles.Contains(single.SingleId))
                .Select(single => new { single.SingleId, single.Title })
                .ToListAsync(cancellationToken);

            var singleArtists = await (
                from link in _db.SingleArtists.AsNoTracking()
                join artist in _db.Artists.AsNoTracking() on link.ArtistId equals artist.ArtistId
                where singles.Contains(link.SingleId)
                orderby artist.Name
                select new { link.SingleId, artist.Name }).ToListAsync(cancellationToken);

            var titles = albumRows.ToDictionary(row => row.AlbumId, row => row.Title);
            var singleTitles = singleRows.ToDictionary(row => row.SingleId, row => row.Title);

            return albums.Where(titles.ContainsKey)
                .Select(id => new RecentRelease(
                    MusicRemoval.AlbumKind,
                    id,
                    titles[id],
                    albumArtists.Where(link => link.AlbumId == id).Select(link => link.Name).ToList()))
                .Concat(singles.Where(singleTitles.ContainsKey)
                    .Select(id => new RecentRelease(
                        MusicRemoval.SingleKind,
                        id,
                        singleTitles[id],
                        singleArtists.Where(link => link.SingleId == id).Select(link => link.Name).ToList())))
                .ToList();
        }

        public async Task<IReadOnlySet<int>> HiddenArtistsAsync(CancellationToken cancellationToken = default) =>
            (await _viewer.PublicHiddenAsync(cancellationToken)).ArtistIds.ToHashSet();
    }
}

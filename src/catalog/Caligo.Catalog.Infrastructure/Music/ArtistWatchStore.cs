using Microsoft.EntityFrameworkCore;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Infrastructure.Persistence;

namespace Caligo.Catalog.Infrastructure.Music
{
    public class ArtistWatchStore : IArtistWatchStore
    {
        private const string UnknownArtist = "Unknown";

        private readonly StreamingDbContext _db;

        public ArtistWatchStore(StreamingDbContext db)
        {
            _db = db;
        }

        public async Task<IReadOnlyList<WatchedArtist>> ListAsync(CancellationToken cancellationToken = default)
        {
            var rows = await (
                from artist in _db.Artists.AsNoTracking()
                where artist.Name != UnknownArtist &&
                      (_db.AlbumArtists.Any(link => link.ArtistId == artist.ArtistId) ||
                       _db.SingleArtists.Any(link => link.ArtistId == artist.ArtistId))
                join watch in _db.MusicArtistWatches.AsNoTracking() on artist.ArtistId equals watch.ArtistId into watches
                from watch in watches.DefaultIfEmpty()
                orderby artist.Name, artist.ArtistId
                select new { artist.ArtistId, artist.Name, Watch = watch }).ToListAsync(cancellationToken);

            return rows.Select(row => new WatchedArtist(row.ArtistId, row.Name, row.Watch)).ToList();
        }

        public async Task SaveAsync(MusicArtistWatch watch, CancellationToken cancellationToken = default)
        {
            var exists = await _db.MusicArtistWatches.AsNoTracking().AnyAsync(w => w.ArtistId == watch.ArtistId, cancellationToken);

            if (exists)
            {
                _db.MusicArtistWatches.Update(watch);
            }
            else
            {
                _db.MusicArtistWatches.Add(watch);
            }

            await _db.SaveChangesAsync(cancellationToken);

            _db.ChangeTracker.Clear();
        }

        public async Task<bool> SetEnabledAsync(int artistId, bool enabled, CancellationToken cancellationToken = default)
        {
            if (!await _db.Artists.AsNoTracking().AnyAsync(a => a.ArtistId == artistId, cancellationToken))
            {
                return false;
            }

            var watch = await _db.MusicArtistWatches.AsNoTracking().FirstOrDefaultAsync(w => w.ArtistId == artistId, cancellationToken)
                ?? new MusicArtistWatch { ArtistId = artistId };

            watch.Enabled = enabled;

            await SaveAsync(watch, cancellationToken);

            return true;
        }

        public Task<bool> RequestedAsync(string title, string artist, string link, CancellationToken cancellationToken = default)
        {
            var titlePattern = ContentRows.EscapeLike(title);
            var artistPattern = ContentRows.EscapeLike(artist);

            return _db.MusicRequests.AsNoTracking().AnyAsync(
                r => r.ResolvedUrl == link || r.Query == link
                    || (r.Title != null && r.Artist != null
                        && EF.Functions.ILike(r.Title, titlePattern, "\\") && EF.Functions.ILike(r.Artist, artistPattern, "\\")),
                cancellationToken);
        }

        public async Task<bool> AlbumKnownAsync(
            string title, string artist, string spotifyAlbumId, CancellationToken cancellationToken = default)
        {
            if (await _db.MusicRequests.AsNoTracking().AnyAsync(r => r.SpotifyAlbumId == spotifyAlbumId, cancellationToken))
            {
                return true;
            }

            var titlePattern = ContentRows.EscapeLike(title);
            var artistPattern = ContentRows.EscapeLike(artist);

            var inCatalog = await (
                from album in _db.Albums.AsNoTracking()
                join link in _db.AlbumArtists on album.AlbumId equals link.AlbumId
                join a in _db.Artists on link.ArtistId equals a.ArtistId
                where EF.Functions.ILike(album.Title, titlePattern, "\\") && EF.Functions.ILike(a.Name, artistPattern, "\\")
                select album.AlbumId).AnyAsync(cancellationToken)
                || await (
                    from single in _db.Singles.AsNoTracking()
                    join link in _db.SingleArtists on single.SingleId equals link.SingleId
                    join a in _db.Artists on link.ArtistId equals a.ArtistId
                    where EF.Functions.ILike(single.Title, titlePattern, "\\") && EF.Functions.ILike(a.Name, artistPattern, "\\")
                    select single.SingleId).AnyAsync(cancellationToken);

            return inCatalog || await _db.MusicRemovals.AsNoTracking().AnyAsync(
                r => EF.Functions.ILike(r.Title, titlePattern, "\\") && r.Artist != null && EF.Functions.ILike(r.Artist, artistPattern, "\\"),
                cancellationToken);
        }
    }
}

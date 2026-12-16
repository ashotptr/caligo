using Microsoft.EntityFrameworkCore;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Contents;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Infrastructure.Persistence;

namespace Caligo.Catalog.Infrastructure.Music
{
    public class SongFactsStore : ISongFactsStore
    {
        private readonly StreamingDbContext _db;

        public SongFactsStore(StreamingDbContext db)
        {
            _db = db;
        }

        public async Task<SongToCount?> NextSongAsync(DateTime checkedBefore, CancellationToken cancellationToken = default)
        {
            var next = await (
                from s in _db.Songs.AsNoTracking()
                join c in _db.Contents on s.ContentId equals c.ContentId
                join p in _db.SongPlays on s.SongId equals p.SongId into checks
                from p in checks.DefaultIfEmpty()
                where p == null || p.CheckedAt < checkedBefore
                orderby p == null ? 0 : 1, p.CheckedAt, s.SongId
                select new { s.SongId, c.Title }).FirstOrDefaultAsync(cancellationToken);

            if (next is null)
            {
                return null;
            }

            var artist = await (
                from link in _db.SongArtists.AsNoTracking()
                join a in _db.Artists on link.ArtistId equals a.ArtistId
                where link.SongId == next.SongId
                orderby link.Role == SongArtist.PrimaryRole ? 0 : 1, a.ArtistId
                select a.Name).FirstOrDefaultAsync(cancellationToken);

            return new SongToCount(next.SongId, artist ?? string.Empty, next.Title);
        }

        public async Task SavePlaysAsync(int songId, SongPlaysFound? plays, DateTime now, CancellationToken cancellationToken = default)
        {
            var row = await _db.SongPlays.FirstOrDefaultAsync(p => p.SongId == songId, cancellationToken);

            if (row is null)
            {
                if (!await _db.Songs.AnyAsync(s => s.SongId == songId, cancellationToken))
                {
                    return;
                }

                row = new SongPlays { SongId = songId };
                _db.SongPlays.Add(row);
            }

            if (plays is not null)
            {
                row.Plays = plays.Plays;
                row.Listeners = plays.Listeners;
                row.Source = plays.Source;
            }

            row.CheckedAt = now;

            await _db.SaveChangesAsync(cancellationToken);
        }

        public async Task<ReleaseToFind?> NextReleaseAsync(DateTime missingBefore, CancellationToken cancellationToken = default)
        {
            var album = await (
                from a in _db.Albums.AsNoTracking()
                join f in _db.ReleaseFacts.Where(f => f.Kind == ReleaseKinds.Album) on a.AlbumId equals f.ReleaseId into facts
                from f in facts.DefaultIfEmpty()
                where f == null || (!f.Found && f.CheckedAt < missingBefore)
                orderby f == null ? 0 : 1, a.AlbumId
                select new { a.AlbumId, a.Title }).FirstOrDefaultAsync(cancellationToken);

            if (album is not null)
            {
                var artist = await (
                    from link in _db.AlbumArtists.AsNoTracking()
                    join a in _db.Artists on link.ArtistId equals a.ArtistId
                    where link.AlbumId == album.AlbumId
                    orderby a.ArtistId
                    select a.Name).FirstOrDefaultAsync(cancellationToken);

                return new ReleaseToFind(
                    ReleaseKinds.Album, album.AlbumId, album.Title, artist,
                    await LinkAsync(r => r.AlbumId == album.AlbumId, cancellationToken));
            }

            var single = await (
                from s in _db.Singles.AsNoTracking()
                join f in _db.ReleaseFacts.Where(f => f.Kind == ReleaseKinds.Single) on s.SingleId equals f.ReleaseId into facts
                from f in facts.DefaultIfEmpty()
                where f == null || (!f.Found && f.CheckedAt < missingBefore)
                orderby f == null ? 0 : 1, s.SingleId
                select new { s.SingleId, s.Title }).FirstOrDefaultAsync(cancellationToken);

            if (single is null)
            {
                return null;
            }

            var singer = await (
                from link in _db.SingleArtists.AsNoTracking()
                join a in _db.Artists on link.ArtistId equals a.ArtistId
                where link.SingleId == single.SingleId
                orderby a.ArtistId
                select a.Name).FirstOrDefaultAsync(cancellationToken);

            return new ReleaseToFind(
                ReleaseKinds.Single, single.SingleId, single.Title, singer,
                await LinkAsync(r => r.SingleId == single.SingleId, cancellationToken));
        }

        public async Task SaveReleaseAsync(string kind, int id, DeezerAlbumFacts? facts, DateTime now, CancellationToken cancellationToken = default)
        {
            if (facts?.Released is { } released)
            {
                if (kind == ReleaseKinds.Single)
                {
                    await _db.Singles
                        .Where(s => s.SingleId == id && s.ReleaseDate == null)
                        .ExecuteUpdateAsync(set => set.SetProperty(s => s.ReleaseDate, released), cancellationToken);
                }
                else
                {
                    await _db.Albums
                        .Where(a => a.AlbumId == id && a.ReleaseDate == null)
                        .ExecuteUpdateAsync(set => set.SetProperty(a => a.ReleaseDate, released), cancellationToken);
                }
            }

            var row = await _db.ReleaseFacts.FirstOrDefaultAsync(f => f.Kind == kind && f.ReleaseId == id, cancellationToken);

            if (row is null)
            {
                row = new ReleaseFacts { Kind = kind, ReleaseId = id };
                _db.ReleaseFacts.Add(row);
            }

            row.Found = facts is not null && (facts.Released is not null || facts.Genres.Count > 0);
            row.CheckedAt = now;

            await _db.SaveChangesAsync(cancellationToken);
        }

        private async Task<string?> LinkAsync(
            System.Linq.Expressions.Expression<Func<MusicRequest, bool>> release, CancellationToken cancellationToken)
        {
            var links = await _db.MusicRequests.AsNoTracking()
                .Where(r => r.Status == MusicRequest.Published)
                .Where(release)
                .OrderByDescending(r => r.RequestId)
                .Select(r => new { r.Query, r.ResolvedUrl })
                .FirstOrDefaultAsync(cancellationToken);

            return links is null ? null : $"{links.Query} {links.ResolvedUrl}".Trim();
        }
    }
}

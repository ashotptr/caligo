using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Infrastructure.Engine;
using Caligo.Catalog.Infrastructure.Persistence;

namespace Caligo.Catalog.Infrastructure.Music
{
    public class ReleaseCreditStore : IReleaseCredits
    {
        private readonly StreamingDbContext _db;
        private readonly CatalogOptions _options;

        public ReleaseCreditStore(StreamingDbContext db, IOptions<CatalogOptions> options)
        {
            _db = db;
            _options = options.Value;
        }

        public async Task<ReleaseCredit?> FindAsync(string kind, int id, CancellationToken cancellationToken = default)
        {
            var cover = kind == MusicCreditService.Album
                ? await _db.Albums.AsNoTracking().Where(a => a.AlbumId == id).Select(a => new { a.CoverUri }).FirstOrDefaultAsync(cancellationToken)
                : await _db.Singles.AsNoTracking().Where(s => s.SingleId == id).Select(s => new { s.CoverUri }).FirstOrDefaultAsync(cancellationToken);

            if (cover is null)
            {
                return null;
            }

            var artists = kind == MusicCreditService.Album
                ? await (from link in _db.AlbumArtists
                         join a in _db.Artists on link.ArtistId equals a.ArtistId
                         where link.AlbumId == id
                         orderby a.ArtistId
                         select a.Name).ToListAsync(cancellationToken)
                : await (from link in _db.SingleArtists
                         join a in _db.Artists on link.ArtistId equals a.ArtistId
                         where link.SingleId == id
                         orderby a.ArtistId
                         select a.Name).ToListAsync(cancellationToken);

            return new ReleaseCredit(MixtapePaths.Folder(cover.CoverUri, _options.MixtapeUrlPrefix), artists);
        }

        public async Task SetAsync(string kind, int id, IReadOnlyList<string> artists, CancellationToken cancellationToken = default)
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

            var credited = new List<int>();

            foreach (var name in artists)
            {
                var artist = await FindArtistAsync(name, cancellationToken);

                if (artist is null)
                {
                    artist = new Artist { Name = name };
                    _db.Artists.Add(artist);
                    await _db.SaveChangesAsync(cancellationToken);
                }

                if (!credited.Contains(artist.ArtistId))
                {
                    credited.Add(artist.ArtistId);
                }
            }

            List<int> previous;
            List<int> songIds;

            if (kind == MusicCreditService.Album)
            {
                previous = await _db.AlbumArtists.Where(l => l.AlbumId == id).Select(l => l.ArtistId).ToListAsync(cancellationToken);
                await _db.AlbumArtists.Where(l => l.AlbumId == id && !credited.Contains(l.ArtistId)).ExecuteDeleteAsync(cancellationToken);
                _db.AlbumArtists.AddRange(credited.Except(previous).Select(artistId => new AlbumArtist { AlbumId = id, ArtistId = artistId }));
                songIds = await _db.AlbumSongs.Where(l => l.AlbumId == id).Select(l => l.SongId).ToListAsync(cancellationToken);
            }
            else
            {
                previous = await _db.SingleArtists.Where(l => l.SingleId == id).Select(l => l.ArtistId).ToListAsync(cancellationToken);
                await _db.SingleArtists.Where(l => l.SingleId == id && !credited.Contains(l.ArtistId)).ExecuteDeleteAsync(cancellationToken);
                _db.SingleArtists.AddRange(credited.Except(previous).Select(artistId => new SingleArtist { SingleId = id, ArtistId = artistId }));
                songIds = await _db.SingleSongs.Where(l => l.SingleId == id).Select(l => l.SongId).ToListAsync(cancellationToken);
            }

            var dropped = previous.Except(credited).ToList();

            await _db.SongArtists
                .Where(l => songIds.Contains(l.SongId) && dropped.Contains(l.ArtistId) && l.Role == SongArtist.PrimaryRole)
                .ExecuteDeleteAsync(cancellationToken);

            var linked = (await _db.SongArtists
                    .Where(l => songIds.Contains(l.SongId) && credited.Contains(l.ArtistId))
                    .Select(l => new { l.SongId, l.ArtistId })
                    .ToListAsync(cancellationToken))
                .Select(l => (l.SongId, l.ArtistId))
                .ToHashSet();

            foreach (var songId in songIds)
            {
                foreach (var artistId in credited.Where(artistId => !linked.Contains((songId, artistId))))
                {
                    _db.SongArtists.Add(new SongArtist { SongId = songId, ArtistId = artistId, Role = SongArtist.PrimaryRole });
                }
            }

            await _db.SaveChangesAsync(cancellationToken);

            await _db.Artists
                .Where(a => dropped.Contains(a.ArtistId)
                            && !_db.SongArtists.Any(l => l.ArtistId == a.ArtistId)
                            && !_db.AlbumArtists.Any(l => l.ArtistId == a.ArtistId)
                            && !_db.SingleArtists.Any(l => l.ArtistId == a.ArtistId))
                .ExecuteDeleteAsync(cancellationToken);

            await transaction.CommitAsync(cancellationToken);

            _db.ChangeTracker.Clear();
        }

        private Task<Artist?> FindArtistAsync(string name, CancellationToken cancellationToken)
        {
            var pattern = ContentRows.EscapeLike(name);

            return _db.Artists
                .Where(a => EF.Functions.ILike(a.Name, pattern, "\\"))
                .OrderBy(a => a.ArtistId)
                .FirstOrDefaultAsync(cancellationToken);
        }
    }
}

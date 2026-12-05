using Microsoft.EntityFrameworkCore;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Domain.Contents;
using Caligo.Catalog.Infrastructure.Persistence;

namespace Caligo.Catalog.Infrastructure.Music
{
    public class AlbumGenreStore : IAlbumGenreStore
    {
        private readonly StreamingDbContext _db;

        public AlbumGenreStore(StreamingDbContext db)
        {
            _db = db;
        }

        public async Task<bool> SetAsync(int albumId, string genre, bool tagged, CancellationToken cancellationToken = default)
        {
            if (!await _db.Albums.AnyAsync(a => a.AlbumId == albumId, cancellationToken))
            {
                return false;
            }

            var contentIds = await (
                from link in _db.AlbumSongs
                join song in _db.Songs on link.SongId equals song.SongId
                where link.AlbumId == albumId
                select song.ContentId).Distinct().ToListAsync(cancellationToken);

            var genreId = await GenreIdAsync(genre, tagged, cancellationToken);

            if (genreId is null || contentIds.Count == 0)
            {
                return true;
            }

            var existing = await _db.ContentGenres
                .Where(link => link.GenreId == genreId && contentIds.Contains(link.ContentId))
                .ToListAsync(cancellationToken);

            if (tagged)
            {
                var have = existing.Select(link => link.ContentId).ToHashSet();

                foreach (var contentId in contentIds.Where(id => !have.Contains(id)))
                {
                    _db.ContentGenres.Add(new ContentGenre { ContentId = contentId, GenreId = genreId.Value });
                }
            }
            else
            {
                _db.ContentGenres.RemoveRange(existing);
            }

            await _db.SaveChangesAsync(cancellationToken);

            return true;
        }

        private async Task<int?> GenreIdAsync(string name, bool create, CancellationToken cancellationToken)
        {
            var pattern = ContentRows.EscapeLike(name);

            var existing = await _db.Genres
                .Where(g => EF.Functions.ILike(g.Name, pattern, "\\"))
                .OrderBy(g => g.GenreId)
                .Select(g => (int?)g.GenreId)
                .FirstOrDefaultAsync(cancellationToken);

            if (existing is not null || !create)
            {
                return existing;
            }

            var genre = new Genre { Name = name };

            _db.Genres.Add(genre);

            await _db.SaveChangesAsync(cancellationToken);

            return genre.GenreId;
        }
    }
}

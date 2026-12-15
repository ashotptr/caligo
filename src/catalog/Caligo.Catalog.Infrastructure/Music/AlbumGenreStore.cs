using Microsoft.EntityFrameworkCore;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Contents;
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

            var contentIds = await ContentIdsAsync(ReleaseKinds.Album, albumId, cancellationToken);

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

        public async Task TagAsync(string kind, int id, IReadOnlyList<string> genres, CancellationToken cancellationToken = default)
        {
            var contentIds = await ContentIdsAsync(kind, id, cancellationToken);
            var names = genres
                .Select(name => name.Trim())
                .Where(name => name.Length is > 0 and <= Genre.MaxNameLength)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (contentIds.Count == 0 || names.Count == 0)
            {
                return;
            }

            foreach (var name in names)
            {
                var genreId = (await GenreIdAsync(name, true, cancellationToken))!.Value;
                var have = await _db.ContentGenres
                    .Where(link => link.GenreId == genreId && contentIds.Contains(link.ContentId))
                    .Select(link => link.ContentId)
                    .ToListAsync(cancellationToken);

                foreach (var contentId in contentIds.Except(have))
                {
                    _db.ContentGenres.Add(new ContentGenre { ContentId = contentId, GenreId = genreId });
                }
            }

            await _db.SaveChangesAsync(cancellationToken);
        }

        private Task<List<int>> ContentIdsAsync(string kind, int id, CancellationToken cancellationToken) =>
            kind == ReleaseKinds.Single
                ? (from link in _db.SingleSongs
                   join song in _db.Songs on link.SongId equals song.SongId
                   where link.SingleId == id
                   select song.ContentId).Distinct().ToListAsync(cancellationToken)
                : (from link in _db.AlbumSongs
                   join song in _db.Songs on link.SongId equals song.SongId
                   where link.AlbumId == id
                   select song.ContentId).Distinct().ToListAsync(cancellationToken);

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

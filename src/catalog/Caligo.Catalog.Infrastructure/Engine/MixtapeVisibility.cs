using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Contents;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Infrastructure.Persistence;

namespace Caligo.Catalog.Infrastructure.Engine
{
    public class MixtapeVisibility
    {
        private readonly StreamingDbContext _db;
        private readonly ICaligoEngine _engine;
        private readonly MixtapeVisibilityCache _cache;
        private readonly string _prefix;

        public MixtapeVisibility(
            StreamingDbContext db, ICaligoEngine engine, MixtapeVisibilityCache cache, IOptions<CatalogOptions> options)
        {
            _db = db;
            _engine = engine;
            _cache = cache;
            _prefix = options.Value.MixtapeUrlPrefix;
        }

        public async Task<HiddenMusic> HiddenForAsync(string? user, CancellationToken cancellationToken = default)
        {
            var sets = await RemovedAsync(cancellationToken);

            if (_engine.IsConfigured)
            {
                await AddPrivateAsync(user, sets, cancellationToken);
            }

            return await BuildAsync(sets, cancellationToken);
        }

        public async Task<HiddenMusic> RemovedOnlyAsync(CancellationToken cancellationToken = default) =>
            await BuildAsync(await RemovedAsync(cancellationToken), cancellationToken);

        private async Task<Sets> RemovedAsync(CancellationToken cancellationToken)
        {
            var sets = new Sets();

            var active = _db.MusicRemovals.AsNoTracking().Where(r => r.Status != MusicRemoval.Restored);

            var releases = await active.Select(r => new { r.AlbumId, r.SingleId }).ToListAsync(cancellationToken);

            if (releases.Count == 0)
            {
                return sets;
            }

            var items = await (
                from item in _db.MusicRemovalItems.AsNoTracking()
                join removal in active on item.RemovalId equals removal.RemovalId
                select new { item.SongId, item.ContentId }).ToListAsync(cancellationToken);

            foreach (var release in releases)
            {
                if (release.AlbumId is { } albumId)
                {
                    sets.Albums.Add(albumId);
                }

                if (release.SingleId is { } singleId)
                {
                    sets.Singles.Add(singleId);
                }
            }

            foreach (var item in items)
            {
                sets.Songs.Add(item.SongId);
                sets.Contents.Add(item.ContentId);
            }

            return sets;
        }

        private async Task AddPrivateAsync(string? user, Sets sets, CancellationToken cancellationToken)
        {
            var prefix = _prefix;

            var songs = await _db.Songs.AsNoTracking()
                .Where(s => s.AudioUri != null && s.AudioUri.StartsWith(prefix))
                .Select(s => new { s.SongId, s.ContentId, s.AudioUri })
                .ToListAsync(cancellationToken);

            var albums = await _db.Albums.AsNoTracking()
                .Where(a => a.CoverUri != null && a.CoverUri.StartsWith(prefix))
                .Select(a => new { a.AlbumId, a.CoverUri })
                .ToListAsync(cancellationToken);

            var singles = await _db.Singles.AsNoTracking()
                .Where(s => s.CoverUri != null && s.CoverUri.StartsWith(prefix))
                .Select(s => new { s.SingleId, s.CoverUri })
                .ToListAsync(cancellationToken);

            if (songs.Count == 0 && albums.Count == 0 && singles.Count == 0)
            {
                return;
            }

            var visible = await _cache.VisibleAsync(user, _engine, cancellationToken);

            bool Hidden(string? uri) => MixtapePaths.Folder(uri, prefix) is { } folder && !visible.Contains(folder);

            foreach (var song in songs.Where(s => Hidden(s.AudioUri)))
            {
                sets.Songs.Add(song.SongId);
                sets.Contents.Add(song.ContentId);
            }

            sets.Albums.UnionWith(albums.Where(a => Hidden(a.CoverUri)).Select(a => a.AlbumId));
            sets.Singles.UnionWith(singles.Where(s => Hidden(s.CoverUri)).Select(s => s.SingleId));
        }

        private async Task<HiddenMusic> BuildAsync(Sets sets, CancellationToken cancellationToken)
        {
            if (sets.IsEmpty)
            {
                return HiddenMusic.None;
            }

            if (sets.Songs.Count > 0)
            {
                var hiddenList = sets.Songs.ToList();

                var albumLinks = await _db.AlbumSongs.AsNoTracking()
                    .Where(link => _db.AlbumSongs.Any(other => other.AlbumId == link.AlbumId && hiddenList.Contains(other.SongId)))
                    .Select(link => new { link.AlbumId, link.SongId })
                    .ToListAsync(cancellationToken);

                foreach (var album in albumLinks.GroupBy(link => link.AlbumId))
                {
                    if (album.All(link => sets.Songs.Contains(link.SongId)))
                    {
                        sets.Albums.Add(album.Key);
                    }
                }

                var singleLinks = await _db.SingleSongs.AsNoTracking()
                    .Where(link => _db.SingleSongs.Any(other => other.SingleId == link.SingleId && hiddenList.Contains(other.SongId)))
                    .Select(link => new { link.SingleId, link.SongId })
                    .ToListAsync(cancellationToken);

                foreach (var single in singleLinks.GroupBy(link => link.SingleId))
                {
                    if (single.All(link => sets.Songs.Contains(link.SongId)))
                    {
                        sets.Singles.Add(single.Key);
                    }
                }
            }

            return new HiddenMusic(
                sets.Contents.ToArray(),
                sets.Songs.ToArray(),
                sets.Albums.ToArray(),
                sets.Singles.ToArray())
            {
                ArtistIds = await HiddenArtistsAsync(sets.Songs, sets.Albums, sets.Singles, cancellationToken)
            };
        }

        private async Task<IReadOnlyList<int>> HiddenArtistsAsync(
            HashSet<int> songs, HashSet<int> albums, HashSet<int> singles, CancellationToken cancellationToken)
        {
            var songList = songs.ToList();
            var albumList = albums.ToList();
            var singleList = singles.ToList();

            var candidates = await _db.SongArtists.Where(link => songList.Contains(link.SongId)).Select(link => link.ArtistId)
                .Union(_db.AlbumArtists.Where(link => albumList.Contains(link.AlbumId)).Select(link => link.ArtistId))
                .Union(_db.SingleArtists.Where(link => singleList.Contains(link.SingleId)).Select(link => link.ArtistId))
                .ToListAsync(cancellationToken);

            if (candidates.Count == 0)
            {
                return Array.Empty<int>();
            }

            var songLinks = await _db.SongArtists.AsNoTracking()
                .Where(link => candidates.Contains(link.ArtistId))
                .Select(link => new { link.ArtistId, link.SongId })
                .ToListAsync(cancellationToken);

            var albumLinks = await _db.AlbumArtists.AsNoTracking()
                .Where(link => candidates.Contains(link.ArtistId))
                .Select(link => new { link.ArtistId, link.AlbumId })
                .ToListAsync(cancellationToken);

            var singleLinks = await _db.SingleArtists.AsNoTracking()
                .Where(link => candidates.Contains(link.ArtistId))
                .Select(link => new { link.ArtistId, link.SingleId })
                .ToListAsync(cancellationToken);

            return HiddenMusic.ArtistsWithNothingVisible(
                songLinks.Select(link => (link.ArtistId, link.SongId)).ToList(),
                albumLinks.Select(link => (link.ArtistId, link.AlbumId)).ToList(),
                singleLinks.Select(link => (link.ArtistId, link.SingleId)).ToList(),
                songs,
                albums,
                singles);
        }

        private sealed class Sets
        {
            public HashSet<int> Contents { get; } = new();

            public HashSet<int> Songs { get; } = new();

            public HashSet<int> Albums { get; } = new();

            public HashSet<int> Singles { get; } = new();

            public bool IsEmpty => Contents.Count == 0 && Songs.Count == 0 && Albums.Count == 0 && Singles.Count == 0;
        }
    }
}

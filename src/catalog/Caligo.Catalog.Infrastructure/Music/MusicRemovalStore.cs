using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Domain.Activity;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Infrastructure.Engine;
using Caligo.Catalog.Infrastructure.Persistence;

namespace Caligo.Catalog.Infrastructure.Music
{
    public class MusicRemovalStore : IMusicRemovalStore
    {
        public const int ContentRemovedReason = 5;
        private const string FilesLock = "SELECT pg_advisory_lock(hashtext('caligo-music-files'))";
        private const string FilesUnlock = "SELECT pg_advisory_unlock(hashtext('caligo-music-files'))";

        private readonly StreamingDbContext _db;
        private readonly string _prefix;

        public MusicRemovalStore(StreamingDbContext db, IOptions<CatalogOptions> options)
        {
            _db = db;
            _prefix = options.Value.MixtapeUrlPrefix;
        }

        public async Task<ReleaseToRemove?> FindReleaseAsync(string kind, int id, CancellationToken cancellationToken = default)
        {
            string? title;
            string? cover;
            string? artist;
            List<(int SongId, int ContentId, string Title, string? AudioUri, bool Shared)> songs;

            if (kind == MusicRemoval.AlbumKind)
            {
                var album = await _db.Albums.AsNoTracking().FirstOrDefaultAsync(a => a.AlbumId == id, cancellationToken);

                if (album is null)
                {
                    return null;
                }

                (title, cover) = (album.Title, album.CoverUri);

                artist = await (
                    from link in _db.AlbumArtists.AsNoTracking()
                    join a in _db.Artists on link.ArtistId equals a.ArtistId
                    where link.AlbumId == id
                    orderby a.ArtistId
                    select a.Name).FirstOrDefaultAsync(cancellationToken);

                var rows = await (
                    from link in _db.AlbumSongs.AsNoTracking()
                    join s in _db.Songs on link.SongId equals s.SongId
                    join c in _db.Contents on s.ContentId equals c.ContentId
                    where link.AlbumId == id
                    orderby link.DiscNumber, link.TrackNumber, s.SongId
                    select new
                    {
                        s.SongId,
                        s.ContentId,
                        c.Title,
                        s.AudioUri,
                        Shared = _db.AlbumSongs.Any(other => other.SongId == s.SongId && other.AlbumId != id &&
                                     !_db.MusicRemovals.Any(r => r.AlbumId == other.AlbumId && r.Status != MusicRemoval.Restored))
                                 || _db.SingleSongs.Any(other => other.SongId == s.SongId &&
                                     !_db.MusicRemovals.Any(r => r.SingleId == other.SingleId && r.Status != MusicRemoval.Restored))
                    }).ToListAsync(cancellationToken);

                songs = rows.Select(r => (r.SongId, r.ContentId, r.Title, (string?)r.AudioUri, r.Shared)).ToList();
            }
            else
            {
                var single = await _db.Singles.AsNoTracking().FirstOrDefaultAsync(s => s.SingleId == id, cancellationToken);

                if (single is null)
                {
                    return null;
                }

                (title, cover) = (single.Title, single.CoverUri);

                artist = await (
                    from link in _db.SingleArtists.AsNoTracking()
                    join a in _db.Artists on link.ArtistId equals a.ArtistId
                    where link.SingleId == id
                    orderby a.ArtistId
                    select a.Name).FirstOrDefaultAsync(cancellationToken);

                var rows = await (
                    from link in _db.SingleSongs.AsNoTracking()
                    join s in _db.Songs on link.SongId equals s.SongId
                    join c in _db.Contents on s.ContentId equals c.ContentId
                    where link.SingleId == id
                    orderby link.TrackNumber, s.SongId
                    select new
                    {
                        s.SongId,
                        s.ContentId,
                        c.Title,
                        s.AudioUri,
                        Shared = _db.SingleSongs.Any(other => other.SongId == s.SongId && other.SingleId != id &&
                                     !_db.MusicRemovals.Any(r => r.SingleId == other.SingleId && r.Status != MusicRemoval.Restored))
                                 || _db.AlbumSongs.Any(other => other.SongId == s.SongId &&
                                     !_db.MusicRemovals.Any(r => r.AlbumId == other.AlbumId && r.Status != MusicRemoval.Restored))
                    }).ToListAsync(cancellationToken);

                songs = rows.Select(r => (r.SongId, r.ContentId, r.Title, (string?)r.AudioUri, r.Shared)).ToList();
            }

            var folder = MixtapePaths.Folder(cover, _prefix)
                ?? songs.Select(song => MixtapePaths.Folder(song.AudioUri, _prefix)).FirstOrDefault(found => found is not null);

            return folder is null
                ? null
                : new ReleaseToRemove(
                    kind,
                    id,
                    title,
                    artist,
                    folder,
                    songs.Select(song => new ReleaseSong(song.SongId, song.ContentId, song.Title, song.Shared)).ToList());
        }

        public Task<bool> IsRemovedAsync(string kind, int id, CancellationToken cancellationToken = default) =>
            kind == MusicRemoval.AlbumKind
                ? _db.MusicRemovals.AnyAsync(r => r.AlbumId == id && r.Status != MusicRemoval.Restored, cancellationToken)
                : _db.MusicRemovals.AnyAsync(r => r.SingleId == id && r.Status != MusicRemoval.Restored, cancellationToken);

        public async Task<RemovalCounts> CountsAsync(IReadOnlyCollection<int> contentIds, CancellationToken cancellationToken = default)
        {
            if (contentIds.Count == 0)
            {
                return new RemovalCounts(0, 0, 0, 0);
            }

            var ids = contentIds.ToList();

            return new RemovalCounts(
                await _db.WatchHistory.CountAsync(w => ids.Contains(w.ContentId), cancellationToken),
                await _db.Interactions.CountAsync(i => ids.Contains(i.ContentId) && i.Rating != null, cancellationToken),
                await _db.Comments.CountAsync(c => ids.Contains(c.ContentId), cancellationToken),
                await _db.CollectionTitles.CountAsync(t => ids.Contains(t.ContentId), cancellationToken));
        }

        public async Task<int?> StartAsync(
            MusicRemoval removal, IReadOnlyCollection<ReleaseSong> hidden, CancellationToken cancellationToken = default)
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

            _db.MusicRemovals.Add(removal);

            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                _db.ChangeTracker.Clear();

                return null;
            }

            _db.MusicRemovalItems.AddRange(hidden.Select(song => new MusicRemovalItem
            {
                RemovalId = removal.RemovalId,
                SongId = song.SongId,
                ContentId = song.ContentId
            }));

            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            _db.ChangeTracker.Clear();

            return removal.RemovalId;
        }

        public Task FinishAsync(
            int removalId, string status, string? message, string? archivedCover, CancellationToken cancellationToken = default) =>
            _db.MusicRemovals
                .Where(r => r.RemovalId == removalId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, status)
                    .SetProperty(r => r.Message, message)
                    .SetProperty(r => r.ArchivedCover, archivedCover), cancellationToken);

        public async Task<bool> MarkRetryingAsync(int removalId, CancellationToken cancellationToken = default) =>
            await _db.MusicRemovals
                .Where(r => r.RemovalId == removalId && r.Status == MusicRemoval.Failed)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.Status, MusicRemoval.Removing), cancellationToken) == 1;

        public async Task<int> NotifyListenersAsync(
            IReadOnlyCollection<int> contentIds, DateTime at, CancellationToken cancellationToken = default)
        {
            if (contentIds.Count == 0)
            {
                return 0;
            }

            var ids = contentIds.ToList();

            var watchers = _db.WatchHistory.Where(w => ids.Contains(w.ContentId)).Select(w => w.UserId);
            var raters = _db.Interactions.Where(i => ids.Contains(i.ContentId)).Select(i => i.UserId);
            var collectors =
                from title in _db.CollectionTitles
                join collection in _db.Collections on title.CollectionId equals collection.CollectionId
                join link in _db.BlogUsers on collection.IdentityId equals link.IdentityId
                where ids.Contains(title.ContentId)
                select link.UserId;

            var users = await watchers.Union(raters).Union(collectors).ToListAsync(cancellationToken);

            _db.Notifications.AddRange(users.Select(userId => new Notification
            {
                UserId = userId,
                ReasonId = ContentRemovedReason,
                NotificationDate = at
            }));

            await _db.SaveChangesAsync(cancellationToken);

            _db.ChangeTracker.Clear();

            return users.Count;
        }

        public async Task<IAsyncDisposable> LockFilesAsync(CancellationToken cancellationToken = default)
        {
            await _db.Database.OpenConnectionAsync(cancellationToken);
            await _db.Database.ExecuteSqlRawAsync(FilesLock, cancellationToken);

            return new FilesLease(_db);
        }

        public async Task<IReadOnlyList<MusicRemoval>> ListAsync(int limit, CancellationToken cancellationToken = default) =>
            await _db.MusicRemovals.AsNoTracking()
                .OrderByDescending(r => r.RemovedAt)
                .ThenByDescending(r => r.RemovalId)
                .Take(limit)
                .ToListAsync(cancellationToken);

        public Task<MusicRemoval?> GetAsync(int removalId, CancellationToken cancellationToken = default) =>
            _db.MusicRemovals.AsNoTracking().FirstOrDefaultAsync(r => r.RemovalId == removalId, cancellationToken);

        public async Task<IReadOnlyList<int>> ContentIdsAsync(int removalId, CancellationToken cancellationToken = default) =>
            await _db.MusicRemovalItems.AsNoTracking()
                .Where(item => item.RemovalId == removalId)
                .Select(item => item.ContentId)
                .ToListAsync(cancellationToken);

        public async Task<MusicRemoval?> FindActiveByQueryAsync(string query, CancellationToken cancellationToken = default)
        {
            var wanted = query.Trim().ToLowerInvariant();

            var active = await _db.MusicRemovals.AsNoTracking()
                .Where(r => r.Status != MusicRemoval.Restored)
                .OrderByDescending(r => r.RemovedAt)
                .ToListAsync(cancellationToken);

            return active.FirstOrDefault(r =>
                string.Equals(r.RestoreQuery(), wanted, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(r.Title, wanted, StringComparison.OrdinalIgnoreCase) ||
                (r.SourceUrl is { } url && string.Equals(url, wanted, StringComparison.OrdinalIgnoreCase)));
        }

        public Task<MusicRemoval?> FindActiveByFolderAsync(string folder, CancellationToken cancellationToken = default) =>
            _db.MusicRemovals.AsNoTracking()
                .Where(r => r.Folder == folder && r.Status != MusicRemoval.Restored)
                .OrderByDescending(r => r.RemovedAt)
                .FirstOrDefaultAsync(cancellationToken);

        public async Task<bool> SetStatusAsync(
            int removalId, string fromStatus, string toStatus, CancellationToken cancellationToken = default) =>
            await _db.MusicRemovals
                .Where(r => r.RemovalId == removalId && r.Status == fromStatus)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.Status, toStatus), cancellationToken) == 1;

        public Task MarkRestoredAsync(int removalId, string restoredBy, DateTime at, CancellationToken cancellationToken = default) =>
            _db.MusicRemovals
                .Where(r => r.RemovalId == removalId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, MusicRemoval.Restored)
                    .SetProperty(r => r.RestoredBy, restoredBy)
                    .SetProperty(r => r.RestoredAt, (DateTime?)at), cancellationToken);

        private sealed class FilesLease : IAsyncDisposable
        {
            private readonly StreamingDbContext _db;

            public FilesLease(StreamingDbContext db)
            {
                _db = db;
            }

            public async ValueTask DisposeAsync()
            {
                try
                {
                    await _db.Database.ExecuteSqlRawAsync(FilesUnlock);
                }
                finally
                {
                    await _db.Database.CloseConnectionAsync();
                }
            }
        }
    }
}

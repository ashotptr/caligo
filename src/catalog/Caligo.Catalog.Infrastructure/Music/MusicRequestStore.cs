using Microsoft.EntityFrameworkCore;
using Npgsql;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Contents;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Infrastructure.Persistence;

namespace Caligo.Catalog.Infrastructure.Music
{
    public class MusicRequestStore : IMusicRequestStore
    {
        public const string Abandoned = "The download stopped too many times.";

        private readonly StreamingDbContext _db;

        public MusicRequestStore(StreamingDbContext db)
        {
            _db = db;
        }

        public async Task<MusicRequest?> AddAsync(MusicRequest request, CancellationToken cancellationToken = default)
        {
            _db.MusicRequests.Add(request);

            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                _db.ChangeTracker.Clear();

                return null;
            }

            _db.ChangeTracker.Clear();

            return request;
        }

        public Task<MusicRequest?> FindActiveAsync(string query, string? spotifyAlbumId, CancellationToken cancellationToken = default)
        {
            var lowered = query.ToLowerInvariant();

            return _db.MusicRequests.AsNoTracking()
                .Where(r => (r.Status == MusicRequest.Queued || r.Status == MusicRequest.Fetching) &&
                            (r.Query.ToLower() == lowered || (spotifyAlbumId != null && r.SpotifyAlbumId == spotifyAlbumId)))
                .OrderBy(r => r.RequestId)
                .FirstOrDefaultAsync(cancellationToken);
        }

        public Task<MusicRequest?> GetAsync(int requestId, CancellationToken cancellationToken = default) =>
            _db.MusicRequests.AsNoTracking().FirstOrDefaultAsync(r => r.RequestId == requestId, cancellationToken);

        public async Task<IReadOnlyList<MusicRequest>> ListAsync(string? requestedBy, int limit, CancellationToken cancellationToken = default)
        {
            return await Of(requestedBy)
                .OrderBy(r => r.Status == MusicRequest.Fetching ? 0 : 1)
                .ThenByDescending(r => r.CreatedAt)
                .ThenByDescending(r => r.RequestId)
                .Take(limit)
                .ToListAsync(cancellationToken);
        }

        public async Task<IReadOnlyList<MusicRequestCount>> CountAsync(string? requestedBy, CancellationToken cancellationToken = default)
        {
            return await Of(requestedBy)
                .GroupBy(r => r.Status)
                .Select(group => new MusicRequestCount(group.Key, group.Count()))
                .ToListAsync(cancellationToken);
        }

        private IQueryable<MusicRequest> Of(string? requestedBy)
        {
            var requests = _db.MusicRequests.AsNoTracking();

            return requestedBy is null ? requests : requests.Where(r => r.RequestedBy == requestedBy);
        }

        public async Task<MusicRequest?> ClaimAsync(
            DateTime now, DateTime claimedUntil, short maxPriority, CancellationToken cancellationToken = default)
        {
            await _db.Database.ExecuteSqlAsync(
                $"""
                UPDATE streamingservice.musicrequest
                SET status = {MusicRequest.Failed}, claimed_until = NULL, progress = NULL, message = {Abandoned},
                    updated_at = {SqlValues.Timestamp(now)}
                WHERE status = {MusicRequest.Fetching}
                  AND (claimed_until IS NULL OR claimed_until < {SqlValues.Timestamp(now)})
                  AND attempts >= {MusicRequest.MaxAttempts}
                """,
                cancellationToken);

            var claimed = await _db.Database
                .SqlQuery<int>(
                    $"""
                    UPDATE streamingservice.musicrequest
                    SET status = {MusicRequest.Fetching},
                        claimed_until = {SqlValues.Timestamp(claimedUntil)},
                        attempts = attempts + 1,
                        progress = NULL,
                        updated_at = {SqlValues.Timestamp(now)}
                    WHERE request_id = (
                        SELECT request_id
                        FROM streamingservice.musicrequest
                        WHERE (status = {MusicRequest.Queued} AND priority <= {maxPriority} AND next_attempt_at <= {SqlValues.Timestamp(now)})
                           OR (status = {MusicRequest.Fetching} AND (claimed_until IS NULL OR claimed_until < {SqlValues.Timestamp(now)}))
                        ORDER BY priority, next_attempt_at, request_id
                        LIMIT 1
                        FOR UPDATE SKIP LOCKED)
                    RETURNING request_id AS "Value"
                    """)
                .ToListAsync(cancellationToken);

            return claimed.Count == 0 ? null : await GetAsync(claimed[0], cancellationToken);
        }

        public async Task<bool> ExtendAsync(int requestId, DateTime claimedUntil, CancellationToken cancellationToken = default) =>
            await _db.MusicRequests
                .Where(r => r.RequestId == requestId && r.Status == MusicRequest.Fetching)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.ClaimedUntil, (DateTime?)claimedUntil), cancellationToken) > 0;

        public async Task<bool> ResolveAsync(int requestId, SpotifyAlbum album, DateTime now, CancellationToken cancellationToken = default)
        {
            try
            {
                return await _db.MusicRequests
                    .Where(r => r.RequestId == requestId)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(r => r.ResolvedUrl, album.Url)
                        .SetProperty(r => r.SpotifyAlbumId, album.Id)
                        .SetProperty(r => r.Title, album.Name)
                        .SetProperty(r => r.Artist, album.Artist)
                        .SetProperty(r => r.UpdatedAt, now), cancellationToken) == 1;
            }
            catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return false;
            }
        }

        public async Task<bool> ResolveLinkAsync(
            int requestId, string url, string title, string artist, DateTime now, CancellationToken cancellationToken = default)
        {
            try
            {
                return await _db.MusicRequests
                    .Where(r => r.RequestId == requestId)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(r => r.ResolvedUrl, url)
                        .SetProperty(r => r.Title, title)
                        .SetProperty(r => r.Artist, artist)
                        .SetProperty(r => r.UpdatedAt, now), cancellationToken) == 1;
            }
            catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return false;
            }
        }

        public Task ProgressAsync(
            int requestId, FetchProgress progress, string log, DateTime now, CancellationToken cancellationToken = default) =>
            _db.MusicRequests
                .Where(r => r.RequestId == requestId && r.Status == MusicRequest.Fetching)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Progress, progress.Text)
                    .SetProperty(r => r.TracksExpected, r => progress.Expected ?? r.TracksExpected)
                    .SetProperty(r => r.TracksFetched, r => progress.Done ?? r.TracksFetched)
                    .SetProperty(r => r.Log, log)
                    .SetProperty(r => r.UpdatedAt, now), cancellationToken);

        public Task FinishAsync(
            int requestId, string status, string message, FetchOutcome? outcome, string? log, DateTime now,
            CancellationToken cancellationToken = default)
        {
            var folder = outcome?.Folder;
            int? expected = outcome?.Expected;
            int? fetched = outcome is null ? null : outcome.Fetched;

            return _db.MusicRequests
                .Where(r => r.RequestId == requestId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, status)
                    .SetProperty(r => r.Message, message)
                    .SetProperty(r => r.ClaimedUntil, (DateTime?)null)
                    .SetProperty(r => r.Progress, (string?)null)
                    .SetProperty(r => r.Folder, r => folder ?? r.Folder)
                    .SetProperty(r => r.TracksExpected, r => expected ?? r.TracksExpected)
                    .SetProperty(r => r.TracksFetched, r => fetched ?? r.TracksFetched)
                    .SetProperty(r => r.Log, r => log ?? r.Log)
                    .SetProperty(r => r.UpdatedAt, now), cancellationToken);
        }

        public Task RetryLaterAsync(
            int requestId, DateTime nextAttemptAt, string message, string? log, DateTime now, CancellationToken cancellationToken = default) =>
            _db.MusicRequests
                .Where(r => r.RequestId == requestId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, MusicRequest.Queued)
                    .SetProperty(r => r.NextAttemptAt, nextAttemptAt)
                    .SetProperty(r => r.Message, message)
                    .SetProperty(r => r.ClaimedUntil, (DateTime?)null)
                    .SetProperty(r => r.Progress, (string?)null)
                    .SetProperty(r => r.Log, r => log ?? r.Log)
                    .SetProperty(r => r.UpdatedAt, now), cancellationToken);

        public Task ReleaseAsync(int requestId, DateTime now, CancellationToken cancellationToken = default) =>
            _db.MusicRequests
                .Where(r => r.RequestId == requestId && r.Status == MusicRequest.Fetching)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, MusicRequest.Queued)
                    .SetProperty(r => r.Attempts, r => r.Attempts > 0 ? r.Attempts - 1 : 0)
                    .SetProperty(r => r.ClaimedUntil, (DateTime?)null)
                    .SetProperty(r => r.Progress, (string?)null)
                    .SetProperty(r => r.UpdatedAt, now), cancellationToken);

        public async Task<bool> CancelAsync(int requestId, DateTime now, CancellationToken cancellationToken = default) =>
            await _db.MusicRequests
                .Where(r => r.RequestId == requestId && r.Status == MusicRequest.Queued)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, MusicRequest.Cancelled)
                    .SetProperty(r => r.UpdatedAt, now), cancellationToken) == 1;

        public Task<int> DecideAsync(
            string folder, string fromStatus, string toStatus, string decidedBy, DateTime now, int? removalId,
            CancellationToken cancellationToken = default) =>
            _db.MusicRequests
                .Where(r => r.Folder == folder && r.Status == fromStatus)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, toStatus)
                    .SetProperty(r => r.DecidedBy, decidedBy)
                    .SetProperty(r => r.DecidedAt, (DateTime?)now)
                    .SetProperty(r => r.RemovalId, r => removalId ?? r.RemovalId)
                    .SetProperty(r => r.UpdatedAt, now), cancellationToken);

        public async Task<IReadOnlyList<AdderDto>> AddersAsync(CancellationToken cancellationToken = default)
        {
            var rows = await _db.MusicRequests.AsNoTracking()
                .Where(r => r.Status == MusicRequest.Published && (r.AlbumId != null || r.SingleId != null))
                .Select(r => new { r.RequestedBy, r.OwnerName, r.CreatedAt })
                .ToListAsync(cancellationToken);

            return rows
                .GroupBy(r => r.RequestedBy, StringComparer.Ordinal)
                .Select(group => new AdderDto(
                    group.Key,
                    group.Key == MusicRequest.Curator ? ReleaseAdded.CurationName : group.OrderByDescending(r => r.CreatedAt).First().OwnerName,
                    group.Count()))
                .OrderByDescending(adder => adder.Releases)
                .ThenBy(adder => adder.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public async Task<int> LinkPublishedAsync(string mixtapePrefix, CancellationToken cancellationToken = default)
        {
            var albums = await _db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE streamingservice.musicrequest r
                SET album_id = a.album_id
                FROM streamingservice.album a
                WHERE r.status = {MusicRequest.Published} AND r.album_id IS NULL AND r.single_id IS NULL AND r.folder IS NOT NULL
                  AND starts_with(a.cover_uri, {mixtapePrefix})
                  AND split_part(substr(a.cover_uri, length({mixtapePrefix}) + 1), '/', 1) = r.folder
                """, cancellationToken);

            var singles = await _db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE streamingservice.musicrequest r
                SET single_id = s.single_id
                FROM streamingservice.single s
                WHERE r.status = {MusicRequest.Published} AND r.album_id IS NULL AND r.single_id IS NULL AND r.folder IS NOT NULL
                  AND starts_with(s.cover_uri, {mixtapePrefix})
                  AND split_part(substr(s.cover_uri, length({mixtapePrefix}) + 1), '/', 1) = r.folder
                """, cancellationToken);

            return albums + singles;
        }

        public async Task<IReadOnlyDictionary<string, MusicRequest>> LatestByFolderAsync(
            IReadOnlyCollection<string> folders, CancellationToken cancellationToken = default)
        {
            if (folders.Count == 0)
            {
                return new Dictionary<string, MusicRequest>();
            }

            var wanted = folders.ToList();

            var rows = await _db.MusicRequests.AsNoTracking()
                .Where(r => r.Folder != null && wanted.Contains(r.Folder))
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync(cancellationToken);

            return rows
                .GroupBy(r => r.Folder!, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        }
    }
}

using Microsoft.EntityFrameworkCore;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Music;
using Caligo.Catalog.Infrastructure.Persistence;

namespace Caligo.Catalog.Infrastructure.Music
{
    public class MusicWorkerRow
    {
        public short WorkerId { get; set; } = 1;

        public bool Paused { get; set; }

        public int RunNowLeft { get; set; }

        public DateTime? RunNowUntil { get; set; }

        public DateTime? WindowStartedAt { get; set; }

        public int WindowUsed { get; set; }

        public DateTime? LastScanAt { get; set; }

        public string? LastScan { get; set; }

        public DateTime UpdatedAt { get; set; }
    }

    public class MusicWorkerStore : IMusicWorkerStore
    {
        private readonly StreamingDbContext _db;

        public MusicWorkerStore(StreamingDbContext db)
        {
            _db = db;
        }

        private IQueryable<MusicWorkerRow> Row => _db.MusicWorker.Where(w => w.WorkerId == 1);

        public async Task<WorkerState> GetAsync(CancellationToken cancellationToken = default)
        {
            var row = await _db.MusicWorker.AsNoTracking().FirstOrDefaultAsync(w => w.WorkerId == 1, cancellationToken)
                ?? new MusicWorkerRow();

            return new WorkerState(row.Paused, row.RunNowLeft, row.RunNowUntil, row.WindowStartedAt, row.WindowUsed, row.LastScanAt, row.LastScan);
        }

        public Task SetPausedAsync(bool paused, DateTime now, CancellationToken cancellationToken = default) =>
            Row.ExecuteUpdateAsync(set => set
                .SetProperty(w => w.Paused, paused)
                .SetProperty(w => w.UpdatedAt, now), cancellationToken);

        public Task SetRunNowAsync(int count, DateTime? until, DateTime now, CancellationToken cancellationToken = default) =>
            Row.ExecuteUpdateAsync(set => set
                .SetProperty(w => w.RunNowLeft, count)
                .SetProperty(w => w.RunNowUntil, until)
                .SetProperty(w => w.UpdatedAt, now), cancellationToken);

        public Task ConsumeAsync(bool runNow, DateTime? windowStart, DateTime now, CancellationToken cancellationToken = default) =>
            runNow
                ? Row.ExecuteUpdateAsync(set => set
                    .SetProperty(w => w.RunNowLeft, w => w.RunNowLeft > 0 ? w.RunNowLeft - 1 : 0)
                    .SetProperty(w => w.UpdatedAt, now), cancellationToken)
                : Row.ExecuteUpdateAsync(set => set
                    .SetProperty(w => w.WindowUsed, w => w.WindowStartedAt == windowStart ? w.WindowUsed + 1 : 1)
                    .SetProperty(w => w.WindowStartedAt, windowStart)
                    .SetProperty(w => w.UpdatedAt, now), cancellationToken);

        public Task SaveScanAsync(string result, DateTime now, CancellationToken cancellationToken = default) =>
            Row.ExecuteUpdateAsync(set => set
                .SetProperty(w => w.LastScan, result)
                .SetProperty(w => w.LastScanAt, (DateTime?)now)
                .SetProperty(w => w.UpdatedAt, now), cancellationToken);

        public async Task<IReadOnlyDictionary<short, int>> QueuedByPriorityAsync(CancellationToken cancellationToken = default) =>
            await _db.MusicRequests.AsNoTracking()
                .Where(r => r.Status == MusicRequest.Queued || r.Status == MusicRequest.Fetching)
                .GroupBy(r => r.Priority)
                .Select(group => new { Priority = group.Key, Count = group.Count() })
                .ToDictionaryAsync(row => row.Priority, row => row.Count, cancellationToken);
    }
}

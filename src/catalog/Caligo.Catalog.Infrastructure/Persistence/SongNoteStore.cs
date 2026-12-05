using Microsoft.EntityFrameworkCore;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Activity;
using Caligo.Catalog.Domain.Activity;

namespace Caligo.Catalog.Infrastructure.Persistence
{
    public class SongNoteStore : ISongNoteStore
    {
        private readonly StreamingDbContext _db;

        public SongNoteStore(StreamingDbContext db)
        {
            _db = db;
        }

        public Task<SongNoteDto?> GetAsync(int userId, int contentId, CancellationToken cancellationToken = default) =>
            _db.SongNotes.AsNoTracking()
                .Where(n => n.UserId == userId && n.ContentId == contentId)
                .Select(n => new SongNoteDto(n.Note, n.UpdatedAt))
                .FirstOrDefaultAsync(cancellationToken);

        public async Task<SongNoteDto> SaveAsync(
            int userId, int contentId, string note, DateTime at, CancellationToken cancellationToken = default)
        {
            var row = await _db.SongNotes.FirstOrDefaultAsync(n => n.UserId == userId && n.ContentId == contentId, cancellationToken);

            if (row is null)
            {
                row = new SongNote { UserId = userId, ContentId = contentId };
                _db.SongNotes.Add(row);
            }

            row.Note = note;
            row.UpdatedAt = at;

            await _db.SaveChangesAsync(cancellationToken);

            return new SongNoteDto(row.Note, row.UpdatedAt);
        }

        public async Task<bool> RemoveAsync(int userId, int contentId, CancellationToken cancellationToken = default) =>
            await _db.SongNotes
                .Where(n => n.UserId == userId && n.ContentId == contentId)
                .ExecuteDeleteAsync(cancellationToken) > 0;

        public async Task<bool> SetDescriptionAsync(int contentId, string? description, CancellationToken cancellationToken = default) =>
            await _db.Contents
                .Where(c => c.ContentId == contentId)
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.Description, description), cancellationToken) > 0;
    }
}

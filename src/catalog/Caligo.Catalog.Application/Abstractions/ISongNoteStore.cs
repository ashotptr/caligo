using Caligo.Catalog.Application.Activity;

namespace Caligo.Catalog.Application.Abstractions;

public interface ISongNoteStore
{
    Task<SongNoteDto?> GetAsync(int userId, int contentId, CancellationToken cancellationToken = default);

    Task<SongNoteDto> SaveAsync(int userId, int contentId, string note, DateTime at, CancellationToken cancellationToken = default);

    Task<bool> RemoveAsync(int userId, int contentId, CancellationToken cancellationToken = default);

    Task<bool> SetDescriptionAsync(int contentId, string? description, CancellationToken cancellationToken = default);
}

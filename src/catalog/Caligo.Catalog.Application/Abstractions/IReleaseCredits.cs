namespace Caligo.Catalog.Application.Abstractions;

public record ReleaseCredit(string? Folder, IReadOnlyList<string> Artists);

public interface IReleaseCredits
{
    Task<ReleaseCredit?> FindAsync(string kind, int id, CancellationToken cancellationToken = default);

    Task SetAsync(string kind, int id, IReadOnlyList<string> artists, CancellationToken cancellationToken = default);
}

namespace Caligo.Catalog.Application.Abstractions;

public sealed record RecentRelease(string Kind, int Id, string Title, IReadOnlyList<string> Artists);

public interface IRecentMusic
{
    Task<IReadOnlyList<RecentRelease>> PublishedAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default);

    Task<IReadOnlySet<int>> HiddenArtistsAsync(CancellationToken cancellationToken = default);
}

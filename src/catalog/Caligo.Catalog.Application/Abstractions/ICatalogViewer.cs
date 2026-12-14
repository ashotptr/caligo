using Caligo.Catalog.Application.Contents;

namespace Caligo.Catalog.Application.Abstractions;

public interface ICatalogViewer
{
    string? UserName { get; }

    bool IsAdministrator { get; }

    Task<IReadOnlySet<string>> CuratorIdsAsync(CancellationToken cancellationToken = default);

    Task<HiddenMusic> HiddenAsync(CancellationToken cancellationToken = default);

    Task<HiddenMusic> PublicHiddenAsync(CancellationToken cancellationToken = default);
}

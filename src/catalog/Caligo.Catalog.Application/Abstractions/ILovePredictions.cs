using Caligo.Catalog.Application.Activity;

namespace Caligo.Catalog.Application.Abstractions;

public interface ILovePredictions
{
    Task<IReadOnlyList<LovePick>> ForUserAsync(int userId, CancellationToken cancellationToken = default);
}

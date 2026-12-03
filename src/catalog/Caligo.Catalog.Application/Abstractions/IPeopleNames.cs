namespace Caligo.Catalog.Application.Abstractions;

public interface IPeopleNames
{
    Task<IReadOnlyDictionary<string, string>> ByIdentityAsync(
        IReadOnlyCollection<string> identityIds, CancellationToken cancellationToken = default);
}

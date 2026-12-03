using Microsoft.Extensions.Options;
using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Infrastructure;
using Caligo.Posts.Application.Abstractions;

namespace Caligo.Api.Composition;

public class CatalogAuthorNames : IAuthorNames
{
    private static readonly IReadOnlyDictionary<string, string> NoNames = new Dictionary<string, string>();

    private readonly IPeopleNames _people;
    private readonly CatalogOptions _options;

    public CatalogAuthorNames(IPeopleNames people, IOptions<CatalogOptions> options)
    {
        _people = people;
        _options = options.Value;
    }

    public Task<IReadOnlyDictionary<string, string>> GetAsync(
        IReadOnlyCollection<string> authorIds, CancellationToken cancellationToken = default) =>
        _options.Enabled
            ? _people.ByIdentityAsync(authorIds, cancellationToken)
            : Task.FromResult(NoNames);
}

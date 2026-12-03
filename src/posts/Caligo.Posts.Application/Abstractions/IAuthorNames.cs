namespace Caligo.Posts.Application.Abstractions;

public interface IAuthorNames
{
    Task<IReadOnlyDictionary<string, string>> GetAsync(
        IReadOnlyCollection<string> authorIds, CancellationToken cancellationToken = default);
}

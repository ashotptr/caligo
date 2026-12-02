namespace Caligo.Catalog.Application.Abstractions;

public interface ISiteContext
{
    Task<string?> ForQuestionAsync(string question, CancellationToken cancellationToken = default);
}

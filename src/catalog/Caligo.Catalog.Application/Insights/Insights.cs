using Caligo.Catalog.Application.Abstractions;
using Caligo.SharedKernel;

namespace Caligo.Catalog.Application.Insights;

public record PopularContentDto(int ContentId, string Title, long TotalViews);

public record EngagingContentDto(
    int ContentId, string Title, long TotalViews, long TotalInteractions, long CommentsLeft, decimal? EngagementRatio);

public record ActiveUserDto(int UserId, string? FullName, long TotalViews, long TotalInteractions, long CommentsLeft);

public record SavedQueryDto(int Number, string Title);

public record QueryResultDto(int Number, string Title, List<string> Columns, List<List<object?>> Rows);

public interface IInsights
{
    Task<IReadOnlyList<PopularContentDto>> GetPopularAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EngagingContentDto>> GetEngagingAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ActiveUserDto>> GetActiveUsersAsync(CancellationToken cancellationToken = default);

    IReadOnlyList<SavedQueryDto> Queries { get; }

    Task<QueryResultDto?> RunQueryAsync(int number, CancellationToken cancellationToken = default);
}

public class InsightsService
{
    private readonly IInsights _insights;
    private readonly ICatalogViewer _viewer;

    public InsightsService(IInsights insights, ICatalogViewer viewer)
    {
        _insights = insights;
        _viewer = viewer;
    }

    public async Task<IReadOnlyList<PopularContentDto>> GetPopularAsync(CancellationToken cancellationToken = default) =>
        await VisibleAsync(await _insights.GetPopularAsync(cancellationToken), row => row.ContentId, cancellationToken);

    public async Task<IReadOnlyList<EngagingContentDto>> GetEngagingAsync(CancellationToken cancellationToken = default) =>
        await VisibleAsync(await _insights.GetEngagingAsync(cancellationToken), row => row.ContentId, cancellationToken);

    private async Task<IReadOnlyList<T>> VisibleAsync<T>(
        IReadOnlyList<T> rows, Func<T, int> contentId, CancellationToken cancellationToken)
    {
        var hidden = (await _viewer.HiddenAsync(cancellationToken)).ContentIds.ToHashSet();

        return hidden.Count == 0 ? rows : rows.Where(row => !hidden.Contains(contentId(row))).ToList();
    }

    public Task<IReadOnlyList<ActiveUserDto>> GetActiveUsersAsync(CancellationToken cancellationToken = default) =>
        _insights.GetActiveUsersAsync(cancellationToken);

    public IReadOnlyList<SavedQueryDto> Queries => _insights.Queries;

    public async Task<Result<QueryResultDto>> RunQueryAsync(int number, CancellationToken cancellationToken = default)
    {
        var result = await _insights.RunQueryAsync(number, cancellationToken);

        return result is null ? Result<QueryResultDto>.NotFound() : Result<QueryResultDto>.Ok(result);
    }
}

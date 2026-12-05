using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Accounts;
using Caligo.SharedKernel;

namespace Caligo.Catalog.Application.Activity;

public class LoveService
{
    public const int Shown = 10;
    public const int RecentlyHeard = 100;

    private readonly ICatalogReader _catalog;
    private readonly IStreamingAccounts _accounts;
    private readonly IActivityStore _activity;
    private readonly ILovePredictions _love;

    public LoveService(ICatalogReader catalog, IStreamingAccounts accounts, IActivityStore activity, ILovePredictions love)
    {
        _catalog = catalog;
        _accounts = accounts;
        _activity = activity;
        _love = love;
    }

    public async Task<Result<IReadOnlyList<LoveDto>>> GetAsync(Caller caller, CancellationToken cancellationToken = default)
    {
        if (!caller.IsAuthenticated)
        {
            return Result<IReadOnlyList<LoveDto>>.Unauthorized();
        }

        var userId = await _accounts.FindUserIdAsync(caller.UserId!, cancellationToken);

        if (userId is null)
        {
            return Result<IReadOnlyList<LoveDto>>.Conflict(StreamingAccountService.ProfileRequired);
        }

        var picks = await _love.ForUserAsync(userId.Value, cancellationToken);

        if (picks.Count == 0)
        {
            return Result<IReadOnlyList<LoveDto>>.Ok(Array.Empty<LoveDto>());
        }

        var heard = (await _activity.GetHistoryAsync(userId.Value, RecentlyHeard, cancellationToken))
            .Select(watch => watch.ContentId)
            .ToHashSet();
        var titles = await _catalog.GetTitlesAsync(picks.Select(pick => pick.ContentId).Distinct().ToList(), cancellationToken);

        IReadOnlyList<LoveDto> shown = picks
            .Where(pick => !heard.Contains(pick.ContentId) && titles.ContainsKey(pick.ContentId))
            .DistinctBy(pick => pick.ContentId)
            .Take(Shown)
            .Select(pick => new LoveDto(pick.ContentId, titles[pick.ContentId], pick.Reason))
            .ToList();

        return Result<IReadOnlyList<LoveDto>>.Ok(shown);
    }
}

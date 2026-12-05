using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Music;
using Caligo.SharedKernel;

namespace Caligo.Api.MachineLearning;

public class MusicSuggestions
{
    public const string Queued = "queued";
    public const string Dismissed = "dismissed";
    private const string CuratorsOnly = "ACCESS DENIED: CURATORS ONLY";
    private const string TryLater = "This can't be done right now. Try again later.";

    private readonly MachineLearningClient _ml;
    private readonly MusicRequestService _requests;

    public MusicSuggestions(MachineLearningClient ml, MusicRequestService requests)
    {
        _ml = ml;
        _requests = requests;
    }

    public static string QueryFor(MusicSuggestion suggestion)
    {
        var query = $"{suggestion.Artist.Trim()} - {suggestion.Title.Trim()}";

        return query.Length > MusicRequest.MaxQueryLength ? query[..MusicRequest.MaxQueryLength] : query;
    }

    public async Task<Result<IReadOnlyList<MusicSuggestion>>> ListAsync(Caller caller, CancellationToken cancellationToken = default) =>
        MusicRights.CanAdd(caller)
            ? Result<IReadOnlyList<MusicSuggestion>>.Ok(await _ml.SuggestionsAsync(cancellationToken))
            : Result<IReadOnlyList<MusicSuggestion>>.Forbidden(CuratorsOnly);

    public async Task<Result<MusicRequestDto>> QueueAsync(
        int suggestionId, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanAdd(caller))
        {
            return Result<MusicRequestDto>.Forbidden(CuratorsOnly);
        }

        try
        {
            if (await _ml.SuggestionAsync(suggestionId, cancellationToken) is not { } suggestion)
            {
                return Result<MusicRequestDto>.NotFound();
            }

            var queued = await _requests.EnqueueAsync(new AddMusicCommand(QueryFor(suggestion)), caller, cancellationToken);

            if (queued.IsSuccess)
            {
                await _ml.DecideSuggestionAsync(suggestionId, Queued, cancellationToken);
            }

            return queued;
        }
        catch (Exception exception) when (
            exception is HttpRequestException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return Result<MusicRequestDto>.Unavailable(TryLater);
        }
    }

    public async Task<Result> DismissAsync(int suggestionId, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanAdd(caller))
        {
            return Result.Forbidden(CuratorsOnly);
        }

        try
        {
            return await _ml.DecideSuggestionAsync(suggestionId, Dismissed, cancellationToken)
                ? Result.Ok()
                : Result.NotFound();
        }
        catch (Exception exception) when (
            exception is HttpRequestException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return Result.Unavailable(TryLater);
        }
    }
}

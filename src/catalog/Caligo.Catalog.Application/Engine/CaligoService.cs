using System.Text.RegularExpressions;
using Caligo.Catalog.Application.Abstractions;
using Caligo.SharedKernel;

namespace Caligo.Catalog.Application.Engine;

public partial class CaligoService
{
    public const int MaxQueryLength = 500;

    private readonly ICaligoEngine _engine;
    private readonly ICatalogViewer _viewer;
    private readonly IMixtapeLookup _mixtape;
    private readonly ISiteContext? _context;

    public CaligoService(
        ICaligoEngine engine, ICatalogViewer viewer, IMixtapeLookup mixtape, ISiteContext? context = null)
    {
        _engine = engine;
        _viewer = viewer;
        _mixtape = mixtape;
        _context = context;
    }

    public async Task<Result<RadioQueueResult>> QueueAsync(
        QueueTrackCommand command, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!_engine.IsConfigured)
        {
            return Result<RadioQueueResult>.Unavailable("Caligo isn't connected here.");
        }

        var hidden = await _viewer.PublicHiddenAsync(cancellationToken);

        if (hidden.ContentIds.Contains(command.ContentId) ||
            await _mixtape.TrackAsync(command.ContentId, cancellationToken) is not { } track)
        {
            return Result<RadioQueueResult>.NotFound("Only songs from the Thesaurarium's albums can go to the live radio.");
        }

        var result = await _engine.QueueToRadioAsync(
            new RadioQueueRequest($"{track.Folder}/{track.File}", track.Artist, track.Album, track.Title),
            cancellationToken);

        return Result<RadioQueueResult>.Ok(result);
    }

    public async Task<Result<AskAnswer>> AskAsync(
        AskCommand command, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!_engine.IsConfigured)
        {
            return Result<AskAnswer>.Unavailable("Caligo isn't connected here.");
        }

        var query = command.Query?.Trim();

        if (string.IsNullOrEmpty(query) || query.Length > MaxQueryLength)
        {
            return Result<AskAnswer>.Invalid($"Ask something of up to {MaxQueryLength} characters.");
        }

        string session;

        if (caller.UserId is { } userId)
        {
            session = "user-" + userId;
        }
        else if (command.SessionId is { } browser && BrowserSession().IsMatch(browser))
        {
            session = browser;
        }
        else
        {
            return Result<AskAnswer>.Invalid("Send the session id this browser uses for the Omniscient AI.");
        }

        var context = _context is null ? null : await _context.ForQuestionAsync(query, cancellationToken);
        var answer = await _engine.AskAsync(session, context is null ? query : $"{query}\n\n{context}", cancellationToken);

        return answer is null ? Result<AskAnswer>.Unavailable("Connection Failed") : Result<AskAnswer>.Ok(answer);
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex BrowserSession();
}

using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Accounts;
using Caligo.Catalog.Application.Contents;
using Caligo.Catalog.Application.Music;
using Caligo.Catalog.Domain.Activity;
using Caligo.Catalog.Domain.Contents;
using Caligo.SharedKernel;

namespace Caligo.Catalog.Application.Activity;

public class SongNotesService
{
    public const int MomentLimit = 200;

    private readonly ICatalogReader _catalog;
    private readonly IStreamingAccounts _accounts;
    private readonly ISongNoteStore _notes;
    private readonly TimeProvider _time;

    public SongNotesService(ICatalogReader catalog, IStreamingAccounts accounts, ISongNoteStore notes, TimeProvider time)
    {
        _catalog = catalog;
        _accounts = accounts;
        _notes = notes;
        _time = time;
    }

    public async Task<Result<SongNoteDto>> GetNoteAsync(int contentId, Caller caller, CancellationToken cancellationToken = default)
    {
        var who = await ResolveAsync(caller, contentId, cancellationToken);

        if (who.Failure is { } failure)
        {
            return new Result<SongNoteDto>(failure.Status, default, failure.Error);
        }

        var note = await _notes.GetAsync(who.UserId, contentId, cancellationToken);

        return note is null ? Result<SongNoteDto>.NotFound() : Result<SongNoteDto>.Ok(note);
    }

    public async Task<Result<SongNoteDto>> SaveNoteAsync(
        int contentId, string? text, Caller caller, CancellationToken cancellationToken = default)
    {
        var problem = SongNote.Validate(text);

        if (problem is not null)
        {
            return Result<SongNoteDto>.Invalid(problem);
        }

        var who = await ResolveAsync(caller, contentId, cancellationToken);

        if (who.Failure is { } failure)
        {
            return new Result<SongNoteDto>(failure.Status, default, failure.Error);
        }

        var now = DateTime.SpecifyKind(_time.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified);

        return Result<SongNoteDto>.Ok(await _notes.SaveAsync(who.UserId, contentId, text!.Trim(), now, cancellationToken));
    }

    public async Task<Result> RemoveNoteAsync(int contentId, Caller caller, CancellationToken cancellationToken = default)
    {
        var who = await ResolveAsync(caller, contentId, cancellationToken);

        if (who.Failure is { } failure)
        {
            return failure;
        }

        return await _notes.RemoveAsync(who.UserId, contentId, cancellationToken) ? Result.Ok() : Result.NotFound();
    }

    public async Task<Result> SetDescriptionAsync(
        int contentId, string? description, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanAdd(caller))
        {
            return Result.Forbidden();
        }

        var text = string.IsNullOrWhiteSpace(description) ? null : description.Trim();

        if (text is { Length: > Content.MaxDescriptionLength })
        {
            return Result.Invalid($"It can be at most {Content.MaxDescriptionLength} characters.");
        }

        return await _notes.SetDescriptionAsync(contentId, text, cancellationToken) ? Result.Ok() : Result.NotFound();
    }

    public async Task<Result<IReadOnlyList<MomentDto>>> GetMomentsAsync(int contentId, CancellationToken cancellationToken = default) =>
        Result<IReadOnlyList<MomentDto>>.Ok(await _catalog.GetMomentsAsync(contentId, MomentLimit, cancellationToken));

    private async Task<(int UserId, Result? Failure)> ResolveAsync(Caller caller, int contentId, CancellationToken cancellationToken)
    {
        if (!caller.IsAuthenticated)
        {
            return (0, Result.Unauthorized());
        }

        if (!await _catalog.ContentExistsAsync(contentId, cancellationToken))
        {
            return (0, Result.NotFound());
        }

        var userId = await _accounts.FindUserIdAsync(caller.UserId!, cancellationToken);

        return userId is null
            ? (0, Result.Conflict(StreamingAccountService.ProfileRequired))
            : (userId.Value, null);
    }
}

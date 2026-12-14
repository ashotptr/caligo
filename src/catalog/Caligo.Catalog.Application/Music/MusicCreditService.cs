using Caligo.Catalog.Application.Abstractions;
using Caligo.Catalog.Application.Engine;
using Caligo.SharedKernel;

namespace Caligo.Catalog.Application.Music;

public class MusicCreditService
{
    public const string Album = "album";
    public const string Single = "single";
    public const int MaxArtists = 10;
    public const int MaxNameLength = 100;

    private readonly IReleaseCredits _credits;
    private readonly ICaligoEngine _engine;

    public MusicCreditService(IReleaseCredits credits, ICaligoEngine engine)
    {
        _credits = credits;
        _engine = engine;
    }

    public static IReadOnlyList<string> Names(IEnumerable<string?>? artists) =>
        (artists ?? Enumerable.Empty<string?>())
            .Select(name => (name ?? string.Empty).Trim())
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public async Task<Result> SetAsync(
        string kind, int id, IEnumerable<string?>? artists, Caller caller, CancellationToken cancellationToken = default)
    {
        if (!MusicRights.CanRemove(caller))
        {
            return Result.Forbidden();
        }

        if (kind is not (Album or Single))
        {
            return Result.NotFound();
        }

        var names = Names(artists);

        if (names.Count == 0 || names.Count > MaxArtists)
        {
            return Result.Invalid($"Give between 1 and {MaxArtists} artists.");
        }

        if (names.Any(name => name.Length > MaxNameLength || name.Contains(MusicArtists.Separator, StringComparison.Ordinal)))
        {
            return Result.Invalid($"An artist's name can be at most {MaxNameLength} characters.");
        }

        var release = await _credits.FindAsync(kind, id, cancellationToken);

        if (release is null)
        {
            return Result.NotFound();
        }

        if (release.Folder is null)
        {
            return Result.Conflict($"The artists of this {kind} can't be changed.");
        }

        if (_engine.IsConfigured)
        {
            string? error = null;
            var done = false;

            await foreach (var line in _engine.MusicAdminAsync(
                               new MusicAdminRequest("credit", release.Folder, Artists: names), cancellationToken))
            {
                if (line.StartsWith("ERROR", StringComparison.Ordinal))
                {
                    error = line["ERROR".Length..].TrimStart(':').Trim();
                }
                else if (line.StartsWith("SUCCESS", StringComparison.Ordinal))
                {
                    done = true;
                }
            }

            if (!done)
            {
                return Result.Conflict(string.IsNullOrWhiteSpace(error) ? $"Could not change the {kind}'s artists." : error);
            }
        }

        await _credits.SetAsync(kind, id, names, CancellationToken.None);

        return Result.Ok();
    }
}

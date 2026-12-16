using System.Net.Sockets;
using System.Text.RegularExpressions;
using Caligo.Catalog.Application.Abstractions;

namespace Caligo.Catalog.Application.Music;

public sealed partial class SongFacts
{
    public static readonly TimeSpan PlaysFor = TimeSpan.FromDays(7);
    public static readonly TimeSpan MissingFor = TimeSpan.FromDays(30);
    public static readonly TimeSpan FirstRetry = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan LastRetry = TimeSpan.FromMinutes(30);

    private readonly ISongFactsStore _store;
    private readonly ISongPlaysSource _plays;
    private readonly IDeezerCatalog _deezer;
    private readonly IAlbumGenreStore _genres;
    private readonly TimeProvider _time;

    public SongFacts(ISongFactsStore store, ISongPlaysSource plays, IDeezerCatalog deezer, IAlbumGenreStore genres, TimeProvider time)
    {
        _store = store;
        _plays = plays;
        _deezer = deezer;
        _genres = genres;
        _time = time;
    }

    public async Task<bool> CountPlaysAsync(CancellationToken cancellationToken = default)
    {
        if (!_plays.Ready)
        {
            return false;
        }

        var song = await _store.NextSongAsync(Now() - PlaysFor, cancellationToken);

        if (song is null)
        {
            return false;
        }

        SongPlaysFound? found = null;

        try
        {
            if (song.Artist.Length > 0 && song.Title.Length > 0)
            {
                found = await _plays.PlaysAsync(song.Artist, song.Title, cancellationToken);

                var plain = Plain(song.Title);

                if (found is null && plain.Length > 0 && plain != song.Title)
                {
                    found = await _plays.PlaysAsync(song.Artist, plain, cancellationToken);
                }
            }
        }
        catch (Exception ex) when (ex is not MusicSourceBusyException and not OperationCanceledException && !Unreachable(ex))
        {
            await _store.SavePlaysAsync(song.SongId, null, Now(), cancellationToken);
            throw;
        }

        await _store.SavePlaysAsync(song.SongId, found, Now(), cancellationToken);

        return true;
    }

    public async Task<bool> FindFactsAsync(CancellationToken cancellationToken = default)
    {
        var release = await _store.NextReleaseAsync(Now() - MissingFor, cancellationToken);

        if (release is null)
        {
            return false;
        }

        DeezerAlbumFacts? facts;

        try
        {
            var id = DeezerAlbumId(release.Link);

            if (id is null && !string.IsNullOrWhiteSpace(release.Artist))
            {
                var album = await _deezer.FindAlbumAsync(release.Artist, release.Title, cancellationToken);

                id = album is not null && SameTitle(album.Name, release.Title) ? album.Id : null;
            }

            facts = id is null ? null : await _deezer.AlbumFactsAsync(id, cancellationToken);
        }
        catch (Exception ex) when (ex is not MusicSourceBusyException and not OperationCanceledException && !Unreachable(ex))
        {
            await _store.SaveReleaseAsync(release.Kind, release.Id, null, Now(), cancellationToken);
            throw;
        }

        await _store.SaveReleaseAsync(release.Kind, release.Id, facts, Now(), cancellationToken);

        if (facts is { Genres.Count: > 0 })
        {
            await _genres.TagAsync(release.Kind, release.Id, facts.Genres, cancellationToken);
        }

        return true;
    }

    public static bool Unreachable(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: not null } => false,
        HttpRequestException { HttpRequestError: not HttpRequestError.Unknown } => true,
        TaskCanceledException { InnerException: TimeoutException } => true,
        IOException or SocketException => true,
        _ => ex.InnerException is { } inner && Unreachable(inner),
    };

    public static TimeSpan RetryIn(int blips) =>
        TimeSpan.FromTicks(Math.Min(FirstRetry.Ticks << Math.Clamp(blips, 0, 5), LastRetry.Ticks));

    public static string Plain(string title) => TitleEnd().Split(title, 2)[0].Trim();

    public static string? DeezerAlbumId(string? link)
    {
        var match = link is null ? null : DeezerAlbum().Match(link);

        return match is { Success: true } ? match.Groups[1].Value : null;
    }

    private static bool SameTitle(string found, string wanted) =>
        Letters(found) == Letters(wanted) || Letters(Plain(found)) == Letters(Plain(wanted));

    private static string Letters(string text) =>
        string.Concat(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));

    private DateTime Now() => DateTime.SpecifyKind(_time.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified);

    [GeneratedRegex(@"\s+[-–(\[/]|,?\s+(?:feat|ft)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TitleEnd();

    [GeneratedRegex(@"deezer\.com/(?:[a-z]{2}(?:-[a-z]{2})?/)?album/([0-9]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeezerAlbum();
}

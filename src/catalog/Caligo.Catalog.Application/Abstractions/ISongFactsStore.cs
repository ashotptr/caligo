namespace Caligo.Catalog.Application.Abstractions;

public sealed record SongToCount(int SongId, string Artist, string Title);

public sealed record ReleaseToFind(string Kind, int Id, string Title, string? Artist, string? Link);

public sealed record SongPlaysFound(long Plays, long Listeners, string Source);

public sealed record DeezerAlbumFacts(DateOnly? Released, IReadOnlyList<string> Genres);

public interface ISongPlaysSource
{
    bool Ready { get; }

    Task<SongPlaysFound?> PlaysAsync(string artist, string title, CancellationToken cancellationToken = default);
}

public interface ISongFactsStore
{
    Task<SongToCount?> NextSongAsync(DateTime checkedBefore, CancellationToken cancellationToken = default);

    Task SavePlaysAsync(int songId, SongPlaysFound? plays, DateTime now, CancellationToken cancellationToken = default);

    Task<ReleaseToFind?> NextReleaseAsync(DateTime missingBefore, CancellationToken cancellationToken = default);

    Task SaveReleaseAsync(string kind, int id, DeezerAlbumFacts? facts, DateTime now, CancellationToken cancellationToken = default);
}

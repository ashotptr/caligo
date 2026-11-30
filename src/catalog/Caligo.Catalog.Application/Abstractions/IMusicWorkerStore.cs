using Caligo.Catalog.Application.Music;

namespace Caligo.Catalog.Application.Abstractions;

public interface IMusicWorkerStore
{
    Task<WorkerState> GetAsync(CancellationToken cancellationToken = default);

    Task SetPausedAsync(bool paused, DateTime now, CancellationToken cancellationToken = default);

    Task SetRunNowAsync(int count, DateTime? until, DateTime now, CancellationToken cancellationToken = default);

    Task ConsumeAsync(bool runNow, DateTime? windowStart, DateTime now, CancellationToken cancellationToken = default);

    Task SaveScanAsync(string result, DateTime now, CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<short, int>> QueuedByPriorityAsync(CancellationToken cancellationToken = default);
}

public sealed class MusicSourceBusyException : Exception
{
    public MusicSourceBusyException(string source, TimeSpan retryAfter)
        : base($"{source} asked to wait {retryAfter.TotalSeconds:0} seconds.")
    {
        RetryAfter = retryAfter;
    }

    public TimeSpan RetryAfter { get; }
}

public record SpotifyAlbum(string Id, string Name, string Artist, string Url, string? ReleaseDate, int TotalTracks, string AlbumType);

public record SpotifyArtist(string Id, string Name);

public interface ISpotifyCatalog
{
    bool IsConfigured { get; }

    Task<SpotifyAlbum?> FindAlbumAsync(string artist, string album, CancellationToken cancellationToken = default);

    Task<SpotifyArtist?> FindArtistAsync(string name, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SpotifyAlbum>> ArtistAlbumsAsync(string artistId, CancellationToken cancellationToken = default);
}

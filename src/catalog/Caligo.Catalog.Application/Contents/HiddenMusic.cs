namespace Caligo.Catalog.Application.Contents;

public sealed record HiddenMusic(
    IReadOnlyList<int> ContentIds,
    IReadOnlyList<int> SongIds,
    IReadOnlyList<int> AlbumIds,
    IReadOnlyList<int> SingleIds)
{
    public static readonly HiddenMusic None = new(Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>());

    public IReadOnlyList<int> ArtistIds { get; init; } = Array.Empty<int>();

    public bool IsEmpty =>
        ContentIds.Count == 0 && SongIds.Count == 0 && AlbumIds.Count == 0 && SingleIds.Count == 0 && ArtistIds.Count == 0;

    public static IReadOnlyList<int> ArtistsWithNothingVisible(
        IReadOnlyCollection<(int ArtistId, int SongId)> songs,
        IReadOnlyCollection<(int ArtistId, int AlbumId)> albums,
        IReadOnlyCollection<(int ArtistId, int SingleId)> singles,
        IReadOnlySet<int> hiddenSongs,
        IReadOnlySet<int> hiddenAlbums,
        IReadOnlySet<int> hiddenSingles)
    {
        var visible = songs.Where(link => !hiddenSongs.Contains(link.SongId)).Select(link => link.ArtistId)
            .Concat(albums.Where(link => !hiddenAlbums.Contains(link.AlbumId)).Select(link => link.ArtistId))
            .Concat(singles.Where(link => !hiddenSingles.Contains(link.SingleId)).Select(link => link.ArtistId))
            .ToHashSet();

        return songs.Select(link => link.ArtistId)
            .Concat(albums.Select(link => link.ArtistId))
            .Concat(singles.Select(link => link.ArtistId))
            .Where(artistId => !visible.Contains(artistId))
            .Distinct()
            .OrderBy(artistId => artistId)
            .ToList();
    }
}

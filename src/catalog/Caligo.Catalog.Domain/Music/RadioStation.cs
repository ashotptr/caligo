namespace Caligo.Catalog.Domain.Music;

public class RadioStation
{
    public const int MaxNameLength = 100;
    public const int MaxSongs = 500;

    public int StationId { get; set; }

    public string Name { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

public class RadioStationSong
{
    public int StationId { get; set; }

    public int SongId { get; set; }

    public int Position { get; set; }

    public DateTime AddedAt { get; set; }
}

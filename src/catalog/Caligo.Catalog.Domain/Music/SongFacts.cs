namespace Caligo.Catalog.Domain.Music;

public class SongPlays
{
    public int SongId { get; set; }

    public long? Plays { get; set; }

    public long? Listeners { get; set; }

    public string? Source { get; set; }

    public DateTime CheckedAt { get; set; }
}

public class ReleaseFacts
{
    public string Kind { get; set; } = string.Empty;

    public int ReleaseId { get; set; }

    public bool Found { get; set; }

    public DateTime CheckedAt { get; set; }
}

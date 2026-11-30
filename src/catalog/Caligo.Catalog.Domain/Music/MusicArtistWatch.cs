using System.Globalization;

namespace Caligo.Catalog.Domain.Music;

public class MusicArtistWatch
{
    public int ArtistId { get; set; }

    public string? SpotifyArtistId { get; set; }

    public bool Enabled { get; set; } = true;

    public DateOnly? WatchingSince { get; set; }

    public DateTime? LastCheckedAt { get; set; }

    public string? LastFound { get; set; }

    public string? Message { get; set; }

    public static DateOnly? ReleaseDay(string? releaseDate)
    {
        if (string.IsNullOrWhiteSpace(releaseDate))
        {
            return null;
        }

        var formats = new[] { "yyyy-MM-dd", "yyyy-MM", "yyyy" };

        return DateOnly.TryParseExact(releaseDate, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
    }
}

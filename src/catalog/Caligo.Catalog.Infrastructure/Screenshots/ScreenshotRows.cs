namespace Caligo.Catalog.Infrastructure.Screenshots
{
    public enum ScreenshotKind
    {
        Wrapped,
        Playlist
    }

    public enum ScreenshotItemKind
    {
        Artist,
        Song,
        Genre
    }

    public class ScreenshotReadRow
    {
        public int ReadId { get; set; }

        public int UserId { get; set; }

        public ScreenshotKind Kind { get; set; }

        public string Title { get; set; } = string.Empty;

        public string? Service { get; set; }

        public int? Year { get; set; }

        public int? MinutesListened { get; set; }

        public string Summary { get; set; } = string.Empty;

        public string ScreenText { get; set; } = string.Empty;

        public int Pictures { get; set; }

        public int Dropped { get; set; }

        public DateTime CreatedAt { get; set; }

        public List<ScreenshotItemRow> Items { get; set; } = new();
    }

    public class ScreenshotItemRow
    {
        public int ItemId { get; set; }

        public int ReadId { get; set; }

        public ScreenshotItemKind Kind { get; set; }

        public int Position { get; set; }

        public string Name { get; set; } = string.Empty;

        public string? Artist { get; set; }

        public string? Album { get; set; }

        public int? ContentId { get; set; }

        public int? ArtistId { get; set; }

        public string? CurationLine { get; set; }
    }

    public class ScreenshotUseRow
    {
        public int UserId { get; set; }

        public DateOnly Day { get; set; }

        public int Reads { get; set; }
    }
}

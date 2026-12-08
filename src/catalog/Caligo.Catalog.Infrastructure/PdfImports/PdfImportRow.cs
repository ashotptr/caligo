namespace Caligo.Catalog.Infrastructure.PdfImports
{
    public static class PdfImportStatus
    {
        public const string Waiting = "waiting";
        public const string Reading = "reading";
        public const string Writing = "writing";
        public const string Done = "done";
        public const string Failed = "failed";

        public static readonly string[] Open = [Waiting, Reading, Writing];
    }

    public class PdfImportRow
    {
        public int ImportId { get; set; }

        public string AuthorId { get; set; } = string.Empty;

        public string FileName { get; set; } = string.Empty;

        public string Status { get; set; } = PdfImportStatus.Waiting;

        public string? Step { get; set; }

        public int Attempts { get; set; }

        public int Pages { get; set; }

        public int TextPages { get; set; }

        public int ScannedPages { get; set; }

        public int Dropped { get; set; }

        public string? Error { get; set; }

        public int? PostId { get; set; }

        public DateTime CreatedAt { get; set; }

        public DateTime? FinishedAt { get; set; }
    }
}
